namespace GmcSmeta.Core.Tests;

public sealed class SharedGridProjectionSlotSourceTests
{
    [Theory]
    [InlineData("EstimateView.Materials.Queue.cs", "_materialsProjection", "MaterialsRebuild(preserveRows: true)")]
    [InlineData("EstimateView.CostSummary.Queue.cs", "_summaryProjection", "SummaryRebuild()")]
    [InlineData("EstimateView.CostTotals.Queue.cs", "_totalsProjection", "TotalsShow(preserveRows: true)")]
    public void EachTabUsesItsOwnSlotAndRetainsDomainPublication(string file, string field, string publish)
    {
        var app = AppResourceSource.AppDirectory();
        var source = File.ReadAllText(Path.Combine(app, file));
        Assert.Contains("readonly GridProjectionSlot " + field + " = new();", source);
        Assert.Contains(field + ".Schedule(Dispatcher, () =>", source);
        Assert.Contains(publish, source);
        Assert.DoesNotContain("Dispatcher.BeginInvoke(DispatcherPriority.DataBind", source);
        var adapter = File.ReadAllText(Path.Combine(app, "GridProjectionSlotExtensions.cs"));
        Assert.Contains("dispatcher.VerifyAccess();", adapter);
        Assert.Contains("dispatcher.BeginInvoke(DispatcherPriority.DataBind, action)", adapter);
    }
}
