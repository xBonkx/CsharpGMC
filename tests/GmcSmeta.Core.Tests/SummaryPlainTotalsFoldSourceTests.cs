namespace GmcSmeta.Core.Tests;

public sealed class SummaryPlainTotalsFoldSourceTests
{
    [Fact]
    public void PlainCompleteSummaryDoesNotAccumulateDiscardedVisibleTotals()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        const string file="EstimateView.CostSummary.Projection.cs";
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file)))root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
        var body=source.Split("internal static SummaryProjection BuildSummaryProjection(")[1];
        Assert.Contains("var plain = input.SystemIds is null && !input.MissingOnly && string.IsNullOrWhiteSpace(input.Search);",body);
        Assert.Contains("var sumVisible = !plain || shown != data.Rows.Count;",body);
        var helper=body.Split("void AddVisibleTotals(")[1].Split("int stripe = 0;")[0];
        Assert.Contains("if (!sumVisible) return;",helper);
        foreach(var name in new[]{"totMCost","totMSell","totWCost","totWSell"})
        {
            Assert.Equal(1,body.Split(name+" +=",StringSplitOptions.None).Length-1);
            Assert.True(helper.IndexOf("if (!sumVisible) return;",StringComparison.Ordinal)<
                helper.IndexOf(name+" +=",StringComparison.Ordinal));
        }
        // Exactly the four existing grouping paths still sum filtered rows,
        // never the unfiltered extra rows which the shared snapshot already owns.
        Assert.Equal(5,body.Split("AddVisibleTotals(",StringSplitOptions.None).Length-1);
        Assert.Contains("bool filtered = shown != data.Rows.Count;",body);
        Assert.Contains("totMCost = amounts.MaterialCost;",body);
        Assert.Contains("totMSell = amounts.MaterialSell;",body);
        Assert.Contains("totWCost = amounts.WorkCost;",body);
        Assert.Contains("totWSell = amounts.WorkSell;",body);
    }
}
