using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class MainWorkspacesVisualTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Theory]
    [InlineData("EstimateMaterialsPanel.xaml", "MaterialsGrid")]
    [InlineData("EstimateSummaryPanel.xaml", "SummaryGrid")]
    public void WorkingTablesUseReadableMinimumHeight(string file, string name)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = XDocument.Parse(Source(file)).Descendants()
            .Single(e => e.Name.LocalName == "DataGrid" && (string?)e.Attribute(x + "Name") == name);
        var gridText = grid.ToString();
var hasMinHeight = (string?)grid.Attribute("MinRowHeight") == "27";
var hasAdaptive = gridText.Contains("AdaptiveGridRowHeight");
Assert.True(hasMinHeight || hasAdaptive, "Grid has neither MinRowHeight=27 nor AdaptiveGridRowHeight.");
var rowHeight = grid.Attribute("RowHeight");
Assert.True(rowHeight is null || (rowHeight.Value?.Contains("Binding") ?? false));
    }

    [Theory]
    [InlineData("EstimateMaterialsPanel.xaml")]
    [InlineData("EstimateSummaryPanel.xaml")]
    public void CostNamesFollowGlobalWrapPreference(string file)
    {
        var source = Source(file);
        Assert.Contains("NameWrapPreference.Current", source);
        Assert.Contains("DocumentNameDisplay", source);
        Assert.Contains("KsWrapAwareName", source);
    }

    [Fact]
    public void ClearSearchKeepsExistingFilterWiring()
    {
        Assert.Contains("local:GridSearchChrome.Enabled=\"True\"", Source("EstimateMaterialsPanel.xaml"));
        Assert.Contains("view.MaterialsSearch.TextChanged += MaterialsSearch_TextChanged", Source("EstimateView.MaterialsPanel.cs"));
        Assert.Contains("local:GridSearchChrome.Enabled=\"True\"", Source("EstimateSummaryPanel.xaml"));
        Assert.Contains("TextChanged=\"SummarySearch_TextChanged\"", Source("EstimateSummaryPanel.xaml"));
        Assert.Contains("GridSearchDebounce.ClearAndFocus(search);", Source("GridSearchChrome.cs"));
        var clear = Source("GridSearchDebounce.cs");
        Assert.Contains("search.Clear();", clear);
        Assert.Contains("search.Focus();", clear);
        Assert.Contains("ReferenceEquals(focusedAfter, focusedBefore)", clear);
    }

    [Fact]
    public void DocumentCardsWrapMoneyAndKeepCommandIdentity()
    {
        var source = Source("MainWindow.xaml");
        Assert.Contains("Margin=\"0,10,0,4\" TextWrapping=\"Wrap\"", source);
        Assert.Contains("Click=\"DocumentCard_Click\" Tag=\"{Binding Id}\"", source);
        Assert.Contains("Click=\"CardSignedPdf_Click\"", source);
    }
}
