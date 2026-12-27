namespace GmcSmeta.Core.Tests;

public sealed class MaterialsPendingPurchaseSourceTests
{
    [Fact]
    public void PlainForecastIsPaintedWithoutWaitingForSqlButDoesNotOverwriteInvoiceFactOrTotal()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string App(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));

        var preview = App("EstimateView.Materials.PricePreview.cs");
        Assert.Contains("var plannedPurchase = editor.Field == \"purchase_price\";", preview);
        Assert.Contains("row.IsWork || row.HasFact", preview);
        Assert.Contains("ParentId: null, Fact: null, Work: false", preview);
        Assert.Contains("row.Source.IsAreaSummary && editor.FinancialPlan?.Derived is null", preview);
        Assert.Contains("cost: plannedPurchase ||", preview);
        Assert.Contains("plannedPurchase && value is null ? MissingMaterialPurchaseText(row.Price)", preview);
        Assert.Contains("outcome == PendingCellOutcome.Rejected", preview);
        Assert.Contains("preview.SettledAfter <= readback", preview);
        Assert.DoesNotContain("CostSumText =", preview);
        var xaml = App("EstimateMaterialsPanel.xaml");
        Assert.Contains("Text=\"{Binding PendingCostText}\"", xaml);
        Assert.Contains("ToolTip=\"{Binding PendingCostTooltip,", xaml);
        var route = App("EstimateView.Materials.cs");
        var paint = route.IndexOf("pricePreview = BeginMaterialsSalePreview(editor, input);", StringComparison.Ordinal);
        Assert.True(paint >= 0);
        Assert.True(route.IndexOf("await Task.Run", paint, StringComparison.Ordinal) > paint);
    }
}
