using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    // Only the ordinary empty stage produced by the existing S-01 stage
    // deletion route. The durable old receipt is read, not reconstructed.
    internal sealed record StageForgetBasis(SqlStageRestoreCommand.Original Stage, string NativeDigest,
        Guid DeleteOperation, Guid DeleteSession, string RequestHash, JsonElement Envelope)
    {
        internal string FamilyDigest=>SqlActSignatureCommand.Digest(Stage);
    }

    private static SqlWriteDependencyException InvalidStageForget()=>
        new("Не подтверждён пустой неподписанный этап и его исходное удаление. Снимок оставлен в корзине.");

    internal static (long OldId,long Parent,long ObjectId) RequireEmptyStageForgetEnvelope(JsonElement root)
    {
        TrashRestoreSafety.ValidateSnapshot(root,"contract",allowStage:true);
        var row=root.GetProperty("contracts")[0];
        bool IsNull(string field)=>row.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.Null;
        bool IsText(string field,string value)=>row.TryGetProperty(field,out var text)&&text.ValueKind==JsonValueKind.String&&text.GetString()==value;
        bool IsZero(string field)=>IsNull(field)||row.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.Number&&
            value.TryGetDouble(out var number)&&number==0d;
        long Key(string field)=>row.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.Number&&
            value.TryGetInt64(out var key)&&key>0?key:throw InvalidStageForget();
        if(root.GetProperty("systems").GetArrayLength()!=0 || root.GetProperty("positions").GetArrayLength()!=0 ||
            !IsNull("agreement_id") || !IsNull("company_id") || !IsNull("base_contract_id") || !IsNull("stage_sum") ||
            row.GetProperty("stage_rest").ValueKind!=JsonValueKind.False || !IsText("annex_number","") ||
            !(IsText("form","")||IsText("form","kp")) || !IsText("smr_mode","sum") ||
            new[]{"smr_amount","transport_amount","pnr_amount","discount_percent","transport_cost","pnr_cost",
                "consumables_cost","other_cost","reserve_cost"}.Any(field=>!IsZero(field)) ||
            !IsNull("declared_material") || !IsNull("declared_total")) throw InvalidStageForget();
        _=Key("stage_no");
        var identity=(Key("id"),Key("stage_of"),Key("object_id"));
        if(identity.Item1==identity.Item2) throw InvalidStageForget();
        return identity;
    }

    internal static string RequireStageForgetSourceDigest(JsonElement envelope,string nativeDigest)
    {
        // StageDelete's receipt stores SHA-256 of exact UTF-8 payload; the
        // current reader hashes native UTF-16. Compare both exact bytes, not
        // a normalized/re-serialized JSON object or a missing original.
        var payload=envelope.GetRawText();
        if(payload.Length>SqlWriteBinaryCodec.MaxTextLength ||
            Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(payload)))!=nativeDigest) throw InvalidStageForget();
        using var source=new StringReader(payload);
        return DigestPayload(source);
    }

    internal static Guid StageForgetOperation(string details,long trashId,string expectedPrefix)
    {
        var suffix=":trash:"+trashId.ToString(CultureInfo.InvariantCulture);
        var marker=details.LastIndexOf(" | S1:",StringComparison.Ordinal);
        if(marker<0 || !details.AsSpan(0,marker).SequenceEqual(expectedPrefix.AsSpan()) ||
            !details.EndsWith(suffix,StringComparison.Ordinal) || details.Length-marker!=6+32+suffix.Length ||
            !Guid.TryParseExact(details.AsSpan(marker+6,32),"N",out var operation) || operation==Guid.Empty ||
            !details.AsSpan(marker+6,32).SequenceEqual(operation.ToString("N").AsSpan())) throw InvalidStageForget();
        return operation;
    }

    private static bool DigestValue(SqlWriteValue value)=>value.Value is string text && text.Length==64 &&
        text.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');

    internal static void RequireStageForgetReceipt(byte[] receipt,byte[] notification,Guid operation,Guid session,Guid epoch,
        string requestHash,long oldId,long parent,string exactDigest)
    {
        // This narrow consumer inspects only the existing immutable stage
        // deletion receipt format. Standard replay still needs the original
        // full intent and cannot use this as a weaker execution/retry path.
        if(receipt.Length>4096 || notification.Length>4096 || operation==Guid.Empty || session==Guid.Empty || epoch==Guid.Empty)
            throw InvalidStageForget();
        using var stream=new MemoryStream(receipt,writable:false);
        using var reader=new BinaryReader(stream);
        if(!SqlWriteBinaryCodec.MatchesJournalIdentity(reader,SqlWriteReceiptCodec.Version,operation,session,null,requestHash))
            throw InvalidStageForget();
        var count=SqlWriteBinaryCodec.ReadJournalCount(reader,SqlWriteBinaryCodec.MinTargetSize+2);
        if(count is not (3 or 6)) throw InvalidStageForget();
        var changes=new List<SqlWriteAppliedChange>(count);
        for(var i=0;i<count;i++) changes.Add(new(SqlWriteBinaryCodec.Target(reader),SqlWriteBinaryCodec.Scalar(reader),SqlWriteBinaryCodec.Scalar(reader)));
        if(stream.Position!=stream.Length || !changes.Select(c=>c.Target).SequenceEqual(changes.Select(c=>c.Target).Distinct()
            .OrderBy(t=>t.Entity).ThenBy(t=>t.Id).ThenBy(t=>t.Field,StringComparer.Ordinal))) throw InvalidStageForget();
        SqlWriteAppliedChange Find(long id,string field)=>changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Contract,id,field))
            ?? throw InvalidStageForget();
        var exists=Find(oldId,"stage_exists"); var snapshot=Find(oldId,"stage_trash_snapshot"); var membership=Find(parent,"stage_membership");
        if(!exists.Before.MatchesNative(true)||!exists.After.MatchesNative(false)||!snapshot.Before.MatchesNative(null)||
            !snapshot.After.MatchesNative(exactDigest)||!DigestValue(membership.Before)||!DigestValue(membership.After)||
            membership.Before.Equals(membership.After)) throw InvalidStageForget();
        if(count==6)
        {
            var mode=Find(parent,"smr_mode"); var smr=Find(parent,"smr_amount"); var transport=Find(parent,"transport_amount");
            if(mode.Before.Value is not (null or string)||!mode.After.MatchesNative("sum")||
                smr.Before.Value is not (null or double)||smr.After.Value is not double||
                transport.Before.Value is not (null or double)||transport.After.Value is not double) throw InvalidStageForget();
        }
        var feed=SqlWriteNotificationCodec.Decode(notification,operation,session,epoch,requestHash,0);
        if(!feed.Targets.SequenceEqual(changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target))) throw InvalidStageForget();
    }

    internal static StageForgetBasis ReadStageForget(SqlConnection conn,SqlTransaction tx,StageRestoreRecord record,
        Guid epoch,bool forWrite,CancellationToken token)
    {
        var root=record.Document.RootElement;
        var (oldId,parent,objectId)=RequireEmptyStageForgetEnvelope(root);
        if(record.Entry.Kind!="contract"||record.Entry.Rows!=0||record.Entry.DeletedAt is null||string.IsNullOrWhiteSpace(record.Entry.DeletedBy))
            throw InvalidStageForget();
        _=ReadCompleteEmptyContractRow(conn,tx,root); // same exact native contract columns; no DS/Stage field coercion
        var sourceDigest=RequireStageForgetSourceDigest(root,record.PayloadDigest);
        Guid operation;
        using(var audit=new SqlCommand("""
            SELECT TOP(2) details,[user] FROM dbo.change_log
            WHERE entity=N'contract' AND entity_id=@old AND action=N'delete' AND contract_id=@old AND object_id IS NULL
                AND RIGHT(details,LEN(@suffix)) COLLATE Latin1_General_100_BIN2=@suffix;
            """,conn,tx))
        {
            audit.Parameters.Add("@old",SqlDbType.BigInt).Value=oldId;
            audit.Parameters.Add("@suffix",SqlDbType.NVarChar,40).Value=":trash:"+record.Entry.Id.ToString(CultureInfo.InvariantCulture);
            using var cancel=SqlReadCancellation.Register(audit,token);
            using var r=SqlReadCancellation.ExecuteReader(audit,token);
            if(!r.Read()||r.IsDBNull(0)||r.IsDBNull(1)||r.GetString(1)!=record.Entry.DeletedBy) throw InvalidStageForget();
            operation=StageForgetOperation(r.GetString(0),record.Entry.Id,$"{record.Entry.ObjectName}: {record.Entry.Title}");
            if(r.Read()||r.NextResult()) throw InvalidStageForget();
        }
        Guid session; string hash;
        using(var journal=new SqlCommand("""
            SELECT client_session_id,request_hash,receipt_version,outcome,
                CASE WHEN DATALENGTH(receipt) BETWEEN 1 AND 4096 THEN receipt END,
                CASE WHEN DATALENGTH(notification) BETWEEN 1 AND 4096 THEN notification END
            FROM dbo.gmc_write_operations WHERE operation_id=@operation;
            """,conn,tx))
        {
            journal.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=operation;
            using var cancel=SqlReadCancellation.Register(journal,token);
            using var r=SqlReadCancellation.ExecuteReader(journal,token);
            if(!r.Read()||r.GetInt32(2)!=SqlWriteReceiptCodec.Version||r.GetByte(3)!=1||r.IsDBNull(4)||r.IsDBNull(5))
                throw InvalidStageForget();
            session=r.GetGuid(0); hash=Convert.ToHexString((byte[])r.GetValue(1));
            RequireStageForgetReceipt((byte[])r.GetValue(4),(byte[])r.GetValue(5),operation,session,epoch,hash,oldId,parent,sourceDigest);
            if(r.Read()||r.NextResult()) throw InvalidStageForget();
        }
        // Reuse the empty-document exact absence/referencing range guard and
        // the protected live stage-owner/distribution reader. No live mutation.
        using(var absent=new SqlCommand(SqlServerWorkspace.SqlEmptyKpTrashCommand.ShapeSql(forWrite,present:false),conn,tx))
        {
            absent.Parameters.Add("@id",SqlDbType.BigInt).Value=oldId;
            absent.Parameters.Add("@owner",SqlDbType.BigInt).Value=objectId;
            if(SqlReadCancellation.Scalar(absent,token) is not true) throw InvalidStageForget();
        }
        var hold=forWrite?" WITH(HOLDLOCK,FORCESEEK)":"";
        using(var owner=new SqlCommand("SELECT id FROM dbo.contracts"+hold+
            " WHERE id=@parent AND object_id=@owner AND company_id IS NULL AND agreement_id IS NULL;",conn,tx))
        {
            owner.Parameters.Add("@parent",SqlDbType.BigInt).Value=parent;
            owner.Parameters.Add("@owner",SqlDbType.BigInt).Value=objectId;
            if(SqlReadCancellation.Scalar(owner,token) is not long id||id!=parent) throw InvalidStageForget();
        }
        var stage=SqlStageRestoreCommand.Read(conn,tx,record.Entry.Id,record,token,protectWholeGroup:true);
        if(stage.Group.Epoch!=epoch||stage.Snapshot.OldId!=oldId||stage.Snapshot.FullId!=parent||stage.Snapshot.ObjectId!=objectId||
            stage.Snapshot.AgreementId is not null||stage.Money.Stages.Any(s=>!s.Rest && (s.Locked||s.Target.Value is not null)))
            throw InvalidStageForget();
        if(!forWrite) _=RequireNoExternalDependencies(conn,tx,root);
        return new(stage,record.PayloadDigest,operation,session,hash,root.Clone());
    }

    internal static void VerifyStageForgetExternal(SqlConnection conn,SqlTransaction tx,StageForgetBasis source)=>
        _=RequireNoExternalDependencies(conn,tx,source.Envelope);

    internal static void RequireSameStageForget(StageForgetBasis before,StageForgetBasis current)
    {
        if(current.NativeDigest!=before.NativeDigest||current.DeleteOperation!=before.DeleteOperation||
            current.DeleteSession!=before.DeleteSession||current.RequestHash!=before.RequestHash||current.FamilyDigest!=before.FamilyDigest||
            !current.Stage.Money.PreservesIndependentParentMoney(before.Stage.Money)) throw InvalidStageForget();
    }
}
