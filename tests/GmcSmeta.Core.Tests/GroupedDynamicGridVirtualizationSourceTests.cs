using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class GroupedDynamicGridVirtualizationSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, file));
    }

    [Theory]
    [InlineData("ProcurementPane.xaml", "BuyGrid")]
    [InlineData("ShipmentsPane.xaml", "LinesGrid")]
    public void GroupedGridRetainsVirtualizationAndGroupTemplate(string file, string name)
    {
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = Assert.Single(XDocument.Parse(Source("src/GmcSmeta.App/" + file))
            .Descendants(p + "DataGrid").Where(e => (string?)e.Attribute(x + "Name") == name));
        foreach (var flag in new[] { "EnableRowVirtualization", "EnableColumnVirtualization",
            "VirtualizingPanel.IsVirtualizing", "VirtualizingPanel.IsVirtualizingWhenGrouping",
            "ScrollViewer.CanContentScroll" })
            Assert.Equal("True", (string?)grid.Attribute(flag));
        Assert.Equal("Recycling", (string?)grid.Attribute("VirtualizingPanel.VirtualizationMode"));
        Assert.NotEmpty(grid.Descendants(p + "ItemsPresenter"));
        var host = grid.Parent!;
        var index = int.Parse((string)grid.Attribute("Grid.Row")!);
        Assert.Equal("*", (string?)host.Element(p + "Grid.RowDefinitions")!.Elements().ElementAt(index).Attribute("Height"));
    }

    [Theory]
    [InlineData("grid")]
    [InlineData("table")]
    public void SpecPreviewAndHistoryHaveExplicitRecyclingWithoutChangingColumns(string name)
    {
        var source = Source("src/GmcSmeta.App/EstimateView.SpecUpdate.cs");
        var start = source.IndexOf("var " + name + " = new DataGrid", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf(name + ".Columns.Add(", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var setup = source[start..end];
        Assert.Contains("EnableRowVirtualization = true", setup);
        Assert.Contains("EnableColumnVirtualization = true", setup);
        Assert.Contains("VirtualizingPanel.SetIsVirtualizing(" + name + ", true)", setup);
        Assert.Contains("VirtualizingPanel.SetVirtualizationMode(" + name + ", VirtualizationMode.Recycling)", setup);
        Assert.Contains("ScrollViewer.SetCanContentScroll(" + name + ", true)", setup);
        Assert.DoesNotContain("StyleTable", setup);
    }
}
