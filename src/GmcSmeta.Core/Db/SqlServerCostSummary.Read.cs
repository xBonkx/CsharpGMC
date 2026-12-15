using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerCostSummary
{
    // One network command, five ordered result sets. Keep the SELECT
    // projections and row order identical to the separate reads.
    private const string SummarySystemsSql =
        "SELECT id,name,parent_id FROM dbo.systems WHERE contract_id=@id ORDER BY [order],id";

    private const string SummaryPositionColumns =
        "SELECT p.id, p.system_id, p.name, p.unit, p.qty, p.price, p.purchase_price, " +
        "p.work_cost, p.work_sell, p.out_of_kp, p.parent_id, " +
        "pr.cost_price, sup.name, " +
        "c.smr_mode, p.cost_color, p.cost_note";
    private const string SummaryPositionFromSql =
        " FROM dbo.positions p " +
        "JOIN dbo.systems sy ON sy.id=p.system_id " +
        "JOIN dbo.contracts c ON c.id=sy.contract_id " +
        "LEFT JOIN dbo.procurement pr ON pr.position_id=p.id " +
        "LEFT JOIN dbo.suppliers sup ON sup.id=pr.supplier_id " +
        "WHERE sy.contract_id=@id AND p.parent_id IS NULL " +
        "AND ISNULL(p.out_of_kp,0)=0";
    private const string SummaryPositionsSelectSql = SummaryPositionColumns + SummaryPositionFromSql;
    private const string FinancialPositionsSelectSql = SummaryPositionColumns + ", pr.id" + SummaryPositionFromSql;
    private const string SummaryPositionsOrderSql = " ORDER BY sy.[order], sy.id, p.[order], p.id";
    private const string SummaryPositionsSql = SummaryPositionsSelectSql + SummaryPositionsOrderSql;

    private const string SummaryComponentsSelectSql =
        "SELECT p.parent_id, p.system_id, p.qty, p.price, p.purchase_price, p.out_of_kp, pr.cost_price " +
        "FROM dbo.positions p " +
        "JOIN dbo.systems sy ON sy.id=p.system_id " +
        "JOIN dbo.contracts c ON c.id=sy.contract_id " +
        "LEFT JOIN dbo.procurement pr ON pr.position_id=p.id " +
        "WHERE sy.contract_id=@id " +
        "AND (p.parent_id IS NOT NULL OR ISNULL(p.out_of_kp,0)=1)";
    private const string SummaryComponentsOrderSql = " ORDER BY p.[order], p.id";
    private const string SummaryComponentsSql = SummaryComponentsSelectSql + SummaryComponentsOrderSql;

    private const string SummaryExpensesSql =
        "SELECT ISNULL(SUM(amount),0) FROM dbo.smr_costs WHERE contract_id=@id";

    private const string SummaryTransportSql =
        "SELECT transport_amount, transport_cost, pnr_cost, pnr_amount, consumables_cost, other_cost, reserve_cost FROM dbo.contracts WHERE id=@id";

    private const string CostSummaryReadBatchSql =
        SummarySystemsSql + ";" + SummaryPositionsSql + ";" +
        SummaryComponentsSql + ";" + SummaryExpensesSql + ";" + SummaryTransportSql + ";";

    private const string FinancialSummaryReadBatchSql =
        SummarySystemsSql + ";" + FinancialPositionsSelectSql + SummaryPositionsOrderSql + ";" +
        SummaryComponentsSql + ";" + SummaryExpensesSql + ";" + SummaryTransportSql + ";";

    private static CostSummaryRow MapSummaryPosition(SqlDataReader r)
    {
        string Text(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
        decimal? Dec(int i) => r.IsDBNull(i)
            ? null : Money.FromDouble(Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture));
        var name = Text(2);
        var plan = Dec(6);
        var fact = Dec(11);
        var rawWorkCost = r.IsDBNull(7) ? null : r.GetValue(7);
        // Keep both the displayed Money value and the writer's native conversion
        // from one read of the same column.
        var workCost = rawWorkCost is null ? null : (decimal?)Money.FromDouble(Convert.ToDouble(rawWorkCost, CultureInfo.InvariantCulture));
        var markupCost = rawWorkCost is null ? null : (decimal?)Convert.ToDecimal(rawWorkCost, CultureInfo.InvariantCulture);
        return new CostSummaryRow(
            Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
            Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture),
            name, Text(3),
            r.IsDBNull(4) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(4), CultureInfo.InvariantCulture)),
            Text(12),
            0m, 0m, 0m, 0m,
            false, false, false, false,
            EffectiveUnitCost(fact, plan),
            r.IsDBNull(5) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(5), CultureInfo.InvariantCulture)),
            workCost, Dec(8),
            fact.HasValue,
            plan,
            false,
            EstimateStatistics.IsWorkName(name), Text(14), Text(15),
            fact) { MarkupCostOverride = markupCost == workCost ? null : markupCost };
    }

    private static CostSummaryRow FoldSummaryComponent(CostSummaryRow owner, decimal qty, decimal cost) =>
        owner with { MCost = decimal.Round(owner.MCost + qty * cost, 2),
            ComponentCost = decimal.Round(owner.MCost + qty * cost, 2), Kids = true };

    internal static void FinalizePrivateSummaryRows(List<CostSummaryRow> rows, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        for (var i = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            rows[i] = FinalizeRow(rows[i]);
        }
    }

    public static CostSummaryData Summary(SqlConnection conn, int contractId) =>
        Summary(conn, contractId, out _, out _);

    /// <summary>Cancellable read-only summary on a guarded SQL connection.</summary>
    public static CostSummaryData Summary(SqlConnection conn, int contractId, CancellationToken token) =>
        Summary(conn, contractId, out _, out _, token);

    internal static CostSummaryData Summary(SqlConnection conn, int contractId,
        out ContractTotals? documentTotals, out TagRules rules, CancellationToken token = default,
        SqlTransaction? transaction = null, int? rehearsalSchema = null,
        Dictionary<long, long>? financialProcurements = null, Totals.ClientCapture? clientCapture = null)
    {
        token.ThrowIfCancellationRequested();
        using var readTiming = StartupTrace.Measure("cost_summary_sql_and_mapping");
        using var command = new SqlCommand(financialProcurements is null ? CostSummaryReadBatchSql : FinancialSummaryReadBatchSql, conn);
        if (transaction is not null) command.Transaction = transaction;
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        using var cancellation = SqlReadCancellation.Register(command, token);
        using var r = (SqlDataReader)SqlReadCancellation.ExecuteReader(command, token);

        void Next()
        {
            token.ThrowIfCancellationRequested();
            var hasNext = r.NextResult();
            token.ThrowIfCancellationRequested();
            if (!hasNext)
                throw new InvalidOperationException("Неполный пакет себестоимости SQL Server.");
        }

        var systems = new List<(long Id, string Label, bool IsSub)>();
        var systemParents = new Dictionary<long, long>();
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var id = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
                var isSub = !r.IsDBNull(2);
                systems.Add((id, r.IsDBNull(1) ? "" : r.GetString(1), isSub));
                if (isSub) systemParents[id] = Convert.ToInt64(r.GetValue(2), CultureInfo.InvariantCulture);
            }
        }

        var rows = new List<CostSummaryRow>();
        // Build the exact unique root index during the existing reader pass.
        var rowIndex = new Dictionary<long, int>();
        Next();
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var row = MapSummaryPosition(r);
                if (financialProcurements is not null && !r.IsDBNull(16))
                {
                    var id = SqlInteger.ReadInt64(r, 16);
                    if (id <= 0 || !financialProcurements.TryAdd(id, row.Id))
                        throw new SqlWriteDependencyException("Ambiguous financial procurement identity.");
                }
                // Add (not assignment) preserves rejection of ambiguous root IDs.
                rowIndex.Add(row.Id, rows.Count);
                rows.Add(row);
            }
        }

        // Комплектующие: их закуп прибавляется к своей строке; вне КП — в «Куплено вне КП».
        // The root lookup avoids a second full pass and O(positions × components) scans.
        decimal outCost = 0m;
        Next();
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var isOutOfKp = !r.IsDBNull(5) && Convert.ToBoolean(r.GetValue(5), CultureInfo.InvariantCulture);
                var cost = CostOf(r, 6, 4);
                var qty = r.IsDBNull(2) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(2), CultureInfo.InvariantCulture));
                if (isOutOfKp)
                {
                    if (cost is not null) outCost += qty * cost.Value;
                    continue;
                }
                if (cost is null) continue;
                if (r.IsDBNull(0)) continue;
                var parentId = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
                if (!rowIndex.TryGetValue(parentId, out var index)) continue;
                var owner = rows[index];
                rows[index] = FoldSummaryComponent(owner, qty, cost.Value);
            }
        }

        var extra = new List<(string, decimal, decimal, string)>();
        using var smrTiming = StartupTrace.Measure("cost_smr_expense_projection");
        decimal other = 0m;
        Next();
        {
            if (r.Read())
                other = Money.FromDouble(Convert.ToDouble(r.GetValue(0), CultureInfo.InvariantCulture));
        }
        if (other != 0m) extra.Add(("Прочие затраты на монтаж", other, 0m, "works"));
        if (outCost != 0m) extra.Add(("Куплено вне КП", decimal.Round(outCost, 2), 0m, "mat"));

        smrTiming?.Dispose();
        using var transportTiming = StartupTrace.Measure("cost_transport_projection");
        var notes = new List<string>();
        Next();
        decimal? pnrCost = null, transportCost = null, consumables = null, otherCost = null, reserve = null;
        decimal pnrSell = 0m, transportSell = 0m;
        if (r.Read())
        {
            decimal? Article(int i) => r.IsDBNull(i) ? null :
                Money.FromDouble(Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture));
            transportSell = Article(0) ?? 0m;
            transportCost = Article(1);
            pnrCost = Article(2);
            pnrSell = Article(3) ?? 0m;
            consumables = Article(4);
            otherCost = Article(5);
            reserve = Article(6);
        }
        CostArticleProjection.Append(extra, notes, pnrCost, pnrSell, transportCost, transportSell,
            consumables, otherCost, reserve);

        transportTiming?.Dispose();
        // СМР документа — из проверенного Totals (Contract.stats()["smr"] эталона).
        // Release the reader before the existing contract totals query. No MARS required.
        token.ThrowIfCancellationRequested();
        r.Close();
        readTiming?.Dispose();
        token.ThrowIfCancellationRequested();
        // This list has not been published or shared. Replace its entries by
        // index, retaining the public pure projection for borrowed collections.
        // Consume and close the reader before the CPU-only finalization.
        using (StartupTrace.Measure("cost_summary_financial_projection"))
            FinalizePrivateSummaryRows(rows, token);
        token.ThrowIfCancellationRequested();
        rules = new TagRules();
        using var totalsTiming = StartupTrace.Measure("cost_summary_contract_totals");
        documentTotals = contractId > 0
            ? Totals.ReadSqlBatch(conn, new ContractReadScope(new[] { contractId }), out rules, rehearsalSchema: rehearsalSchema, token: token, transaction: transaction, clientCapture: clientCapture).SingleOrDefault()
            : null;
        token.ThrowIfCancellationRequested();
        return new CostSummaryData(systems, rows, extra, notes, documentTotals?.Smr ?? 0m)
            { SystemParents = systemParents, Origin = CostSummaryOrigin.From(conn, contractId), DocumentTotals = documentTotals };
    }
}
