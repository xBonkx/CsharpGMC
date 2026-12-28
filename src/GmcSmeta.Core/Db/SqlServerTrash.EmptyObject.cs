using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    internal const string EmptyObjectMarker = "s1_empty_object_v1";

    internal static Dictionary<string,object?> CaptureEmptyObject(SqlConnection conn,SqlTransaction tx,long id,
        out string name,out SavedFolderMode mode,out string digest,out EmptyFolderRestoreProof proof)
    {
        // Caller has already proved that no ordinary members/references exist.
        // Reuse the native folder snapshot, source row equality and archive checks.
        var dump=BuildObjectDump(conn,tx,id,out digest,out var captured,protectedEmpty:true);
        proof=captured ?? throw new SqlWriteDependencyException("Нет полного исходного заголовка пустой папки.");
        var row=((List<Dictionary<string,object?>>)dump["objects"]!).Single();
        name=row["name"] as string ?? throw new InvalidDataException("Missing native folder name.");
        if((row["form"] is not (null or "")) || row["archived_on"] is not null ||
            string.IsNullOrWhiteSpace(name) || name.Length>255) throw new SqlWriteDependencyException("Недоступная пустая папка.");
        mode=SavedFolderMode.Decode(JsonSerializer.SerializeToElement(dump,JsonOptions))
            ?? throw new InvalidDataException("Missing native folder mode.");
        return dump;
    }

    internal static void RequireCapturedEmptyHeader(SqlConnection conn,SqlTransaction tx,long id,
        EmptyFolderRestoreProof proof) => proof.RequireSourceHeader(DumpRows(conn,tx,"objects",[id],"id"));

    internal static long KeepCapturedEmptyObject(SqlConnection conn,SqlTransaction tx,
        Dictionary<string,object?> dump,SqlServerWorkspace.SqlEmptyObjectTrashCommand command)
    {
        var b=command.Source;
        return Store(conn,tx,"object",b.Name,b.Name,MarkEmptyObject(dump,command)).Id;
    }

    internal static Dictionary<string,object?> MarkEmptyObject(Dictionary<string,object?> dump,
        SqlServerWorkspace.SqlEmptyObjectTrashCommand command)
    {
        var c=command.Source.Cursor;
        return new(dump)
        {
            [EmptyObjectMarker]=new KpReceiptMarker(command.Intent.OperationId,command.Intent.ClientSessionId,
                c.ProtocolEpoch,c.Version,c.TrackingStartVersion,c.JournalTableObjectId)
        };
    }

    internal static (JsonDocument Document,SqlServerWorkspace.SqlEmptyObjectTrashCommand Command) DecodeEmptyObject(
        JsonElement root,TrashEntry entry,string nonce,Guid epoch)
    {
        if(entry.Id<=0 || entry.Kind!="object" || entry.Rows!=0 || entry.Title!=entry.ObjectName ||
            string.IsNullOrWhiteSpace(entry.Title) || entry.DeletedAt is null || string.IsNullOrWhiteSpace(entry.DeletedBy) ||
            !root.TryGetProperty(EmptyObjectMarker,out var field)) throw new SqlWriteDependencyException("Неверная запись корзины.");
        var (m,source)=ReadLifecycleMarker(root,EmptyObjectMarker,field,epoch);
        var doc=JsonDocument.Parse(source);
        try
        {
            var raw=doc.RootElement;
            TrashRestoreSafety.ValidateSnapshot(raw,"object");
            if(raw.EnumerateObject().Any(p=>p.Name is not ("objects" or SavedFolderMode.Section) && p.Value.GetArrayLength()!=0) ||
                raw.GetProperty("objects").GetArrayLength()!=1) throw new InvalidDataException("Expected a single empty folder.");
            var row=raw.GetProperty("objects")[0];
            var id=row.GetProperty("id").GetInt64();
            if(row.GetProperty("name").GetString()!=entry.Title || row.GetProperty("archived_on").ValueKind!=JsonValueKind.Null ||
                row.GetProperty("form").GetString() is not (null or "")) throw new InvalidDataException("Invalid folder header.");
            var mode=SavedFolderMode.Decode(raw) ?? throw new InvalidDataException("Missing folder mode.");
            var cursor=new SqlWriteFeedCursor(m.Epoch,m.Version,m.TrackingStartVersion,m.JournalTableObjectId);
            var cmd=new SqlServerWorkspace.SqlEmptyObjectTrashCommand(nonce,
                new(cursor,id,entry.Title,mode,NativeTrashPayloadDigest(source)),m.Operation,m.Session);
            return (doc,cmd);
        }
        catch {doc.Dispose();throw;}
    }

    // Ordinary Restore/Forget still reject the unknown marker; only the typed
    // consumer gets the clean payload after binding the source ID to its receipt.
    internal static JsonDocument OpenConfirmedEmptyObject(SqlConnection conn,SqlTransaction tx,StageRestoreRecord record,
        string nonce,Guid epoch,bool locked,CancellationToken token,SqlWriteIntent? expected=null)
    {
        var (doc,cmd)=DecodeEmptyObject(record.Document.RootElement,record.Entry,nonce,epoch);
        try
        {
            if(expected is not null && (cmd.Intent.OperationId!=expected.OperationId ||
                cmd.Intent.ClientSessionId!=expected.ClientSessionId || cmd.Intent.RequestFingerprint!=expected.RequestFingerprint))
                throw new SqlWriteDependencyException("Не совпала исходная квитанция папки.");
            RequireLifecyclePair(conn,tx,locked,cmd.Kind,SqlStandaloneTrashRestoreCommand.FixtureKind,token);
            var payload=SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(cmd.Intent),SqlWriteGeneratedIds.PayloadBytes(1),token)
                ?? throw new SqlWriteDependencyException("Нет квитанции исходного переноса.");
            if(SqlWriteGeneratedIds.Decode(payload,cmd.Intent,nonce,1).Single()!=record.Entry.Id)
                throw new SqlWriteDependencyException("Квитанция относится к другой записи корзины.");
            SqlEmptyFolderTrashRanges.Require(conn,tx,token);
            RequireEmptyObjectRetired(conn,tx,cmd.Source.Id,locked,token);
            return doc;
        }
        catch {doc.Dispose();throw;}
    }

    // A selected historical folder must not acquire the legacy path if a stored
    // protected envelope was stripped or its payload replaced. Use the existing
    // immutable move audit, whose suffix contains its generated *trash* ID, not
    // the old object ID supplied by the possibly edited JSON. This runs only on
    // an unmarked selected object, never for a grid scan or a marked happy path.
    internal static void RequireNoStrippedEmptyObjectMarker(SqlConnection conn,SqlTransaction tx,long trashId,CancellationToken token)
    {
        using var cmd=new SqlCommand("""
            SELECT TOP(1) 1 FROM dbo.change_log
            WHERE entity=N'object' AND action=N'delete' AND entity_id=object_id AND contract_id IS NULL
              AND CHARINDEX(N' | S1:',details)>0
              AND RIGHT(details,LEN(@suffix)) COLLATE Latin1_General_100_BIN2=@suffix;
            """,conn,tx);
        cmd.Parameters.Add("@suffix",System.Data.SqlDbType.NVarChar,40).Value=
            FormattableString.Invariant($":trash:{trashId}");
        if(SqlReadCancellation.Scalar(cmd,token) is not null)
            throw new SqlWriteDependencyException("Исходная квитанция есть, но маркер снимка этой папки отсутствует. Запись оставлена в корзине.");
    }

    internal static void RequireEmptyObjectRetired(SqlConnection conn,SqlTransaction tx,long id,bool locked,CancellationToken token)
    {
        SqlEmptyFolderTrashRanges.RequireState(conn,tx,id,locked,present:false,token);
        if(SavedFolderMode.Read(conn,tx,id,forInsert:locked,token).Exists)
            throw new SqlWriteDependencyException("Исходный ключ режима папки ещё существует.");
        RequireNoExternalFolderRefs(conn,tx,id);
    }

    internal static void RequireNoExternalFolderRefs(SqlConnection conn,SqlTransaction tx,long id) =>
        _=RequireNoExternalDependencies(conn,tx,JsonSerializer.SerializeToElement(new{objects=new[]{new{id}}}));
}
