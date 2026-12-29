using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Восстановление из корзины SQL Server — перенос trash.py (restore/list/purge/days_left).
/// Снимок объекта или документа вставляется с НОВЫМИ id (старые могли быть заняты) и
/// перезаписью ссылок: внутри копии — на новые id, наружу — сохраняются, если цель
/// ещё существует, иначе восстановление отклоняется. Ссылки на ещё не вставленные строки копии (FK NO ACTION)
/// откладываются и проставляются отдельным UPDATE, как в Python. Запись корзины
/// удаляется, журнал и новая ревизия пишутся в одной транзакции.
/// </summary>
public static partial class SqlServerTrash
{
    public sealed record TrashEntry(long Id, string Kind, string Title, string ObjectName,
        long Rows, DateTime? DeletedAt, string DeletedBy)
    {
        // Only a scoped list projection; persisted evidence is compared separately.
        internal long? StageOf { get; init; }
        internal bool StageForgetCandidate { get; init; }
        internal bool IsEmptyRestSnapshot { get; init; }
        internal bool IsPairedEmptyDop { get; init; }
        internal bool IsProtectedEmptyFolder { get; init; }
        internal bool EmptyFolderRestoreAvailable { get; init; }
        internal bool PairedEmptyDopRestoreAvailable { get; init; }
        internal bool IsProcurementKpSnapshot { get; init; }
        internal bool ProcurementSnapshotRestoreAvailable { get; init; }
        internal bool IsLegacyAreaKpSnapshot { get; init; }
        internal bool LegacyAreaSnapshotRestoreAvailable { get; init; }
        public int DaysLeft => DeletedAt is DateTime deleted
            ? Math.Max(0, Days - (DateTime.Now - deleted).Days)
            : Days;
    }

    internal static bool SameTrashMetadata(TrashEntry a, TrashEntry b) =>
        a.Id == b.Id && a.Kind == b.Kind && a.Title == b.Title &&
        a.ObjectName == b.ObjectName && a.Rows == b.Rows &&
        a.DeletedAt == b.DeletedAt && a.DeletedBy == b.DeletedBy;

    public sealed record RestoredItem(string Kind, long Id)
    {
        internal SavedFolderMode? FolderMode { get; init; }
    }

    // Both estimate and shell owners consume the exact same native receipt
    // projection. No guessed restored IDs or duplicate journal lookups.
    internal static IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadScopedLifecycleReceipt(
        SqlConnection conn, SqlTransaction tx, ISqlWriteAdapter adapter, CancellationToken token,
        out (long ObjectId, long? DocumentId)? restoredIdentity,
        SqlWriteFeedCursor? cursor = null, byte[]? expectedGenerated = null)
    {
        restoredIdentity = null;
        switch (adapter)
        {
            case SqlStageRestoreCommand stageRestore:
                var stageValues = stageRestore.ReadReceiptValues(conn, tx, token, out var restoredId,expectedGenerated);
                // A manual restore opens the returned document. Ctrl+Z
                // restores the same data but keeps the parent editor active.
                if (!stageRestore.IsOwnEmptyRestUndo)
                    restoredIdentity = (stageRestore.ObjectId, restoredId);
                return stageValues;
            case SqlStandaloneTrashRestoreCommand restore:
                var values = restore.ReadReceiptValues(conn, tx, token, out var objectId, out var documentId);
                restoredIdentity = (objectId, documentId);
                return values;
            case SqlEmptyDopTrashRestoreCommand paired:
                var pairedValues = paired.ReadReceiptValues(conn, tx, cursor, expectedGenerated, token, out var pairedId);
                restoredIdentity = (paired.ObjectId, pairedId);
                return pairedValues;
            case SqlTrashForgetCommand forget:
                return forget.ReadReceiptValues(conn, tx, token);
            default:
                return null;
        }
    }

    // Порядок следует trash.ORDER: родительские таблицы вставляются раньше дочерних.
    private static readonly string[] RestoreOrder =
    {
        "objects", "agreements", "contracts", "systems", "positions", "procurement", "shipments",
        "movements", "acts", "act_lines", "shipment_lines", "smr_costs",
        "attachments", "spec_revisions", "access_lists",
    };

    // Внешние ключи повторяют trash.FK.
    private static readonly IReadOnlyDictionary<string, string> RestoreForeignKeys =
        new Dictionary<string, string>
        {
            ["object_id"] = "objects", ["contract_id"] = "contracts", ["agreement_id"] = "agreements",
            ["base_contract_id"] = "contracts", ["system_id"] = "systems",
            ["position_id"] = "positions", ["act_id"] = "acts",
            ["shipment_id"] = "shipments", ["stage_of"] = "contracts",
            ["stage_src"] = "positions", ["stage_sys_src"] = "systems",
        };

    /// <summary>parent_id ссылается на ту же таблицу (trash.SELF_PARENT): родители раньше детей.</summary>
    private static readonly string[] SelfParentTables = { "systems", "positions" };

    private sealed record ColumnMeta(string Name, string DataType, bool Nullable);

    /// <summary>Записи корзины по убыванию времени удаления (Python UI trash_dialog.reload).</summary>
    public static IReadOnlyList<TrashEntry> List(string connectionString)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        return List(conn);
    }

    public static (IReadOnlyList<TrashEntry> Entries, string Revision) ReadSnapshot(string connectionString,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var conn = token.CanBeCanceled
            ? SqlServerDatabase.OpenAsync(connectionString, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Open(connectionString);
        string Revision() => token.CanBeCanceled
            ? SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Revision(conn);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var before = Revision();
            var entries = List(conn, token);
            var after = Revision();
            token.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(before) && before == after)
                return (entries, before);
        }
        throw new InvalidOperationException("Корзина изменилась при чтении. Откройте её повторно.");
    }

    internal static async Task<IReadOnlyList<TrashEntry>> ReadOwnedStageEntriesAsync(string cs, string nonce,
        long fullId, Guid epoch, CancellationToken token = default, bool includeStandalone = false,
        SqlWriteFeedCursor? displayed = null) =>
        (await ReadOwnedStageListAsync(cs, nonce, fullId, epoch, token, includeStandalone, displayed)
            .ConfigureAwait(false)).Entries;

    internal static Task<(IReadOnlyList<TrashEntry> Entries, SqlWriteFeedCursor Cursor)> ReadOwnedStageListAsync(
        string cs, string nonce, long fullId, Guid epoch, CancellationToken token, bool includeStandalone,
        SqlWriteFeedCursor? displayed) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            if (cursor.ProtocolEpoch != epoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола корзины.");
            return (List(conn, ct, tx, fullId, includeStandalone), cursor);
        }, token);

    // These are display classification flags, not restore authorization.
    // Parse each retained native payload once for the four top-level marker
    // existence tests. MAX over the key predicate preserves duplicates and
    // key/value presence (including JSON null); empty/invalid payloads remain
    // false via the original checked_data expression and outer CASE tests.
    // The protected object marker intentionally retains its original
    // collation-only comparison (no additional DATALENGTH constraint).
    internal static string ScopedTrashMarkerFlagsSql => $$"""
        CROSS APPLY (
            SELECT MAX(CASE WHEN marker.[key] COLLATE Latin1_General_100_CI_AS=N'empty_legal_dop'
                    AND DATALENGTH(marker.[key])=DATALENGTH(N'empty_legal_dop') THEN 1 ELSE 0 END) AS paired_dop,
                MAX(CASE WHEN marker.[key] COLLATE Latin1_General_100_CI_AS=N'{{TrashRestoreSafety.ProcurementKpMarker}}'
                    AND DATALENGTH(marker.[key])=DATALENGTH(N'{{TrashRestoreSafety.ProcurementKpMarker}}') THEN 1 ELSE 0 END) AS procurement_kp,
                MAX(CASE WHEN marker.[key] COLLATE Latin1_General_100_CI_AS=N'{{TrashRestoreSafety.LegacyAreaKpMarker}}'
                    AND DATALENGTH(marker.[key])=DATALENGTH(N'{{TrashRestoreSafety.LegacyAreaKpMarker}}') THEN 1 ELSE 0 END) AS legacy_area_kp,
                MAX(CASE WHEN marker.[key] COLLATE Latin1_General_100_CI_AS=N'{{EmptyObjectMarker}}' THEN 1 ELSE 0 END) AS protected_object
            FROM OPENJSON(checked_data.payload) marker
        ) marker_flags
        """ + " ";

    private static IReadOnlyList<TrashEntry> List(SqlConnection conn, CancellationToken token = default,
        SqlTransaction? tx = null, long? fullId = null, bool includeStandalone = false)
    {
        var entries = new List<TrashEntry>();
        var scoped = fullId is not null;
        using var cmd = new SqlCommand(
            "SELECT id,kind,title,object_name,[rows],deleted_at,deleted_by" +
            (scoped ? """
                ,stage.parent_id,CONVERT(bit,CASE WHEN kind=N'contract' AND marker_flags.paired_dop=1 THEN 1 ELSE 0 END)
                ,CONVERT(bit,CASE WHEN kind=N'contract' AND stage.parent_id>0 AND [rows]>=0
                    AND JSON_VALUE(checked_data.payload,'$.contracts[0].form') IN(N'',N'kp')
                    AND JSON_VALUE(checked_data.payload,'$.contracts[0].smr_mode')=N'sum'
                    AND EXISTS(SELECT 1 FROM dbo.change_log l
                      WHERE l.entity=N'contract' AND l.entity_id=TRY_CONVERT(bigint,JSON_VALUE(checked_data.payload,'$.contracts[0].id'))
                        AND l.contract_id=l.entity_id AND l.object_id IS NULL AND l.action=N'delete'
                        AND CHARINDEX(N' | S1:',l.details)>0 AND RIGHT(l.details,LEN(N':trash:'+CONVERT(nvarchar(32),t.id)))
                            COLLATE Latin1_General_100_BIN2=N':trash:'+CONVERT(nvarchar(32),t.id)) THEN 1 ELSE 0 END)
                """ + ",CONVERT(bit,CASE WHEN JSON_VALUE(checked_data.payload,'$." + TrashRestoreSafety.EmptyRestMarker +
                "') IS NOT NULL THEN 1 ELSE 0 END)" +
                ",CONVERT(bit,CASE WHEN kind=N'contract' AND marker_flags.procurement_kp=1 THEN 1 ELSE 0 END)" +
                ",CONVERT(bit,CASE WHEN kind=N'contract' AND marker_flags.legacy_area_kp=1 THEN 1 ELSE 0 END)" +
                ",CONVERT(bit,CASE WHEN kind=N'object' AND marker_flags.protected_object=1 THEN 1 ELSE 0 END)" : "") + " FROM dbo.trash t " +
            (scoped ? """
                CROSS APPLY (VALUES(CASE WHEN ISJSON(data)=1 THEN data ELSE N'{}' END)) checked_data(payload)
                CROSS APPLY (VALUES(TRY_CONVERT(bigint,JSON_VALUE(checked_data.payload,'$.contracts[0].stage_of')))) stage(parent_id)
                """ + " " + ScopedTrashMarkerFlagsSql + """
                WHERE (kind=N'contract' AND stage.parent_id>0 AND (@full=0 OR stage.parent_id=@full))
                """ + (includeStandalone ? " OR (kind IN(N'object',N'contract') AND stage.parent_id IS NULL) " : " ") : "") +
            "ORDER BY deleted_at DESC, id DESC", conn, tx);
        if (fullId is long parent)
            cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = parent;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            string Text(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            entries.Add(new TrashEntry(
                Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture), Text(1), Text(2), Text(3),
                r.IsDBNull(4) ? 0 : Convert.ToInt64(r.GetValue(4), CultureInfo.InvariantCulture),
                r.IsDBNull(5) ? null : Convert.ToDateTime(r.GetValue(5), CultureInfo.InvariantCulture),
                Text(6))
            {
                StageOf = scoped && !r.IsDBNull(7) ? SqlInteger.ReadInt64(r, 7) : null,
                IsPairedEmptyDop = scoped && SqlFlag.Read(r, 8),
                StageForgetCandidate = scoped && SqlFlag.Read(r, 9),
                IsEmptyRestSnapshot = scoped && SqlFlag.Read(r, 10),
                IsProcurementKpSnapshot = scoped && SqlFlag.Read(r, 11),
                IsLegacyAreaKpSnapshot = scoped && SqlFlag.Read(r, 12),
                IsProtectedEmptyFolder = scoped && SqlFlag.Read(r, 13)
            });
        }
        if (tx is not null && entries.Any(entry => entry.IsProtectedEmptyFolder))
        {
            r.Close();
            try
            {
                RequireLifecyclePair(conn,tx,false,SqlServerWorkspace.SqlEmptyObjectTrashCommand.FixtureKind,
                    SqlStandaloneTrashRestoreCommand.FixtureKind,token);
                for (var i=0;i<entries.Count;i++)
                    if (entries[i].IsProtectedEmptyFolder)
                        entries[i]=entries[i] with { EmptyFolderRestoreAvailable=true };
            }
            catch(Exception ex) when (ex is SqlWriteDependencyException or InvalidDataException)
            { /* Unavailable marked rows cannot block ordinary entries. */ }
        }
        if (tx is not null && entries.Any(entry => entry.IsPairedEmptyDop))
        {
            // Marker presence only classifies the row. The picker and write
            // transaction still verify both kinds and the exact native receipt.
            r.Close();
            try
            {
                SqlEmptyDopTrashCommand.RequirePairAvailable(conn, tx, locked: false, token);
                for (var i = 0; i < entries.Count; i++)
                    if (entries[i].IsPairedEmptyDop)
                        entries[i] = entries[i] with { PairedEmptyDopRestoreAvailable = true };
            }
            catch (Exception ex) when (ex is SqlWriteDependencyException or InvalidDataException)
            { /* an unavailable pair cannot disable ordinary trash entries */ }
        }
        if (tx is not null)
        {
            // Marker presence only classifies the row. The picker separately
            // checks the exact original receipt and unchanged native evidence.
            ReviewMarkedEntries(legacyArea:false);
            ReviewMarkedEntries(legacyArea:true);
        }
        void ReviewMarkedEntries(bool legacyArea)
        {
            bool Matches(TrashEntry e)=>legacyArea ? e.IsLegacyAreaKpSnapshot : e.IsProcurementKpSnapshot;
            if (tx is null || !entries.Any(Matches)) return;
            r.Close();
            try
            {
                if (legacyArea) SqlServerWorkspace.SqlEmptyKpTrashCommand.RequireLegacyAreaPairAvailable(conn,tx,forWrite:false,token);
                else SqlServerWorkspace.SqlEmptyKpTrashCommand.RequireProcurementPairAvailable(conn,tx,forWrite:false,token);
                for(var i=0;i<entries.Count;i++) if (Matches(entries[i]))
                    entries[i]=legacyArea ? entries[i] with { LegacyAreaSnapshotRestoreAvailable=true } :
                        entries[i] with { ProcurementSnapshotRestoreAvailable=true };
            }
            catch(Exception ex) when (ex is SqlWriteDependencyException or InvalidDataException)
            { /* An unavailable marked pair must not block ordinary trash entries. */ }
        }
        token.ThrowIfCancellationRequested();
        return entries;
    }

    /// <summary>
    /// Вернуть удалённый объект или документ с новыми id (trash.restore). Для одного
    /// документа можно указать существующий объект назначения; если объект документа
    /// удалён, создаётся замена с названием из записи корзины. Атомарно.
    /// </summary>
    public static RestoredItem Restore(string connectionString, long trashId,
        string expectedRevision, long? intoObjectId = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);

        var restored = RestoreCore(conn, tx, trashId, ReadRestoreRecord(conn, tx, trashId, forWrite: true),
            intoObjectId);
        SqlServerWorkspace.BumpRevision(conn, tx);
        restored.FolderMode?.RequireCurrent(conn, tx, restored.Id);
        try
        {
            tx.Commit();
        }
        catch (Exception error) when (error is SqlException or InvalidOperationException or TimeoutException)
        {
            // A network error can occur AFTER SQL Server has committed. Do not replay.
            if (!RestoreReadbackConfirmed(connectionString, restored, trashId))
                throw new TrashCommitUnknownException(error);
        }
        return restored;
    }

    internal sealed record RestoreRecord(string Kind, string Title, string ObjectName, string Payload, long Rows,
        DateTime? DeletedAt, string DeletedBy);
    internal static RestoreRecord ReadRestoreRecord(SqlConnection conn, SqlTransaction tx, long trashId,
        bool forWrite = false, CancellationToken token = default)
    {
        var hint = forWrite ? " WITH (UPDLOCK,HOLDLOCK)" : "";
        using var cmd = new SqlCommand(
            "SELECT kind,title,object_name,data,[rows],deleted_at,deleted_by FROM dbo.trash" + hint + " WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = trashId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!r.Read()) throw new SqlWriteDependencyException("Запись корзины не найдена.");
        string Text(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
        var record = new RestoreRecord(Text(0), Text(1), Text(2), Text(3),
            r.IsDBNull(4) ? 0 : SqlInteger.ReadInt64(r, 4),
            r.IsDBNull(5) ? null : Convert.ToDateTime(r.GetValue(5), CultureInfo.InvariantCulture), Text(6));
        if (r.Read() || r.NextResult()) throw new InvalidDataException("Неоднозначная запись корзины.");
        token.ThrowIfCancellationRequested();
        return record;
    }

    internal sealed record StageRestoreRecord(TrashEntry Entry, JsonDocument Document, string Digest, string PayloadDigest) : IDisposable
    {
        public void Dispose() => Document.Dispose();
    }

    // Hash the exact native SQL bytes, not a second serialization of the
    // JSON string. Decode UTF-16LE to UTF-8 directly into the JSON parser.
    // The parser still retains its document; no second full text buffer.
    internal static (JsonDocument Document, string Digest) ReadStagePayload(Stream source,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var sha = SHA256.Create();
        using var hashed = new CryptoStream(source, sha, CryptoStreamMode.Read, leaveOpen: true);
        using var utf8 = Encoding.CreateTranscodingStream(hashed,
            new UnicodeEncoding(false, false, true), new UTF8Encoding(false, true), leaveOpen: true);
        var document = token.CanBeCanceled
            ? JsonDocument.ParseAsync(utf8, cancellationToken: token).GetAwaiter().GetResult()
            : JsonDocument.Parse(utf8);
        try
        {
            token.ThrowIfCancellationRequested();
            return (document, Convert.ToHexString(sha.Hash ??
                throw new InvalidDataException("Снимок корзины прочитан не полностью.")));
        }
        catch { document.Dispose(); throw; }
    }

    internal static StageRestoreRecord ReadStageRestoreRecord(SqlConnection conn, SqlTransaction tx, long trashId,
        bool forWrite = false, CancellationToken token = default, bool allowObject = false)
    {
        var hint = forWrite ? " WITH (UPDLOCK,HOLDLOCK)" : "";
        using var cmd = new SqlCommand(
            "SELECT kind,title,object_name,[rows],deleted_at,deleted_by,CONVERT(varbinary(max),data) " +
            "FROM dbo.trash" + hint + " WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = trashId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        token.ThrowIfCancellationRequested();
        using var reader = token.CanBeCanceled
            ? cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess, token).GetAwaiter().GetResult()
            : cmd.ExecuteReader(CommandBehavior.SequentialAccess);
        if (!reader.Read()) throw new SqlWriteDependencyException("Запись корзины не найдена.");
        string Text(int i) => reader.IsDBNull(i) ? "" : reader.GetString(i);
        var entry = new TrashEntry(trashId, Text(0), Text(1), Text(2),
            reader.IsDBNull(3) ? 0 : SqlInteger.ReadInt64(reader, 3),
            reader.IsDBNull(4) ? null : Convert.ToDateTime(reader.GetValue(4), CultureInfo.InvariantCulture), Text(5));
        if ((entry.Kind != "contract" && !(allowObject && entry.Kind == "object")) || reader.IsDBNull(6))
            throw new SqlWriteDependencyException("Запись корзины вне проверенной области восстановления этапов.");
        JsonDocument? document = null;
        try
        {
            string digest;
            using (var stream = reader.GetStream(6))
                (document, digest) = ReadStagePayload(stream, token);
            if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Неоднозначная запись корзины.");
            token.ThrowIfCancellationRequested();
            // The paired DOP route has its own restore DML; it too must reject
            // a former protected folder even if reclassified as a document.
            if(document.RootElement.ValueKind!=JsonValueKind.Object ||
                !document.RootElement.TryGetProperty(EmptyObjectMarker,out _))
            {
                reader.Close();
                RequireOrdinaryTrashEntry(conn,tx,trashId,document.RootElement,token);
            }
            else if(entry.Kind!="object") throw ProtectedFolder();
            // DaysLeft is a UI clock projection, not persisted evidence.
            return new(entry, document, SqlActSignatureCommand.Digest(new
            {
                entry.Id, entry.Kind, entry.Title, entry.ObjectName, entry.Rows,
                entry.DeletedAt, entry.DeletedBy, PayloadDigest = digest
            }), digest);
        }
        catch { document?.Dispose(); throw; }
    }

    // Both transaction owners share the exact same restore implementation.
    internal static RestoredItem RestoreCore(SqlConnection conn, SqlTransaction tx, long trashId,
        RestoreRecord record, long? intoObjectId, Guid? scopedStageOperation = null)
    {
        using var document = JsonDocument.Parse(record.Payload);
        RequireOrdinaryTrashEntry(conn,tx,trashId,document.RootElement);
        return RestoreCore(conn, tx, trashId, record.Kind, record.Title, record.ObjectName,
            record.Rows, document.RootElement, intoObjectId, scopedStageOperation);
    }

    internal static RestoredItem RestoreCore(SqlConnection conn, SqlTransaction tx, StageRestoreRecord record,
        long? intoObjectId, Guid scopedStageOperation, Action<long, long, long>? recordStandalone = null,
        Action<long,long,long>? recordStage = null, string? emptyRestSource = null, bool procurementRestore=false,bool legacyAreaRestore=false,
        VerifiedEmptyObject? confirmedFolder=null)
    {
        if(confirmedFolder is null)
            RequireOrdinaryTrashEntry(conn,tx,record.Entry.Id,record.Document.RootElement);
        else
        {
            if(recordStandalone is null || recordStage is not null || intoObjectId is not null ||
                emptyRestSource is not null || procurementRestore || legacyAreaRestore)
                throw ProtectedFolder();
            confirmedFolder.RequireSource(conn,tx,record);
        }
        return RestoreCore(conn, tx, record.Entry.Id, record.Entry.Kind, record.Entry.Title, record.Entry.ObjectName,
            record.Entry.Rows, (confirmedFolder?.Document??record.Document).RootElement, intoObjectId, scopedStageOperation,
            recordStandalone, recordStage, emptyRestSource, procurementRestore,legacyAreaRestore);
    }

    private static RestoredItem RestoreCore(SqlConnection conn, SqlTransaction tx, long trashId,
        string kind, string title, string objectName, long rowCount, JsonElement root,
        long? intoObjectId, Guid? scopedStageOperation, Action<long, long, long>? recordStandalone = null,
        Action<long,long,long>? recordStage = null, string? emptyRestSource = null, bool procurementRestore=false,bool legacyAreaRestore=false)
    {
        var scoped = scopedStageOperation is not null;
        bool traceOrdinary=recordStandalone is not null && kind=="contract" && !procurementRestore && !legacyAreaRestore;
        using var remapTiming=traceOrdinary?StartupTrace.LiveMeasure("live_ui_trash_restore_insert_remap"):null;
        var remapped=InsertRemappedSnapshot(conn,tx,kind,objectName,rowCount,root,intoObjectId,scoped,
            recordStandalone is not null,recordStage is not null,emptyRestSource,procurementRestore,legacyAreaRestore);
        remapTiming?.Dispose();
        var (restoredId,stageParent,decoded,columns)=
            (remapped.RootId,remapped.StageParent,remapped.Decoded,remapped.Columns);
        long auditId = 0;
        if (emptyRestSource is not null)
        {
            // No ordinary-stage distribution index, no sync/rebuild of a
            // computed rest: restore the proven empty native header exactly.
            if (stageParent is null || recordStage is null || !scoped)
                throw new SqlWriteDependencyException("Остаток требует отдельного восстановления.");
            CompleteRestore();
        }
        else if (stageParent is long restoredParent)
        {
            var restoredStageId = restoredId;
            if (scoped)
            {
                SqlServerStages.RequireScopedStageDeleteLinks(conn, tx, restoredParent, restoredStageId);
            }
            var (stages, rows) = scoped
                ? ReadScopedDistribution()
                : SqlServerStages.StageTable(conn, restoredParent, tx);
            (List<SqlServerStages.StageInfo>, List<SqlServerStages.StageTableRow>) ReadScopedDistribution()
            {
                var distribution = SqlServerStages.ReadStageDistributionCore(conn, restoredParent, tx, default);
                return (distribution.Stages, distribution.Rows);
            }
            var stageIndex = stages.FindIndex(stage => stage.Id == restoredStageId);
            if (stageIndex < 0 || rows.Any(row => row.PerStage[stageIndex] > 0m && row.Rest < -0.000001m))
                throw new InvalidOperationException("Объёмы этапа превышают текущий остаток полного КП.");
            // Keep the original write order: trash, audit and (for an
            // owned stage) receipt are all before the final rest proof.
            SqlServerStages.RefreshStageGroup(conn, tx, restoredParent, verifyMoney: scoped,
                distribution: scoped ? rows : null, afterRefresh: scoped ? CompleteRestore : null);
        }

        using var completionTiming=traceOrdinary?StartupTrace.LiveMeasure("live_ui_trash_restore_audit_receipt"):null;
        if (!scoped || stageParent is null)
            CompleteRestore();
        // This callback records the provisional standalone receipt, never commits.
        // Keep the existing exact remapped-row proof after both the audit and receipt.
        if (recordStandalone is not null)
            recordStandalone(restoredId, RestoredObjectId(), auditId);
        completionTiming?.Dispose();
        if (scoped)
        {
            using var verifyTiming=traceOrdinary?StartupTrace.LiveMeasure("live_ui_trash_restore_verify_native_rows"):null;
            VerifyRestoredRows(conn, tx, kind, restoredId, decoded, columns, procurementRestore);
        }
        return new RestoredItem(kind, restoredId) { FolderMode = remapped.FolderMode };

        void CompleteRestore()
        {
            auditId=CompleteRemappedSnapshot(conn,tx,trashId,kind,title,remapped,scopedStageOperation,
                captureId:recordStandalone is not null || recordStage is not null);
            recordStage?.Invoke(restoredId, RestoredObjectId(), auditId);
        }

        long RestoredObjectId() => remapped.ObjectId;
    }

    // Shared, transaction-local insert/remap phase. It deliberately does not
    // remove the trash row, write an audit, refresh Rest or record a receipt.
    // The single and batch lifecycle owners finish that same native phase.
    private sealed record RemappedSnapshot(long RootId,long ObjectId,long? StageParent,SavedFolderMode? FolderMode,
        Dictionary<string,List<Dictionary<string,object?>>> Decoded,
        Dictionary<string,List<ColumnMeta>> Columns);

    private static RemappedSnapshot InsertRemappedSnapshot(SqlConnection conn,SqlTransaction tx,string kind,
        string objectName,long rowCount,JsonElement root,long? intoObjectId,bool scoped,
        bool standaloneReceipt,bool stageReceipt,string? emptyRestSource = null,bool procurementRestore=false,bool legacyAreaRestore=false)
    {
        if (kind is not ("object" or "contract"))
            throw new InvalidOperationException($"Неизвестный тип записи корзины: {kind}");
        if (intoObjectId is long destination && (kind != "contract" || !Exists(conn, tx, "objects", destination)))
            throw new ArgumentException("Объект назначения не найден или не подходит для восстановления.");

        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Неверный формат снимка корзины.");
        // P1 #67: no partial restoration that silently drops protected history or FK.
        // Runs before INSERT under either the legacy SERIALIZABLE transaction
        // or the admitted scoped lifecycle transaction.
        LegacyAreaTrashProof? legacyAreaProof=null;
        if (procurementRestore || legacyAreaRestore)
        {
            if (!scoped || !standaloneReceipt || stageReceipt || emptyRestSource is not null || kind!="contract" ||
                procurementRestore && legacyAreaRestore)
                throw new SqlWriteDependencyException("Проверяемое восстановление требует точной самостоятельной квитанции КП.");
            TrashRestoreSafety.ValidatePopulatedKpCapture(root,withProcurement:procurementRestore,marked:true,legacyArea:legacyAreaRestore);
            if (procurementRestore)
                legacyAreaProof=LegacyAreaTrashProof.CaptureCopied(root,root.GetProperty("contracts")[0].GetProperty("id").GetInt64());
            else if (legacyAreaRestore)
                legacyAreaProof=LegacyAreaTrashProof.Capture(root,root.GetProperty("contracts")[0].GetProperty("id").GetInt64()) ??
                    throw new SqlWriteDependencyException("Не подтверждены сохранённые старые свёрнутые группы м².");
        }
        else if (emptyRestSource is not null)
        {
            if (!scoped || !stageReceipt || standaloneReceipt || kind != "contract" || rowCount != 0)
                throw new SqlWriteDependencyException("Неверный режим восстановления пустого остатка.");
            TrashRestoreSafety.ValidateEmptyRestSnapshot(root, emptyRestSource);
        }
        else TrashRestoreSafety.ValidateSnapshot(root, kind, allowStage: true, allowStageAgreement: scoped);
        bool traceOrdinary=standaloneReceipt && kind=="contract" && !procurementRestore && !legacyAreaRestore;
        using var dependenciesTiming=traceOrdinary?StartupTrace.LiveMeasure("live_ui_trash_restore_external_dependencies"):null;
        ValidateCurrentKpSourceLinks(conn, tx, root, restoring: true);
        var verifiedReferences = RequireNoExternalDependencies(conn, tx, root);
        dependenciesTiming?.Dispose();
        // Only transaction-local, exact keys. The directory preflight retains
        // read protection until commit; stage sources are fenced by the
        // existing stage group scope (legacy uses SERIALIZABLE).
        bool ReferenceExists(string table, long id) =>
            verifiedReferences.Contains((table, id)) || Exists(conn, tx, table, id);

        var legalEnabled = SqlServerAgreements.Enabled(conn, tx);
        TrashRestoreSafety.ValidateLegalSchema(root, legalEnabled);
        var restoreOrder = RestoreOrder.Where(t => t != "agreements" || legalEnabled).ToArray();
        using var columnTiming=traceOrdinary?StartupTrace.LiveMeasure("live_ui_trash_restore_schema_columns"):null;
        var columns = LoadColumns(conn, tx, restoreOrder);
        columnTiming?.Dispose();
        using var decodeTiming=traceOrdinary?StartupTrace.LiveMeasure("live_ui_trash_restore_decode_validate"):null;
        if (legalEnabled)
            TrashRestoreSafety.ValidateLegalColumns(root, columns["agreements"].Select(c => c.Name));
        var decoded = restoreOrder.ToDictionary(t => t, t => SnapshotRows(root, t, columns[t]));
        var maps = restoreOrder.ToDictionary(t => t, _ => new Dictionary<long, long>());
        var copied = decoded.ToDictionary(p => p.Key,
            p => p.Value.Select(r => Convert.ToInt64(r["id"]!, CultureInfo.InvariantCulture)).ToHashSet());
        if ((kind == "object" && decoded["objects"].Count == 0)
            || (kind == "contract" && decoded["contracts"].Count == 0))
            throw new InvalidOperationException("Снимок корзины неполный: отсутствует корневая запись.");

        long? stageParent = kind == "contract" && decoded["contracts"][0].GetValueOrDefault("stage_of") is object parentLink
            ? Convert.ToInt64(parentLink, CultureInfo.InvariantCulture) : null;
        if (standaloneReceipt && stageParent is not null)
            throw new InvalidOperationException("Самостоятельное восстановление не применяется к этапу.");
        if (stageReceipt && (!scoped || stageParent is null || standaloneReceipt))
            throw new InvalidOperationException("Квитанция этапа требует точного восстановления этапа.");
        if (stageParent is long fullId)
            ValidateStageRestore(conn, tx, fullId, decoded, intoObjectId, verifiedReferences, scoped);
        if (scoped)
        {
            if ((stageParent is not null && intoObjectId is null) || rowCount != decoded["positions"].Count)
                throw new SqlWriteDependencyException("Восстановление вне подтверждённого состава.");
            foreach (var table in restoreOrder)
            {
                RequireCompleteSnapshotColumns(columns[table],decoded[table]);
            }
        }

        // trash.restore: одиночный документ остаётся на живом объекте; иначе — объект назначения
        // или новый объект с названием из записи корзины.
        decodeTiming?.Dispose();
        if (kind == "contract" && decoded["objects"].Count == 0)
        {
            var oldObjectId = RequiredId(decoded["contracts"][0], "object_id");
            if (intoObjectId is null && !Exists(conn, tx, "objects", oldObjectId))
                intoObjectId = InsertReplacementObject(conn, tx,
                    string.IsNullOrEmpty(objectName) ? "Восстановленный объект" : objectName);
            var destinationId = intoObjectId ?? oldObjectId;
            using (var active = new SqlCommand(
                "SELECT COUNT_BIG(*) FROM dbo.objects WITH (UPDLOCK,HOLDLOCK) WHERE id=@id AND archived=0", conn, tx))
            {
                active.Parameters.Add("@id", SqlDbType.BigInt).Value = destinationId;
                if (SqlInteger.RequireInt64(active.ExecuteScalar()) != 1)
                    throw new InvalidOperationException("Восстановление в архивную карточку запрещено.");
            }
            maps["objects"][oldObjectId] = destinationId;
        }

        // Keep the original ownership before foreign keys are rewritten in-place.
        var ownedSystems=decoded["systems"].GroupBy(r=>RequiredId(r,"contract_id"))
            .ToDictionary(g=>g.Key,g=>(IReadOnlySet<long>)g.Select(r=>RequiredId(r,"id")).ToHashSet());

        // Отложенные ссылки: цель в копии, но ещё не вставлена — NULL сейчас, UPDATE после всех вставок.
        var pending = new List<(string Table, long OldId, Dictionary<string, (string Target, long Ref)> Links)>();
        using var insertTiming=traceOrdinary && StartupTrace.LiveInputEnabled?new RestoreInsertTiming():null;
        foreach (var table in restoreOrder)
        {
            using var positionLoopTiming=traceOrdinary && table=="positions"?StartupTrace.LiveMeasure("live_ui_trash_restore_position_loop"):null;
            var rows = decoded[table];
            if (legacyAreaProof is not null && table == "positions")
                rows = legacyAreaProof.OrderForRestore(rows,r=>RequiredId(r,"id"));
            else if (Array.IndexOf(SelfParentTables, table) >= 0)
                rows = TrashRestoreSafety.ParentFirst(rows, r => RequiredId(r, "id"),
                    r => r.GetValueOrDefault("parent_id") is object parent
                        ? Convert.ToInt64(parent, CultureInfo.InvariantCulture) : null).ToList();

            foreach (var row in rows)
            {
                var oldId = RequiredId(row, "id");
                if (table == "positions" && row.TryGetValue("extra_json", out var areaMetadata) && areaMetadata is string areaJson)
                    row["extra_json"] = legacyAreaProof?.RemapLocation(areaJson, maps["systems"]) ??
                        AreaCollapsePlan.RemapOriginalLocation(areaJson, maps["systems"]);
                if(table=="acts"&&row.TryGetValue("section_amounts_json",out var allocation)&&allocation is string json)
                {
                    var originalContract=RequiredId(row,"contract_id");
                    row["section_amounts_json"]=KsActAllocation.RemapManual(json,maps["systems"],
                        ownedSystems.GetValueOrDefault(originalContract)??new HashSet<long>());
                }
                row.Remove("id");
                var delayed = new Dictionary<string, (string Target, long Ref)>();
                foreach (var (column, target) in RestoreForeignKeys)
                {
                    if (!row.TryGetValue(column, out var fkValue) || fkValue is null) continue;
                    var oldForeignId = Convert.ToInt64(fkValue, CultureInfo.InvariantCulture);
                    if (!maps.TryGetValue(target, out var targetMap) || !copied.TryGetValue(target, out var targetIds))
                        throw new InvalidOperationException("Недоступная таблица ссылки корзины: " + target);
                    var link = TrashRestoreSafety.ResolveForeignKey(oldForeignId, targetMap, targetIds,
                        Nullable(columns[table], column), id => ReferenceExists(target, id), column);
                    row[column] = link.Value;
                    if (link.Deferred)
                        delayed[column] = (target, oldForeignId);
                }
                if (Array.IndexOf(SelfParentTables, table) >= 0 && row.TryGetValue("parent_id", out var parent)
                    && parent is not null)
                {
                    var oldParentId = Convert.ToInt64(parent, CultureInfo.InvariantCulture);
                    if (maps[table].TryGetValue(oldParentId, out var newParentId))
                        row["parent_id"] = newParentId;
                    else
                        throw new InvalidOperationException("Не удалось восстановить родительскую строку корзины.");
                }
                foreach (var (column, target) in new[]
                {
                    ("catalog_item_id", "catalog_items"), ("supplier_id", "suppliers"),
                    ("company_id", "companies"),
                })
                {
                    if (row.TryGetValue(column, out var value) && value is not null &&
                        !ReferenceExists(target, Convert.ToInt64(value, CultureInfo.InvariantCulture)))
                    {
                        throw new InvalidOperationException("Внешняя ссылка корзины отсутствует: " + column);
                    }
                }
                if (table == "act_lines" && row.TryGetValue("qty_formula", out var formula)
                    && formula is string text && text.Contains('@', StringComparison.Ordinal))
                    row["qty_formula"] = ActQuantityFormulas.RemapIds(text, maps["positions"]);

                maps[table][oldId] = InsertRow(conn, tx, table, columns[table], row,insertTiming);
                if ((procurementRestore || legacyAreaRestore) && copied[table].Contains(maps[table][oldId]))
                    throw new DBConcurrencyException("Повторно использован исходный ID КП или закупки.");
                if (scoped)
                {
                    if (delayed.Count != 0)
                        throw new SqlWriteDependencyException("Отложенные ссылки корзины не подтверждены.");
                    row["id"] = maps[table][oldId]; // integral comparison normalizes native SQL width
                }
                if (delayed.Count > 0) pending.Add((table, oldId, delayed));
            }
        }

        insertTiming?.Dispose();
        foreach (var (table, oldId, delayed) in pending)
            foreach (var (column, (target, oldRef)) in delayed)
            {
                using var cmd = new SqlCommand(
                    $"UPDATE dbo.[{table}] SET [{column}]=@ref WHERE id=@id", conn, tx);
                cmd.Parameters.Add("@ref", SqlDbType.BigInt).Value = maps[target][oldRef];
                cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = maps[table][oldId];
                if (SqlDmlCount.Execute(cmd) != 1)
                    throw new DBConcurrencyException("Не восстановлена отложенная ссылка корзины.");
            }

        legacyAreaProof?.RequireRemapped(maps["systems"],maps["positions"],decoded["positions"]);

        // Связи строк за пределами копии (trash.restore, финальный блок): «держатель» удалённой
        // стороны обнулялся при удалении — восстанавливаем ссылку, если поле до сих пор пусто.
        RestoreKpSourceLinks(conn, tx, root, maps["contracts"]);
        Relink(conn, tx, root, "contract_links", "contracts", "base_contract_id", maps["contracts"]);
        Relink(conn, tx, root, "price_links", "price_history", "contract_id", maps["contracts"]);
        Relink(conn, tx, root, "metal_links", "metal_entries", "object_id", maps["objects"]);

        var restoredId=kind=="object"?maps["objects"].Values.Single():maps["contracts"].Values.Single();
        var restoredObject=kind=="object"?restoredId:RequiredId(decoded["contracts"][0],"object_id");
        var folderMode = kind == "object" ? SavedFolderMode.Decode(root) : null;
        if (folderMode is not null)
        {
            if (restoredId == maps["objects"].Keys.Single())
                throw new DBConcurrencyException("Не получен новый ID восстановленной папки.");
            folderMode.RestoreToNewId(conn, tx, restoredId);
        }
        return new(restoredId,restoredObject,stageParent,folderMode,decoded,columns);
    }

    private static long CompleteRemappedSnapshot(SqlConnection conn,SqlTransaction tx,long trashId,string kind,
        string title,RemappedSnapshot remapped,Guid? operation,bool captureId)
    {
        using var del = new SqlCommand("DELETE dbo.trash WHERE id=@id", conn, tx);
        del.Parameters.Add("@id", SqlDbType.BigInt).Value = trashId;
        if (SqlDmlCount.Execute(del) != 1)
            throw new DBConcurrencyException("Запись корзины не удалена после восстановления.");
        var details = captureId && operation is Guid exact
            ? SqlStandaloneTrashRestoreCommand.AuditPrefix(title,exact,trashId)+
                FormattableString.Invariant($":root:{remapped.RootId}:owner:{remapped.ObjectId}")
            : $"из корзины: {title}"+(operation is Guid op?$" | S1:{op:N}:trash:{trashId}":"");
        return Log(conn,tx,kind,remapped.RootId,"restore",details,captureId:captureId);
    }

    internal static void RequireStageBatchColumns(SqlConnection conn,SqlTransaction tx,IReadOnlyList<StageRestoreRecord> records)
    {
        var tables=new[]{"contracts","systems","positions"};
        var columns=LoadColumns(conn,tx,tables);
        foreach(var record in records)
            foreach(var table in tables)
                RequireCompleteSnapshotColumns(columns[table],SnapshotRows(record.Document.RootElement,table,columns[table]));
    }

    // One insertion phase per snapshot, one stage distribution and one
    // lifecycle completion for the whole family. No child records a journal.
    internal static IReadOnlyList<SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity> RestoreStageBatchCore(
        SqlConnection conn,SqlTransaction tx,IReadOnlyList<StageRestoreRecord> records,long objectId,long fullId,Guid operation,
        Action<IReadOnlyList<SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity>> recordReceipt)
    {
        if(records.Count<2 || records.Select(r=>r.Entry.Id).Distinct().Count()!=records.Count || operation==Guid.Empty)
            throw new SqlWriteDependencyException("Не подтверждён набор этапов для восстановления.");
        var remapped=new List<RemappedSnapshot>(records.Count);
        foreach(var record in records)
        {
            var r=InsertRemappedSnapshot(conn,tx,record.Entry.Kind,record.Entry.ObjectName,record.Entry.Rows,
                record.Document.RootElement,objectId,scoped:true,standaloneReceipt:false,stageReceipt:true);
            if(r.StageParent!=fullId || r.ObjectId!=objectId)
                throw new SqlWriteDependencyException("Восстановленный этап относится к другому КП.");
            SqlServerStages.RequireScopedStageDeleteLinks(conn,tx,fullId,r.RootId);
            remapped.Add(r);
        }
        var distribution=SqlServerStages.ReadStageDistributionCore(conn,fullId,tx,default);
        var restored=remapped.Select(r=>r.RootId).ToHashSet();
        var indexes=distribution.Stages.Select((stage,index)=>(stage.Id,index)).Where(s=>restored.Contains(s.Id)).Select(s=>s.index).ToArray();
        if(indexes.Length!=records.Count || distribution.Rows.Any(row=>row.Rest< -0.000001m && indexes.Any(i=>row.PerStage[i]>0m)))
            throw new SqlWriteDependencyException("Общие объёмы восстанавливаемых этапов превышают остаток полного КП.");
        var identities=new List<SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity>(records.Count);
        SqlServerStages.RefreshStageGroup(conn,tx,fullId,verifyMoney:true,distribution:distribution.Rows,afterRefresh:()=>
        {
            for(var i=0;i<records.Count;i++)
            {
                var r=remapped[i];var entry=records[i].Entry;
                var audit=CompleteRemappedSnapshot(conn,tx,entry.Id,entry.Kind,entry.Title,r,operation,captureId:true);
                identities.Add(new(r.RootId,r.ObjectId,audit));
            }
            recordReceipt(identities.AsReadOnly());
        });
        if(identities.Count!=records.Count)
            throw new SqlWriteDependencyException("Не подтверждена общая квитанция восстановления этапов.");
        foreach(var r in remapped)
        {
            VerifyRestoredRows(conn,tx,"contract",r.RootId,r.Decoded,r.Columns);
            SqlServerStages.RequireScopedStageDeleteLinks(conn,tx,fullId,r.RootId);
        }
        foreach(var record in records) RequireNoExternalDependencies(conn,tx,record.Document.RootElement);
        // Protect any newly generated native document links after auditing
        // and recording too, not only the retired IDs in the source dumps.
        RequireNoExternalDependencies(conn,tx,JsonSerializer.SerializeToElement(new
        { contracts=remapped.Select(r=>new{id=r.RootId}).ToArray() }));
        return identities.AsReadOnly();
    }

    // Verify the exact remapped rows and their membership, after all scoped
    // restoration DML, including remainder refresh and audit. Object restore also verifies legal cards.
    private static void VerifyRestoredRows(SqlConnection conn, SqlTransaction tx, string kind, long restoredId,
        Dictionary<string, List<Dictionary<string, object?>>> decoded,
        Dictionary<string, List<ColumnMeta>> columns,bool procurementRestore=false)
    {
        if (kind == "object")
        {
            Verify("objects", DumpRows(conn, tx, "objects", [restoredId], "id"));
            if (decoded.ContainsKey("agreements"))
                Verify("agreements", DumpRows(conn, tx, "agreements", [restoredId], "object_id"));
        }
        var contracts = DumpRows(conn, tx, "contracts", [restoredId], kind == "object" ? "object_id" : "id");
        Verify("contracts", contracts);
        var systems = DumpRows(conn, tx, "systems", contracts.Select(row => RequiredId(row, "id")).ToArray(), "contract_id");
        Verify("systems", systems);
        var positions=DumpRows(conn, tx, "positions",
            systems.Select(row => RequiredId(row, "id")).ToArray(), "system_id");
        Verify("positions", positions);
        if (procurementRestore)
            Verify("procurement",DumpRows(conn,tx,"procurement",positions.Select(row=>RequiredId(row,"id")).ToArray(),"position_id"));

        void Verify(string table, List<Dictionary<string, object?>> actual) =>
            VerifyRestoredTable(table, actual, decoded[table], columns[table]);
    }

    private static void VerifyRestoredTable(string table, List<Dictionary<string, object?>> actual,
        IReadOnlyList<Dictionary<string, object?>> expectedRows, IReadOnlyList<ColumnMeta> columns)
    {
        var expected = expectedRows.ToDictionary(row => RequiredId(row, "id"));
        if (actual.Count != expected.Count)
            throw new InvalidDataException("Не подтверждён состав восстановленного этапа.");
        var types = columns.ToDictionary(column => column.Name, column => column.DataType,
            StringComparer.OrdinalIgnoreCase);
        foreach (var row in actual)
        {
            if (!expected.Remove(RequiredId(row, "id"), out var wanted) || row.Count != wanted.Count)
                throw new InvalidDataException("Не подтверждена принадлежность восстановленной строки.");
            foreach (var field in wanted)
            {
                if (!row.TryGetValue(field.Key, out var saved))
                    throw new InvalidDataException("Нет восстановленного поля: " + field.Key);
                var value = field.Value;
                if (value is not null && saved is not null && types[field.Key] is "float" or "real")
                {
                    // SQL real uses a native single; the JSON decoder
                    // represents it as double until binding the parameter.
                    var same = types[field.Key] == "real"
                        ? SqlWriteValue.From(Convert.ToSingle(saved, CultureInfo.InvariantCulture))
                            .Equals(SqlWriteValue.From(Convert.ToSingle(value, CultureInfo.InvariantCulture)))
                        : SqlWriteValue.From(Convert.ToDouble(saved, CultureInfo.InvariantCulture))
                            .Equals(SqlWriteValue.From(Convert.ToDouble(value, CultureInfo.InvariantCulture)));
                    if (same) continue;
                }
                else if (value is not null && saved is not null && types[field.Key] is "bigint" or "int" or "smallint" or "tinyint")
                {
                    if (Convert.ToInt64(saved, CultureInfo.InvariantCulture) == Convert.ToInt64(value, CultureInfo.InvariantCulture)) continue;
                }
                else if (Equals(saved, value)) continue;
                throw new InvalidDataException("Не подтверждено восстановленное поле: " + table + "." + field.Key);
            }
        }
    }

    // Scoped lifecycle callers hold the agreement's logical scope before
    // this read. Retain the native card until commit too, so its reviewed
    // rowversion cannot change between the original comparison and DML.
    internal static void RequireActiveStageAgreement(SqlConnection conn, SqlTransaction tx,
        long objectId, long? agreementId)
    {
        if (agreementId is not long id) return;
        using var cmd = new SqlCommand("""
            SELECT id FROM dbo.agreements WITH(HOLDLOCK)
            WHERE id=@id AND object_id=@object AND archived=0;
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        if (SqlInteger.RequireInt64(cmd.ExecuteScalar() ?? 0L) != id)
            throw new SqlWriteDependencyException("Юридическая карточка этапа изменена или архивирована.");
    }

    private static void ValidateStageRestore(SqlConnection conn, SqlTransaction tx, long fullId,
        Dictionary<string, List<Dictionary<string, object?>>> rows, long? destination,
        HashSet<(string Table, long Id)> verifiedReferences, bool scoped)
    {
        var contract = rows["contracts"].Single();
        var objectId = RequiredId(contract, "object_id");
        // Schema32 permits only the same active external legal card and
        // company as the full KP. Hold the card and parent until commit.
        // Legacy schemas keep their original, agreement-free policy.
        var legal = scoped ? """
              AND (c.agreement_id=@agreement OR (c.agreement_id IS NULL AND @agreement IS NULL))
              AND (c.company_id=@company OR (c.company_id IS NULL AND @company IS NULL))
              AND (@agreement IS NULL OR EXISTS(SELECT 1 FROM dbo.agreements g WITH(HOLDLOCK)
                  WHERE g.id=@agreement AND g.object_id=c.object_id AND g.archived=0))
            """ : "";
        using (var check = new SqlCommand("""
            SELECT COUNT(*) FROM dbo.contracts c WITH(UPDLOCK,HOLDLOCK)
            JOIN dbo.objects o WITH(HOLDLOCK) ON o.id=c.object_id
            WHERE c.id=@full AND c.object_id=@object AND c.kind=N'kp' AND c.stage_of IS NULL
              AND c.locked=0 AND o.archived=0
              AND NOT EXISTS (SELECT 1 FROM dbo.contracts s WITH(HOLDLOCK) WHERE s.stage_of=c.id AND s.stage_no=@number)
            """ + "\n" + legal, conn, tx))
        {
            check.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            check.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            check.Parameters.Add("@number", SqlDbType.BigInt).Value = RequiredId(contract, "stage_no");
            if (scoped)
            {
                check.Parameters.Add("@agreement", SqlDbType.BigInt).Value = contract.GetValueOrDefault("agreement_id") ?? DBNull.Value;
                check.Parameters.Add("@company", SqlDbType.BigInt).Value = contract.GetValueOrDefault("company_id") ?? DBNull.Value;
            }
            if ((destination.HasValue && destination != objectId) || SqlInteger.RequireInt32(check.ExecuteScalar()) != 1)
                throw new InvalidOperationException("Исходное КП недоступно или номер этапа уже занят.");
        }

        verifiedReferences.Add(("contracts", fullId));
        if (scoped && contract.GetValueOrDefault("agreement_id") is object agreement)
            verifiedReferences.Add(("agreements", Convert.ToInt64(agreement, CultureInfo.InvariantCulture)));
        var sourceSystems = new HashSet<long>();
        var sourcePositions = new HashSet<long>();
        using (var sources = new SqlCommand("""
            SELECT id FROM dbo.systems WHERE contract_id=@full;
            SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@full;
            """, conn, tx))
        {
            sources.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            using var reader = sources.ExecuteReader();
            while (reader.Read()) sourceSystems.Add(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
            if (!reader.NextResult()) throw new InvalidDataException("Нет состава исходных позиций этапа.");
            while (reader.Read()) sourcePositions.Add(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
            if (reader.NextResult()) throw new InvalidDataException("Неоднозначный состав исходного КП.");
        }
        foreach (var row in rows["systems"])
            VerifySource(row, "stage_sys_src", "systems", sourceSystems);
        foreach (var row in rows["positions"])
            VerifySource(row, "stage_src", "positions", sourcePositions);

        void VerifySource(Dictionary<string, object?> row, string column, string table, HashSet<long> valid)
        {
            if (row.GetValueOrDefault(column) is not object id) return;
            var key = Convert.ToInt64(id, CultureInfo.InvariantCulture);
            if (!valid.Contains(key))
                throw new InvalidOperationException("Исходные разделы или позиции этапа изменились.");
            verifiedReferences.Add((table, key));
        }
    }

    /// <summary>Удалить навсегда одну запись из корзины (данные были удалены раньше).</summary>
    public static bool Forget(string connectionString, long trashId, string expectedRevision)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);
        // Irreversible removal must not discard the only snapshot of protected rows.
        string kind, payload;
        using (var read = new SqlCommand(
            "SELECT kind,data FROM dbo.trash WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = trashId;
            using var r = read.ExecuteReader();
            if (!r.Read()) return false;
            kind = r.GetString(0);
            payload = r.GetString(1);
        }
        using var snapshot = JsonDocument.Parse(payload);
        var removed = ForgetCore(conn, tx, trashId, kind, snapshot.RootElement);
        if (removed)
        {
            SqlServerWorkspace.BumpRevision(conn, tx);
            try { tx.Commit(); }
            catch (Exception error) when (error is SqlException or InvalidOperationException or TimeoutException)
            {
                throw new TrashCommitUnknownException(error);
            }
        }
        return removed;
    }

    // Same irreversible-deletion safeguards for both transaction owners.
    // Caller holds the exact trash row lock before reviewing the snapshot.
    internal static bool ForgetCore(SqlConnection conn, SqlTransaction tx, long trashId, string kind,
        JsonElement root, string? scopedAudit = null, EmptyDopEvidence? provenEmptyDop = null,
        StageForgetBasis? provenEmptyStage = null)
    {
        RequireOrdinaryTrashEntry(conn,tx,trashId,root);
        if (provenEmptyStage is { } stage)
        {
            if(provenEmptyDop is not null||scopedAudit is null) throw InvalidStageForget();
            var shape=RequireStageForgetEnvelopeMatch(trashId,kind,root,stage);
            RequireIndependentStageDeletion(shape,stage.Deletion,stage.Stage);
        }
        else if (provenEmptyDop is null)
        {
            TrashRestoreSafety.ValidateForget(root, kind);
            if(scopedAudit is not null) ValidateCurrentKpSourceLinks(conn,tx,root,restoring:false);
            // Unknown fields must never be discarded merely because this is Forget.
            var tables = new[] { "objects", "contracts", "systems", "positions" };
            var columns = LoadColumns(conn, tx, tables);
            foreach (var table in tables)
            {
                var decoded=SnapshotRows(root, table, columns[table]);
                if(scopedAudit is not null) RequireCompleteSnapshotColumns(columns[table],decoded);
            }
        }
        else
        {
            // The scoped paired caller has already pinned the exact durable
            // source receipt and live family. The generic/legacy guard stays
            // closed to legal envelopes; only this complete empty row is legal.
            if (scopedAudit is null || kind != "contract" || RequireEmptyDopEnvelope(root) != provenEmptyDop)
                throw InvalidEmptyDop();
            _ = ReadCompleteEmptyContractRow(conn, tx, root);
        }
        RequireNoExternalDependencies(conn, tx, root);
        return DeleteForgetRow(conn,tx,trashId,scopedAudit);
    }

    private static StageForgetShape RequireStageForgetEnvelopeMatch(long trashId,string kind,JsonElement root,StageForgetBasis stage)
    {
        var shape=RequireStageForgetEnvelope(root);
        if(kind!="contract"||stage.Stage.Snapshot.TrashId!=trashId||(shape.OldId,shape.Parent,shape.ObjectId)!=
            (stage.Stage.Snapshot.OldId,stage.Stage.Snapshot.FullId,stage.Stage.Snapshot.ObjectId))
            throw InvalidStageForget();
        // NativeDigest was verified against the immutable stage-deletion
        // receipt under this same trash-row lock immediately before DML.
        _=RequireStageForgetSourceDigest(root,stage.NativeDigest);
        return shape;
    }

    internal static string ForgetMarker(Guid operation,long trashId,string digest)=>
        FormattableString.Invariant($"S1:{operation:N}:trash:{trashId}:{digest}");

    private static bool DeleteForgetRow(SqlConnection conn,SqlTransaction tx,long trashId,string? scopedAudit)
    {
        using var cmd = new SqlCommand("DELETE dbo.trash WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = trashId;
        var removed = SqlDmlCount.Execute(cmd);
        if (removed != 1)
        {
            if (removed == 0 && scopedAudit is null) return false;
            throw new DBConcurrencyException("Изменено неожиданное число записей корзины.");
        }
        if (scopedAudit is not null) Log(conn, tx, "trash", trashId, "forget", scopedAudit);
        return true;
    }

    /// <summary>Очистка просроченных снимков (trash.purge). В Python вызывается только в файловом режиме.</summary>
    public static int Purge(string connectionString, int days = Days)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        // A bulk DELETE cannot distinguish protected signed/issued snapshots and
        // has no caller-provided meta.rev. Keep the records until a reviewed,
        // per-item retention policy can run in a single audited transaction.
        throw new InvalidOperationException(
            "Автоматическая очистка корзины SQL Server отключена: требуется проверка каждого снимка.");
    }

    // ---------------------------------------------------------------- внутреннее

    private static long InsertReplacementObject(SqlConnection conn, SqlTransaction tx, string name)
    {
        // SQLAlchemy defaults применяются на клиенте: заполняем все NOT NULL колонки явно
        // (как SqlServerWorkspace.CreateObject); журнал не пишется — Python его не делает.
        using var cmd = new SqlCommand(
            @"DECLARE @created TABLE(id bigint NOT NULL);
              INSERT dbo.objects
              (name,customer,address,folder,note,created_at,customer_full,site_full,
               cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,
               work_title,archived,form,archived_on,works_start)
              OUTPUT INSERTED.id INTO @created
              VALUES (@name,N'',N'',N'',N'',SYSDATETIME(),N'',N'',
                      N'',N'',N'',N'',N'',N'',N'',N'Монтаж системы вентиляции',0,N'',NULL,N'');
              SELECT id FROM @created;",
            conn, tx);
        cmd.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name;
        return SqlInteger.RequireInt64(cmd.ExecuteScalar());
    }

    private static void Relink(SqlConnection conn, SqlTransaction tx, JsonElement root,
        string key, string table, string column, IReadOnlyDictionary<long, long> map)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out var links)
            || links.ValueKind != JsonValueKind.Array) return;
        foreach (var link in links.EnumerateArray())
        {
            if (link.ValueKind != JsonValueKind.Object) continue;
            if (!link.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number
                || !link.TryGetProperty(column, out var refEl) || refEl.ValueKind != JsonValueKind.Number) continue;
            var oldId = idEl.GetInt64();
            var oldRef = refEl.GetInt64();
            if (!map.TryGetValue(oldRef, out var newRef)) continue;
            using var cmd = new SqlCommand(
                $"UPDATE dbo.[{table}] SET [{column}]=@ref WHERE id=@id AND [{column}] IS NULL", conn, tx);
            cmd.Parameters.Add("@ref", SqlDbType.BigInt).Value = newRef;
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = oldId;
            cmd.ExecuteNonQuery();
        }
    }

    private static bool HasCompleteSnapshotColumns(IReadOnlyList<ColumnMeta> columns,IReadOnlyList<Dictionary<string,object?>> rows)
    {
        var names=columns.Select(column=>column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return rows.All(row=>names.SetEquals(row.Keys));
    }

    private static void RequireCompleteSnapshotColumns(IReadOnlyList<ColumnMeta> columns,IReadOnlyList<Dictionary<string,object?>> rows)
    {
        if(!HasCompleteSnapshotColumns(columns,rows))
            throw new SqlWriteDependencyException("Состав полей снимка корзины не соответствует текущей схеме.");
    }

    /// <summary>Строки одной таблицы снимка, приведённые к колонкам реальной таблицы (trash._decode).</summary>
    private static List<Dictionary<string, object?>> SnapshotRows(JsonElement root, string table,
        IReadOnlyList<ColumnMeta> columns)
    {
        var rows = new List<Dictionary<string, object?>>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(table, out var array)
            || array.ValueKind is JsonValueKind.Null) return rows;
        if (array.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException($"Неверная таблица в снимке корзины: {table}");
        var known = columns.ToDictionary(c => c.Name, c => c, StringComparer.OrdinalIgnoreCase);
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException($"Неверная строка в снимке корзины: {table}");
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in item.EnumerateObject())
            {
                known.TryGetValue(property.Name, out var meta);
                TrashRestoreSafety.RequireRestorableColumn(table, property.Name, meta?.DataType, property.Value);
                // null хранится как null: DBNull появится только при привязке параметров
                // (проверки ссылок в restore различают null и DBNull).
                var value = JsonToSql(property.Value, meta!.DataType);
                row[meta.Name] = value is DBNull ? null : value;
            }
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>Значение JSON → значение параметра SQL Server по типу колонки (trash._decode).</summary>
    public static object? JsonToSql(JsonElement value, string dataType)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return DBNull.Value;
        return dataType switch
        {
            "bit" => value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => ExactInteger(value) switch
                {
                    0 => false,
                    1 => true,
                    _ => throw new InvalidDataException("Недопустимый флаг bit в снимке корзины.")
                }
            },
            "bigint" => ExactInteger(value),
            "int" => checked((int)ExactInteger(value)),
            "smallint" => checked((short)ExactInteger(value)),
            "tinyint" => checked((byte)ExactInteger(value)),
            "float" or "real" => ToDouble(value),
            "decimal" or "numeric" or "money" or "smallmoney" =>
                value.ValueKind == JsonValueKind.Number ? value.GetDecimal()
                    : decimal.Parse(value.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture),
            "date" or "datetime" or "datetime2" or "smalldatetime" => ParseDate(value),
            "uniqueidentifier" => Guid.Parse(value.GetString() ?? ""),
            _ => value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText(),
        };
    }

    private static long ExactInteger(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number))
            throw new InvalidDataException("Нецелое или недопустимое числовое поле в снимке корзины.");
        return number;
    }

    private static double ToDouble(JsonElement value) => value.ValueKind == JsonValueKind.Number
        ? value.GetDouble()
        : Convert.ToDouble(value.GetRawText(), CultureInfo.InvariantCulture);

    private static DateTime ParseDate(JsonElement value)
    {
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
        return DateTime.Parse(text ?? "", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }

    private static long RequiredId(IReadOnlyDictionary<string, object?> row, string column)
    {
        if (!row.TryGetValue(column, out var value) || value is null or DBNull)
            throw new InvalidOperationException($"В снимке отсутствует обязательное поле {column}.");
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static bool Nullable(IReadOnlyList<ColumnMeta> columns, string name)
    {
        foreach (var c in columns)
            if (string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) return c.Nullable;
        return false;
    }

    private static bool Exists(SqlConnection conn, SqlTransaction tx, string table, long id)
    {
        using var cmd = new SqlCommand($"SELECT 1 FROM dbo.[{table}] WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        return cmd.ExecuteScalar() is not null;
    }

    /// <summary>Колонки таблиц восстановления из INFORMATION_SCHEMA — типы и nullability берутся из базы.</summary>
    private static Dictionary<string, List<ColumnMeta>> LoadColumns(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<string> tables)
    {
        var names = string.Join(", ", tables.Select(t => $"'{t}'"));
        var result = tables.ToDictionary(t => t, _ => new List<ColumnMeta>());
        using var cmd = new SqlCommand(
            "SELECT TABLE_NAME, COLUMN_NAME, DATA_TYPE, IS_NULLABLE FROM INFORMATION_SCHEMA.COLUMNS " +
            $"WHERE TABLE_SCHEMA='dbo' AND DATA_TYPE<>'timestamp' AND TABLE_NAME IN ({names}) ORDER BY TABLE_NAME, ORDINAL_POSITION", conn, tx);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var table = r.GetString(0);
            if (!result.ContainsKey(table)) continue;
            result[table].Add(new ColumnMeta(r.GetString(1), r.GetString(2), r.GetString(3) == "YES"));
        }
        foreach (var table in tables)
            if (result[table].Count == 0)
                throw new InvalidOperationException($"В базе нет таблицы dbo.{table}.");
        return result;
    }

    /// <summary>Вставить строку с НОВЫМ id (IDENTITY) и вернуть его.</summary>
    // Aggregate timings on the SQL worker only when live diagnostics are
    // enabled. No generated keys, names, field values, or per-row events.
    private sealed class RestoreInsertTiming : IDisposable
    {
        private bool disposed;
        private long positionBind,positionExecute,otherBind,otherExecute;
        private int positions,others;

        internal void Record(bool position,long bind,long execute)
        {
            if(position)
            {
                positionBind+=bind;
                positionExecute+=execute;
                positions++;
            }
            else
            {
                otherBind+=bind;
                otherExecute+=execute;
                others++;
            }
        }

        public void Dispose()
        {
            if(disposed)return;
            disposed=true;
            static double Ms(long ticks)=>ticks*1000d/Stopwatch.Frequency;
            StartupTrace.LiveMark("live_ui_trash_restore_position_bind_sum",duration:Ms(positionBind));
            StartupTrace.LiveMark("live_ui_trash_restore_position_execute_sum",duration:Ms(positionExecute));
            StartupTrace.LiveMark("live_ui_trash_restore_other_bind_sum",duration:Ms(otherBind));
            StartupTrace.LiveMark("live_ui_trash_restore_other_execute_sum",duration:Ms(otherExecute));
            StartupTrace.Sample("trash_restore_insert_attempt_counts",positions,others);
        }
    }

    private static long InsertRow(SqlConnection conn, SqlTransaction tx, string table,
        IReadOnlyList<ColumnMeta> columns, Dictionary<string, object?> row,RestoreInsertTiming? timing=null)
    {
        long bindingStarted=timing is null?0:Stopwatch.GetTimestamp();
        var names = new List<string>();
        var values = new List<string>();
        var parameters = new List<(string Name, ColumnMeta Meta, object? Value)>();
        var index = 0;
        foreach (var c in columns)
        {
            if (!row.TryGetValue(c.Name, out var value)) continue;
            names.Add($"[{c.Name}]");
            values.Add($"@p{index}");
            parameters.Add(($"@p{index}", c, value));
            ++index;
        }
        if (names.Count == 0)
            throw new InvalidOperationException($"Пустая строка снимка для таблицы dbo.{table}.");

        using var insert = new SqlCommand(
            "DECLARE @created TABLE(id bigint NOT NULL); " +
            $"INSERT dbo.[{table}] ({string.Join(", ", names)}) OUTPUT INSERTED.id INTO @created " +
            $"VALUES ({string.Join(", ", values)}); SELECT id FROM @created;", conn, tx);
        foreach (var (name, meta, value) in parameters)
            insert.Parameters.Add(name, SqlDbTypeFor(meta.DataType)).Value = value ?? DBNull.Value;
        if(timing is null)return SqlInteger.RequireInt64(insert.ExecuteScalar());
        var executeStarted=Stopwatch.GetTimestamp();
        try { return SqlInteger.RequireInt64(insert.ExecuteScalar()); }
        finally { timing.Record(table=="positions",executeStarted-bindingStarted,Stopwatch.GetTimestamp()-executeStarted); }
    }

    private static SqlDbType SqlDbTypeFor(string dataType) => dataType switch
    {
        "bit" => SqlDbType.Bit,
        "bigint" => SqlDbType.BigInt,
        "int" => SqlDbType.Int,
        "smallint" => SqlDbType.SmallInt,
        "tinyint" => SqlDbType.TinyInt,
        "float" => SqlDbType.Float,
        "real" => SqlDbType.Real,
        "decimal" or "numeric" => SqlDbType.Decimal,
        "money" => SqlDbType.Money,
        "smallmoney" => SqlDbType.SmallMoney,
        "date" => SqlDbType.Date,
        "datetime" or "smalldatetime" => SqlDbType.DateTime,
        "datetime2" => SqlDbType.DateTime2,
        "uniqueidentifier" => SqlDbType.UniqueIdentifier,
        "varbinary" or "binary" or "image" => SqlDbType.VarBinary,
        _ => SqlDbType.NVarChar,
    };

    private static long Log(SqlConnection conn, SqlTransaction tx,
        string entity, long id, string action, string details, bool captureId = false)
    {
        // Владелец журнала — как в Python log_change/_log_owner: для документа ещё и его объект.
        using var cmd = new SqlCommand(
            (captureId ? "DECLARE @written table(id bigint NOT NULL); " : "") +
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            (captureId ? "OUTPUT INSERTED.id INTO @written(id) " : "") +
            "VALUES (@ts,@user,@entity,@id,@action,@details,@contract,@obj)", conn, tx);
        cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        var user = Environment.UserName;
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = user[..Math.Min(64, user.Length)];
        cmd.Parameters.Add("@entity", SqlDbType.NVarChar, 32).Value = entity;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@action", SqlDbType.NVarChar, 32).Value = action;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value =
            entity == "contract" ? id : DBNull.Value;
        cmd.Parameters.Add("@obj", SqlDbType.BigInt).Value = entity == "object" ? id
            : entity == "contract" ? ScalarObject(conn, tx, id) : DBNull.Value;
        SqlParameter? audit = null;
        if (captureId)
        {
            audit = cmd.Parameters.Add("@audit_id", SqlDbType.BigInt);
            audit.Direction = ParameterDirection.Output;
        }
        if (SqlDmlCount.Execute(cmd, captureId ? " SET @audit_id=(SELECT id FROM @written);" : "") != 1)
            throw new DBConcurrencyException("Не подтверждён журнал восстановления.");
        return audit is null ? 0 : SqlInteger.RequireInt64(audit.Value);
    }

    private static object ScalarObject(SqlConnection conn, SqlTransaction tx, long contractId)
    {
        using var cmd = new SqlCommand(
            "SELECT object_id FROM dbo.contracts WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        return cmd.ExecuteScalar() ?? DBNull.Value;
    }
}
