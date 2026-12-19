using GmcSmeta.Core.Domain;
using GmcSmeta.Core;

namespace GmcSmeta.Core.Tests;

public sealed class TotalsDisplayPolicyTests
{
    [Fact]
    public void ClearingAKnownFreeTransportCostIsAnEditButRetainsTheSameFinancialSubtotal()
    {
        static (string Input, string Cost, string Sale, bool Missing) Read(double? stored)
        {
            decimal? cost = stored is double d ? Money.FromDouble(d) : null;
            var extra = new List<(string Name, decimal Cost, decimal Sell, string Kind)>();
            var notes = new List<string>();
            GmcSmeta.Core.Db.CostArticleProjection.Append(extra, notes, null, 0m, cost, 123.45m, null, null, null);
            var line = Assert.Single(extra);
            var display = GmcSmeta.Core.Db.CostArticleProjection.DisplayCost(cost);
            return (TotalsDisplayPolicy.CostEditText(display, stored), Money.Format(line.Cost),
                Money.Format(line.Sell), notes.Contains(GmcSmeta.Core.Db.CostArticleProjection.MissingTransportNote));
        }

        Assert.Equal(("0", "0,00", "123,45", false), Read(0d));
        Assert.Equal(("", "0,00", "123,45", true), Read(null));
        Assert.Equal(("7,25", "7,25", "123,45", false), Read(7.25d));
        Assert.Equal("9,5", TotalsDisplayPolicy.CostEditText(9.5m, null)); // legacy display, no scoped original
    }

    [Fact]
    public void NullZeroAndNonApplicableAreDistinct()
    {
        Assert.Equal("", TotalsDisplayPolicy.MoneyText(null));
        Assert.Equal("", TotalsDisplayPolicy.MoneyText(0m));
        Assert.Equal("—", TotalsDisplayPolicy.SellText(null));
        Assert.Equal("", TotalsDisplayPolicy.SellText(0m));
        Assert.Equal(Money.Format(123456789.01m), TotalsDisplayPolicy.MoneyText(123456789.01m));
    }

    [Fact]
    public void MarginMatchesPythonEmptyZeroAndCostOnlyRules()
    {
        Assert.Equal(("", "", false), TotalsDisplayPolicy.Margin(null, null));
        Assert.Equal(("", "", false), TotalsDisplayPolicy.Margin(0m, 0m));
        Assert.Equal(("—", "", false), TotalsDisplayPolicy.Margin(null, 100m));
        Assert.Equal(("—", "", false), TotalsDisplayPolicy.Margin(0m, 100m));
        Assert.Equal(("−" + Money.Format(100m), "", true), TotalsDisplayPolicy.Margin(100m, null));
        Assert.Equal((Money.Format(0m), "0,0%", false), TotalsDisplayPolicy.Margin(100m, 100m));
        Assert.Equal((Money.Format(-100m), "-100,0%", true), TotalsDisplayPolicy.Margin(100m, 0m));
        Assert.Equal((Money.Format(50m), "50,0%", false), TotalsDisplayPolicy.Margin(100m, 150m));
    }
}
