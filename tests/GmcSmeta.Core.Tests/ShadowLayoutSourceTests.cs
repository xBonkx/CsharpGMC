using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// SPACE-17: a DropShadowEffect is presentation chrome, never a layout margin.
/// Card styles keep their content padding and sibling gaps; only a popup/window
/// visual root reserves edge room for the shadow, because that root clips.
/// </summary>
public sealed class ShadowLayoutSourceTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return AppResourceSource.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    private static XElement Style(XDocument doc, string key) =>
        Assert.Single(doc.Descendants(W + "Style").Where(s => (string?)s.Attribute(X + "Key") == key));

    private static XElement Shadow(XElement host) => Assert.Single(host.Descendants(W + "DropShadowEffect"));

    private static void AssertShadow(XElement host, string blur, string depth, string opacity, string? direction = null)
    {
        var shadow = Shadow(host);
        Assert.Equal("#0F172A", (string?)shadow.Attribute("Color"));
        Assert.Equal(blur, (string?)shadow.Attribute("BlurRadius"));
        Assert.Equal(depth, (string?)shadow.Attribute("ShadowDepth"));
        Assert.Equal(opacity, (string?)shadow.Attribute("Opacity"));
        if (direction is not null) Assert.Equal(direction, (string?)shadow.Attribute("Direction"));
    }

    private static string? Value(XElement style, string property) =>
        (string?)style.Elements(W + "Setter").SingleOrDefault(s => (string?)s.Attribute("Property") == property)?.Attribute("Value");

    [Fact]
    public void CardsOwnTheirShadowWithoutReservingItAsLayout()
    {
        var tile = Style(XDocument.Parse(Source("Theme/TileAndFilterStyles.xaml")), "PythonTile");
        AssertShadow(tile, "18", "2", "0.06", "270");
        Assert.Null(Value(tile, "Margin"));
        Assert.Equal("{StaticResource LayoutTilePadding}", Value(tile, "Padding"));
        Assert.Equal("70", Value(tile, "MinHeight"));

        var director = Style(XDocument.Parse(Source("DirectorView.xaml")), "DirectorTableFrame");
        AssertShadow(director, "20", "2", "0.047", "270");
        Assert.Null(Value(director, "Margin"));
        Assert.Equal("0", Value(director, "Padding"));

        var main = XDocument.Parse(Source("MainWindow.xaml"));
        var objectTile = Style(main, "ObjectTileShadow");
        AssertShadow(objectTile, "18", "2", "0.063", "270");
        Assert.Null(Value(objectTile, "Margin"));

        var cardButton = Style(main, "DocumentCardButton");
        Assert.Equal("0,0,12,12", Value(cardButton, "Margin"));
        var cardBorder = cardButton.Descendants(W + "Border")
            .Single(b => (string?)b.Attribute(X + "Name") == "CardBorder");
        AssertShadow(cardBorder, "20", "2", "0.055", "270");
        Assert.Equal("{StaticResource LayoutCardPadding}", (string?)cardBorder.Attribute("Padding"));
        Assert.Null((string?)cardBorder.Attribute("Margin"));

        var procurement = XDocument.Parse(Source("ProcurementPane.xaml"));
        var popup = procurement.Descendants(W + "Border")
            .Single(b => b.Descendants(W + "DropShadowEffect").Any());
        AssertShadow(popup, "12", "3", "0.18", "270");
        Assert.Null(popup.Attribute("Margin"));
        Assert.Equal("320", (string?)popup.Attribute("Width"));
    }

    [Fact]
    public void OnlyPopupsAndTransparentWindowRootsReserveShadowRoom()
    {
        var menu = Style(XDocument.Parse(Source("Theme/MenuStyles.xaml")), "MenuPopupChrome");
        AssertShadow(menu, "18", "3", "0.18", "270");
        Assert.Equal("10,10,10,14", Value(menu, "Margin"));
        Assert.Equal("6", Value(menu, "Padding"));

        var combo = XDocument.Parse(Source("Theme/BaseControlStyles.xaml"));
        var dropdown = combo.Descendants(W + "Border")
            .Single(b => b.Descendants(W + "DropShadowEffect").Any());
        AssertShadow(dropdown, "14", "2", "0.16", "270");
        Assert.Equal("4,2,4,8", (string?)dropdown.Attribute("Margin"));
        Assert.Equal("4,4", (string?)Assert.Single(dropdown.Elements(W + "ScrollViewer")).Attribute("Margin"));

        var metrics = XDocument.Parse(Source("Theme/LayoutMetrics.xaml"));
        var inset = metrics.Root!.Elements().Single(e => (string?)e.Attribute(X + "Key") == "LayoutSectionDialogShadowInset");
        Assert.Equal("15", inset.Value);
        var dialogPadding = metrics.Root!.Elements().Single(e => (string?)e.Attribute(X + "Key") == "LayoutSectionDialogPadding");
        Assert.Equal("24", dialogPadding.Value);

        var dialog = XDocument.Parse(Source("DeletePositionsDialog.xaml"));
        Assert.Equal("True", (string?)dialog.Root!.Attribute("AllowsTransparency"));
        Assert.Equal("Transparent", (string?)dialog.Root!.Attribute("Background"));
        var chrome = dialog.Descendants(W + "Border")
            .Single(b => b.Descendants(W + "DropShadowEffect").Any());
        Assert.Equal("15", (string?)chrome.Attribute("Margin"));
        AssertShadow(chrome, "24", "7", "0.20");

        var sections = Source("EstimateView.Sections.cs");
        Assert.Contains("LayoutSectionDialogShadowInset", sections);
        Assert.Contains("BlurRadius = 24, ShadowDepth = 7, Opacity = 0.2", sections);
    }

    [Fact]
    public void NoCardStyleUsesAShadowSizedMargin()
    {
        foreach (var file in new[]
                 {
                     "Theme/TileAndFilterStyles.xaml", "Theme/BaseControlStyles.xaml", "Theme/MenuStyles.xaml",
                     "DirectorView.xaml", "MainWindow.xaml", "ProcurementPane.xaml", "DeletePositionsDialog.xaml"
                 })
        {
            var doc = XDocument.Parse(Source(file));
            foreach (var style in doc.Descendants(W + "Style").Where(s => s.Descendants(W + "DropShadowEffect").Any()))
            {
                var key = (string?)style.Attribute(X + "Key") ?? "(implicit)";
                var margin = Value(style, "Margin");
                if (key is "MenuPopupChrome" or "DocumentCardButton")
                {
                    Assert.Equal(key == "MenuPopupChrome" ? "10,10,10,14" : "0,0,12,12", margin);
                    continue;
                }
                Assert.True(margin is null or "0",
                    $"{file}: the shadowed style {key} must not reserve its shadow as margin ({margin}).");
            }
        }
    }
}
