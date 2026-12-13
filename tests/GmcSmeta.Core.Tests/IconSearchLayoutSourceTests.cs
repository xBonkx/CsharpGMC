using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class IconSearchLayoutSourceTests
{
    private static XDocument Load(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return AppResourceSource.Load(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void IconSearchReservesSpaceOnceAndCentersUnclippedTextHost()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var style = Load("App.xaml").Descendants(p + "Style")
            .Single(e => (string?)e.Attribute(x + "Key") == "PythonIconSearch");
        Assert.Contains(style.Elements(p + "Setter"), e =>
            (string?)e.Attribute("Property") == "Padding" && (string?)e.Attribute("Value") == "0");
        var host = style.Descendants(p + "ScrollViewer")
            .Single(e => (string?)e.Attribute(x + "Name") == "PART_ContentHost");
        Assert.Equal("30,0,32,0", (string?)host.Attribute("Margin"));
        Assert.Equal("Center", (string?)host.Attribute("VerticalAlignment"));
        Assert.Null(host.Attribute("Height"));
        Assert.Null(host.Parent!.Attribute("Padding"));
    }

    [Theory]
    [InlineData("EstimateView.xaml", "EstimateSearch")]
    [InlineData("EstimateSummaryPanel.xaml", "SummarySearch")]
    [InlineData("EstimateMaterialsPanel.xaml", "MaterialsSearch")]
    public void DocumentSearchUsesSingleOptInChrome(string file, string name)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace local = "clr-namespace:GmcSmeta.App";
        var input = Load(file).Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
        Assert.Equal("True", (string?)input.Attribute(local + "GridSearchChrome.Enabled"));
        Assert.Single(input.Parent!.Elements());
        var style = Load("App.xaml").Descendants(p + "Style")
            .Single(e => (string?)e.Attribute(x + "Key") == "PythonIconSearch");
        var chrome = style.Descendants(p + "Grid").Single(e => (string?)e.Attribute(x + "Name") == "SearchChrome");
        Assert.Equal("Collapsed", (string?)chrome.Attribute("Visibility"));
        var icon = Assert.Single(chrome.Descendants(p + "Viewbox"));
        Assert.Equal("{StaticResource LayoutSmallSearchIcon}", (string?)icon.Attribute("Style"));
        Assert.Equal("False", (string?)icon.Attribute("IsHitTestVisible"));
        var clear = Assert.Single(chrome.Descendants(p + "Button"));
        Assert.Equal("26", (string?)clear.Attribute("Width"));
        Assert.Equal("26", (string?)clear.Attribute("Height"));
        Assert.NotNull(clear.Attribute(local + "GridSearchChrome.ClearTarget"));
        Assert.Contains(style.Descendants(p + "Trigger"), e =>
            (string?)e.Attribute("Property") == "local:GridSearchChrome.Enabled" &&
            (string?)e.Attribute("Value") == "True");
    }

    [Theory]
    [InlineData("EstimateView.xaml", "EstimateSearch")]
    [InlineData("EstimateSummaryPanel.xaml", "SummarySearch")]
    [InlineData("EstimateMaterialsPanel.xaml", "MaterialsSearch")]
    [InlineData("ProcurementPane.xaml", "ProcurementSearchBox")]
    [InlineData("ShipmentsPane.xaml", "RowSearch")]
    public void DocumentSearchUsesAdaptiveIconTemplate(string file, string name)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var input = Load(file).Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
        Assert.Equal("{StaticResource PythonIconSearch}", (string?)input.Attribute("Style"));
        Assert.Null(input.Attribute("Padding"));
        Assert.Null(input.Attribute("Height"));
        Assert.Null(input.Parent!.Attribute("Height"));
    }
}
