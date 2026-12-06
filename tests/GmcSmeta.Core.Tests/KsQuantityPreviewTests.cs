using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsQuantityPreviewTests
{
    private static SqlServerActs.ActSheetRow Row(long id, decimal qty, string formula = "", bool extra = false) =>
        new(id, 1, id.ToString(), "Позиция", "м", 100m, 20m, 3m, extra, "",
            qty > 0 ? id : null, qty, formula, qty > 0 ? 10m : 0m, 0m, 5m, 0m, false);

    private static KsQuantityPreview Preview(params SqlServerActs.ActSheetRow[] rows) =>
        new(new SqlServerActs.ActSheetData([], rows, new Dictionary<long, string>(),
            new Dictionary<long, string>(), false, ""));

    [Fact]
    public void SequentialEditsUseAlreadyAcceptedQuantitiesAndRecalculateChain()
    {
        var preview = Preview(Row(1, 2), Row(2, 4, "@1*2"), Row(3, 5, "@2+1"));
        preview.Apply(preview.Prepare(1, 10, ""));
        preview.Apply(preview.Prepare(1, 12, "=6*2"));
        var rows = preview.Snapshot().Positions;
        Assert.Equal(new decimal[] { 12, 24, 25 }, rows.Select(r => r.LineQty));
        Assert.Equal(10m, rows[0].LinePrice); // existing frozen price
        Assert.Equal("=6*2", rows[0].LineFormula);
    }

    [Fact]
    public void NewLineUsesEstimatePriceAndZeroRemovesFormula()
    {
        var preview = Preview(Row(1, 0));
        preview.Apply(preview.Prepare(1, 1, "=1"));
        Assert.Equal(20m, preview.Snapshot().Positions[0].LinePrice);
        preview.Apply(preview.Prepare(1, 0, "=0"));
        Assert.Null(preview.Snapshot().Positions[0].LineId);
        Assert.Equal("", preview.Snapshot().Positions[0].LineFormula);
    }

    [Fact]
    public void DependentOverageIsDetectedBeforeAnyMutation()
    {
        var preview = Preview(Row(1, 10), Row(2, 20, "@1*2"));
        var plan = preview.Prepare(1, 50, "");
        Assert.Equal(2L, Assert.Single(plan.Over).PositionId);
        Assert.Equal(10m, preview.Snapshot().Positions[0].LineQty);
    }

    [Fact]
    public void ExtraAndCycleDoNotChangePreview()
    {
        var preview = Preview(Row(1, 5), Row(2, 10, "@1*2", extra: true));
        Assert.True(preview.Prepare(1, 8, "").RequiresLegacy);
        Assert.Throws<InvalidOperationException>(() => preview.Prepare(1, 0, "@1"));
        Assert.Equal(5m, preview.Snapshot().Positions[0].LineQty);
    }
}
