using System.Data;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed record ExcelExistingSnapshot(
    long ContractId, long ObjectId, string Revision, bool Protected,
    IReadOnlyList<ExcelExistingDbRow> Rows, IReadOnlyList<string> UniqueSystems)
{
    public Func<ExcelExistingSourceRow, string?>? AdditionBlocker { get; init; }
    public CellWriteBaseline? DocumentBaseline { get; init; }
    public ExcelExistingComposition? Composition { get; init; }
}

public sealed class ExcelExistingCommitUncertainException : Exception
{
    public string OperationId { get; }
    internal SqlServerExcelExistingUpdate.ExcelAuditRecovery? Audit { get; init; }
    public ExcelExistingCommitUncertainException(string operationId, Exception inner)
        : base("Исход COMMIT неизвестен. Не повторяй импорт; проверь operationId=" + operationId, inner)
    {
        OperationId = operationId;
    }
}

/// <summary>
/// Non-destructive Excel reconciliation on the ordinary approved writable SQL target. No existing price, note, formula,
/// act, supplementary agreement, stage or shipment is ever written by this service.
/// </summary>
public static partial class SqlServerExcelExistingUpdate
{
    // extra_json is rewritten with the quantity. SQL collation equality can
    // collapse case-only and trailing-space peer changes in this opaque payload.
    private static string ExistingMetadataDiffers(string expected) =>
        "(DATALENGTH(ISNULL(p.extra_json,N''))<>DATALENGTH(" + expected + ")" +
        " OR CONVERT(varbinary(max),ISNULL(p.extra_json,N''))<>CONVERT(varbinary(max)," + expected + "))";

    // Transaction-local witness for only existing quantity and area-summary targets. Capture
    // SQL-native values, not the rounded preview or the historical undo payload.
    // Quantity/extra_json are the only fields the existing update is allowed to change.
    private const string ExistingPreservedProjection = @"
        p.id AS position_id,p.system_id,p.parent_id,p.catalog_item_id,p.[order],p.source_row,
        sy.id AS physical_system_id,sy.contract_id AS system_contract_id,sy.parent_id AS system_parent_id,
        ps.id AS physical_parent_system_id,ps.contract_id AS parent_system_contract_id,
        CONVERT(varbinary(max),sy.name) AS system_name,DATALENGTH(sy.name) AS system_name_len,
        CONVERT(varbinary(max),ps.name) AS parent_system_name,DATALENGTH(ps.name) AS parent_system_name_len,
        p.out_of_kp,p.stage_src,p.area_manual,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost,
        CONVERT(varbinary(max),p.num) AS num,DATALENGTH(p.num) AS num_len,
        CONVERT(varbinary(max),p.basis) AS basis,DATALENGTH(p.basis) AS basis_len,
        CONVERT(varbinary(max),p.name) AS name,DATALENGTH(p.name) AS name_len,
        CONVERT(varbinary(max),p.unit) AS unit,DATALENGTH(p.unit) AS unit_len,
        CONVERT(varbinary(max),p.note) AS position_note,DATALENGTH(p.note) AS position_note_len,
        CONVERT(varbinary(max),p.formulas) AS formulas,DATALENGTH(p.formulas) AS formulas_len,
        CONVERT(varbinary(max),p.cost_note) AS cost_note,DATALENGTH(p.cost_note) AS cost_note_len,
        CONVERT(varbinary(max),p.cost_color) AS cost_color,DATALENGTH(p.cost_color) AS cost_color_len,
        q.id AS procurement_id,q.position_id AS procurement_position_id,q.supplier_id,
        q.paid_date,q.due_date,q.cost_price,q.direct_to_site,q.updated_at,
        CONVERT(varbinary(max),q.source) AS source,DATALENGTH(q.source) AS source_len,
        CONVERT(varbinary(max),q.stage) AS stage,DATALENGTH(q.stage) AS stage_len,
        CONVERT(varbinary(max),q.order_ref) AS order_ref,DATALENGTH(q.order_ref) AS order_ref_len,
        CONVERT(varbinary(max),q.invoice_ref) AS invoice_ref,DATALENGTH(q.invoice_ref) AS invoice_ref_len,
        CONVERT(varbinary(max),q.responsible) AS responsible,DATALENGTH(q.responsible) AS responsible_len,
        CONVERT(varbinary(max),q.replacement) AS replacement,DATALENGTH(q.replacement) AS replacement_len,
        CONVERT(varbinary(max),q.note) AS procurement_note,DATALENGTH(q.note) AS procurement_note_len,
        CONVERT(varbinary(max),q.buy_name) AS buy_name,DATALENGTH(q.buy_name) AS buy_name_len,
        CONVERT(varbinary(max),q.updated_by) AS updated_by,DATALENGTH(q.updated_by) AS updated_by_len";

    // A row can retain its system_id while the section itself moves to
    // another contract or changes matching path. Witness the same physical
    // section and parent before and after the write, without another query.
    private const string ExistingPreservedSectionJoins = @"
            LEFT JOIN dbo.systems sy WITH (HOLDLOCK) ON sy.id=p.system_id
            LEFT JOIN dbo.systems ps WITH (HOLDLOCK) ON ps.id=sy.parent_id";

    private static void CaptureExistingPreserved(SqlConnection conn, SqlTransaction tx, bool undo,
        bool additionalAreaTargets = false)
    {
        var targets = undo ? "#excel_undo_qty" : additionalAreaTargets
            ? "(SELECT id FROM #excel_changes UNION ALL SELECT id FROM #excel_area_preserve)"
            : "#excel_changes";
        using var capture = new SqlCommand("SELECT " + ExistingPreservedProjection +
            " INTO #excel_preserved FROM " + targets + @" e
            JOIN dbo.positions p WITH (HOLDLOCK) ON p.id=e.id" + ExistingPreservedSectionJoins + @"
            LEFT JOIN dbo.procurement q WITH (HOLDLOCK) ON q.position_id=p.id;
            CREATE UNIQUE CLUSTERED INDEX IX_excel_preserved ON #excel_preserved(position_id);", conn, tx);
        capture.CommandTimeout = 180;
        capture.ExecuteNonQuery();
    }

    private static void VerifyExistingPreserved(SqlConnection conn, SqlTransaction tx,
        bool verifyMatched = false, bool hasAreaMoves = false)
    {
        // EXCEPT is NULL-aware. Binary text plus lengths distinguishes case,
        // whitespace and NULL; both directions catch missing/replaced/added procurement.
        // Check the final tables after all business and journal DML, not OUTPUT.
        // Apply also verifies the requested values after the last journal write.
        // Only a summary with its own recalculated postimage has a different expectation.
        // Ordinary additions and moves into other groups do not relax any quantity check.
        var expectedQuantity = hasAreaMoves
            ? "ISNULL((SELECT a.qty FROM #excel_area_summary_after a WHERE a.id=e.id AND e.area_role=2),e.new_qty)"
            : "e.new_qty";
        var matchedDiffers = verifyMatched ? @"
                OR EXISTS(SELECT 1 FROM #excel_changes e
                    LEFT JOIN dbo.positions p ON p.id=e.id
                    WHERE p.id IS NULL OR p.extra_json IS NULL
                    OR " + ExistingMetadataDiffers("e.new_extra") + @"
                    OR p.qty IS NULL
                    OR CONVERT(binary(8),p.qty)<>CONVERT(binary(8)," + expectedQuantity + @"))" : "";
        using var verify = new SqlCommand("WITH actual AS (SELECT " + ExistingPreservedProjection + @"
            FROM #excel_preserved e
            JOIN dbo.positions p WITH (HOLDLOCK) ON p.id=e.position_id" + ExistingPreservedSectionJoins + @"
            LEFT JOIN dbo.procurement q WITH (HOLDLOCK) ON q.position_id=p.id)
            SELECT CASE WHEN EXISTS(SELECT * FROM #excel_preserved EXCEPT SELECT * FROM actual)
                OR EXISTS(SELECT * FROM actual EXCEPT SELECT * FROM #excel_preserved)" +
                matchedDiffers + @"
                THEN CAST(1 AS bigint) ELSE CAST(0 AS bigint) END;", conn, tx);
        verify.CommandTimeout = 180;
        if (SqlInteger.RequireInt64(verify.ExecuteScalar()) != 0)
            throw new DBConcurrencyException("Excel: объём, реквизиты, цены или закупка существующей позиции не подтверждены. Операция отменена целиком.");
    }

    // A supplier assignment alone is not an order. Only an uncommitted buy
    // plan is eligible; missing/unknown states and any purchase evidence block.
    // The identical predicate is used in preview, transaction and Undo.
    internal const string ProtectedProcurement = @"CASE WHEN q.source=N'buy'
        AND q.stage IN (N'',N'none',N'plan') AND q.order_ref=N'' AND q.invoice_ref=N''
        AND q.paid_date IS NULL AND q.due_date IS NULL AND q.cost_price IS NULL
        AND q.direct_to_site=0 AND q.replacement=N''
        THEN 0 ELSE 1 END=1";

    public static string FileFingerprint(string filePath) => FileFingerprint(filePath, default);

    public static string FileFingerprint(string filePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return FileFingerprint(stream, token);
    }

    // Hash the caller's already-open source without closing it; the caller owns
    // both the file sharing contract and the stream position.
    public static string FileFingerprint(Stream stream, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var hash = token.CanBeCanceled
            ? SHA256.HashDataAsync(stream, token).GetAwaiter().GetResult()
            : SHA256.HashData(stream);
        token.ThrowIfCancellationRequested();
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    // Verify the SQL Server-selected database, not merely the caller-supplied
    // connection string. SQL Server aliases may differ from @@SERVERNAME, so
    // enforce the actual database and report the server for audit.
    private static (string? Server, string Database) VerifyConnectedWritableTarget(
        SqlConnection conn, string connectionString,
        CancellationToken token = default)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        var expected = builder.InitialCatalog;
        using var cmd = new SqlCommand(
            "SELECT DB_NAME(), CONVERT(nvarchar(256),SERVERPROPERTY('ServerName')), CONVERT(nvarchar(32),DATABASEPROPERTYEX(DB_NAME(),'Updateability'))", conn);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read() || reader.IsDBNull(0))
            throw new InvalidOperationException("SQL Server не подтвердил выбранную базу данных.");
        var actual = reader.GetString(0);
        var server = reader.IsDBNull(1) ? null : reader.GetString(1);
        if (!SqlSchemaCompatibility.IsWritablePilot(actual, builder.DataSource) ||
            !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase) ||
            reader.IsDBNull(2) || !string.Equals(reader.GetString(2), "READ_WRITE", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Небезопасная SQL-цель: сервер=" + (server ?? "неизвестный сервер") + "; база=" + actual +
                "; ожидалась " + expected + ". Запись запрещена.");
        return (server, actual);
    }

    public static ExcelExistingSnapshot Read(string connectionString, long contractId,
        CancellationToken token = default, bool captureBaseline = false)
    {
        token.ThrowIfCancellationRequested();
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        if (contractId is <= 0 or > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(contractId));
        using var conn = SqlReadCancellation.Open(connectionString, token);
        VerifyConnectedWritableTarget(conn, connectionString, token);
        token.ThrowIfCancellationRequested();
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var revision = SqlWriteClientAdmission.ReadLegacyRevision(conn, token, tx);
        if (string.IsNullOrWhiteSpace(revision))
            throw new InvalidOperationException("Не найдена meta.rev.");

        var (objectId, protection, areaMode, projection, baseline) =
            ReadPreviewInTransaction(conn, tx, contractId, captureBaseline, token);
        token.ThrowIfCancellationRequested();
        tx.Commit();
        token.ThrowIfCancellationRequested();
        return new ExcelExistingSnapshot(contractId, objectId, revision, protection,
            projection.Rows, projection.InsertionSystems)
        {
            AdditionBlocker = projection.AdditionIssue, DocumentBaseline = baseline,
            Composition = new ExcelExistingComposition(contractId, objectId, areaMode, projection.NativeSections)
        };
    }

    internal sealed record PreviewPayload(long ObjectId, bool Protected, string AreaMode,
        ExcelExistingAreaProjection Projection, CellWriteBaseline? DocumentBaseline);

    // Caller has already admitted the target and owns the read transaction.
    // Keep the matcher projection and its native baseline in one image; no
    // protocol selection, connection, revision or commit belongs here.
    internal static PreviewPayload ReadPreviewInTransaction(SqlConnection conn, SqlTransaction tx,
        long contractId, bool captureBaseline, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (contractId is <= 0 or > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(contractId));
        if (conn.State != ConnectionState.Open || !ReferenceEquals(tx.Connection, conn))
            throw new InvalidOperationException("Для предпросмотра нужна активная транзакция чтения КП.");
        var isolation = tx.IsolationLevel;
        var versionedSnapshot = isolation == IsolationLevel.Snapshot;

        long objectId;
        bool protection;
        string areaMode;
        using (var cmd = new SqlCommand(PreviewHeaderSql(isolation), conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var registration = SqlReadCancellation.Register(cmd, token);
            using var r = SqlReadCancellation.ExecuteReader(cmd, token);
            if (!r.Read()) throw new ArgumentException("Договор не найден.");
            objectId = SqlInteger.ReadInt64(r, 0);
            areaMode = ReadSpecificationAreaMode(r, 4);
            protection = SqlFlag.Read(r, 1) ||
                SqlFlag.Read(r, 2) ||
                SqlFlag.Read(r, 3) ||
                (versionedSnapshot && SqlFlag.Read(r, 5));
        }

        // The Serializable path retains the original separate locked lookup.
        // Snapshot already read the same marker in its versioned header.
        if (!versionedSnapshot) protection |= SqlServerWorkspace.IsKpArchived(conn, tx, contractId);
        var projection = ReadSpecificationRows(conn, tx, contractId, areaMode, token);
        var baseline = captureBaseline
            ? SqlServerDatabase.ReadCellWriteBaseline(conn, tx, (int)contractId, token)
                ?? throw new DBConcurrencyException("Не прочитан исходный снимок КП.")
            : null;
        return new PreviewPayload(objectId, protection, areaMode, projection, baseline);
    }

    internal static string PreviewHeaderSql(IsolationLevel isolation) =>
        @"SELECT c.object_id,c.locked,o.archived,
               CASE WHEN c.base_contract_id IS NOT NULL OR c.stage_of IS NOT NULL
                   OR c.stage_rest=1 OR EXISTS(SELECT 1 FROM dbo.contracts d
                   WHERE d.base_contract_id=c.id OR d.stage_of=c.id)
                   THEN 1 ELSE 0 END,c.m2_mode" +
        (isolation switch
        {
            IsolationLevel.Serializable => @"
              FROM dbo.contracts c WITH (HOLDLOCK)",
            IsolationLevel.Snapshot => ",CASE WHEN " + SqlServerWorkspace.KpArchiveExistsInSnapshotSql +
                @" THEN 1 ELSE 0 END
              FROM dbo.contracts c",
            _ => throw new ArgumentOutOfRangeException(nameof(isolation))
        }) + @"
              JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id";

    public static ExcelExistingUpdatePlan Prepare(string connectionString, long contractId,
        string filePath, IReadOnlyList<ExcelImportBlock> blocks, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var snapshot = Read(connectionString, contractId, token, captureBaseline: true);
        return ExcelExistingUpdatePlan.Build(contractId, snapshot.Revision,
            FileFingerprint(filePath, token), snapshot.Rows,
            ExcelExistingUpdatePlan.Flatten(blocks, token), snapshot.UniqueSystems,
            snapshot.Protected, string.Join(";", blocks.Select(x =>
                x.Sheet + ":" + x.FirstRow + "-" + x.LastRow)), token: token,
            additionBlocker: snapshot.AdditionBlocker, documentBaseline: snapshot.DocumentBaseline,
            composition: snapshot.Composition);
    }

    public static bool WasCommitted(string connectionString, long contractId, string operationId)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        if (contractId <= 0 || operationId.Length != 64 || !operationId.All(Uri.IsHexDigit))
            throw new ArgumentException("Некорректный идентификатор операции.");
        using var conn = SqlServerDatabase.Open(connectionString);
        VerifyConnectedWritableTarget(conn, connectionString);
        using var command = new SqlCommand(
            @"SELECT details FROM dbo.change_log
              WHERE contract_id=@contract AND entity=N'contract'
                AND action=N'excel_safe_update'", conn);
        command.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (!reader.IsDBNull(0) &&
                reader.GetString(0).Contains("|" + operationId + "|", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public static SqlServerDatabase.SaveResult Apply(string connectionString,
        string filePath, ExcelExistingUpdatePlan plan,
        CancellationToken cancellationToken = default)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        ArgumentNullException.ThrowIfNull(plan);
        var chosen = plan.Selected();
        if (FileFingerprint(filePath) != plan.FileSha256)
            throw new InvalidOperationException("Файл Excel изменён после предпросмотра. Построй план заново.");
        cancellationToken.ThrowIfCancellationRequested();
        var operationId = plan.OperationId();
        var prefix = "ExcelSafe|" + plan.FileSha256 + "|" + plan.ScopeKey + "|";
        var detail = prefix + operationId + "|" + plan.PlanId;
        using var conn = SqlServerDatabase.Open(connectionString);
        var target = VerifyConnectedWritableTarget(conn, connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        // Resolve replay, undo and the current revision under ONE lock. A
        // read-only check on separate connections races a concurrent Undo.
        var lockedRevision = SqlServerDatabase.LockRevision(conn, tx);
        if (string.IsNullOrWhiteSpace(lockedRevision))
            throw new DBConcurrencyException("Отсутствует meta.rev.");

        // Same-file imports with a different plan are never replayed silently.
        bool exactReplay = false;
        bool differentPlan = false;
        using (var seen = new SqlCommand(
            @"SELECT details FROM dbo.change_log WITH (UPDLOCK,HOLDLOCK)
              WHERE contract_id=@contract AND entity=N'contract'
                AND action=N'excel_safe_update'", conn, tx))
        {
            seen.Parameters.Add("@contract", SqlDbType.BigInt).Value = plan.ContractId;
            using var reader = seen.ExecuteReader();
            while (reader.Read())
            {
                var prev = reader.IsDBNull(0) ? "" : reader.GetString(0);
                if (prev == detail)
                {
                    if (exactReplay)
                        throw new InvalidOperationException("Найден дублирующий журнал Excel. Требуется сверка.");
                    exactReplay = true;
                }
                else if (prev.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    differentPlan = true;
            }
        }
        if (differentPlan)
            throw new InvalidOperationException(
                "Этот файл Excel уже был применён с другим выбором. Повторное применение запрещено.");
        if (exactReplay)
        {
            if (UndoJournalExists(conn, tx, plan.ContractId, operationId))
                throw new InvalidOperationException(
                    "Этот импорт уже был отменён. Старый план нельзя повторять; построй новый предпросмотр.");
            var evidence = LoadUndoSnapshot(conn, tx, plan.ContractId, operationId);
            // No changes on this path. Never pass off a later, foreign revision
            // as the revision of the old Excel transaction.
            return new SqlServerDatabase.SaveResult(true, null, evidence.AfterRevision);
        }
        if (plan.ContractId is <= 0 or > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(plan.ContractId));
        var confirmedBaseline = SqlServerDatabase.RequireDocumentBaseline(conn, tx, (int)plan.ContractId,
            plan.Revision, lockedRevision, plan.DocumentBaseline);
        SqlServerWorkspace.RequireKpActive(conn, tx, plan.ContractId);

        long objectId;
        string areaMode;
        using (var check = new SqlCommand(
            @"SELECT c.object_id,c.locked,o.archived,
                CASE WHEN c.base_contract_id IS NOT NULL OR c.stage_of IS NOT NULL
                    OR c.stage_rest=1 OR EXISTS(SELECT 1 FROM dbo.contracts d WITH (HOLDLOCK)
                    WHERE d.base_contract_id=c.id OR d.stage_of=c.id)
                    THEN 1 ELSE 0 END,c.m2_mode
              FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK)
              JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id
              WHERE c.id=@id", conn, tx))
        {
            check.Parameters.Add("@id", SqlDbType.BigInt).Value = plan.ContractId;
            using var r = check.ExecuteReader();
            if (!r.Read()) throw new DBConcurrencyException("Договор удалён.");
            objectId = SqlInteger.ReadInt64(r, 0);
            areaMode = ReadSpecificationAreaMode(r, 4);
            if (SqlFlag.Read(r, 1) ||
                SqlFlag.Read(r, 2) ||
                SqlFlag.Read(r, 3))
                throw new InvalidOperationException("Договор заблокирован, архивирован либо связан с ДС/этапами.");
        }

        ExcelExistingAreaProjection? compatibilityProjection = null;
        if (plan.DocumentBaseline is null)
        {
            // Compare the detached preview before any DML; meta.rev alone cannot see peer writes.
            compatibilityProjection = ReadSpecificationRows(conn, tx, plan.ContractId, areaMode, cancellationToken);
            var composition = new ExcelExistingComposition(plan.ContractId, objectId, areaMode,
                compatibilityProjection.NativeSections);
            if (!plan.MatchesSourceComposition(compatibilityProjection.Rows,
                    compatibilityProjection.InsertionSystems, cancellationToken, composition))
                throw new DBConcurrencyException("Исходный состав КП изменился. Повтори сравнение Excel.");
        }

        var edits = chosen.Where(x => x.Action == ExcelExistingAction.ApplyQuantity).ToArray();
        var adds = chosen.Where(x => x.Action == ExcelExistingAction.AddPosition).ToArray();
        var createdAreaIds = new List<long>();
        var hasAreaMoves = false;
        Dictionary<int, (long Home, string Key, long? SummaryId)>? initialAreaTargets = null;
        var quantitySnapshot = PrepareAreaEdits(conn, tx, plan.ContractId, areaMode, edits, cancellationToken,
            adds.Length > 0 ? area => initialAreaTargets = AreaAdditionTargets(area, adds) : null,
            compatibilityProjection);
        if (areaMode.Length == 0 && adds.Length == 0)
            quantitySnapshot = PreserveOrdinaryNativeQuantities(quantitySnapshot,
                plan.DocumentBaseline?.ReadbackSnapshot, confirmedBaseline?.ReadbackSnapshot, plan.ContractId, objectId,
                cancellationToken);
        // Area additions may update an existing summary even without a selected quantity edit.
        // Capture those original IDs before the first business DML, reusing the initial projection.
        var additionalPreservedIds = initialAreaTargets is null ? Array.Empty<long>() :
            initialAreaTargets.Values.Where(x => x.SummaryId.HasValue).Select(x => x.SummaryId.GetValueOrDefault())
                .Except(quantitySnapshot.Select(x => x.Id)).ToArray();
        var hasExistingPreservedTargets = quantitySnapshot.Length > 0 || additionalPreservedIds.Length > 0;
        using (var create = new SqlCommand(
            MatchedChangesStagingSql + InsertAdditionStagingSql + ExcelAuditStagingSql, conn, tx))
            create.ExecuteNonQuery();

        if (additionalPreservedIds.Length > 0)
        {
            using (var create = new SqlCommand(
                "CREATE TABLE #excel_area_preserve(id bigint NOT NULL PRIMARY KEY)", conn, tx))
                create.ExecuteNonQuery();
            var ids = new DataTable();
            ids.Columns.Add("id", typeof(long));
            foreach (var id in additionalPreservedIds) ids.Rows.Add(id);
            BulkCopy(conn, tx, "#excel_area_preserve", ids);
        }
        ApplyMatchedRowsInTransaction(conn, tx, plan.ContractId, objectId, plan.PlanId,
            areaMode, quantitySnapshot, additionalPreservedIds.Length > 0, cancellationToken);

        if (quantitySnapshot.Length == 0 && additionalPreservedIds.Length > 0)
            CaptureExistingPreserved(conn, tx, undo: false, additionalAreaTargets: true);

        if (adds.Length > 0)
        {
            ExcelExistingAreaProjection? additionProjection = null;
            if (areaMode != "")
            {
                additionProjection = ReadSpecificationRows(conn, tx, plan.ContractId, areaMode, cancellationToken);
                var actualTargets = AreaAdditionTargets(additionProjection, adds);
                if (initialAreaTargets is null || actualTargets.Count != initialAreaTargets.Count ||
                    actualTargets.Any(pair => !initialAreaTargets.TryGetValue(pair.Key, out var initial) || initial != pair.Value))
                    throw new DBConcurrencyException("Целевые группы м² изменились в ходе импорта.");
                var freshAdds = ExcelExistingUpdatePlan.Build(plan.ContractId, plan.Revision, plan.FileSha256,
                    additionProjection.Rows, adds.Select(d => d.Source!).ToArray(),
                    additionProjection.InsertionSystems, additionBlocker: additionProjection.AdditionIssue,
                    token: cancellationToken);
                if (freshAdds.Differences.Count(d => d.Kind == ExcelExistingChangeKind.Added && d.SafeToApply) != adds.Length)
                    throw new DBConcurrencyException("Новые детали или группы м² изменились. Повтори сравнение.");
            }
            InsertAdditionsInTransaction(conn, tx, plan.ContractId, plan.FileSha256,
                adds, additionProjection, cancellationToken);
            if (additionProjection is not null)
                quantitySnapshot = AttachNewAreaRows(conn, tx, plan, areaMode, additionProjection,
                    adds, quantitySnapshot, createdAreaIds, cancellationToken, out hasAreaMoves);
            // Record each inserted position ID for reconciliation and audit.
            using (var rowLog = new SqlCommand(
                @"INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                  SELECT SYSDATETIME(),@user,N'position',ids.id,N'excel_add',
                    CONCAT(N'Excel row ',n.source_row,N': ',n.name,N'; plan=',@plan),
                    @contract,@obj
                  FROM #excel_new_ids ids JOIN #excel_new n ON n.idx=ids.idx", conn, tx))
            {
                CommonParams(rowLog, plan.ContractId, objectId, plan.PlanId);
                if (rowLog.ExecuteNonQuery() != adds.Length)
                    throw new DBConcurrencyException("Не все добавления отражены в журнале.");
            }
            using (var log = new SqlCommand(
                @"INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                  VALUES(SYSDATETIME(),@user,N'contract',@contract,N'excel_added',
                    CONCAT(N'Added: ',@count,N'; plan=',@plan),@contract,@obj)", conn, tx))
            {
                CommonParams(log, plan.ContractId, objectId, plan.PlanId);
                log.Parameters.Add("@count", SqlDbType.Int).Value = adds.Length;
                log.ExecuteNonQuery();
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        using (var journal = new SqlCommand(
            @"INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
              OUTPUT 1,INSERTED.id,INSERTED.ts INTO #excel_audit
              VALUES(SYSDATETIME(),@user,N'contract',@contract,
                N'excel_safe_update',@details,@contract,@obj)", conn, tx))
        {
            CommonParams(journal, plan.ContractId, objectId, plan.PlanId);
            journal.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = detail;
            if (SqlDmlCount.Execute(journal) != 1)
                throw new DBConcurrencyException("Журнал Excel не записан.");
        }
        SqlServerWorkspace.BumpRevision(conn, tx);

        // Capture the reversible quantity delta and every newly generated position ID
        // in the SAME transaction. An add-containing batch is deliberately not
        // undoable automatically: deletion needs separate dependency validation.
        var addedIds = new List<long>();
        using (var ids = new SqlCommand("SELECT id FROM #excel_new_ids ORDER BY idx", conn, tx))
        using (var reader = ids.ExecuteReader())
            while (reader.Read()) addedIds.Add(SqlInteger.ReadInt64(reader, 0));
        if (addedIds.Count != adds.Length)
            throw new DBConcurrencyException("Не все ID новых Excel-позиций подтверждены.");
        addedIds.AddRange(createdAreaIds);
        string appliedRevision;
        using (var rev = new SqlCommand(
            "SELECT [value] FROM dbo.meta WITH (HOLDLOCK) WHERE [key]=N'rev'", conn, tx))
            appliedRevision = Convert.ToString(rev.ExecuteScalar(), CultureInfo.InvariantCulture) ??
                throw new DBConcurrencyException("Нет ревизии после Excel обновления.");
        var snapshot = new ExcelExistingUndoSnapshot(1, plan.ContractId, operationId,
            plan.PlanId, plan.Revision, appliedRevision, quantitySnapshot, addedIds);
        // Persist only a digest, not a second copy of the complete document.
        // Capture under the same transaction, after all own quantity writes.
        // Add-containing batches are deliberately not eligible for Undo.
        if (snapshot.CanUndoQuantities)
        {
            var after = SqlServerDatabase.ReadCellWriteBaseline(conn, tx, (int)plan.ContractId, cancellationToken)
                ?? throw new DBConcurrencyException("Не прочитан снимок Excel после изменения.");
            snapshot = snapshot with { AfterDocumentFingerprintV1 = after.DocumentFingerprintV1() };
        }
        snapshot.Validate(operationId, plan.ContractId);
        var result = new SqlServerDatabase.SaveResult(true, null, appliedRevision)
        { MergedConcurrentChanges = lockedRevision != plan.Revision };
        ExcelAuditRecovery recovery;
        using (var evidence = new SqlCommand(
            @"INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
              OUTPUT 2,INSERTED.id,INSERTED.ts INTO #excel_audit
              VALUES(SYSDATETIME(),@user,N'contract',@contract,
                N'excel_snapshot_v1',@details,@contract,@obj)", conn, tx))
        {
            CommonParams(evidence, plan.ContractId, objectId, plan.PlanId);
            evidence.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                JsonSerializer.Serialize(snapshot);
            if (hasAreaMoves) evidence.CommandTimeout = 180;
            var terminalProof = hasAreaMoves ? VerifyAreaAdditionsSql :
                areaMode.Length == 0 && adds.Length > 0 ? VerifyOrdinaryAdditionsSql : "";
            evidence.Parameters.Add("@commitDetails", SqlDbType.NVarChar, -1).Value = detail;
            AddExcelAuditOutputs(evidence, undo: false);
            if (SqlDmlCount.Execute(evidence, terminalProof + ExcelAuditProofSql(undo: false)) != 1)
                throw new DBConcurrencyException("Снимок отката Excel не записан.");
            recovery = CaptureExcelAuditRecovery(evidence, target, result, undo: false);
        }
        if (hasExistingPreservedTargets)
            VerifyExistingPreserved(conn, tx, verifyMatched: true, hasAreaMoves: hasAreaMoves);
        cancellationToken.ThrowIfCancellationRequested();
        // Do not observe cancellation after this point: an exception from Commit may
        // mean the server committed while the client lost its acknowledgement.
        try { tx.Commit(); }
        catch (Exception ex)
        {
            throw new ExcelExistingCommitUncertainException(operationId, ex) { Audit = recovery };
        }
        // Use the revision observed in the committed transaction. A second
        // network read after COMMIT could fail and falsely look like a failed write.
        // Excel has its own persistent, dependency-checked quantity Undo.
        // Do not publish a generic full-document Undo receipt for this operation.
        return result;
    }

    internal const string MatchedChangesStagingSql = @"CREATE TABLE #excel_changes(
                id BIGINT NOT NULL PRIMARY KEY, sy BIGINT NOT NULL, parent BIGINT NULL,
                area_role INT NOT NULL, old_qty FLOAT NOT NULL, new_qty FLOAT NOT NULL,
                old_name NVARCHAR(2000) NOT NULL, old_unit NVARCHAR(32) NOT NULL,
                old_price FLOAT NOT NULL,
                old_purchase_price FLOAT NULL, old_work_price FLOAT NULL,
                old_note NVARCHAR(MAX) NOT NULL,
                old_formula NVARCHAR(MAX) NOT NULL, old_extra NVARCHAR(MAX) NOT NULL, new_extra NVARCHAR(MAX) NOT NULL,
                old_source_row INT NULL);";

    // Caller has admitted the original composition, owns the active write
    // transaction and has created MatchedChangesStagingSql (and the existing
    // area preservation staging if requested). Keep the transaction open
    // through the last journal and VerifyExistingPreserved before commit.
    internal static void ApplyMatchedRowsInTransaction(SqlConnection conn, SqlTransaction tx,
        long contractId, long objectId, string planId, string areaMode,
        ExcelExistingQuantityUndoRow[] quantitySnapshot, bool additionalAreaTargets,
        CancellationToken cancellationToken)
    {
        if (quantitySnapshot.Length > 0)
        {
            var table = new DataTable();
            foreach (var (name, type) in new (string, Type)[] {
                ("id",typeof(long)), ("sy",typeof(long)), ("parent",typeof(long)),
                ("area_role",typeof(int)), ("old_qty",typeof(double)), ("new_qty",typeof(double)),
                ("old_name",typeof(string)), ("old_unit",typeof(string)),
                ("old_price",typeof(double)),
                ("old_purchase_price",typeof(double)), ("old_work_price",typeof(double)),
                ("old_note",typeof(string)),
                ("old_formula",typeof(string)), ("old_extra",typeof(string)), ("new_extra",typeof(string)),
                ("old_source_row",typeof(int)) }) table.Columns.Add(name, type);
            foreach (var old in quantitySnapshot)
            {
                table.Rows.Add(old.Id, old.SystemId, old.ParentId is long parent ? parent : DBNull.Value,
                    AreaRole(areaMode, old), (double)old.BeforeQuantity, (double)old.AppliedQuantity,
                    old.Name, old.Unit, (double)old.Price,
                    old.PurchasePrice is decimal purchase ? (double)purchase : DBNull.Value,
                    old.WorkPrice is decimal work ? (double)work : DBNull.Value,
                    old.Note, old.Formulas, old.ExtraJson, old.AppliedExtraJson ?? old.ExtraJson,
                    old.SourceRow is int sr ? sr : DBNull.Value);
            }
            BulkCopy(conn, tx, "#excel_changes", table);
            cancellationToken.ThrowIfCancellationRequested();
            using (var validate = new SqlCommand(
                @"SELECT COUNT_BIG(*) FROM #excel_changes e
                  LEFT JOIN dbo.positions p WITH (UPDLOCK,HOLDLOCK) ON p.id=e.id
                  LEFT JOIN dbo.systems s WITH (HOLDLOCK) ON s.id=p.system_id
                  WHERE p.id IS NULL OR s.contract_id<>@contract OR p.system_id<>e.sy
                    OR ISNULL(p.parent_id,-1)<>ISNULL(e.parent,-1)
                    OR p.qty<>e.old_qty OR p.price<>e.old_price
                    OR EXISTS(SELECT p.purchase_price,p.work_price
                              EXCEPT SELECT e.old_purchase_price,e.old_work_price)
                    OR p.name<>e.old_name OR p.unit<>e.old_unit
                    OR ISNULL(p.note,N'')<>e.old_note
                    OR ISNULL(p.formulas,N'')<>e.old_formula
                    OR " + ExistingMetadataDiffers("e.old_extra") + @"
                    OR ISNULL(p.source_row,-1)<>ISNULL(e.old_source_row,-1)
                    OR (e.area_role<>2 AND ISNULL(p.source_row,0)<=0 AND
                        ISNULL(p.extra_json,N'') NOT LIKE N'%""src""%')
                    OR (ISNULL(p.formulas,N'') NOT IN (N'',N'{}'))
                    OR (e.area_role<>2 AND EXISTS(SELECT 1 FROM dbo.positions child WITH (HOLDLOCK) WHERE child.parent_id=e.id))
                    OR EXISTS(SELECT 1 FROM dbo.act_lines a WITH (HOLDLOCK) WHERE a.position_id=e.id)
                    OR EXISTS(SELECT 1 FROM dbo.shipment_lines sh WITH (HOLDLOCK) WHERE sh.position_id=e.id)
                    OR EXISTS(SELECT 1 FROM dbo.procurement q WITH (HOLDLOCK) WHERE q.position_id=e.id AND " + ProtectedProcurement + @")
                    OR EXISTS(SELECT 1 FROM dbo.movements m WITH (HOLDLOCK) WHERE m.position_id=e.id)
                    OR EXISTS(SELECT 1 FROM dbo.positions st WITH (HOLDLOCK) WHERE st.stage_src=e.id)
                    OR p.stage_src IS NOT NULL OR (e.area_role<>1 AND p.parent_id IS NOT NULL)
                    OR p.out_of_kp=1 OR p.area_manual IS NOT NULL", conn, tx))
            {
                validate.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
                validate.CommandTimeout = 180;
                if (SqlInteger.RequireInt64(validate.ExecuteScalar()) != 0)
                    throw new DBConcurrencyException("Позиция, формула или связь изменились. Импорт отменён целиком.");
            }
            CaptureExistingPreserved(conn, tx, undo: false, additionalAreaTargets: additionalAreaTargets);
            using (var update = new SqlCommand(
                @"UPDATE p SET qty=e.new_qty,extra_json=e.new_extra
                  FROM dbo.positions p JOIN #excel_changes e ON e.id=p.id", conn, tx))
            {
                update.CommandTimeout = 180;
                if (SqlDmlCount.Execute(update) != quantitySnapshot.Length)
                    throw new DBConcurrencyException("Не все объёмы изменены.");
            }
            using (var log = new SqlCommand(
                @"INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                  SELECT SYSDATETIME(),@user,N'position',e.id,N'excel_qty',
                   CONCAT(N'Excel: ',CONVERT(NVARCHAR(40),e.old_qty),N' -> ',
                     CONVERT(NVARCHAR(40),e.new_qty),N'; plan=',@plan),
                   @contract,@obj FROM #excel_changes e", conn, tx))
            {
                CommonParams(log, contractId, objectId, planId);
                if (SqlDmlCount.Execute(log) != quantitySnapshot.Length)
                    throw new DBConcurrencyException("Не все объёмы отражены в журнале.");
            }
        }
    }

    // Caller owns admission, scope, area placement, receipt, commit and inverse.
    // Caller runs InsertAdditionStagingSql before DML and retains both temp tables for those steps.
    internal static void InsertAdditionsInTransaction(SqlConnection conn, SqlTransaction tx,
        long contractId, string fileSha256, IReadOnlyList<ExcelExistingDifference> adds,
        ExcelExistingAreaProjection? additionProjection, CancellationToken cancellationToken,bool protectedCatalog=false,string? newCatalogSeek=null)
    {
        if (adds.Count == 0) return;
        // One unique existing section per incoming system; never create or rename systems.
        var sectionMap = new Dictionary<string, long>(StringComparer.Ordinal);
        using (var section = new SqlCommand(
            @"SELECT s.id,s.name,ISNULL(parent.name,N'')
              FROM dbo.systems s WITH (UPDLOCK,HOLDLOCK)
              LEFT JOIN dbo.systems parent ON parent.id=s.parent_id
              WHERE s.contract_id=@contract", conn, tx))
        {
            section.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var r = section.ExecuteReader();
            while (r.Read())
            {
                var path = r.GetString(2).Length == 0 ? r.GetString(1) :
                    r.GetString(2) + " / " + r.GetString(1);
                var key = ExcelExistingUpdatePlan.Normalize(path);
                if (!sectionMap.TryAdd(key, SqlInteger.ReadInt64(r, 0))) sectionMap[key] = -1;
            }
        }
        // In a whole-KP collapse the physical source section may
        // have lost its highest order values to another section.
        // Append all new source rows after the saved original orders,
        // including ordinary circular rows that will never be moved.
        var minOrders = new Dictionary<long, int>();
        if (additionProjection is not null)
            foreach (var row in additionProjection.Rows)
                if (AreaCollapsePlan.OriginalLocation(row.ExtraJson) is { } location)
                    minOrders[location.System] = Math.Max(minOrders.GetValueOrDefault(location.System),
                        checked(location.Order + 1));
        var table = new DataTable();
        foreach (var (name, type) in new (string, Type)[] {
            ("idx",typeof(int)),("sy",typeof(long)),("min_order",typeof(int)),("key",typeof(string)),
            ("num",typeof(string)),("basis",typeof(string)),
            ("name",typeof(string)),("unit",typeof(string)),
            ("qty",typeof(double)),("price",typeof(double)),
            ("purchase_price",typeof(double)),("work_price",typeof(double)),
            ("note",typeof(string)),("source_row",typeof(int)),("extra_json",typeof(string))
            }) table.Columns.Add(name, type);
        foreach (var d in adds)
        {
            var source = d.Source!;
            if (source.ParentOrdinal is not null ||
                !sectionMap.TryGetValue(ExcelExistingUpdatePlan.Normalize(source.SectionPath), out var sy) ||
                sy <= 0)
                throw new DBConcurrencyException("Раздел неоднозначен или отсутствует.");
            var key = Catalog.Key(source.Name, source.Unit);
            if (key.Length > 600) throw new ArgumentException("Слишком длинный ключ каталога.");
            var extra = string.IsNullOrWhiteSpace(source.ExtraJson)
                ? new Dictionary<string, string>()
                : JsonSerializer.Deserialize<Dictionary<string, string>>(source.ExtraJson)
                    ?? throw new InvalidOperationException("Некорректные данные источника Excel.");
            if (extra.ContainsKey("m2") || extra.ContainsKey("m2_sys") || extra.ContainsKey("m2_order"))
                throw new InvalidOperationException("Служебные поля свёртки м² в Excel не допускаются.");
            extra["excel_source_sha256"] = fileSha256;
            var extraText = ExcelSourceIdentity.Initial(JsonSerializer.Serialize(extra), source.Name, source.Quantity);
            table.Rows.Add(source.Ordinal, sy, minOrders.GetValueOrDefault(sy), key, source.Number, source.Basis, source.Name,
                source.Unit, (double)source.Quantity, (double)source.Price,
                source.PurchasePrice is decimal purchase ? (double)purchase : DBNull.Value,
                source.WorkPrice is decimal work ? (double)work : DBNull.Value,
                source.Note, source.SourceRow, extraText);
        }
        BulkCopy(conn, tx, "#excel_new", table);
        cancellationToken.ThrowIfCancellationRequested();
        VerifyNewOrdinaryRoots(conn,tx,protectedCatalog);
        if (!protectedCatalog || newCatalogSeek is not null)
            SqlServerExcelPositionBatch.WriteStagedCatalog(conn,tx,existingSection:true,newCatalogSeek);
        using (var insert = new SqlCommand(
            @"MERGE dbo.positions AS target
              USING (
                SELECT n.*,c.id AS catalog_id,
                  CASE WHEN ord.physical_order>n.min_order THEN ord.physical_order ELSE n.min_order END +
                  ROW_NUMBER() OVER(PARTITION BY n.sy ORDER BY n.idx)-1 AS new_order
                FROM #excel_new n JOIN dbo.catalog_items c ON c.[key]=n.[key]
                CROSS APPLY (SELECT COALESCE(MAX(p.[order])+1,0) AS physical_order
                     FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK)
                     WHERE p.system_id=n.sy) ord
              ) AS source ON 1=0
              WHEN NOT MATCHED THEN INSERT
                (system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price,purchase_price,
                 note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual,
                 work_price,cost_note,cost_color,work_sell,work_cost)
              VALUES (source.sy,NULL,source.catalog_id,source.num,source.basis,source.name,source.unit,
                source.qty,source.price,source.purchase_price,source.note,source.extra_json,
                source.source_row,source.new_order,0,N'',NULL,NULL,source.work_price,
                N'',N'',NULL,NULL)
              OUTPUT source.idx,INSERTED.id,INSERTED.[order],source.catalog_id
              INTO #excel_new_ids(idx,id,source_order,catalog_id);", conn, tx))
        {
            insert.CommandTimeout = 180;
            if (insert.ExecuteNonQuery() != adds.Count)
                throw new DBConcurrencyException("Не все новые позиции записаны.");
        }
    }

    internal static void VerifyNewOrdinaryRoots(SqlConnection conn,SqlTransaction tx,bool protectedCatalog,bool mixedStage=false,SqlServerExcelPositionBatch.ExternalParent[]? externalParents=null)
    {
        // The mixed stage includes genuinely new sections too; only existing-section
        // roots need the collision check against the pre-existing names.
        var table=mixedStage ? "#excel_rows" : "#excel_new";
        var section=mixedStage ? "system_id" : "sy";
        var existing=mixedStage ? (externalParents is null ? "n.parent_idx IS NULL" : "(n.parent_idx IS NULL OR n.parent_idx=-1 AND ep.parent_id IS NOT NULL)")+
            " AND NOT EXISTS(SELECT 1 FROM #excel_sections sy WHERE sy.id=n.system_id) AND " : "";
        var familyJoin=externalParents is null ? "" : $" LEFT JOIN {SqlServerExcelPositionBatch.ExternalParentMapSql} ep ON {SqlServerExcelPositionBatch.ExternalParentMatch("n")}";
        var parentFilter=externalParents is null ? "p.parent_id IS NULL" : "(n.parent_idx IS NULL AND p.parent_id IS NULL OR p.parent_id=ep.parent_id)";
        var groupParent=externalParents is null ? "" : ",ep.parent_id";
        using var duplicates=new SqlCommand($"""
            SELECT (SELECT COUNT_BIG(*) FROM {table} n{familyJoin} WHERE {existing}EXISTS(
                SELECT 1 FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK)
                WHERE p.system_id=n.{section} AND {parentFilter} AND p.name=n.name AND p.unit=n.unit))
            """+(protectedCatalog ? $"""
              + (SELECT COUNT_BIG(*) FROM (SELECT n.{section},CONVERT(nvarchar(2000),n.name) name,n.unit FROM {table} n{familyJoin}
                 WHERE {existing}1=1 GROUP BY n.{section}{groupParent},CONVERT(nvarchar(2000),n.name),n.unit HAVING COUNT_BIG(*)>1) duplicates)
              """ : ""),conn,tx);
        if(externalParents is not null)SqlServerExcelPositionBatch.BindExternalParents(duplicates,externalParents);
        if(SqlInteger.RequireInt64(duplicates.ExecuteScalar())!=0)
            throw new DBConcurrencyException("Новая позиция уже существует. Повтори сравнение.");
    }

    // Can also be appended to the scoped caller's temp-table setup without another round trip.
    // Catalog-key and native name/unit equality must use the current database
    // collation, not the unrelated server/tempdb default. Keep the comparisons
    // themselves unchanged, including exact-case binary databases.
    internal const string InsertAdditionStagingSql = """

        CREATE TABLE #excel_new(
          idx INT NOT NULL PRIMARY KEY, sy BIGINT NOT NULL, min_order INT NOT NULL, [key] NVARCHAR(600) COLLATE DATABASE_DEFAULT NOT NULL,
          num NVARCHAR(32) NOT NULL, basis NVARCHAR(64) NOT NULL,
          name NVARCHAR(2000) COLLATE DATABASE_DEFAULT NOT NULL,
          unit NVARCHAR(32) COLLATE DATABASE_DEFAULT NOT NULL, qty FLOAT NOT NULL, price FLOAT NOT NULL,
          purchase_price FLOAT NULL, work_price FLOAT NULL, note NVARCHAR(MAX) NOT NULL,
          source_row INT NOT NULL, extra_json NVARCHAR(MAX) NOT NULL);
        CREATE TABLE #excel_new_ids(idx INT NOT NULL PRIMARY KEY,id BIGINT NOT NULL UNIQUE,
          source_order INT NOT NULL,catalog_id BIGINT NOT NULL);
        """;

    // Execute after the caller's last journal DML, before COMMIT. MERGE OUTPUT
    // describes the pre-trigger image, not the value that another client will read.
    internal const string VerifyOrdinaryAdditionsSql = """
        IF EXISTS (
            SELECT 1
            FROM #excel_new n
            LEFT JOIN #excel_new_ids ids ON ids.idx=n.idx
            LEFT JOIN dbo.positions p ON p.id=ids.id
            LEFT JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@contract
            LEFT JOIN dbo.catalog_items ci ON ci.id=p.catalog_item_id AND ci.[key]=n.[key]
            WHERE ids.id IS NULL OR p.id IS NULL OR sy.id IS NULL OR ci.id IS NULL OR EXISTS (
                SELECT p.system_id,p.parent_id,p.[order],p.catalog_item_id,p.source_row,
                       CONVERT(binary(8),p.qty),CONVERT(binary(8),p.price),
                       CONVERT(binary(8),p.purchase_price),CONVERT(binary(8),p.work_price),
                       DATALENGTH(p.extra_json),CONVERT(varbinary(max),p.extra_json),
                       DATALENGTH(p.name),CONVERT(varbinary(max),p.name),DATALENGTH(p.unit),CONVERT(varbinary(max),p.unit),
                       DATALENGTH(p.num),CONVERT(varbinary(max),p.num),DATALENGTH(p.basis),CONVERT(varbinary(max),p.basis),
                       DATALENGTH(p.note),CONVERT(varbinary(max),p.note),p.out_of_kp,p.stage_src,p.area_manual,
                       DATALENGTH(p.formulas),DATALENGTH(p.cost_note),DATALENGTH(p.cost_color),p.work_sell,p.work_cost
                EXCEPT
                SELECT n.sy,NULL,ids.source_order,ids.catalog_id,n.source_row,
                       CONVERT(binary(8),n.qty),CONVERT(binary(8),n.price),
                       CONVERT(binary(8),n.purchase_price),CONVERT(binary(8),n.work_price),
                       DATALENGTH(n.extra_json),CONVERT(varbinary(max),n.extra_json),
                       DATALENGTH(n.name),CONVERT(varbinary(max),n.name),DATALENGTH(n.unit),CONVERT(varbinary(max),n.unit),
                       DATALENGTH(n.num),CONVERT(varbinary(max),n.num),DATALENGTH(n.basis),CONVERT(varbinary(max),n.basis),
                       DATALENGTH(n.note),CONVERT(varbinary(max),n.note),0,NULL,NULL,0,0,0,NULL,NULL
            )
        ) THROW 51007,'Ordinary Excel addition differs after final audit',1;
        """;

    private static Dictionary<int, (long Home, string Key, long? SummaryId)> AreaAdditionTargets(
        ExcelExistingAreaProjection projection, IReadOnlyList<ExcelExistingDifference> adds)
    {
        var result = new Dictionary<int, (long Home, string Key, long? SummaryId)>();
        foreach (var difference in adds)
        {
            var source = difference.Source!;
            if (projection.ResolveAddition(source) is { } target)
                result.Add(source.Ordinal, (target.Home, target.Key, target.Summary?.Id));
        }
        return result;
    }

    private static void CommonParams(SqlCommand cmd, long contractId, long objectId, string planId)
    {
        var user = Environment.UserName;
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value =
            user[..Math.Min(user.Length, 64)];
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
        cmd.Parameters.Add("@plan", SqlDbType.NVarChar, 64).Value = planId;
    }

    private static void BulkCopy(SqlConnection conn, SqlTransaction tx, string destination, DataTable source)
    {
        // This helper stages data only. Business DML must follow through the
        // guarded SQL statements, not through a trigger-skipping bulk target.
        if (destination is not ("#excel_changes" or "#excel_new" or "#excel_undo_qty" or "#excel_area_moves" or "#excel_area_preserve"))
            throw new ArgumentException("Expected a reviewed temporary Excel staging table.", nameof(destination));
        using var copy = new SqlBulkCopy(conn, SqlBulkCopyOptions.Default, tx)
        {
            DestinationTableName = destination, BatchSize = 500, BulkCopyTimeout = 180
        };
        foreach (DataColumn col in source.Columns)
            copy.ColumnMappings.Add(col.ColumnName, col.ColumnName);
        copy.WriteToServer(source);
    }
}
