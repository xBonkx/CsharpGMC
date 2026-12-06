using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementInlinePreviewTests
{
    private static readonly DateTime Day = new(2026, 12, 7);
    private static SqlServerProcurement.BuyRow Row() => new(
        1, "System", "Material", "шт", 10m, 100m, "none", "Не заказано", "#FFFFFF", "#B91C1C",
        null, "", "", "", null, null, "", "", false, 0m, 0m, false, false, Array.Empty<string>());
    private static SqlServerProcurement.BuyRow Edit(SqlServerProcurement.BuyRow row, string field,
        string input, decimal? cost = null, DateTime? due = null) =>
        SqlServerProcurement.PreviewInlineChange(row,
            SqlServerProcurement.InlineChange.Create(row.PositionId, field, input, cost, due, row.Stage), Day);

    [Fact]
    public void SequentialEditsPreservePreviousValuesAndRecomputeStatus()
    {
        var row = Edit(Row(), "supplier", "Цех");
        row = Edit(row, "order_ref", "123");
        row = Edit(row, "cost_price", "50", 50m);
        Assert.Equal("Цех", row.Supplier);
        Assert.Equal("shop", row.Source);
        Assert.Equal("123", row.OrderRef);
        Assert.Equal("ordered", row.Stage);
        Assert.Equal("ordered", row.Status);
        Assert.Equal(50m, row.CostPrice);
        Assert.Equal(100m, row.Price);
        row = Edit(row, "cost_price", "");
        Assert.Null(row.CostPrice);
        Assert.Equal("123", row.OrderRef);
    }

    [Fact]
    public void DueFlagsAndMovementDerivedStatusFollowSqlRules()
    {
        var row = Edit(Row(), "due_date", "06.12.2026", due: Day.AddDays(-1));
        Assert.Contains(row.Flags, f => f.StartsWith("просрочена поставка"));
        row = Edit(row with { Issued = 10m }, "stage", "paid");
        Assert.Equal("issued", row.Status);
        Assert.DoesNotContain(row.Flags, f => f.StartsWith("просрочена поставка"));
        row = Edit(row, "due_date", "");
        Assert.Null(row.DueDate);
    }

    [Fact]
    public void ExplicitStageUsesOriginalStageAndWrongPositionIsRejected()
    {
        var row = Edit(Row(), "stage", "invoice");
        row = Edit(row, "order_ref", "123");
        Assert.Equal("invoice", row.Stage);
        Assert.Throws<InvalidOperationException>(() => SqlServerProcurement.PreviewInlineChange(row,
            SqlServerProcurement.InlineChange.Create(2, "note", "bad", null, null, ""), Day));
    }
}
