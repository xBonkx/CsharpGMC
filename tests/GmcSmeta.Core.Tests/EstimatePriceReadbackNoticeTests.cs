using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class EstimatePriceReadbackNoticeTests
{
    private static string App(string file) => AppResourceSource.ReadSource(file);

    [Fact]
    public void TheNoticeIsInTheVisibleHeaderWithoutAnExtraRowOrFocusableControl()
    {
        var x = XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var doc = XDocument.Parse(App("EstimateView.xaml"));
        XElement Named(string name) => Assert.Single(doc.Descendants(), e => (string?)e.Attribute(x + "Name") == name);
        var notice = Named("PriceReadbackNotice");
        Assert.Same(Named("TitleText").Parent, notice.Parent);
        Assert.Equal("TextBlock", notice.Name.LocalName);
        Assert.Equal("Right", (string?)notice.Attribute("DockPanel.Dock"));
        Assert.Equal("False", (string?)notice.Attribute("IsHitTestVisible"));
        Assert.Contains(notice.Descendants(), t => (string?)t.Attribute("Property") == "Text" &&
            (string?)t.Attribute("Value") == "" && t.Elements().Any(s => (string?)s.Attribute("Value") == "Collapsed"));
    }

    [Fact]
    public void ConfirmedSaleShowsWaitingDistinctFromFailureUntilAnAcceptedPublication()
    {
        var cells = App("EstimateView.ScopedCells.cs");
        var view = App("EstimateView.xaml.cs");
        var saved = cells.IndexOf("var saved = !unknown && confirmed is not null &&", StringComparison.Ordinal);
        var receipt = cells.IndexOf("SqlWriteReceipt.IsConfirmed(_scopedSession, item.Command.Intent, confirmed);", saved, StringComparison.Ordinal);
        var confirm = cells.IndexOf("RecordScopedFinancialHistory(item.Command, confirmed, 0, cellBurst: true,recovered:uncertainPaint,historyBurst:burst,historyItem:item)", receipt, StringComparison.Ordinal);
        var own = cells.IndexOf("item.ConfirmedReceipt = confirmed.Receipt;", confirm, StringComparison.Ordinal);
        var notice = cells.IndexOf("ShowPendingKpPriceReadback();", own, StringComparison.Ordinal);
        Assert.True(saved >= 0 && receipt > saved && confirm > receipt && own > confirm && notice > own);
        Assert.Contains("_scopedCellReadbacks.Count == 1", view);
        Assert.Contains("Field: SqlPositionNumericField.SalePrice", view);
        Assert.Contains("Цена записана · ожидает сверки", view);
        Assert.Contains("Цена не сверена · нажмите F5", view);
        var verify = view.IndexOf("!VerifyScopedFinancialReadback(loaded, scopedContinuation)", StringComparison.Ordinal);
        var rejected = view.IndexOf("WarnKpPriceReadback();", verify, StringComparison.Ordinal);
        var published = view.IndexOf("_publishedEstimateRevision = identityChanged", verify, StringComparison.Ordinal);
        var settled = view.IndexOf("PriceReadbackNotice.Text = \"\";", published, StringComparison.Ordinal);
        var failed = view.IndexOf("WarnKpPriceReadback();", view.IndexOf("catch (Exception ex)", published, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(0 < verify && verify < rejected && rejected < published && published < settled && settled < failed);
        Assert.Contains("if (_reloadGate.IsLatest(request) && !token.IsCancellationRequested)", view[settled..failed]);
    }
}
