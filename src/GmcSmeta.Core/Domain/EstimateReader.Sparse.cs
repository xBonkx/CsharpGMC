using System.Data.Common;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Domain;

public static partial class EstimateReader
{
    // PERF-014: точечное авторитетное перечитывание после одиночных правок.
    // Whitelist только для ячеек SaveCell: позиционный уровень, без изменения
    // структуры (system_id/parent_id/order/num/out_of_kp не перезаписываются).
    // Остальные поля и любые структурные операции — полный reload.
    public static bool IsSparseReadbackSafe(string field) =>
        field is "qty" or "price" or "purchase_price" or "work_price"
            or "name" or "unit" or "note";

    // Те же колонки, что в полном BatchSql: свежая строка сравнима с полной
    // загрузкой по всем полям, включая formulas/area_manual/basis/extra_json.
    private const string SparsePositionsSql =
        "SELECT p.id, p.system_id, p.parent_id, p.num, p.name, p.unit, p.qty, p.price, " +
        "p.purchase_price, p.out_of_kp, p.note, p.\"order\", p.work_price, " +
        "p.area_manual, p.basis, p.extra_json, p.formulas, p.cost_color " +
        "FROM positions p JOIN systems sy ON sy.id = p.system_id " +
        "WHERE sy.contract_id = @id AND p.id IN ({0}) ORDER BY p.\"order\", p.id";

    private const int SparseChunkSize = 100;

    /// <summary>
    /// Офлайн-вариант для тестов и фиксаций: свежие строки изменённых позиций
    /// плюс авторитетные итоги документа. null — обязательный полный reload.
    /// </summary>
    public static EstimateDocument? ReadSparse(DbConnection conn, int contractId,
        EstimateDocument current, IReadOnlyCollection<long> positionIds, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var ids = NormalizeSparseIds(contractId, current, positionIds);
        if (ids is null) return null;
        var fresh = new Dictionary<int, PositionRow>(ids.Count);
        foreach (var chunk in ids.Chunk(SparseChunkSize))
        {
            using var cmd = CreateSparseCommand(conn, contractId, chunk);
            using var r = cmd.ExecuteReader();
            while (r.Read()) fresh[SqlInteger.ReadInt32(r, 0)] = ReadPositionCurrent(r);
        }
        var totals = Totals.ReadOne(conn, contractId);
        if (totals is null) return null;
        return TryBuildSparse(current, fresh, totals, TagRules.Load(conn), ids.Count, token);
    }

    /// <summary>
    /// SQL Server: свежие строки изменённых позиций ограниченными
    /// запросами плюс авторитетные итоги через ReadOneWithRules. null — полный
    /// reload (структура сдвинулась, позиция исчезла или итоги недоступны).
    /// </summary>
    public static async Task<EstimateDocument?> ReadSparseSqlAsync(SqlConnection conn, int contractId,
        EstimateDocument current, IReadOnlyCollection<long> positionIds, CancellationToken token = default,
        SqlTransaction? schema32Snapshot = null)
    {
        token.ThrowIfCancellationRequested();
        var ids = NormalizeSparseIds(contractId, current, positionIds);
        if (ids is null) return null;
        var fresh = new Dictionary<int, PositionRow>(ids.Count);
        // Same bounded SQL batch size as the stage/financial row readers.
        // 2,500 changed rows require five round trips, not twenty-five.
        foreach (var chunk in ids.Chunk(500))
        {
            using var cmd = CreateSparseCommand(conn, contractId, chunk);
            cmd.Transaction = schema32Snapshot;
            using var r = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
            while (await r.ReadAsync(token).ConfigureAwait(false))
                fresh[SqlInteger.ReadInt32(r, 0)] = ReadPositionCurrent(r);
        }
        return WithSparseSqlTotals(conn,contractId,token,schema32Snapshot,
            (totals,rules) => TryBuildSparse(current,fresh,totals,rules,ids.Count,token));
    }

    private static EstimateDocument? WithSparseSqlTotals(SqlConnection conn, int contractId, CancellationToken token,
        SqlTransaction? snapshot, Func<ContractTotals,TagRules,EstimateDocument?> apply)
    {
        var (totals,rules) = Totals.ReadOneWithRules(conn,contractId,token,snapshot,rehearsalSchema:snapshot is null ? null : 32);
        return totals is null ? null : apply(totals,rules);
    }

    // Display data only. The command keeps its original mask and native readback;
    // neither this row nor its extra columns can grant another writable field.
    internal sealed class LiteralDisplayRow
    {
        // SqlPlainPositionRead.LiteralDisplayExtra; name/unit, prices, note and formula map
        // are the same columns that carried the native write witness, not a second SELECT.
        private static readonly PositionColumns Columns = new(19,1,20,21,3,4,12,13,11,22,6,23,14,24,25,26,15,27);
        private readonly PositionRow row;
        private readonly long contract;
        private readonly SqlTransaction? capture;
        internal LiteralDisplayRow(DbDataReader r, long contractId, long position, SqlTransaction? snapshot = null)
        {
            contract = contractId; capture = snapshot;
            if (r.FieldCount != 28 || SqlInteger.ReadInt64(r,19) != position || !r.IsDBNull(20) ||
                (SqlPositionFeedFields)r.GetInt32(16) is not (SqlPositionFeedFields.SalePrice or SqlPositionFeedFields.Quantity))
                throw new InvalidDataException("Unexpected literal estimate row or owner.");
            row = ReadPositionCurrent(r,Columns,-1);
        }

        private bool Matches(EstimateDocument current,IReadOnlyCollection<long> ids) =>
            current.ContractId == contract && ids.Count == 1 && ids.Contains(row.Id);

        internal EstimateDocument? Complete(SqlConnection conn,SqlTransaction tx,EstimateDocument current,
            IReadOnlyCollection<long> ids,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            return ReferenceEquals(tx,capture) && Matches(current,ids) ? WithSparseSqlTotals(conn,current.ContractId,token,tx,
                (totals,rules) => WithTotals(current,ids,totals,rules,token)) : null;
        }

        internal EstimateDocument? WithTotals(EstimateDocument current,IReadOnlyCollection<long> ids, ContractTotals totals,
            TagRules rules,CancellationToken token = default) =>
            Matches(current,ids) ? TryBuildSparse(current,new() { [row.Id] = row },totals,rules,1,token) : null;
    }

    private static List<long>? NormalizeSparseIds(int contractId,
        EstimateDocument current, IReadOnlyCollection<long> positionIds)
    {
        if (current.ContractId != contractId || positionIds.Count == 0) return null;
        var ids = positionIds.Distinct().OrderBy(id => id).ToList();
        if (ids.Any(id => id is < 1 or > int.MaxValue)) return null;
        return ids;
    }

    private static DbCommand CreateSparseCommand(DbConnection conn, int contractId, long[] chunk)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = string.Format(SparsePositionsSql,
            string.Join(",", chunk.Select((_, i) => "@p" + i)));
        var contract = cmd.CreateParameter();
        contract.ParameterName = "@id";
        contract.Value = contractId;
        cmd.Parameters.Add(contract);
        for (var i = 0; i < chunk.Length; i++)
        {
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = "@p" + i;
            parameter.Value = chunk[i];
            cmd.Parameters.Add(parameter);
        }
        return cmd;
    }

    /// <summary>
    /// Свежие строки подставляются вместо локальных при полном совпадении
    /// структуры; нумерация, разделение и SortKey сохраняются. Итоги — только
    /// авторитетные (SQL), статистика и суммы разделов пересчитываются по тем
    /// же правилам, что в BuildDocument. Результат обязан совпадать с полным
    /// reload той же ревизии (тесты EstimateSparseReadbackTests).
    /// </summary>
    private static EstimateDocument? TryBuildSparse(EstimateDocument current,
        Dictionary<int, PositionRow> fresh, ContractTotals totals, TagRules rules,
        int expectedCount, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (fresh.Count != expectedCount) return null;
        var roundRows = rules.Has(current.Form, "round_rows");
        var rows = new List<EstimateRow>(current.Rows.Count);
        var replaced = 0;
        foreach (var row in current.Rows)
        {
            if (row.Kind == RowKind.Position && fresh.TryGetValue(row.Id, out var p))
            {
                // Сдвиг структуры не подставляется точечно — только полный reload.
                if (p.SystemId != row.SystemId || p.ParentId != row.ParentPositionId) return null;
                rows.Add(MakeRow(p, row.Level, roundRows, row.SortKey, row.Num));
                replaced++;
            }
            else rows.Add(row);
        }
        if (replaced != fresh.Count) return null;

        // Суммы разделов: только верхние позиции без «вне КП», как в BuildDocument.
        var sumBySystem = new Dictionary<int, decimal>();
        var inOrder = new List<EstimateRow>(current.PositionsInOrder.Count);
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Kind != RowKind.Position) continue;
            inOrder.Add(row);
            if (row.ParentPositionId is null && !row.OutOfKp)
            {
                var amount = row.Qty * row.Price;
                sumBySystem[row.SystemId] = sumBySystem.GetValueOrDefault(row.SystemId) +
                    (roundRows ? Money.Round2(amount) : amount);
            }
        }
        // GroupMaterial: сумма раздела плюс суммы его прямых подсистем.
        var childSums = new Dictionary<int, decimal>();
        foreach (var row in rows)
            if (row.Kind == RowKind.System && row.ParentSystemId is int parentId)
                childSums[parentId] = childSums.GetValueOrDefault(parentId) +
                    sumBySystem.GetValueOrDefault(row.SystemId);
        for (var i = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            if (row.Kind != RowKind.System) continue;
            var amount = sumBySystem.GetValueOrDefault(row.SystemId) +
                childSums.GetValueOrDefault(row.SystemId);
            if (row.Amount != amount)
                rows[i] = row with { Amount = amount };
        }

        var statistics = new EstimateStatistics(totals.Materials, totals.Smr, 0m);

        token.ThrowIfCancellationRequested();

        return current with { Rows = rows, PositionsInOrder = inOrder, Totals = totals, Statistics = statistics, RoundRows = roundRows };
    }
}
