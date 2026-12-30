using System.Data;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Pilot-only, reversible version of Python area.collapse / area.expand.
/// Never run on production: reorganises persistent positions and section IDs.
/// One SQL Server SERIALIZABLE transaction and one meta.rev bump per operation.
/// </summary>
public static partial class SqlServerDatabase
{
    public sealed record AreaTransformResult(bool Saved, int Rows, int Groups,
        int Skipped, int NoArea, string? Error, string Revision)
    {
        public bool ModeChanged { get; init; }
        public SaveResult? WriteReceipt { get; init; }

        public static AreaTransformResult Fail(string message, string revision) =>
            new(false, 0, 0, 0, 0, message, revision);
    }

    public static AreaTransformResult CollapseArea(string connectionString,
        long contractId, bool wholeContract, string expectedRevision, bool rectangularOnly = false,
        CellWriteBaseline? documentBaseline = null)
    {
        if (contractId <= 0)
            return AreaTransformResult.Fail("Не выбран документ для сворачивания м².", expectedRevision);
        if (!AreaPilotAllowed(connectionString))
            return AreaTransformResult.Fail(
                "Сворачивание в м² разрешено только в тестовой базе GmcSmetaPilot_*.",
                expectedRevision);
        using var conn = Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var revision = LockRevision(conn, tx);
        if (revision is null) return AreaTransformResult.Fail("Нет meta.rev.", expectedRevision);
        CellWriteBaseline? before;
        try
        {
            if (documentBaseline is not null && documentBaseline.ContractId != contractId)
                return AreaTransformResult.Fail("Исходный снимок относится к другому документу.", revision);
            before = RequireDocumentBaseline(conn, tx, documentBaseline?.ContractId ?? 0,
                expectedRevision, revision, documentBaseline);
            EstimateMutationScope.RequireDocument(conn, tx, contractId, allowLocked: false);
        }
        catch (DBConcurrencyException ex)
        {
            return AreaTransformResult.Fail(ex.Message, revision);
        }

        var (objectId, title, reject) = AreaGuard(conn, tx, contractId);
        if (reject is not null) return AreaTransformResult.Fail(reject, revision);

        var result = CollapseAreaInTransaction(conn, tx, contractId, wholeContract, revision, objectId, title, rectangularOnly);
        if (!result.Saved) return result;
        var next = result.Rows == 0 && !result.ModeChanged ? revision : BumpPositionRevision(conn, tx);
        var receipt = DocumentWriteReceipt(conn, tx, documentBaseline?.ContractId ?? 0,
            expectedRevision, revision, next, before);
        tx.Commit();
        return result with { Revision = next, WriteReceipt = receipt };
    }

    // Shared by normal collapse and initial Excel import: the caller owns the
    // transaction and revision. Import must never commit a half-created KP.
    internal static AreaTransformResult CollapseAreaInTransaction(SqlConnection conn, SqlTransaction tx,
        long contractId, bool wholeContract, string revision, long objectId, string title,
        bool rectangularOnly = false, SqlExcelAreaWitness? excelWitness = null,
        CancellationToken cancellationToken = default, Action<long>? onCreatedSummary = null,
        IReadOnlySet<long>? onlySourceIds = null, long? existingWholeSystemId = null, string? areaSource = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var rows = ReadCollapsePositions(conn, tx, contractId, excelWitness is not null, out var orders);
        var modeName = Area.CollapseMode(wholeContract, rectangularOnly);
        var summaries = ExistingAreaSummaries(conn, tx, contractId);
        if (excelWitness is not null && summaries.Count != 0)
            throw new DBConcurrencyException("Новый Excel уже содержит сводные строки м².");
        using (var readMode = new SqlCommand(
            "SELECT m2_mode FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
        {
            readMode.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            var oldMode = readMode.ExecuteScalar() as string;
            if (!Area.IsCollapseMode(oldMode) || (summaries.Count != 0 && oldMode != modeName))
                return AreaTransformResult.Fail(
                    "Для смены режима сначала разверните существующие строки м².", revision);
        }
        var plan = AreaCollapsePlan.Build(onlySourceIds is null ? rows :
            rows.Where(row => onlySourceIds.Contains(row.Id)).ToArray(), wholeContract, rectangularOnly);
        var modeChanged = SetAreaMode(conn, tx, contractId, modeName);
        if (plan.Groups.Count == 0)
            return new AreaTransformResult(true, 0, 0, plan.Excluded, plan.NoArea, null, revision)
                { ModeChanged = modeChanged };

        // The scoped caller supplied the already verified destination from this
        // transaction's exact preimage. Never create systems through that path.
        var target = wholeContract
            ? existingWholeSystemId ?? FindOrCreateAreaSystem(conn, tx, contractId, excelWitness, orders)
            : 0;
        var rowsById = rows.ToDictionary(row => row.Id);
        var groupsChanged = 0;
        var rowsChanged = 0;
        foreach (var group in plan.Groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destination = wholeContract ? target : group.OriginalSystemId!.Value;
            var key = (destination, group.Key);
            if (!summaries.TryGetValue(key, out var summary))
            {
                var newSummary = InsertAreaSummary(conn, tx, destination,
                    group.Title, group.Key,
                    AreaCollapsePlan.PricePerSquareMeter(group.Money, group.Area),
                    group.Purchase == 0m ? null :
                        AreaCollapsePlan.PricePerSquareMeter(group.Purchase, group.Area), areaSource);
                if (orders is not null && newSummary.Order != orders.NextSummary(destination))
                    throw new DBConcurrencyException("Изменился исходный порядок позиций нового раздела Excel.");
                summaries.Add(key, newSummary);
                onCreatedSummary?.Invoke(newSummary.Id);
                summary = newSummary;
            }
            else if (AreaReferenced(conn, tx, summary.Id))
            {
                return AreaTransformResult.Fail(
                    "Сводная строка м² уже связана с актом или выдачей. " +
                    "Повторное сворачивание отменено.", revision);
            }

            foreach (var child in group.Rows)
            {
                // Use the exact server-side copy of extra_json (not a UI string).
                cancellationToken.ThrowIfCancellationRequested();
                var original = rowsById[child.Id];
                var extras = AreaCollapsePlan.CollapsedMetadata(
                    original.ExtraJson, child.SystemId, child.Order);
                using var move = new SqlCommand(
                    "UPDATE dbo.positions SET system_id=@system,parent_id=@parent," +
                    "extra_json=@extra WHERE id=@id AND parent_id IS NULL" +
                    (excelWitness is null ? "" : SqlExcelAreaWitness.MoveGuard), conn, tx);
                move.Parameters.Add("@system", SqlDbType.BigInt).Value = destination;
                move.Parameters.Add("@parent", SqlDbType.BigInt).Value = summary.Id;
                move.Parameters.Add("@extra", SqlDbType.NVarChar, -1).Value = extras;
                move.Parameters.Add("@id", SqlDbType.BigInt).Value = child.Id;
                if (SqlDmlCount.Execute(move) != 1)
                    throw new DBConcurrencyException("Состав исходных позиций изменился.");
                excelWitness?.RecordMove(child.Id, child.SystemId, child.Order, destination, summary.Id, extras);
                orders?.Moved(destination, child.Order);
                rowsChanged++;
            }

            // Rebuild amounts from every original source row after the move.
            // Incremental weighted totals can compound two-decimal rounding
            // errors across repeated collapses and edits.
            var merged = ReadAreaSummaryTotals(conn, tx, summary.Id);
            if (excelWitness is not null)
                SqlExcelAreaWitness.VerifySummary(group, rowsById, merged);
            using (var update = new SqlCommand(
                "UPDATE dbo.positions SET qty=@qty,price=@price,purchase_price=@purchase " +
                "WHERE id=@id", conn, tx))
            {
                update.Parameters.Add("@qty", SqlDbType.Float).Value = (double)merged.Qty;
                update.Parameters.Add("@price", SqlDbType.Float).Value = (double)merged.Price;
                update.Parameters.Add("@purchase", SqlDbType.Float).Value =
                    merged.PurchasePrice is decimal p ? (object)(double)p : DBNull.Value;
                update.Parameters.Add("@id", SqlDbType.BigInt).Value = summary.Id;
                if (SqlDmlCount.Execute(update) != 1)
                    throw new DBConcurrencyException("Сводная строка м² исчезла.");
            }
            if (excelWitness is not null)
            {
                if (summary.Order is not int order)
                    throw new DBConcurrencyException("Нет точного исходного порядка новой сводной строки м².");
                excelWitness.RecordSummary(summary.Id, destination, order, group.Title, merged.Qty,
                    merged.Price, merged.PurchasePrice, AreaSummaryNote, AreaSummaryMetadata(group.Key));
            }
            summaries[key] = summary with
            {
                Qty = merged.Qty, Price = merged.Price, Purchase = merged.PurchasePrice
            };
            groupsChanged++;
        }

        cancellationToken.ThrowIfCancellationRequested();
        AreaLog(conn, tx, contractId, objectId,
            $"{title}: свёрнуто в м² — {rowsChanged} строк в {groupsChanged} групп" +
            (wholeContract ? " (на всё КП)" : " (по системам)") +
            (rectangularOnly ? " — только прямоугольные" : ""));
        return new AreaTransformResult(true, rowsChanged, groupsChanged,
            plan.Excluded, plan.NoArea, null, revision) { ModeChanged = modeChanged };
    }

    private static bool SetAreaMode(SqlConnection conn, SqlTransaction tx, long contractId, string value)
    {
        using var mode = new SqlCommand(
            "UPDATE dbo.contracts SET m2_mode=@mode WHERE id=@id AND m2_mode<>@mode", conn, tx);
        mode.Parameters.Add("@mode", SqlDbType.NVarChar, 8).Value = value;
        mode.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        var affected = SqlDmlCount.Execute(mode);
        if (affected > 1) throw new DBConcurrencyException("Режим м² изменён неоднозначно.");
        return affected == 1;
    }

    public static AreaTransformResult ExpandArea(string connectionString,
        long contractId, long? onlySummaryId, string expectedRevision,
        CellWriteBaseline? documentBaseline = null)
    {
        if (contractId <= 0 || onlySummaryId is <= 0)
            return AreaTransformResult.Fail("Недопустимая сводная строка м².", expectedRevision);
        if (!AreaPilotAllowed(connectionString))
            return AreaTransformResult.Fail(
                "Разворачивание м² разрешено только в тестовой базе GmcSmetaPilot_*.",
                expectedRevision);
        using var conn = Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var revision = LockRevision(conn, tx);
        if (revision is null) return AreaTransformResult.Fail("Нет meta.rev.", expectedRevision);
        CellWriteBaseline? before;
        try
        {
            if (documentBaseline is not null && documentBaseline.ContractId != contractId)
                return AreaTransformResult.Fail("Исходный снимок относится к другому документу.", revision);
            before = RequireDocumentBaseline(conn, tx, documentBaseline?.ContractId ?? 0,
                expectedRevision, revision, documentBaseline);
            EstimateMutationScope.RequireDocument(conn, tx, contractId, allowLocked: false);
        }
        catch (DBConcurrencyException ex)
        {
            return AreaTransformResult.Fail(ex.Message, revision);
        }

        var (objectId, title, reject) = AreaGuard(conn, tx, contractId);
        if (reject is not null) return AreaTransformResult.Fail(reject, revision);

        var result = ExpandAreaInTransaction(conn, tx, contractId, onlySummaryId, revision, objectId, title);
        if (!result.Saved) return result;
        var next = result.Groups == 0 && !result.ModeChanged ? revision : BumpPositionRevision(conn, tx);
        var receipt = DocumentWriteReceipt(conn, tx, documentBaseline?.ContractId ?? 0,
            expectedRevision, revision, next, before);
        tx.Commit();
        return result with { Revision = next, WriteReceipt = receipt };
    }

    // Same transaction boundary as CollapseAreaInTransaction. Rejects can follow
    // earlier DML: the owner must roll back, never commit a non-Saved result.
    internal static AreaTransformResult ExpandAreaInTransaction(SqlConnection conn, SqlTransaction tx,
        long contractId, long? onlySummaryId, string revision, long objectId, string title)
    {
        var allSystems = new HashSet<long>();
        using (var systems = new SqlCommand(
            "SELECT id FROM dbo.systems WITH (HOLDLOCK) WHERE contract_id=@contract", conn, tx))
        {
            systems.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using var r = systems.ExecuteReader();
            while (r.Read())
                allSystems.Add(SqlInteger.ReadInt64(r, 0));
        }

        var summaries = new List<(long Id, long SystemId)>();
        var cleanupCandidates = new HashSet<long>();
        using (var read = new SqlCommand(
            "SELECT p.id,p.system_id,p.extra_json,CASE WHEN sy.name=@name THEN 1 ELSE 0 END " +
            "FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@contract AND p.parent_id IS NULL", conn, tx))
        {
            read.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            read.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = Area.AllSystems;
            using var r = read.ExecuteReader();
            while (r.Read())
            {
                var id = SqlInteger.ReadInt64(r, 0);
                if (onlySummaryId is not null && onlySummaryId != id) continue;
                var key = AreaCollapsePlan.ExistingKey(r.IsDBNull(2) ? "" : r.GetString(2));
                if (key.Length == 0) continue;
                var systemId = SqlInteger.ReadInt64(r, 1);
                summaries.Add((id, systemId));
                if (SqlFlag.Read(r, 3)) cleanupCandidates.Add(systemId);
            }
        }
        if (onlySummaryId is not null && summaries.Count == 0)
            return AreaTransformResult.Fail("Выбранная строка не является сводной м².", revision);
        if (summaries.Count == 0)
        {
            var changed = SetAreaMode(conn, tx, contractId, "");
            return new AreaTransformResult(true, 0, 0, 0, 0, null, revision)
                { ModeChanged = changed };
        }

        var originSystems = new HashSet<long>();
        var restored = 0;
        foreach (var summary in summaries)
        {
            if (AreaReferenced(conn, tx, summary.Id))
                return AreaTransformResult.Fail(
                    "Сводная строка м² связана с актом, закупкой или выдачей.", revision);
            var children = new List<(long Id, string Json, long Home, int Order)>();
            using (var query = new SqlCommand(
                """
                SELECT p.id,p.extra_json,p.system_id,
                    CASE WHEN EXISTS (SELECT 1 FROM dbo.act_lines WHERE position_id=p.id)
                        OR EXISTS (SELECT 1 FROM dbo.shipment_lines WHERE position_id=p.id)
                        OR EXISTS (SELECT 1 FROM dbo.movements WHERE position_id=p.id)
                        OR EXISTS (SELECT 1 FROM dbo.procurement WHERE position_id=p.id)
                        THEN 1 ELSE 0 END,
                    CASE WHEN EXISTS (SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id)
                        THEN 1 ELSE 0 END
                FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK)
                WHERE p.parent_id=@summary ORDER BY p.[order],p.id
                """, conn, tx))
            {
                query.Parameters.Add("@summary", SqlDbType.BigInt).Value = summary.Id;
                using var r = query.ExecuteReader();
                while (r.Read())
                {
                    var id = SqlInteger.ReadInt64(r, 0);
                    var json = r.IsDBNull(1) ? "" : r.GetString(1);
                    // Validate all children in one locked read, not two extra
                    // SQL roundtrips for each row. Reject foreign system links.
                    if (!allSystems.Contains(SqlInteger.ReadInt64(r, 2)) || SqlFlag.Read(r, 3))
                        return AreaTransformResult.Fail(
                            "Комплектующая сводной м² связана с актом/закупкой/выдачей или чужим договором.", revision);
                    if (SqlFlag.Read(r, 4))
                        return AreaTransformResult.Fail(
                            "У вложенной строки появились собственные комплектующие.", revision);
                    var home = AreaCollapsePlan.OriginalLocation(json);
                    if (home is null || !allSystems.Contains(home.Value.System))
                        return AreaTransformResult.Fail(
                            "Не найден исходный раздел или порядок позиции. Разворачивание отменено.", revision);
                    children.Add((id, json, home.Value.System, home.Value.Order));
                }
            }
            foreach (var child in children)
            {
                // The preceding serializable read already validated dependencies.
                RestoreAreaChild(conn, tx, summary.Id, child.Id, child.Home, child.Order,
                    AreaCollapsePlan.RestoredMetadata(child.Json));
                originSystems.Add(child.Home);
                restored++;
            }
            DeleteAreaSummary(conn, tx, summary.Id);
            originSystems.Add(summary.SystemId);
        }

        // Original m2_order was captured before collapse. On restoration it
        // sorts naturally alongside the untouched positions. A set-based
        // rank update avoids 2500 individual roundtrips.
        foreach (var system in originSystems)
        {
            using var renumber = new SqlCommand(
                "WITH ord AS (SELECT id,ROW_NUMBER() OVER (ORDER BY [order],id)-1 AS rn " +
                "FROM dbo.positions WHERE system_id=@system) " +
                "UPDATE p SET [order]=CONVERT(INT,ord.rn) " +
                "FROM dbo.positions p JOIN ord ON ord.id=p.id WHERE p.[order]<>ord.rn OR p.[order] IS NULL", conn, tx);
            renumber.Parameters.Add("@system", SqlDbType.BigInt).Value = system;
            renumber.ExecuteNonQuery();
        }

        // A by-system expansion never created a section. Whole-KP cleanup is
        // restricted to sections that actually held one of the removed summaries.
        foreach (var candidate in cleanupCandidates)
        {
            using var cleanup = new SqlCommand(AreaExpandCleanupSql, conn, tx);
            cleanup.Parameters.Add("@system", SqlDbType.BigInt).Value = candidate;
            cleanup.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            cleanup.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = Area.AllSystems;
            cleanup.ExecuteNonQuery();
        }

        if (onlySummaryId is null)
            using (var mode = new SqlCommand(
                "UPDATE dbo.contracts SET m2_mode=N'' WHERE id=@id", conn, tx))
            {
                mode.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
                mode.ExecuteNonQuery();
            }

        AreaLog(conn, tx, contractId, objectId,
            $"{title}: м² развёрнуто обратно — {restored} строк");
        return new AreaTransformResult(true, restored, summaries.Count, 0, 0, null, revision);
    }

    private static void RestoreAreaChild(SqlConnection conn, SqlTransaction tx, long summary,
        long id, long home, int order, string? metadata)
    {
        using var restore = new SqlCommand(
            "UPDATE dbo.positions SET system_id=@home,parent_id=NULL,[order]=@order," +
            "extra_json=@extra WHERE id=@id AND parent_id=@summary", conn, tx);
        restore.Parameters.Add("@home", SqlDbType.BigInt).Value = home;
        restore.Parameters.Add("@order", SqlDbType.Int).Value = order;
        restore.Parameters.Add("@extra", SqlDbType.NVarChar, -1).Value = (object?)metadata ?? DBNull.Value;
        restore.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        restore.Parameters.Add("@summary", SqlDbType.BigInt).Value = summary;
        if (SqlDmlCount.Execute(restore) != 1)
            throw new DBConcurrencyException("Комплектующая исчезла во время разворачивания.");
    }

    private static void DeleteAreaSummary(SqlConnection conn, SqlTransaction tx, long summary, bool requireOwnedUnreferenced = false)
    {
        var sql = "DELETE FROM dbo.positions WHERE id=@id AND parent_id IS NULL";
        if (requireOwnedUnreferenced)
            sql += " AND NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=@id) " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.positions stage WHERE stage.stage_src=@id) " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id=@id) " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.procurement q WHERE q.position_id=@id) " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=@id) " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines s WHERE s.position_id=@id)";
        using var delete = new SqlCommand(sql, conn, tx);
        delete.Parameters.Add("@id", SqlDbType.BigInt).Value = summary;
        if (SqlDmlCount.Execute(delete) != 1)
            throw new DBConcurrencyException("Сводная строка была изменена.");
    }

    internal const string AreaExpandCleanupSql = """
        DELETE FROM dbo.systems WHERE id=@system AND contract_id=@contract AND name=@name
          AND EXISTS (SELECT 1 FROM dbo.contracts c WHERE c.id=@contract AND c.m2_mode IN ('all','all_rect'))
          AND NOT EXISTS (SELECT 1 FROM dbo.positions WHERE system_id=dbo.systems.id)
          AND NOT EXISTS (SELECT 1 FROM dbo.systems child WHERE child.parent_id=dbo.systems.id)
        """;

    private sealed record AreaSummaryRow(long Id, decimal Qty,
        decimal Price, decimal? Purchase, int? Order = null);

    private const string AreaSummaryNote = "свёрнуто: строки внутри (▸)";
    private static string AreaSummaryMetadata(string key, string? areaSource = null)
    {
        var fields = new Dictionary<string, string> { ["m2"] = key };
        if (areaSource is not null) fields["m2_source"] = areaSource;
        return JsonSerializer.Serialize(fields);
    }

    private static (long Id, int Order) ReadAreaCreatedIdentity(SqlCommand command)
    {
        using var reader = command.ExecuteReader();
        if (reader.FieldCount != 2 || !reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1))
            throw new DBConcurrencyException("Нет точного ID и порядка сводной строки/раздела м².");
        var id = SqlInteger.ReadInt64(reader, 0);
        var order = SqlInteger.ReadInt32(reader, 1);
        if (id <= 0 || reader.Read() || reader.NextResult())
            throw new DBConcurrencyException("Неоднозначный ID сводной строки/раздела м².");
        return (id, order);
    }
    private static bool AreaPilotAllowed(string connectionString)
    {
        try
        {
            return new SqlConnectionStringBuilder(connectionString).InitialCatalog
                .StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
    }

    private static (long ObjectId, string Name, string? Problem) AreaGuard(
        SqlConnection conn, SqlTransaction tx, long contractId)
    {
        long objectId;
        string name;
        using (var contract = new SqlCommand(
            "SELECT object_id,name,kind,locked,stage_of FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) " +
            "WHERE id=@id", conn, tx))
        {
            contract.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var r = contract.ExecuteReader();
            if (!r.Read()) return (0, "", "Документ уже удалён.");
            objectId = SqlInteger.ReadInt64(r, 0);
            name = r.IsDBNull(1) ? "" : r.GetString(1);
            if (!r.IsDBNull(3) && SqlFlag.Read(r, 3))
                return (objectId, name, "Подписанный договор менять нельзя.");
            if (!r.IsDBNull(4))
                return (objectId, name,
                    "Сворачивание/разворачивание пока доступно только для полного КП, а не для этапов.");
            if (r.IsDBNull(2) || !string.Equals(r.GetString(2), "kp", StringComparison.OrdinalIgnoreCase))
                return (objectId, name, "Операция пока доступна только для полного КП.");
        }
        using (var stages = new SqlCommand(
            "SELECT TOP(1) id FROM dbo.contracts WITH (HOLDLOCK) WHERE stage_of=@full", conn, tx))
        {
            stages.Parameters.Add("@full", SqlDbType.BigInt).Value = contractId;
            if (stages.ExecuteScalar() is not null)
                return (objectId, name,
                    "У КП есть этапы или документ «Остаток». Сначала разберись с распределением.");
        }
        return (objectId, name, null);
    }

    private static List<AreaCollapsePlan.Position> ReadCollapsePositions(
        SqlConnection conn, SqlTransaction tx, long contractId, bool fromExcel, out SqlExcelAreaWitness.Orders? orders)
    {
        var rows = new List<AreaCollapsePlan.Position>();
        using var cmd = new SqlCommand(
            fromExcel ? SqlExcelAreaWitness.StagedPositions : @"SELECT p.id,p.system_id,sy.name,p.name,p.unit,p.qty,p.price,p.purchase_price,
                 p.area_manual,p.[order],p.extra_json,p.out_of_kp,
                 CASE WHEN EXISTS (SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id)
                      THEN 1 ELSE 0 END AS has_child,
                 CASE WHEN EXISTS (SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)
                        OR EXISTS (SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)
                        OR EXISTS (SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
                        OR EXISTS (SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)
                      THEN 1 ELSE 0 END AS referenced
              FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK)
              JOIN dbo.systems sy ON sy.id=p.system_id
              WHERE sy.contract_id=@contract AND p.parent_id IS NULL
              ORDER BY sy.[order],sy.id,p.[order],p.id", conn, tx);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        if (fromExcel) cmd.Parameters.Add("@all", SqlDbType.NVarChar, 255).Value = Area.AllSystems;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var id = SqlInteger.ReadInt64(r, 0);
            var sid = SqlInteger.ReadInt64(r, 1);
            decimal Dec(int i) => r.IsDBNull(i) ? 0m :
                Convert.ToDecimal(r.GetValue(i), CultureInfo.InvariantCulture);
            string Str(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
            var referenced = SqlFlag.Read(r, 13);
            if (fromExcel && referenced)
                throw new DBConcurrencyException("Появилась внешняя ссылка на новую позицию Excel.");
            rows.Add(new AreaCollapsePlan.Position(
                id, sid, Str(2), Str(3), Str(4), Dec(5), Dec(6),
                r.IsDBNull(7) ? null : Dec(7),
                r.IsDBNull(8) ? null :
                    Convert.ToDouble(r.GetValue(8), CultureInfo.InvariantCulture),
                SqlInteger.ReadInt32(r, 9), Str(10),
                !r.IsDBNull(11) && SqlFlag.Read(r, 11),
                SqlFlag.Read(r, 12),
                referenced));
        }
        orders = fromExcel ? SqlExcelAreaWitness.ReadOrders(r) : null;
        return rows;
    }

    internal static long FindOrCreateAreaSystem(SqlConnection conn, SqlTransaction tx,
        long contractId, SqlExcelAreaWitness? excelWitness = null, SqlExcelAreaWitness.Orders? orders = null, int? requireNewOrder = null)
    {
        using (var find = new SqlCommand(
            "SELECT TOP(1) id FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) " +
            "WHERE contract_id=@contract AND name=@name ORDER BY id", conn, tx))
        {
            find.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            find.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = Area.AllSystems;
            var id = find.ExecuteScalar();
            long? existing = id is null or DBNull ? null : Convert.ToInt64(id, CultureInfo.InvariantCulture);
            if (orders is not null && existing != orders.AllSystem)
                throw new DBConcurrencyException("Изменился исходный раздел свёртки Excel.");
            if (existing is long found)
            {
                if (requireNewOrder.HasValue) throw new DBConcurrencyException("Служебный раздел уже существует. Обновите КП.");
                return found;
            }
        }
        using var insert = new SqlCommand(
            "DECLARE @made TABLE(id bigint NOT NULL PRIMARY KEY,[order] bigint NOT NULL); " +
            "INSERT INTO dbo.systems (contract_id,name,[order],parent_id,smr_amount,heading,source_num,stage_sys_src) " +
            "OUTPUT INSERTED.id,INSERTED.[order] INTO @made VALUES (@contract,@name," +
            "(SELECT ISNULL(MAX([order]),-1)+1 FROM dbo.systems WHERE contract_id=@contract)," +
            "NULL,NULL,N'',N'',NULL); SELECT id,[order] FROM @made;", conn, tx);
        insert.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        insert.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = Area.AllSystems;
        var made = ReadAreaCreatedIdentity(insert);
        if (requireNewOrder.HasValue && made.Order!=requireNewOrder.Value)
            throw new DBConcurrencyException("Изменился исходный порядок служебного раздела м².");
        if (orders is not null)
        {
            if (made.Order != checked(orders.HighestSection + 1))
                throw new DBConcurrencyException("Изменился исходный порядок разделов Excel.");
            orders.AddSection(made.Id, made.Order, -1, true);
        }
        excelWitness?.RecordSystem(made.Id, contractId, made.Order, Area.AllSystems);
        return made.Id;
    }

    private static Dictionary<(long SystemId, string Key), AreaSummaryRow> ExistingAreaSummaries(
        SqlConnection conn, SqlTransaction tx, long contractId)
    {
        var result = new Dictionary<(long, string), AreaSummaryRow>();
        using var cmd = new SqlCommand(
            "SELECT p.id,p.system_id,p.extra_json,p.qty,p.price,p.purchase_price FROM dbo.positions p " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@contract AND p.parent_id IS NULL", conn, tx);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var key = AreaCollapsePlan.ExistingKey(r.IsDBNull(2) ? "" : r.GetString(2));
            if (key.Length == 0) continue;
            var id = SqlInteger.ReadInt64(r, 0);
            var systemId = SqlInteger.ReadInt64(r, 1);
            var qty = r.IsDBNull(3) ? 0m :
                Convert.ToDecimal(r.GetValue(3), CultureInfo.InvariantCulture);
            var price = r.IsDBNull(4) ? 0m :
                Convert.ToDecimal(r.GetValue(4), CultureInfo.InvariantCulture);
            var purchase = r.IsDBNull(5) ? (decimal?)null :
                Convert.ToDecimal(r.GetValue(5), CultureInfo.InvariantCulture);
            if (!result.TryAdd((systemId, key), new AreaSummaryRow(id, qty, price, purchase)))
                throw new InvalidOperationException("Повторяющиеся сводные строки м² с одинаковым материалом.");
        }
        return result;
    }

    // Caller owns the existing Excel transaction; no independent revision or commit.
    internal static long InsertSpecificationAreaSummary(SqlConnection conn, SqlTransaction tx,
        long systemId, string title, string key, decimal price, decimal? purchase) =>
        InsertAreaSummary(conn, tx, systemId, title, key, price, purchase).Id;

    private static AreaSummaryRow InsertAreaSummary(SqlConnection conn, SqlTransaction tx,
        long systemId, string title, string key, decimal price, decimal? purchase, string? areaSource = null)
    {
        using var insert = new SqlCommand(
            @"DECLARE @made TABLE(id bigint NOT NULL PRIMARY KEY,[order] bigint NOT NULL);
             INSERT INTO dbo.positions
             (system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price,
              purchase_price,note,extra_json,source_row,[order],out_of_kp,formulas,
              stage_src,area_manual,work_price,cost_note,cost_color,work_sell,work_cost)
              OUTPUT INSERTED.id,INSERTED.[order] INTO @made
              VALUES (@system,NULL,NULL,N'',N'',@name,N'м2',0,@price,
              @purchase,@note,@extra,NULL,
              (SELECT ISNULL(MAX([order]),-1)+1 FROM dbo.positions WHERE system_id=@system),
              0,N'',NULL,NULL,NULL,N'',N'',NULL,NULL);
              SELECT id,[order] FROM @made;", conn, tx);
        insert.Parameters.Add("@system", SqlDbType.BigInt).Value = systemId;
        insert.Parameters.Add("@name", SqlDbType.NVarChar, -1).Value = title;
        insert.Parameters.Add("@price", SqlDbType.Float).Value = (double)price;
        insert.Parameters.Add("@purchase", SqlDbType.Float).Value =
            purchase is decimal p ? (object)(double)p : DBNull.Value;
        insert.Parameters.Add("@note", SqlDbType.NVarChar, -1).Value = AreaSummaryNote;
        insert.Parameters.Add("@extra", SqlDbType.NVarChar, -1).Value = AreaSummaryMetadata(key,areaSource);
        var made = ReadAreaCreatedIdentity(insert);
        return new AreaSummaryRow(made.Id, 0m, price, purchase, made.Order);
    }

    private static AreaCollapsePlan.SummaryValues ReadAreaSummaryTotals(
        SqlConnection conn, SqlTransaction tx, long summaryId)
    {
        var children = new List<AreaCollapsePlan.SummaryComponent>();
        using var cmd = new SqlCommand(
            "SELECT name,unit,qty,price,purchase_price,area_manual " +
            "FROM dbo.positions WITH (UPDLOCK,HOLDLOCK) WHERE parent_id=@summary " +
            "ORDER BY [order],id", conn, tx);
        cmd.Parameters.Add("@summary", SqlDbType.BigInt).Value = summaryId;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string Str(int i) => reader.IsDBNull(i) ? "" : reader.GetString(i);
            decimal Num(int i) => reader.IsDBNull(i) ? 0m :
                Convert.ToDecimal(reader.GetValue(i), CultureInfo.InvariantCulture);
            children.Add(new AreaCollapsePlan.SummaryComponent(
                Str(0), Str(1), Num(2), Num(3),
                reader.IsDBNull(4) ? null : Num(4),
                reader.IsDBNull(5) ? null :
                    Convert.ToDouble(reader.GetValue(5), CultureInfo.InvariantCulture)));
        }
        return AreaCollapsePlan.SumSourceRows(children);
    }

    private static bool AreaReferenced(SqlConnection conn, SqlTransaction tx, long id)
    {
        using var cmd = new SqlCommand(
            @"SELECT CASE WHEN
                EXISTS (SELECT 1 FROM dbo.act_lines WHERE position_id=@id) OR
                EXISTS (SELECT 1 FROM dbo.shipment_lines WHERE position_id=@id) OR
                EXISTS (SELECT 1 FROM dbo.movements WHERE position_id=@id) OR
                EXISTS (SELECT 1 FROM dbo.procurement WHERE position_id=@id)
                THEN 1 ELSE 0 END", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        return SqlFlag.Require(cmd.ExecuteScalar());
    }

    internal static void AreaLog(SqlConnection conn, SqlTransaction tx, long contractId,
        long objectId, string details)
    {
        using var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@time,@user,N'contract',@id,N'update',@details,@contract,@object)", conn, tx);
        log.Parameters.Add("@time", SqlDbType.DateTime2).Value = DateTime.Now;
        log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        log.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        log.ExecuteNonQuery();
    }
}
