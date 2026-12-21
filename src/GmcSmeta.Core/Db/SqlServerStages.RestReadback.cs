using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerStages
{
    // One predicate for the legacy-compatible field update and its scoped
    // native-rate forecast. A NULL comparison which does not select an UPDATE
    // must not be interpreted as permission to normalize the old SQL value.
    private const string RestFieldsDifferSql = """
        (dst.name<>src.name OR dst.unit<>src.unit OR dst.price<>src.price
            OR ISNULL(dst.purchase_price,0)<>ISNULL(src.purchase_price,0) OR dst.note<>src.note
            OR ISNULL(dst.work_price,0)<>ISNULL(src.work_price,0)
            OR ISNULL(dst.area_manual,0)<>ISNULL(src.area_manual,0) OR dst.num<>src.num)
        """;
    // Existing rows keep their own order; only a newly copied row inherits it from the source.
    // Capture the retained source/derived component graph in the same provider
    // batch as the original root read, before any remainder DML can change it.
    private static Dictionary<long, StageExistingRowReader.Row> ReadRestRootsAndComponents(
        SqlConnection conn, SqlTransaction tx, long fullId, long restId,
        IReadOnlyList<StageTableRow> rows, out RestComponentRefreshPlan plan)
    {
        using var cmd = new SqlCommand(StageExistingRowReader.ReadStageSql + ";" + $$"""
            WITH rest_roots AS (
                SELECT p.id,p.stage_src FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@stage AND p.stage_src IS NOT NULL AND p.parent_id IS NULL AND p.out_of_kp=0)
            SELECT src.parent_id,src.id,src.qty,src.formulas,d.id,d.formulas,
                CASE WHEN childSys.contract_id=@full AND
                    NOT EXISTS(SELECT 1 FROM dbo.positions nested WHERE nested.parent_id=src.id)
                    THEN 1 ELSE 0 END,
                CASE WHEN d.id IS NULL THEN src.price ELSE d.price END,
                CASE WHEN d.id IS NULL THEN src.purchase_price ELSE d.purchase_price END,
                CASE WHEN d.id IS NULL THEN src.work_price ELSE d.work_price END,
                CASE WHEN d.id IS NULL THEN src.work_sell ELSE d.work_sell END,
                CASE WHEN d.id IS NULL THEN src.work_cost ELSE d.work_cost END,
                CASE WHEN d.id IS NULL THEN src.[order] ELSE d.[order] END,
                CASE WHEN d.id IS NULL THEN src.area_manual ELSE d.area_manual END
            FROM dbo.positions src
            JOIN dbo.positions root ON root.id=src.parent_id
            JOIN dbo.systems rootSys ON rootSys.id=root.system_id
            LEFT JOIN dbo.systems childSys ON childSys.id=src.system_id
            LEFT JOIN rest_roots r ON r.stage_src=root.id
            LEFT JOIN dbo.positions d ON d.parent_id=r.id AND d.stage_src=src.id
            WHERE rootSys.contract_id=@full AND root.parent_id IS NULL AND root.out_of_kp=0 AND src.out_of_kp=0;
            SELECT src.id,dst.id,
                CASE WHEN dst.id IS NULL THEN src.formulas ELSE dst.formulas END,
                CASE WHEN copy.copy_rates=1 THEN src.price ELSE dst.price END,
                CASE WHEN copy.copy_rates=1 THEN src.purchase_price ELSE dst.purchase_price END,
                CASE WHEN copy.copy_rates=1 THEN src.work_price ELSE dst.work_price END,
                CASE WHEN dst.id IS NULL THEN src.work_sell ELSE dst.work_sell END,
                CASE WHEN dst.id IS NULL THEN src.work_cost ELSE dst.work_cost END,
                CASE WHEN copy.copy_rates=1 THEN src.area_manual ELSE dst.area_manual END,
                CASE WHEN dst.id IS NULL THEN src.[order] ELSE dst.[order] END
            FROM dbo.positions src JOIN dbo.systems sy ON sy.id=src.system_id
            LEFT JOIN (
                SELECT p.id,p.stage_src,p.formulas,p.work_sell,p.work_cost,p.name,p.unit,p.price,
                    p.purchase_price,p.note,p.work_price,p.area_manual,p.num,p.[order]
                FROM dbo.positions p JOIN dbo.systems rs ON rs.id=p.system_id
                WHERE rs.contract_id=@stage AND p.stage_src IS NOT NULL AND p.parent_id IS NULL AND p.out_of_kp=0
            ) dst ON dst.stage_src=src.id
            CROSS APPLY (SELECT CASE WHEN dst.id IS NULL OR {{RestFieldsDifferSql}}
                THEN 1 ELSE 0 END AS copy_rates) copy
            WHERE sy.contract_id=@full AND src.parent_id IS NULL AND src.out_of_kp=0;
            """, conn, tx);
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = restId;
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        using var reader = cmd.ExecuteReader();
        var roots = StageExistingRowReader.ReadStageRows(reader);
        var retained = rows.Select(row => (row.SrcId, Wanted: StageAllocationCommandPolicy.ComputedRest(row.Rest)))
            .Where(row => row.Wanted > (roots.ContainsKey(row.SrcId) ? (decimal)Eps : 0m))
            .ToDictionary(row => row.SrcId, row => row.Wanted);
        if (!reader.NextResult())
            throw new InvalidDataException("Нет исходных комплектующих остатка.");
        var components = new Dictionary<long, RestComponentRefresh>();
        while (reader.Read())
        {
            var root = SqlInteger.ReadInt64(reader, 0);
            if (!retained.ContainsKey(root)) continue;
            var source = SqlInteger.ReadInt64(reader, 1);
            long? destination = reader.IsDBNull(4) ? null : SqlInteger.ReadInt64(reader, 4);
            var formulaColumn = destination is null ? 3 : 5;
            if (reader.GetInt32(6) != 1 || !components.TryAdd(source,
                new(root, reader.IsDBNull(2) ? null : reader.GetDouble(2), destination,
                    reader.IsDBNull(formulaColumn) ? null : reader.GetString(formulaColumn),
                    ReadRestComponentRates(reader, 7), reader.GetInt32(12),
                    reader.IsDBNull(13) ? null : reader.GetDouble(13))))
                throw new SqlWriteDependencyException("Неоднозначный исходный состав комплектующих остатка.");
        }
        // A root without components still has its own non-quantity formula
        // and exact work rates/area. The copy predicate may intentionally
        // retain NULL vs zero. Capture before the first root DML,
        // once per root, not once per component in a fan-out join.
        if (!reader.NextResult())
            throw new InvalidDataException("Нет исходных финансовых полей корней остатка.");
        var rootInputs = new Dictionary<long, RestRootOriginal>(retained.Count);
        while (reader.Read())
        {
            var source = SqlInteger.ReadInt64(reader, 0);
            if (!retained.TryGetValue(source, out var wanted)) continue;
            roots.TryGetValue(source, out var existing);
            long? destination = reader.IsDBNull(1) ? null : SqlInteger.ReadInt64(reader, 1);
            if (destination != existing?.Id)
                throw new SqlWriteDependencyException("Изменился исходный ID корня остатка.");
            var formula = reader.IsDBNull(2) ? null : reader.GetString(2);
            var original = new RestRootOriginal(formula, ReadRestComponentRates(reader, 3),
                reader.IsDBNull(8) ? null : reader.GetDouble(8), reader.GetInt32(9));
            if (existing is null || !MatchesNativeStageChildQuantity(existing.NativeQuantity, (double)wanted))
                original = original.WithQuantityWrite();
            if (!rootInputs.TryAdd(source, original))
                throw new SqlWriteDependencyException("Неоднозначный исходный корень остатка.");
        }
        if (reader.NextResult() || rootInputs.Count != retained.Count)
            throw new InvalidDataException("Не подтверждён исходный состав корней остатка.");
        plan = new RestComponentRefreshPlan(components, rootInputs);
        return roots;
    }

    private sealed class RestComponentRefreshPlan(Dictionary<long, RestComponentRefresh> items,
        Dictionary<long, RestRootOriginal> rootInputs)
    {
        internal bool MatchesRoot(long source, RestRootOriginal observed) =>
            rootInputs.TryGetValue(source, out var expected) && expected.MatchesNative(observed);
        private readonly ILookup<long, long> sources = items.ToLookup(p => p.Value.RootSource, p => p.Key);
        internal int Count => items.Count;
        internal void Prepare(long root)
        {
            foreach (var source in sources[root])
            {
                var component = items[source];
                items[source] = component with { Formula = StageQtyFormulas(component.Formula, null) };
            }
        }
        internal void RecordCreated(long source, long destination)
        {
            if (!items.TryGetValue(source, out var component) || component.DestinationId is not null || destination <= 0)
                throw new InvalidDataException("Неверный ID созданного комплектующего остатка.");
            items[source] = component with { DestinationId = destination };
        }
        internal bool Matches(long source, long root, double? qty, long? destination,
            string? formula, string? sourceFormula, RestComponentRates rates, bool confirm, int? order, double? areaManual) =>
            items.TryGetValue(source, out var expected) && expected.Rates.MatchesNative(rates) &&
            expected.MatchesOrder(destination, order) && expected.MatchesArea(areaManual) &&
            (confirm ? expected.Matches(root, qty, destination, formula) :
                expected.MatchesBeforeRepair(root, qty, destination, formula, sourceFormula));
    }

    // A rest root can keep the same quantity while its source components
    // change. Inspect the complete derived component graph in one read,
    // repairing only the affected roots with the existing scaling helper.
    // Unknown links and user-owned auxiliary data must never be discarded.
    private static int RepairAndConfirmRestRefresh(SqlConnection conn, SqlTransaction tx,
        long fullId, long restId, IReadOnlyList<StageTableRow> rows,
        IReadOnlyDictionary<long, StageExistingRowReader.Row> actual, Func<bool>? afterRestMoney,
        RestComponentRefreshPlan componentPlan, List<StageMoneyRefresh>? deferredMoney)
    {
        var sourceRows = rows.Where(r => actual.ContainsKey(r.SrcId)).ToDictionary(r => r.SrcId);
        var roots = new Dictionary<long, RestMoneyInputs>();
        var repairs = Scan(confirm: false);
        foreach (var (source, system) in repairs)
        {
            var root = actual[source];
            RequireNoAllocationCascade(conn, tx, root.Id);
            if (HasReference(conn, tx, "SELECT TOP(1) id FROM dbo.act_lines WHERE position_id IN " + StageRowPositionSet, root.Id))
                throw new SqlWriteDependencyException("Комплектующие остатка связаны с КС-2.");
            var row = sourceRows[source];
            componentPlan.Prepare(source);
            SyncStageChildren(conn, tx, restId, source, root.Id, system, row.Qty,
                StageAllocationCommandPolicy.ComputedRest(row.Rest), commitmentChecked: true, exactNativeQuantity: true,
                onCreated: componentPlan.RecordCreated);
        }
        // Keep the original write order: component repair, rest money,
        // then (for lifecycle only) parent money. Prove the rest graph
        // after any of these writes and their trigger side effects.
        var moneyPlans = deferredMoney ?? new List<StageMoneyRefresh>();
        var wroteMoney = RefreshMoney(conn, tx, fullId, restId, verify: true, deferred: moneyPlans);
        var wroteParentMoney = afterRestMoney?.Invoke() == true;
        if (repairs.Count != 0 || wroteMoney || wroteParentMoney)
            Scan(confirm: true);
        if (deferredMoney is null)
            VerifyRefreshedStageMoney(conn, tx, fullId, moneyPlans);
        return repairs.Count;

        Dictionary<long, long> Scan(bool confirm)
        {
            using var cmd = new SqlCommand("""
                SELECT p.stage_src,p.id,p.system_id,s.id,s.qty,d.id,d.qty,d.formulas,
                    CASE WHEN ss.contract_id=@full AND
                        NOT EXISTS(SELECT 1 FROM dbo.positions nested WHERE nested.parent_id=s.id)
                        THEN 1 ELSE 0 END,p.qty,p.price,p.work_price,p.formulas,s.formulas,
                    CASE WHEN d.id IS NULL THEN s.price ELSE d.price END,
                    CASE WHEN d.id IS NULL THEN s.purchase_price ELSE d.purchase_price END,
                    CASE WHEN d.id IS NULL THEN s.work_price ELSE d.work_price END,
                    CASE WHEN d.id IS NULL THEN s.work_sell ELSE d.work_sell END,
                    CASE WHEN d.id IS NULL THEN s.work_cost ELSE d.work_cost END,p.purchase_price,p.work_sell,p.work_cost,p.area_manual,
                    p.[order],d.[order],CASE WHEN d.id IS NULL THEN s.area_manual ELSE d.area_manual END
                FROM dbo.positions p JOIN dbo.systems ps ON ps.id=p.system_id
                LEFT JOIN dbo.positions s ON s.parent_id=p.stage_src AND s.out_of_kp=0
                LEFT JOIN dbo.systems ss ON ss.id=s.system_id
                LEFT JOIN dbo.positions d ON d.parent_id=p.id AND d.stage_src=s.id
                WHERE ps.contract_id=@rest AND p.parent_id IS NULL AND p.stage_src IS NOT NULL AND p.out_of_kp=0;
                SELECT TOP(1) p.id FROM dbo.positions p JOIN dbo.systems ps ON ps.id=p.system_id
                LEFT JOIN dbo.positions src ON src.id=p.stage_src
                LEFT JOIN dbo.systems srcsys ON srcsys.id=src.system_id
                WHERE ps.contract_id=@rest AND p.parent_id IS NULL AND p.stage_src IS NOT NULL
                  AND p.out_of_kp=0 AND (srcsys.id IS NULL OR srcsys.contract_id<>@full
                    OR src.parent_id IS NOT NULL OR src.out_of_kp<>0
                    OR ps.stage_sys_src IS NULL OR ps.stage_sys_src<>src.system_id
                    OR p.name<>src.name OR p.unit<>src.unit OR ISNULL(p.price,0)<>ISNULL(src.price,0)
                    OR ISNULL(p.purchase_price,0)<>ISNULL(src.purchase_price,0)
                    OR p.note<>src.note OR ISNULL(p.work_price,0)<>ISNULL(src.work_price,0)
                    OR ISNULL(p.area_manual,0)<>ISNULL(src.area_manual,0) OR p.num<>src.num)
                UNION ALL
                SELECT TOP(1) d.id FROM dbo.positions d
                JOIN dbo.positions p ON p.id=d.parent_id JOIN dbo.systems ps ON ps.id=p.system_id
                LEFT JOIN dbo.positions s ON s.id=d.stage_src
                WHERE ps.contract_id=@rest AND p.parent_id IS NULL AND p.stage_src IS NOT NULL AND p.out_of_kp=0
                  AND (d.system_id<>p.system_id OR d.out_of_kp<>0 OR s.id IS NULL
                    OR s.parent_id IS NULL OR s.parent_id<>p.stage_src OR s.out_of_kp<>0
                    OR EXISTS(SELECT 1 FROM dbo.positions nested WHERE nested.parent_id=d.id));
                """, conn, tx);
            cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            cmd.Parameters.Add("@rest", SqlDbType.BigInt).Value = restId;
            using var reader = cmd.ExecuteReader();
            var needsRepair = new Dictionary<long, long>();
            var seenChildren = new HashSet<long>();
            var seenRoots = new HashSet<long>();
            var rootsUnchanged = true;
            while (reader.Read())
            {
                var source = SqlInteger.ReadInt64(reader, 0);
                if (!sourceRows.TryGetValue(source, out var row) ||
                    actual[source].Id != SqlInteger.ReadInt64(reader, 1) || reader.IsDBNull(9))
                    throw new SqlWriteDependencyException("Неоднозначная исходная позиция остатка.");
                if (seenRoots.Add(source))
                {
                    // Initial scan follows the intended root placement and
                    // quantity writes. Later repair/money writes own neither
                    // root system assignment nor its non-quantity formulas.
                    var inputs = new RestMoneyInputs(SqlInteger.ReadInt64(reader, 2), reader.GetDouble(9),
                        reader.IsDBNull(10) ? null : reader.GetDouble(10),
                        reader.IsDBNull(11) ? null : reader.GetDouble(11),
                        reader.IsDBNull(12) ? null : reader.GetString(12),
                        reader.IsDBNull(19) ? null : reader.GetDouble(19));
                    if (!componentPlan.MatchesRoot(source, new RestRootOriginal(inputs.Formula,
                        new RestComponentRates(inputs.Price, inputs.PurchasePrice, inputs.WorkPrice,
                            reader.IsDBNull(20) ? null : reader.GetDouble(20),
                            reader.IsDBNull(21) ? null : reader.GetDouble(21)),
                        reader.IsDBNull(22) ? null : reader.GetDouble(22), reader.GetInt32(23))))
                        throw new InvalidDataException("Изменились исходные формулы или расценки корня остатка.");
                    if (!MatchesNativeStageChildQuantity(inputs.Quantity,
                        (double)StageAllocationCommandPolicy.ComputedRest(row.Rest)) ||
                        !RestComponentFormulaIsDerived(inputs.Formula))
                        throw new InvalidDataException("Не подтверждены точное количество или формулы остатка.");
                    if (confirm)
                        rootsUnchanged &= roots.TryGetValue(source, out var original) && inputs.MatchesNative(original);
                    else roots.Add(source, inputs);
                }
                if (reader.IsDBNull(3)) continue; // roots with no components still carry money
                var childSource = SqlInteger.ReadInt64(reader, 3);
                if (!seenChildren.Add(childSource) || reader.GetInt32(8) != 1)
                    throw new SqlWriteDependencyException("Неоднозначный состав комплектующих остатка.");
                double? sourceQuantity = reader.IsDBNull(4) ? null : reader.GetDouble(4);
                var want = StageAllocationCommandPolicy.ScaleChild(sourceQuantity ?? 0d,
                    row.Qty, StageAllocationCommandPolicy.ComputedRest(row.Rest));
                long? destinationId = reader.IsDBNull(5) ? null : SqlInteger.ReadInt64(reader, 5);
                var formula = reader.IsDBNull(7) ? null : reader.GetString(7);
                var sourceFormula = reader.IsDBNull(13) ? null : reader.GetString(13);
                if (!componentPlan.Matches(childSource, source, sourceQuantity, destinationId, formula, sourceFormula,
                    ReadRestComponentRates(reader, 14), confirm, reader.IsDBNull(24) ? null : reader.GetInt32(24),
                    reader.IsDBNull(25) ? null : reader.GetDouble(25)))
                    throw new InvalidDataException("Изменились состав, формула, расценки или площадь комплектующего остатка.");
                // Same native FLOAT as both component DML paths; a decimal
                // round-trip would hide drift below the displayed precision.
                if (reader.IsDBNull(5) || reader.IsDBNull(6) ||
                    !MatchesNativeStageChildQuantity(reader.GetDouble(6), want) ||
                    !RestComponentFormulaIsDerived(reader.IsDBNull(7) ? null : reader.GetString(7)))
                    needsRepair[source] = SqlInteger.ReadInt64(reader, 2);
            }
            if (!reader.NextResult() || reader.Read() || reader.NextResult())
                throw new SqlWriteDependencyException("Неверная связь или расценка позиции/комплектующего остатка.");
            if (confirm)
                RequireFinalRestVerification(needsRepair.Count, rootsUnchanged && seenRoots.Count == actual.Count &&
                    seenChildren.Count == componentPlan.Count);
            else if (seenRoots.Count != actual.Count || seenChildren.Count != componentPlan.Count)
                throw new InvalidDataException("Не подтверждён состав остатка.");
            return needsRepair;
        }
    }

    // Retained components keep their own rates; only a newly copied row
    // inherits the native source rates. Do not normalize SQL NULL to zero.
    private static RestComponentRates ReadRestComponentRates(SqlDataReader reader, int ordinal)
    {
        double? Native(int col) => reader.IsDBNull(col) ? null : reader.GetDouble(col);
        return new(Native(ordinal), Native(ordinal + 1), Native(ordinal + 2),
            Native(ordinal + 3), Native(ordinal + 4));
    }

    internal readonly record struct RestComponentRates(double? Price, double? PurchasePrice, double? WorkPrice,
        double? WorkSell = null, double? WorkCost = null)
    {
        internal bool MatchesNative(RestComponentRates other) =>
            SameNullableRestInput(Price, other.Price) && SameNullableRestInput(PurchasePrice, other.PurchasePrice) &&
            SameNullableRestInput(WorkPrice, other.WorkPrice) && SameNullableRestInput(WorkSell, other.WorkSell) &&
            SameNullableRestInput(WorkCost, other.WorkCost);
    }

    internal readonly record struct RestRootOriginal(string? Formula, RestComponentRates Rates, double? AreaManual, int Order)
    {
        internal RestRootOriginal WithQuantityWrite() => this with { Formula = StageQtyFormulas(Formula, null) };
        internal bool MatchesNative(RestRootOriginal other) =>
            string.Equals(Formula, other.Formula, StringComparison.Ordinal) && Rates.MatchesNative(other.Rates) &&
            SameNullableRestInput(AreaManual, other.AreaManual) && Order == other.Order;
    }

    internal readonly record struct RestComponentRefresh(long RootSource, double? SourceQuantity,
        long? DestinationId, string? Formula, RestComponentRates Rates, int Order, double? AreaManual)
    {
        internal bool MatchesArea(double? observed) => SameNullableRestInput(observed, AreaManual);
        internal bool MatchesOrder(long? destination, int? order) => destination is null ? order is null : order == Order;

        internal bool Matches(long rootSource, double? sourceQuantity, long? destinationId, string? formula) =>
            RootSource == rootSource && DestinationId is not null && DestinationId == destinationId &&
            (SourceQuantity is double value ? MatchesNativeStageChildQuantity(sourceQuantity, value) : sourceQuantity is null) &&
            string.Equals(Formula, formula, StringComparison.Ordinal);

        internal bool MatchesBeforeRepair(long rootSource, double? sourceQuantity, long? destinationId,
            string? formula, string? sourceFormula) =>
            RootSource == rootSource && DestinationId == destinationId &&
            (SourceQuantity is double value ? MatchesNativeStageChildQuantity(sourceQuantity, value) : sourceQuantity is null) &&
            string.Equals(Formula, destinationId is null ? sourceFormula : formula, StringComparison.Ordinal);
    }

    internal readonly record struct RestMoneyInputs(long SystemId, double Quantity, double? Price,
        double? WorkPrice, string? Formula, double? PurchasePrice)
    {
        internal bool MatchesNative(RestMoneyInputs other) =>
            SystemId == other.SystemId && MatchesNativeStageChildQuantity(Quantity, other.Quantity) &&
            SameNullableRestInput(Price, other.Price) && SameNullableRestInput(WorkPrice, other.WorkPrice) &&
            SameNullableRestInput(PurchasePrice, other.PurchasePrice) &&
            string.Equals(Formula, other.Formula, StringComparison.Ordinal);

    }

    private static bool SameNullableRestInput(double? left, double? right) =>
        right is double value ? MatchesNativeStageChildQuantity(left, value) : left is null;

    internal static void RequireFinalRestVerification(int repairs, bool rootsUnchanged)
    {
        if (repairs != 0 || !rootsUnchanged)
            throw new InvalidDataException("Итоговый состав и количества остатка не подтверждены после пересчёта сумм.");
    }

    // Blank legacy payload has no formula; malformed JSON must not look like
    // a valid derived value. Retain all other properties untouched here.
    internal static bool RestComponentFormulaIsDerived(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return true;
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(raw);
            return json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                !json.RootElement.TryGetProperty("qty", out _);
        }
        catch (System.Text.Json.JsonException error)
        {
            throw new InvalidDataException("Неверные формулы комплектующего остатка.", error);
        }
    }
}
