namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummarySalePreviewSourceTests
{
    [Fact]
    public void OnlyTheCellDisplayUsesPreviewAndBothExistingPricePathsReportOutcome()
    {
        var grid = AppResourceSource.ReadSource("EstimateSummaryPanel.xaml");
        Assert.Contains("Text=\"{Binding PreviewSalePriceText}\"", grid);
        Assert.DoesNotContain("Text=\"{Binding PreviewSalePriceStatus}\"", grid);
        Assert.Contains("ClipboardContentBinding=\"{Binding PriceUnitText}\"", grid);
        Assert.Contains("{Binding PriceUnitRaw, Mode=OneWay}", grid);
        var owner = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("cellOutcome: outcome => NotifyPendingCellOutcome(pricePreview, outcome)", owner);
        Assert.Contains("var exact=BeginAdmittedSummarySingleRate(edit,rates,money,prepared)",owner);
        Assert.Contains("NotifyPendingCellOutcome(pricePreview, PendingCellOutcome.Rejected)", owner);
        Assert.Contains("pricePreview = BeginScopedSummarySalePreview(edit, input);", owner);
        var preview = AppResourceSource.ReadSource("EstimateView.CostSummary.SalePreview.cs");
        Assert.Contains("!IsScopedSummaryRate(edit.Field)", preview);
        Assert.Contains("edit.MemberIds is not [var id]", preview);
        Assert.Contains("id != row.PositionId", preview);
        Assert.Contains("ReferenceEquals(_summarySalePreviewOwner, token)", preview);
        Assert.Contains("visit == _summaryFeedVisit", preview);
        Assert.Contains("ReferenceEquals(pending, _summarySalePreviewOwner)", preview);
        Assert.Contains("ConditionalWeakTable<SummaryRow, PriceSlots>", preview);
        Assert.Contains("PriceSlots : Dictionary<string, PreviewField>", preview);
        Assert.Contains("PreviewField(PendingCellDisplay Display", preview);
        var load = AppResourceSource.ReadSource("EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("var salePreview = _summarySalePreviewOwner;", load);
        Assert.Contains("if (ContinuePublication()) ClearSummarySalePreview(salePreview);", load);
        var host = AppResourceSource.ReadSource("EstimateView.SummaryPanel.cs");
        Assert.Contains("if (!owner.RetainingAcceptedCellTab && !view.IsVisible) owner.ClearSummarySalePreview(owner._summarySalePreviewOwner);", host);
        Assert.Contains("view.Unloaded +=", host);
    }
}
