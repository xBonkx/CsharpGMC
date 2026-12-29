namespace GmcSmeta.Core.Tests;

public sealed class SharedGridProjectionSlotSourceTests
{
    [Theory]
    [InlineData("EstimateView.Materials.cs", "_materialsProjection", "if (data is null || MaterialsGrid is null) return;", "MaterialsRebuildCurrent(data, preserveRows,preferAddressedGroupPatch)")]
    [InlineData("EstimateView.CostSummary.cs", "_summaryProjection", "if (_costSummaryData is not { } data || SummaryGrid is null) return;", "SummaryRebuildCurrent(data, forceRebind, continuePublication)")]
    [InlineData("EstimateView.CostTotals.cs", "_totalsProjection", "if (d is null || view is null) return;", "TotalsShowCurrent(d, view, preserveRows, publicationCurrent)")]
    public void ImmediateFullViewConsumesPendingProjectionOnlyAfterValidContext(string file, string field, string guard, string publish)
    {
        var source = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), file));
        var immediate = source.IndexOf(field + ".PublishNow(() => " + publish + ");", StringComparison.Ordinal);
        Assert.True(immediate >= 0);
        var validation = source.LastIndexOf(guard, immediate, StringComparison.Ordinal);
        Assert.True(validation >= 0 && validation < immediate);
    }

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
