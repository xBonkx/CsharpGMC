using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class CostSummaryDeltaTests
{
    private static CostSummaryRow Row() => new(1, 2, "QA", "m", 2m, "A",
        12m, 20m, 6m, 8m, false, false, false, false,
        5m, 10m, 3m, 4m, false, 5m, true, false);

    [Fact]
    public void OnlyDeclaredFieldsMayChange()
    {
        var row = Row();
        Assert.True(SqlServerCostSummary.CanPatchCostRow(row, row with { Supplier = "B" }, "supplier"));
        Assert.True(SqlServerCostSummary.CanPatchCostRow(row, row with { MCost = 16, UCost = 7, Plan = 7 }, "purchase_price"));
        Assert.True(SqlServerCostSummary.CanPatchCostRow(row, row with { UWcost = null, WCost = 0, NowCost = true }, "work_cost"));
        Assert.True(SqlServerCostSummary.CanPatchCostRow(row, row with { UWsell = 5, WSell = 10 }, "work_sell"));
        Assert.False(SqlServerCostSummary.CanPatchCostRow(row, row with { Supplier = "B", Qty = 3 }, "supplier"));
        Assert.False(SqlServerCostSummary.CanPatchCostRow(row, row with { SystemId = 3 }, "purchase_price"));
        Assert.False(SqlServerCostSummary.CanPatchCostRow(row, row with { FactPrice = 7 }, "supplier"));
        Assert.False(SqlServerCostSummary.CanPatchCostRow(row, row, "price"));
    }

    [Fact]
    public void UnsupportedOrMissingIdentityAndCancelledReadDoNotContactSql()
    {
        using var conn = new SqlConnection();
        var summary = new CostSummaryData([], [Row()], [], [], 0);
        Assert.Null(SqlServerCostSummary.ReadChangedCostRow(conn, 1, summary, 1, "price", "r"));
        Assert.Null(SqlServerCostSummary.ReadChangedCostRow(conn, 1, summary, 2, "supplier", "r"));
        Assert.Null(SqlServerCostSummary.ReadChangedCostRow(conn, 1, summary, 1, "supplier", ""));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerCostSummary.ReadChangedCostRow(conn, 1, summary, 1, "supplier", "r", cancellation.Token));
    }
    [Fact]
    public void FinancialSelectionIsBoundedDistinctAndPreservesRequestedOrder()
    {
        var ids = Enumerable.Range(1, 256).Reverse().Select(i => (long)i).ToArray();
        Assert.Equal(ids, SqlServerCostSummary.ValidateCostRowSelection(1, ids));
        Assert.Throws<ArgumentException>(() => SqlServerCostSummary.ValidateCostRowSelection(1, []));
        Assert.Throws<ArgumentException>(() => SqlServerCostSummary.ValidateCostRowSelection(1, [1, 1]));
        Assert.Throws<ArgumentException>(() => SqlServerCostSummary.ValidateCostRowSelection(1, [0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlServerCostSummary.ValidateCostRowSelection(0, [1]));
        var visited = 0;
        IEnumerable<long> Infinite()
        {
            while (true) yield return ++visited;
        }
        Assert.Throws<ArgumentException>(() => SqlServerCostSummary.ValidateCostRowSelection(1, Infinite()));
        Assert.Equal(257, visited);
    }

    [Fact]
    public async Task CancelledSelectedFinancialReadNeverOpensSql()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SqlServerCostSummary.ReadSelectedCostRowsAsync(
            "must not connect", 1, [1L], cts.Token));
    }

    [Fact]
    public void MixedPlanningChangesPreserveClientInputsAndExactPredecessor()
    {
        var rows = SqlServerCostSummary.OwnFinancialRows(Enumerable.Range(1, 2500)
            .Select(i => Row() with { Id = i }).ToArray(), default);
        var before = new CostSummaryData([], rows, [], [], 123m);
        var snapshot = CostSummaryAmounts.PrepareSnapshot(before);
        var fields = new Dictionary<long, SqlPositionFeedFields> {
            [1] = SqlPositionFeedFields.PurchasePrice | SqlPositionFeedFields.WorkCost,
            [2500] = SqlPositionFeedFields.WorkSell
        };
        var first = rows[0] with { Plan = null, UCost = null, MCost = 2m, NoCost = true,
            UWcost = 8m, WCost = 16m };
        var last = rows[2499] with { UWsell = 15m, WSell = 30m };
        var next = Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(
            before, fields, [last, first], out var missing));
        Assert.Equal(1, missing);
        Assert.Same(rows[10], next.Rows[10]);
        Assert.Same(first, next.Rows[0]);
        Assert.Same(last, next.Rows[2499]);
        Assert.Equal(before.Rows[0], rows[0]);
        var delta = Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(snapshot, next));
        Assert.Equal(next.Amounts, delta.Amounts);
        Assert.True(delta.Exact);
        Assert.Equal(snapshot.Amounts.DocumentWorkSell, delta.Amounts.DocumentWorkSell);
        Assert.Equal(snapshot.Amounts.DocumentMaterialSell, delta.Amounts.DocumentMaterialSell);
    }

    [Fact]
    public void PlanningPatchRejectsForeignFieldsAndMissingOrRepeatedRows()
    {
        var row = Row();
        var before = new CostSummaryData([], [row], [], [], 0m);
        var fields = new Dictionary<long, SqlPositionFeedFields> { [1] = SqlPositionFeedFields.PurchasePrice };
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before, fields, [row with { Qty = 99 }], out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before, fields, [row with { ComponentCost = 99 }], out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before, fields, [], out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before, fields, [row with { Id = 2 }], out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before with { Rows = [row, row] }, fields, [row], out _));
        Assert.Same(before, SqlServerCostSummary.TryPatchPlanningRows(before, fields, [row], out var unchanged));
        Assert.Equal(0, unchanged);
        var both = new Dictionary<long, SqlPositionFeedFields>(fields) { [2] = SqlPositionFeedFields.Supplier };
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before, both, [row, row with { Id = 2 }], out var missing));
        Assert.Equal(0, missing);
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(before, both, [row, row], out _));
    }

    [Fact]
    public void ActualZeroAndClearedFactRetainPlanAndOnlyExpectedFinancialEffects()
    {
        var row = Row();
        var zero = row with { FactPrice = 0m, Fact = true, UCost = 0m, MCost = row.ComponentCost, NoCost = false };
        var fields = new Dictionary<long, SqlPositionFeedFields> { [row.Id] = SqlPositionFeedFields.FactCost };
        var data = new CostSummaryData([], [row], [], [], 0m);
        var next = Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(data, fields, [zero], out var missing));
        Assert.Equal(0, missing);
        Assert.Equal(row.Plan, next.Rows[0].Plan);
        Assert.Equal(0m, next.Rows[0].FactPrice);
        Assert.True(next.Rows[0].Fact);
        var cleared = Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(next, fields, [row], out _));
        Assert.Equal(row, cleared.Rows[0]);
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data, fields, [zero with { Plan = 999m }], out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data, fields, [zero with { Supplier = "B" }], out _));
        Assert.Null(SqlServerCostSummary.TryPatchPlanningRows(data, fields, [zero with { ComponentCost = 99m }], out _));
        fields[row.Id] |= SqlPositionFeedFields.Supplier;
        Assert.NotNull(SqlServerCostSummary.TryPatchPlanningRows(data, fields, [zero with { Supplier = "B" }], out _));
    }

    [Fact]
    public void ClientQuantityAndPricePermitOnlyCanonicalRowEffects()
    {
        var before = Row();
        var quantity = before with { Qty = 5m, MCost = 25m, MSell = 50m, WCost = 15m, WSell = 20m };
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before, quantity, SqlPositionFeedFields.Quantity));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, quantity with { UPrice = 11m }, SqlPositionFeedFields.Quantity));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, quantity with { ComponentCost = 1m }, SqlPositionFeedFields.Quantity));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, quantity with { UWcost = 4m }, SqlPositionFeedFields.Quantity));
        var both = quantity with { UPrice = 0m, MSell = 0m, NoPrice = true };
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before, both, SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, both, SqlPositionFeedFields.SalePrice));
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before, before, SqlPositionFeedFields.WorkPrice));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, before with { WSell = 1m }, SqlPositionFeedFields.WorkPrice));
        Assert.False(SqlServerCostSummary.CanPatchCostRow(before, quantity, "qty")); // old rev path stays narrow

        var combined = SqlPositionFeedFields.PurchasePrice | SqlPositionFeedFields.FactCost |
            SqlPositionFeedFields.Supplier | SqlPositionFeedFields.WorkCost | SqlPositionFeedFields.WorkSell |
            SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice | SqlPositionFeedFields.WorkPrice;
        var changed = before with
        {
            Plan = 6m, FactPrice = 7m, Fact = true, UCost = 7m, MCost = 35m,
            NoCost = true, Supplier = "B", UWcost = 8m, WCost = 40m,
            NowCost = true, MarkupCostOverride = 8.0000001m, UWsell = 9m,
            WSell = 45m, NowSell = true, Qty = 5m, UPrice = 12m, MSell = 60m, NoPrice = true
        };
        Assert.True(SqlServerCostSummary.CanPatchPlanningRow(before, changed, combined));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, changed with { ComponentCost = 99m }, combined));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, changed with { SystemId = 99 }, combined));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(before, changed, combined & ~SqlPositionFeedFields.Supplier));
    }

}
