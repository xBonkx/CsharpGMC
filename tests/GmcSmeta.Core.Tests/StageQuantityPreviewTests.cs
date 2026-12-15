using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class StageQuantityPreviewTests
{
    private static SqlServerStages.StageTableRow Row(long id = 1) =>
        new(1, "Раздел", id, "Материал", "шт", 10m, 100m, new[] { 2m, 3m }, 5m)
        { StageFormulas = new[] { "=1+1", "" } };

    [Fact]
    public void SequentialEditsUseProjectedPredecessorsAndDoNotModifySource()
    {
        var source = Row();
        var a = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(source, 0, 100, 4m, "=2+2"));
        Assert.Equal(2m, a.PreviousQuantity);
        Assert.Equal(5m, a.PreviousRest);
        Assert.Equal(3m, a.Row.Rest);
        Assert.Equal("=2+2", a.Row.StageFormulas[0]);
        Assert.True(StageAllocationPresentation.NeedsOverrunConfirmation(a.Row.Qty, a.Row.PerStage, 1, 7m));
        var b = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(a.Row, 1, 101, 7m, null));
        Assert.Equal(3m, b.PreviousQuantity);
        Assert.Equal(3m, b.PreviousRest);
        Assert.Equal(-1m, b.Row.Rest);
        var c = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(b.Row, 0, 100, 0m, null));
        Assert.Equal(4m, c.PreviousQuantity);
        Assert.Equal(-1m, c.PreviousRest);
        Assert.Equal(3m, c.Row.Rest);
        Assert.Equal("", c.Row.StageFormulas[0]);
        Assert.Equal(new[] { 2m, 3m }, source.PerStage);
        Assert.Equal(5m, source.Rest);
        Assert.Equal("=1+1", source.StageFormulas[0]);
    }

    [Fact]
    public void HundredEditsAcrossRowsKeepExactQuantitiesAndAllocationAmounts()
    {
        var rows = Enumerable.Range(1, 100).Select(i => Row(i)).ToArray();
        var projected = rows.Select(row =>
            Assert.IsType<StageQuantityPreview.Change>(
                StageQuantityPreview.TryApply(row, 0, 100, 6m, null)).Row).ToArray();
        Assert.All(projected, row => Assert.Equal(1m, row.Rest));
        Assert.Equal(new[] { 60000m, 30000m }, StageQuantityPreview.AllocationAmounts(2, projected));
        Assert.Equal(new[] { 20000m, 30000m }, StageQuantityPreview.AllocationAmounts(2, rows));
        var metrics = StageAllocationPresentation.Summarize(2,
            projected.Select(r => (r.Price, r.Rest, (IReadOnlyList<decimal>)r.PerStage)));
        Assert.Equal(100, metrics.UnassignedCount);
        Assert.Equal(10000m, metrics.RemainingAmount);
        Assert.Equal(0, metrics.OverrunCount);
    }

    [Fact]
    public void TinyQuantitiesMatchSqlDeletionAndInvalidInputIsRejected()
    {
        var source = Row();
        var tiny = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(source, 0, 100, 0.000001m, null));
        Assert.Equal(0m, tiny.Row.PerStage[0]);
        Assert.Equal(7m, tiny.Row.Rest);
        Assert.Null(StageQuantityPreview.TryApply(source, 0, 100, 0m, "=1-1"));
        Assert.Null(StageQuantityPreview.TryApply(source, 0, 100, 3m, "=2+2"));
        Assert.Null(StageQuantityPreview.TryApply(source, 0, 100, -1m, null));
        Assert.Null(StageQuantityPreview.TryApply(source, 2, 100, 1m, null));
        Assert.Null(StageQuantityPreview.TryApply(source, 0, 0, 1m, null));
        Assert.Null(StageQuantityPreview.TryApply(source with { Rest = 8m }, 0, 100, 1m, null));

        var numericSource = source with { StageFormulas = ["", ""] };
        var singleUnit = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(numericSource, 0, 100, 2.000001m, null));
        Assert.Equal(2.000001m, singleUnit.Row.PerStage[0]);
        Assert.Equal(4.999999m, singleUnit.Row.Rest);
        Assert.NotEqual(singleUnit.PreviousQuantity, singleUnit.Row.PerStage[0]);
        Assert.Equal(numericSource.StageFormulas[0], singleUnit.Row.StageFormulas[0]);
        var formulaOnly = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(source, 0, 100, 2m, "=4/2"));
        Assert.Equal(formulaOnly.PreviousQuantity, formulaOnly.Row.PerStage[0]);
        Assert.Equal("=4/2", formulaOnly.Row.StageFormulas[0]);
        Assert.Equal("=1+1", source.StageFormulas[0]);
        var minimum = source with { PerStage = [0.000001m, 3m], Rest = 6.999999m,
            StageFormulas = ["", ""] };
        var delete = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(minimum, 0, 100, 0m, null));
        Assert.NotEqual(delete.PreviousQuantity, delete.Row.PerStage[0]);
        Assert.Equal(7m, delete.Row.Rest);
    }
}
