using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class SharedLayoutMetricsTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return AppResourceSource.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Theory]
    [InlineData("ContractActsWorkspace.xaml")]
    [InlineData("EstimateView.xaml")]
    public void EmbeddedPagesShareOuterMetrics(string file)
    {
        Assert.Contains("Margin=\"{StaticResource LayoutEmbeddedPageMargin}\"", Source(file));
    }

    [Fact]
    public void ThemeUsesCommonMetricsWithoutRemovingSummaryInnerMargin()
    {
        var app = Source("App.xaml");
        Assert.Contains("Theme/LayoutMetrics.xaml", app);
        Assert.Contains("{StaticResource LayoutDocumentRowMinHeight}", app);
        Assert.Contains("{StaticResource LayoutCellPadding}", app);
        Assert.Contains("{StaticResource LayoutSummaryPageMargin}", Source("EstimateView.xaml"));
        Assert.Contains("36,14,44,30", Source("Theme/LayoutMetrics.xaml"));
    }

    [Fact]
    public void ObjectCardAndNavigationUseSharedSmallIconAndSpacingRoles()
    {
        var metrics = XDocument.Parse(Source("Theme/LayoutMetrics.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (var key in new[] { "LayoutSmallAffordanceIcon", "LayoutSmallSearchIcon", "LayoutNavigationIcon", "LayoutObjectTileGap" })
            Assert.Single(metrics.Descendants().Where(e => (string?)e.Attribute(x + "Key") == key));
        var main = Source("MainWindow.xaml");
        Assert.Contains("{StaticResource LayoutSmallAffordanceIcon}", main);
        Assert.Contains("{StaticResource LayoutSmallSearchIcon}", main);
        Assert.Contains("{StaticResource LayoutNavigationIcon}", main);
        Assert.Contains("{StaticResource UiWrappedHeading}", main);
        Assert.Contains("FindResource(\"LayoutObjectTileGap\")", Source("MainWindow.xaml.cs"));
        Assert.Contains("MaxHeight", Source("Theme/TypographyMetrics.xaml"));
    }
}
