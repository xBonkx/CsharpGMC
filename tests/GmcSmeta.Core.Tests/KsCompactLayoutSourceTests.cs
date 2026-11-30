using System.Globalization;
using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class KsCompactLayoutSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", "GmcSmeta.App", name);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }

    [Theory]
    [InlineData("ActsEditorView.xaml", "ActGrid", 10, 826)]
    [InlineData("KsGroupReportWindow.xaml", "ActGrid", 6, 628)]
    [InlineData("KsGroupReportWindow.xaml", "PreviousGrid", 5, 520)]
    [InlineData("ContractActsWorkspace.xaml", "ExtraGrid", 8, 808)]
    public void DefaultWidthsAreCompactWithoutHidingColumns(string file, string gridName, int count, double limit)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = Assert.Single(XDocument.Parse(Source(file)).Descendants()
            .Where(e => e.Name.LocalName == "DataGrid" && (string?)e.Attribute(x + "Name") == gridName));
        var columns = grid.Descendants().Where(e => e.Name.LocalName == "DataGridTextColumn").ToArray();
        Assert.Equal(count, columns.Length);
        Assert.All(columns, c => Assert.NotEqual("Collapsed", (string?)c.Attribute("Visibility")));
        double width = columns.Sum(c => double.TryParse((string?)c.Attribute("Width"), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var value) ? value :
            double.Parse((string)c.Attribute("MinWidth")!, CultureInfo.InvariantCulture));
        Assert.True(width <= limit, $"{gridName}: {width}");
        if (file is "ActsEditorView.xaml" or "ContractActsWorkspace.xaml")
            Assert.Equal("True", (string?)grid.Attribute(XName.Get("AdaptiveGridRowHeight.Enabled", "clr-namespace:GmcSmeta.App")));
        else Assert.Equal("27", (string?)grid.Attribute("MinRowHeight"));
        Assert.Equal("Auto", (string?)grid.Attribute("ScrollViewer.HorizontalScrollBarVisibility"));
    }

    [Fact]
    public void SingleTotalsToggleHidesTilesAndKeepsPreferenceOnReload()
    {
        var code = Source("ActsEditorView.xaml.cs");
        var start = code.IndexOf("private void Tiles_Changed(", StringComparison.Ordinal);
        var end = code.IndexOf("private void ActCaption_Click(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var presentation = code[start..end];
        Assert.Contains("_tilesVisible = TilesToggle.IsChecked == true;", presentation);
        Assert.Contains("ApplyTilesVisibility();", presentation);
        Assert.Contains("var showTiles = _tilesVisible;", presentation);
        Assert.DoesNotContain("CompactToggle", code);
        Assert.DoesNotContain("CompactToggle", Source("ActsEditorView.xaml"));
        Assert.DoesNotContain("CompactToggle", Source("ContractActsWorkspace.xaml.cs"));
        Assert.Contains("ActSub.Visibility = bits.Count > 0 ?", code);
        Assert.Contains("TilesPanel.Visibility = showTiles ? Visibility.Visible : Visibility.Collapsed;", presentation);
        Assert.Contains("TotLine.Visibility = !showTiles && TotLine.Text.Length > 0", presentation);
        var totals = code.IndexOf("TotLine.Inlines.Clear();", StringComparison.Ordinal);
        Assert.True(totals >= 0);
        Assert.Contains("ApplyTilesVisibility();", code[totals..code.IndexOf("private static string FormatRate", totals, StringComparison.Ordinal)]);
        Assert.DoesNotContain("TotLine.Visibility = !_tilesVisible", code);
    }

    [Fact]
    public void TreeViewportCapDoesNotPersistAutomaticResize()
    {
        var layout = Source("ContractActsWorkspace.TreeLayout.cs");
        Assert.Contains("Math.Clamp(viewport - EditorWidthBudget, 180, 600)", layout);
        Assert.Contains("Math.Min(_uiSettings.KsTreeWidth, cap)", layout);
        Assert.Contains("LeftColumn.MaxWidth = open ? cap : 600;", layout);
        Assert.DoesNotContain("_uiSettings.Save()", layout);
        Assert.DoesNotContain("_uiSettings.KsTreeWidth =", layout);
        Assert.Contains("SizeChanged=\"ActsPage_SizeChanged\"", Source("ContractActsWorkspace.xaml"));
    }

    [Fact]
    public void NarrowTreeKeepsFullCaptionAndDoesNotReplaceItsSource()
    {
        Assert.Contains("SizeChanged=\"TreeWidth_Changed\"", Source("AllContractActsWindow.xaml"));
        Assert.Contains("Binding CompactRows", Source("AllContractActsWindow.xaml"));
        Assert.Contains("CompactRows = e.NewSize.Width < 250;", Source("AllContractActsWindow.Presentation.cs"));
        Assert.DoesNotContain("ItemsSource", Source("AllContractActsWindow.Presentation.cs"));
        Assert.Contains("Caption => $\"{TreeLabel} · {Details}\"", Source("AllContractActsWindow.xaml.cs"));
    }
}
