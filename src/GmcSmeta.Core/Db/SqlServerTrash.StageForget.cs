using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    // Only an ordinary independent stage produced by the existing S-01 stage
    // deletion route. The durable old receipt is read, not reconstructed.
    internal sealed record StageForgetBasis(SqlStageRestoreCommand.Original Stage, string NativeDigest,
        Guid DeleteOperation, Guid DeleteSession, string RequestHash, JsonElement Envelope, StageForgetDeletionWitness Deletion)
    {
        internal long? DeleteAuditId { get; init; }
        internal string FamilyDigest=>SqlActSignatureCommand.Digest(Stage);
        internal long? CompanyId=>StageForgetCompany(Envelope.GetProperty("contracts")[0]);
    }

    private static SqlWriteDependencyException InvalidStageForget()=>
        new("Не подтверждён обычный неподписанный этап и его исходное удаление. Снимок оставлен в корзине.");

    internal sealed record StageForgetShape(long OldId,long Parent,long ObjectId,long[] Systems,long[] Positions,bool HasNonzeroQuantity,
        long? CompanyId);

    private static long? StageForgetCompany(JsonElement contract)
    {
        if(!contract.TryGetProperty("company_id",out var value)) throw InvalidStageForget();
        if(value.ValueKind==JsonValueKind.Null) return null;
        if(value.ValueKind==JsonValueKind.Number&&value.TryGetInt64(out var key)&&key>0) return key;
        throw InvalidStageForget();
    }

    internal static StageForgetShape RequireStageForgetEnvelope(JsonElement root)
    {
        TrashRestoreSafety.ValidateSnapshot(root,"contract",allowStage:true);
        var row=root.GetProperty("contracts")[0];
        static bool IsNull(JsonElement fields,string field)=>fields.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.Null;
        static bool IsText(JsonElement fields,string field,string value)=>fields.TryGetProperty(field,out var text)&&text.ValueKind==JsonValueKind.String&&text.GetString()==value;
        static bool IsZero(JsonElement fields,string field)=>IsNull(fields,field)||fields.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.Number&&
            value.TryGetDouble(out var number)&&number==0d;
        static bool Finite(JsonElement fields,string field)=>IsNull(fields,field)||fields.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.Number&&
            value.TryGetDouble(out var number)&&double.IsFinite(number);
        static bool EmptyJson(JsonElement fields,string field)=>IsNull(fields,field)||IsText(fields,field,"")||IsText(fields,field,"{}");
        static long Key(JsonElement fields,string field)=>fields.TryGetProperty(field,out var value)&&value.ValueKind==JsonValueKind.Number&&
            value.TryGetInt64(out var key)&&key>0?key:throw InvalidStageForget();
        var company=StageForgetCompany(row);
        if(!IsNull(row,"agreement_id") || !IsNull(row,"base_contract_id") || !IsNull(row,"stage_sum") ||
            row.GetProperty("stage_rest").ValueKind!=JsonValueKind.False || !IsText(row,"annex_number","") ||
            !(IsText(row,"form","")||IsText(row,"form","kp")) || !IsText(row,"smr_mode","sum") ||
            new[]{"smr_amount","transport_amount","pnr_amount","discount_percent","transport_cost","pnr_cost",
                "consumables_cost","other_cost","reserve_cost"}.Any(field=>!IsZero(row,field)) ||
            !IsNull(row,"declared_material") || !IsNull(row,"declared_total")) throw InvalidStageForget();
        _=Key(row,"stage_no");
        var oldId=Key(row,"id"); var parent=Key(row,"stage_of");
        if(oldId==parent) throw InvalidStageForget();
        var sections=root.GetProperty("systems"); var positions=root.GetProperty("positions");
        // The company's directory key and exact live parent affiliation
        // are checked in ReadStageForget for both empty and populated stages.
        // ValidateSnapshot has already proved ownership and acyclic parents;
        // admit only the ordinary two-level section/direct-component tree.
        if(sections.GetArrayLength()+(long)positions.GetArrayLength()>SqlWriteGeneratedIds.MaxCount) throw InvalidStageForget();
        var sectionRows=sections.EnumerateArray().ToDictionary(section=>Key(section,"id"));
        var positionRows=positions.EnumerateArray().ToDictionary(position=>Key(position,"id"));
        var systems=new List<long>(sections.GetArrayLength());
        foreach(var section in sections.EnumerateArray())
        {
            if(!IsNull(section,"stage_sys_src")||!IsZero(section,"smr_amount")||
                !IsNull(section,"parent_id") && (!sectionRows.TryGetValue(Key(section,"parent_id"),out var parentSection) ||
                    !IsNull(parentSection,"parent_id"))) throw InvalidStageForget();
            systems.Add(Key(section,"id"));
        }
        var ids=new List<long>(positions.GetArrayLength());
        bool nonzero=false;
        foreach(var position in positions.EnumerateArray())
        {
            // Keep the literal native volume (even a tiny positive number),
            // not an amount rounded to zero. Any nonzero independent root
            // or child enters Forget only after the last-stage receipt proof.
            if(!IsNull(position,"stage_src")||!Finite(position,"qty")||
                !IsNull(position,"parent_id") && (!positionRows.TryGetValue(Key(position,"parent_id"),out var parentPosition) ||
                    !IsNull(parentPosition,"parent_id") || Key(position,"system_id")!=Key(parentPosition,"system_id") ||
                    !IsZero(position,"price") || !IsZero(position,"work_price") || !IsZero(position,"work_sell") || !IsZero(position,"work_cost"))||
                (!IsNull(position,"qty")&&position.GetProperty("qty").GetDouble()<0)||
                !IsNull(position,"area_manual")||!EmptyJson(position,"extra_json")||!EmptyJson(position,"formulas")||
                position.GetProperty("out_of_kp").ValueKind!=JsonValueKind.False ||
                new[]{"price","purchase_price","work_price","work_sell","work_cost"}.Any(field=>!Finite(position,field))) throw InvalidStageForget();
            nonzero|=!IsZero(position,"qty");
            ids.Add(Key(position,"id"));
        }
        return new(oldId,parent,Key(row,"object_id"),systems.Order().ToArray(),ids.Order().ToArray(),nonzero,company);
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

    internal sealed record StageForgetDeletionWitness(string BeforeMembership,string AfterMembership,bool RecomputedParent);

    internal static StageForgetDeletionWitness RequireStageForgetReceipt(byte[] receipt,byte[] notification,Guid operation,Guid session,Guid epoch,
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
        return new((string)membership.Before.Value!,(string)membership.After.Value!,count==6);
    }

    internal static void RequireIndependentStageDeletion(StageForgetShape shape,StageForgetDeletionWitness deletion,
        SqlStageRestoreCommand.Original current)
    {
        if(!shape.HasNonzeroQuantity) return;
        var ids=RequireIndependentStageFamily(shape,deletion,current);
        // An ordinary single discard proves exactly one removed native ID.
        if(deletion.BeforeMembership!=SqlStageDeleteCommand.MembershipIds(ids.Append(shape.OldId)) ||
            deletion.AfterMembership!=SqlStageDeleteCommand.MembershipIds(ids))
            throw InvalidIndependentStageForget();
    }

    private static SqlWriteDependencyException InvalidIndependentStageForget()=>
        new("Не подтверждено удаление самостоятельного этапа без пересчёта сумм полного КП. Снимок оставлен в корзине.");

    // Shared live-family predicate. The group consumer proves the missing
    // membership edges as one contiguous chain, never with a weaker shape.
    private static long[] RequireIndependentStageFamily(StageForgetShape shape,StageForgetDeletionWitness deletion,
        SqlStageRestoreCommand.Original current)
    {
        var members=current.Group.Members.OrderBy(m=>m.Id).ToArray();
        var stages=current.Money.Stages.OrderBy(s=>s.Id).ToArray();
        var parts=current.Parts.OrderBy(p=>p.Id).ToArray();
        var ids=stages.Select(s=>s.Id).ToArray();
        static decimal? Amount(SqlWriteValue value)=>value.Value switch
        { null=>0m,double native when double.IsFinite(native)=>Money.FromDouble(native),_=>null };
        if(deletion.RecomputedParent || current.Snapshot.OldId!=shape.OldId ||
            current.Snapshot.FullId!=shape.Parent || current.Snapshot.ObjectId!=shape.ObjectId ||
            current.Snapshot.CompanyId!=shape.CompanyId || current.Snapshot.AgreementId is not null ||
            current.Group.FullId!=shape.Parent || current.Group.ObjectId!=shape.ObjectId ||
            current.Group.AgreementId is not null || current.Group.Rest || current.Money.HasProtectedDocuments ||
            ids.Any(id=>id<=0 || id==shape.OldId) || ids.Distinct().Count()!=ids.Length ||
            !members.Select(m=>m.Id).SequenceEqual(ids) || !parts.Select(p=>p.Id).SequenceEqual(ids) ||
            members.Any(m=>m.Rest || m.Locked || m.HasTarget || m.Number<=0 || m.Number==current.Snapshot.Number) ||
            members.Select(m=>m.Number).Distinct().Count()!=members.Length ||
            stages.Any(s=>s.Rest || s.Locked || s.Target.Value is not null || s.Form is not ("" or "kp") ||
                s.Mode.Value is not "sum") ||
            !parts.Zip(stages).All(p=>Amount(p.Second.Smr)==p.First.Smr && Amount(p.Second.Transport)==p.First.Transport) ||
            !current.Parts.SequenceEqual(current.ExpectedParts))
            throw InvalidIndependentStageForget();
        return ids;
    }

    internal static StageForgetBasis ReadStageForget(SqlConnection conn,SqlTransaction tx,StageRestoreRecord record,
        Guid epoch,bool forWrite,CancellationToken token)
    {
        var evidence=ReadStageForgetReceiptEvidence(conn,tx,record,epoch,token,verifyColumns:true);
        var root=record.Document.RootElement;var shape=evidence.Shape;var deletion=evidence.Deletion;
        var oldId=shape.OldId;var parent=shape.Parent;var objectId=shape.ObjectId;
        // Reuse the empty-document exact absence/referencing range guard and
        // the protected live stage-owner/distribution reader. No live mutation.
        using(var absent=new SqlCommand(SqlServerWorkspace.SqlEmptyKpTrashCommand.ShapeSql(forWrite,present:false),conn,tx))
        {
            absent.Parameters.Add("@id",SqlDbType.BigInt).Value=oldId;
            absent.Parameters.Add("@owner",SqlDbType.BigInt).Value=objectId;
            if(SqlReadCancellation.Scalar(absent,token) is not true) throw InvalidStageForget();
        }
        if(shape.Systems.Length!=0)
        {
            SqlKpCopyUndoSql.RequireRemovedStageRows(conn,tx,oldId,shape.Systems,shape.Positions,token);
            // Live physical PK/incoming SQL edges are already absent. Before
            // forgetting the last durable snapshot also check the shared
            // semantic references from *other* documents (m2 and KS @ID).
            // The same reviewed write proof runs again after the journal.
            if(forWrite) SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,oldId,shape.Positions,shape.Systems,
                allowOwnedAreaOrigins:false,requireSchema:false,token:token);
        }
        RequireStageForgetOwner(conn,tx,shape,forWrite,token);
        var stage=SqlStageRestoreCommand.Read(conn,tx,record.Entry.Id,record,token,protectWholeGroup:true);
        if(stage.Group.Epoch!=epoch||stage.Snapshot.OldId!=oldId||stage.Snapshot.FullId!=parent||stage.Snapshot.ObjectId!=objectId||
            stage.Snapshot.AgreementId is not null||stage.Money.Stages.Any(s=>!s.Rest && (s.Locked||s.Target.Value is not null)))
            throw InvalidStageForget();
        RequireIndependentStageDeletion(shape,deletion,stage);
        if(!forWrite) _=RequireNoExternalDependencies(conn,tx,root);
        return MakeStageForgetBasis(stage,record,evidence);
    }

    private sealed record StageForgetReceiptEvidence(StageForgetShape Shape,Guid Operation,Guid Session,
        string RequestHash,StageForgetDeletionWitness Deletion,long AuditId);

    private static StageForgetReceiptEvidence ReadStageForgetReceiptEvidence(SqlConnection conn,SqlTransaction tx,
        StageRestoreRecord record,Guid epoch,CancellationToken token,bool verifyColumns)
    {
        var root=record.Document.RootElement;
        var shape=RequireStageForgetEnvelope(root);
        var oldId=shape.OldId; var parent=shape.Parent;
        if(record.Entry.Kind!="contract"||record.Entry.Rows!=shape.Positions.Length||record.Entry.DeletedAt is null||string.IsNullOrWhiteSpace(record.Entry.DeletedBy))
            throw InvalidStageForget();
        if(verifyColumns)
        {
            var tables=new[]{"contracts","systems","positions"};
            var columns=LoadColumns(conn,tx,tables);
            foreach(var table in tables)
                RequireCompleteSnapshotColumns(columns[table],SnapshotRows(root,table,columns[table]));
        }
        var evidence=ReadStageDeleteReceipt(conn,tx,record,oldId,parent,epoch,token);
        return new(shape,evidence.Operation,evidence.Session,evidence.RequestHash,evidence.Deletion,evidence.AuditId);
    }

    // Shared lookup by the selected trash PK and native old stage key. The
    // audit only locates a candidate; the immutable terminal receipt binds
    // the exact serialized payload and old/parent keys in this protocol epoch.
    internal sealed record StageDeleteEvidence(Guid Operation, Guid Session, string RequestHash,
        StageForgetDeletionWitness Deletion, long AuditId, string PayloadDigest);

    private static StageDeleteEvidence ReadStageDeleteReceipt(SqlConnection conn,SqlTransaction tx,
        StageRestoreRecord record,long oldId,long parent,Guid epoch,CancellationToken token)
    {
        var sourceDigest=RequireStageForgetSourceDigest(record.Document.RootElement,record.PayloadDigest);
        Guid operation; long auditId;
        using(var audit=new SqlCommand("""
            SELECT TOP(2) details,[user],id FROM dbo.change_log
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
            auditId=SqlInteger.ReadInt64(r,2);
            if(auditId<=0||r.Read()||r.NextResult()) throw InvalidStageForget();
        }
        Guid session; string hash; StageForgetDeletionWitness deletion;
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
            deletion=RequireStageForgetReceipt((byte[])r.GetValue(4),(byte[])r.GetValue(5),operation,session,epoch,hash,oldId,parent,sourceDigest);
            if(r.Read()||r.NextResult()) throw InvalidStageForget();
        }
        return new(operation,session,hash,deletion,auditId,sourceDigest);
    }

    internal static StageDeleteEvidence RequireEmptyRestDeletion(SqlConnection conn,SqlTransaction tx,
        StageRestoreRecord record,string nonce,Guid epoch,long oldId,long fullId,IEnumerable<long> remaining,CancellationToken token)
    {
        if(record.Entry.Kind!="contract" || record.Entry.Rows!=0 || record.Entry.DeletedAt is null ||
            string.IsNullOrWhiteSpace(record.Entry.DeletedBy))
            throw new SqlWriteDependencyException("Нет исходной записи удаления пустого остатка.");
        var evidence=ReadStageDeleteReceipt(conn,tx,record,oldId,fullId,epoch,token);
        var identity=new SqlWriteGeneratedIds.RequestIdentity(evidence.Operation,evidence.Session,epoch,evidence.RequestHash);
        var bytes=SqlWriteGeneratedIds.ReadPayload(conn,tx,identity,SqlWriteGeneratedIds.PayloadBytes(1),token);
        if(bytes is null || SqlWriteGeneratedIds.Decode(bytes,identity,nonce,1).Single()!=record.Entry.Id ||
            evidence.Deletion.RecomputedParent ||
            evidence.Deletion.BeforeMembership!=SqlStageDeleteCommand.MembershipIds(remaining.Append(oldId)) ||
            evidence.Deletion.AfterMembership!=SqlStageDeleteCommand.MembershipIds(remaining))
            throw new SqlWriteDependencyException("Квитанция не подтверждает этот остаток, его запись корзины и состав этапов.");
        return evidence;
    }

    private static StageForgetBasis MakeStageForgetBasis(SqlStageRestoreCommand.Original stage,
        StageRestoreRecord record,StageForgetReceiptEvidence evidence)=>
        new(stage,record.PayloadDigest,evidence.Operation,evidence.Session,evidence.RequestHash,
            record.Document.RootElement.Clone(),evidence.Deletion){DeleteAuditId=evidence.AuditId};

    private static void RequireStageForgetOwner(SqlConnection conn,SqlTransaction tx,StageForgetShape shape,bool forWrite,CancellationToken token)
    {
        var parent=shape.Parent;var objectId=shape.ObjectId;
        var hold=forWrite?" WITH(HOLDLOCK,FORCESEEK)":"";
        using(var owner=new SqlCommand("SELECT id FROM dbo.contracts"+hold+
            " WHERE id=@parent AND object_id=@owner AND agreement_id IS NULL" +
            " AND (company_id=@company OR (company_id IS NULL AND @company IS NULL));",conn,tx))
        {
            owner.Parameters.Add("@parent",SqlDbType.BigInt).Value=parent;
            owner.Parameters.Add("@owner",SqlDbType.BigInt).Value=objectId;
            owner.Parameters.Add("@company",SqlDbType.BigInt).Value=(object?)shape.CompanyId??DBNull.Value;
            if(SqlReadCancellation.Scalar(owner,token) is not long id||id!=parent) throw InvalidStageForget();
        }
    }

    internal static void VerifyStageForgetExternal(SqlConnection conn,SqlTransaction tx,StageForgetBasis source)=>
        _=RequireNoExternalDependencies(conn,tx,source.Envelope);

    internal static void RequireSameStageForget(StageForgetBasis before,StageForgetBasis current)
    {
        if(current.NativeDigest!=before.NativeDigest||current.DeleteOperation!=before.DeleteOperation||
            current.DeleteSession!=before.DeleteSession||current.RequestHash!=before.RequestHash||current.Deletion!=before.Deletion||
            current.DeleteAuditId!=before.DeleteAuditId||
            current.FamilyDigest!=before.FamilyDigest||
            !current.Stage.Money.PreservesIndependentParentMoney(before.Stage.Money)) throw InvalidStageForget();
    }
}
