using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryMarkupInputTests
{
    [Theory]
    [InlineData("50", 50)]
    [InlineData("35,5 %", 35.5)]
    [InlineData("-100", -100)]
    [InlineData("10000%", 10000)]
    [InlineData("=20+30", 50)]
    public void CellAndDialogAcceptSamePercentage(string input, double expected) =>
        Assert.Equal((decimal)expected, SummaryMarkupInput.Parse(input));

    [Theory]
    [InlineData("")]
    [InlineData("%")]
    [InlineData("50%%")]
    [InlineData("-100,01")]
    [InlineData("10000,01")]
    [InlineData("текст")]
    public void InvalidInputCannotReachWriter(string input) => Assert.Null(SummaryMarkupInput.Parse(input));

    [Theory]
    [InlineData("pos", 1, false, true)]
    [InlineData("pos", 3, false, true)]
    [InlineData("system", 3, false, true)]
    [InlineData("system", 0, false, false)]
    [InlineData("pos", 1, true, false)]
    [InlineData("system", 3, true, false)]
    [InlineData("extra", 1, false, false)]
    [InlineData("total", 1, false, false)]
    public void DirectMarkupUsesCustomerPricePermissions(string kind, int count, bool locked, bool expected) =>
        Assert.Equal(expected, SummaryCommandPolicy.CanEdit(kind, "markup", false, false, count,
            kind == "pos" ? 1 : 0, locked));

    [Fact]
    public void ScreenshotAmountsUseSameCalculationAsContextMenu()
    {
        var row = new CostSummaryRow(1, 1, "Синтетическая позиция", "шт", 1, "", 0, 0, 0, 0,
            false, false, false, false, 75660, 135572, 172190, null, false, null, false, false);
        var original = new CostSummaryData([], SqlServerCostSummary.FinalizeRows([row]), [], [], 0);
        var percent = SummaryMarkupInput.Parse("50,00 %")!.Value;
        var next = SqlServerCostSummary.PreviewSmrMarkup(original, new HashSet<long> { 1 }, percent);
        Assert.Equal(258285m, next.Rows[0].WSell);
        Assert.Equal(50m, next.Rows[0].MarkupPct);
        Assert.Equal(0m, original.Rows[0].WSell);
        // Moving SMR to the estimate remains an explicit, confirmed operation.
        Assert.Equal(0m, next.SmrContract);
    }
}
