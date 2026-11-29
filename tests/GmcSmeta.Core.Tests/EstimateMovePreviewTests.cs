using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateMovePreviewTests
{
    private static EstimateDocument Document(bool manual)
    {
        EstimateRow Header(int sy, int sort, string num) => new(RowKind.System, 0, sort, 0,
            false, num, "П" + sy, "", 0, 0, 10, null, false, "") { SystemId = sy };
        EstimateRow Row(int id, int sy, int sort, string num, int? parent = null) =>
            new(RowKind.Position, parent is null ? 1 : 2, sort, id, parent is not null,
                num, "Позиция", "шт", 1, 5, 5, null, false, "")
            { SystemId = sy, ParentPositionId = parent, Formulas = "qty=2+3" };
        var rows = new[] { Header(7, 0, "1"), Row(1, 7, 1, "2"), Row(2, 7, 2, "3"),
            Row(20, 7, 3, "", 2), Row(3, 7, 4, "4"), Header(8, 5, "5"), Row(4, 8, 6, "6") };
        if (manual) rows = rows.Select(r => r with { Num = "X" + r.Id }).ToArray();
        var pos = rows.Where(r => !r.IsSystem).ToArray();
        // Reuse a normal calculator fixture to obtain an authoritative count.
        using var table = new System.Data.DataTable();
        table.Columns.Add("key", typeof(string)); table.Columns.Add("rules", typeof(string));
        table.Rows.Add("qa", "{}");
        using var reader = table.CreateDataReader();
        var totals = Totals.CalculateOne(TagRules.Read(reader),
            new TotalsContract(1, "main", "qa", 22m, "sum", 0m, 0m, 0m, 0m, 0m),
            new[] { new TotalsSystem(7, 0m), new TotalsSystem(8, 0m) },
            pos.Select(r => new TotalsPosition(r.SystemId, r.Qty, r.Price, 0m, r.OutOfKp, r.IsSub)).ToArray(), pos.Length);
        return new EstimateDocument(1, "", "", "", "", "qa", 22m, false, false, "", 2,
            pos.Length, rows, pos, totals) { PrintManualNumbering = manual };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReordersRootsAndChildrenWithoutChangingConfirmedMoney(bool manual)
    {
        var doc = Document(manual);
        var preview = Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreate(doc, new long[] { 2, 3 }, 7, null));
        Assert.Equal(new[] { 2, 20, 3, 1, 4 }, preview.PositionsInOrder.Select(r => r.Id));
        Assert.Equal(new[] { 1, 2, 20, 3, 4 }, doc.PositionsInOrder.Select(r => r.Id));
        Assert.Same(doc.Totals, preview.Totals);
        Assert.Equal(Enumerable.Range(0, 7), preview.Rows.Select(r => r.SortKey));
        Assert.All(preview.PositionsInOrder, r => Assert.Equal("qty=2+3", r.Formulas));
        Assert.Equal(manual ? new[] { "X2", "X20", "X3", "X1", "X4" } :
            new[] { "2", "", "3", "4", "6" }, preview.PositionsInOrder.Select(r => r.Num));
    }

    [Fact]
    public void SingleRootStepUsesTheSamePreviewWithoutMovingAComponentAlone()
    {
        var doc = Document(false);
        var order = doc.PositionsInOrder.Select(r => new EstimateDragPlan.Position(r.Id,
            r.SystemId, r.ParentPositionId, r.SortKey)).ToArray();
        var step = Assert.IsType<EstimateDragPlan.StepDestination>(EstimateDragPlan.PlanStep(order, new long[] { 2 }, -1));
        var preview = Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreate(doc, step.Roots, step.SystemId, step.AfterId));
        Assert.Equal(new[] { 2, 20, 1, 3, 4 }, preview.PositionsInOrder.Select(r => r.Id));
    }

    [Fact]
    public void CrossSystemAndInvalidSnapshotRemainAuthoritativeOnly()
    {
        var doc = Document(false);
        Assert.Null(EstimateMovePreview.TryCreate(doc, new long[] { 2, 3 }, 8, null));
        Assert.Null(EstimateMovePreview.TryCreate(doc, new long[] { 999 }, 7, null));
        Assert.Null(EstimateMovePreview.TryCreate(doc with { Positions = 99 }, new long[] { 2 }, 7, null));
        Assert.Null(EstimateMovePreview.TryCreate(doc, new long[] { 2 }, 7, 20));
    }
}
