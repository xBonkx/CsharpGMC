using System.Xml.Linq;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SidebarAgreementSourceTests
{
    [Theory]
    [InlineData(NavigationMode.Contracts, "Новый договор", "Поиск договора")]
    [InlineData(NavigationMode.Kp, "Новое КП", "Поиск КП")]
    [InlineData(NavigationMode.Archive, "Новый договор", "Поиск в архиве")]
    public void CreationAndSearchCaptionsFollowNavigationMode(NavigationMode mode, string create, string search)
    {
        var captions = NavigationModeCaptions.For(mode);
        Assert.Equal(create, captions.Create);
        Assert.Equal(search, captions.Search);
        if (mode == NavigationMode.Kp)
            Assert.DoesNotContain("договор", captions.EmptyHeading + captions.EmptyHint + captions.CreateHint);
    }

    [Fact]
    public void SidebarSearchHasOneInsetAndNoFixedHeightOrLongPlaceholder()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var markup = XDocument.Load(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "MainWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var search = markup.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "ObjectSearch");
        Assert.Null(search.Attribute("Height"));
        Assert.Null(search.Attribute("Padding"));
        Assert.Equal("{StaticResource SidebarSearch}", (string?)search.Attribute("Style"));
        Assert.Contains("Ctrl+P", (string?)search.Attribute("ToolTip"));
        var style = markup.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "SidebarSearch");
        var host = style.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "PART_ContentHost");
        Assert.Equal("Center", (string?)host.Attribute("VerticalAlignment"));
        Assert.Equal("36,0,32,0", (string?)host.Attribute("Margin"));
        Assert.Contains(markup.Descendants(), e => (string?)e.Attribute("Text") == "Поиск договора…");
        Assert.Contains(markup.Descendants(), e => (string?)e.Attribute(x + "Name") == "NewObjectButton" &&
            (string?)e.Attribute("Content") == "Новый договор");
        Assert.Contains(markup.Descendants(), e => (string?)e.Attribute(x + "Name") == "EmptyNewObjectButton");
        var app = Path.Combine(root.FullName, "src", "GmcSmeta.App");
        var navigation = File.ReadAllText(Path.Combine(app, "MainWindow.NavigationTree.cs"));
        Assert.Contains("private void RefreshNavigation()", navigation);
        Assert.Contains("UpdateNavigationCaptions();", navigation);
        var captions = File.ReadAllText(Path.Combine(app, "MainWindow.NavigationCaptions.cs"));
        Assert.Contains("NewObjectButton.Content = EmptyNewObjectButton.Content = captions.Create;", captions);
    }

    [Fact]
    public void NavigationChromeKeepsFullWidthSelectionAndStableIndent()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var view = XDocument.Load(Path.Combine(app, "MainWindow.xaml"));
        XElement Named(string name) => Assert.Single(view.Descendants().Where(e => (string?)e.Attribute(x + "Name") == name));
        XElement Key(string name) => Assert.Single(view.Descendants().Where(e => (string?)e.Attribute(x + "Key") == name));
        var row = Named("HeaderBorder");
        var mark = Named("SelectionMark");
        Assert.Same(row.Parent, mark.Parent);
        Assert.Equal("3", (string?)row.Attribute("Grid.ColumnSpan"));
        var columns = row.Parent!.Element(w + "Grid.ColumnDefinitions")!.Elements().ToList();
        // Python ::item:selected: the item box starts after the 16-DIP branch column of its level;
        // the 3-DIP border (the bar) is drawn there, the background covers the whole row.
        Assert.Equal("{Binding Padding.Left, RelativeSource={RelativeSource TemplatedParent}}", (string?)columns[0].Attribute("Width"));
        Assert.Equal("16", (string?)columns[1].Attribute("Width"));
        Assert.Equal("2", (string?)mark.Attribute("Grid.Column"));
        Assert.Equal("Stretch", (string?)row.Attribute("HorizontalAlignment"));
        Assert.Equal("33", (string?)row.Attribute("MinHeight"));
        Assert.Equal("3", (string?)mark.Attribute("Width"));
        // A 3-DIP strip of the 33-DIP item box with both ends cut by the radius 6.
        Assert.Equal("M0,6 A6,6 0 0 1 3,0.8 L3,32.2 A6,6 0 0 1 0,27 Z", (string?)mark.Attribute("Data"));
        Assert.Equal("#2563EB", (string?)mark.Attribute("Fill"));
        Assert.Equal("Stretch", (string?)mark.Attribute("VerticalAlignment"));
        Assert.Equal("False", (string?)mark.Attribute("IsHitTestVisible"));
        // The expander is shorter than a row: it can never add to the 33-DIP item height.
        var expander = Key("NavigationExpander");
        Assert.Equal("16", (string?)Assert.Single(expander.Descendants(w + "Border")).Attribute("Width"));
        Assert.Equal("17", (string?)Assert.Single(expander.Descendants(w + "Border")).Attribute("Height"));
        var tree = Named("NavigationTree");
        Assert.Equal("Stretch", (string?)tree.Attribute("HorizontalContentAlignment"));
        Assert.Equal("Disabled", (string?)tree.Attribute("ScrollViewer.HorizontalScrollBarVisibility"));
        var style = view.Descendants(w + "Style").Single(e => (string?)e.Attribute("TargetType") == "TreeViewItem");
        var selected = Assert.Single(style.Descendants(w + "Trigger").Where(e => (string?)e.Attribute("Property") == "IsSelected"));
        Assert.Contains(selected.Elements(w + "Setter"), e => (string?)e.Attribute("TargetName") == "HeaderBorder" &&
            (string?)e.Attribute("Value") == "#E8F0FE");
        Assert.Contains(selected.Elements(w + "Setter"), e => (string?)e.Attribute("Property") == "Foreground" &&
            (string?)e.Attribute("Value") == "#1E40AF");
        // Python keeps the weight of a selected row (a document stays 400: its delegate paints the name).
        Assert.DoesNotContain(selected.Elements(w + "Setter"), e => (string?)e.Attribute("Property") == "TextElement.FontWeight");
        // Measured Qt NavDelegate: the icon is 7 DIP right of the item start and the text 3 DIP after it.
        Assert.Equal("7,0,0,0", (string?)Named("PART_Header").Attribute("Margin"));
        var doc = Key("DocumentNavigationTemplate");
        Assert.Contains(doc.Descendants(w + "TextBlock"), e => (string?)e.Attribute("Text") == "{Binding DisplayName}" &&
            (string?)e.Attribute("TextTrimming") == "CharacterEllipsis" && (string?)e.Attribute("Margin") == "5,0,5,0");
        Assert.Equal("17", (string?)Named("PhaseBadge").Attribute("MinWidth"));
        Assert.Equal("17", (string?)Named("PhaseBadge").Attribute("MinHeight"));
        Assert.Null(Named("PhaseBadge").Attribute("Width"));
        Assert.Null(Named("PhaseBadge").Attribute("Height"));
        XNamespace local = "clr-namespace:GmcSmeta.App";
        var badgeText = Assert.Single(Named("PhaseBadge").Elements(local + "PhaseBadgeText"));
        Assert.Equal("{Binding Document.PhaseNumber}", (string?)badgeText.Attribute("Text"));
        Assert.Equal("Stretch", (string?)badgeText.Attribute("HorizontalAlignment"));
        Assert.Equal("Stretch", (string?)badgeText.Attribute("VerticalAlignment"));
        Assert.Equal("False", (string?)badgeText.Attribute("IsHitTestVisible"));
        var badgeRenderer = File.ReadAllText(Path.Combine(app, "PhaseBadgeText.cs"));
        Assert.Contains("text.BuildGeometry(new Point()).Bounds", badgeRenderer);
        Assert.Contains("(RenderSize.Width - ink.Width) / 2 - ink.X", badgeRenderer);
        Assert.Contains("(RenderSize.Height - ink.Height) / 2 - ink.Y", badgeRenderer);
        Assert.Contains("VisualTreeHelper.GetDpi(this).PixelsPerDip", badgeRenderer);
        Assert.Contains("drawingContext.DrawGeometry(Foreground, null, geometry)", badgeRenderer);
        Assert.Equal("Normal", (string?)badgeText.Attribute("FontStyle"));
        var hiddenBadge = Assert.Single(doc.Elements(w + "DataTemplate.Triggers").Elements(w + "DataTrigger")
            .Where(e => (string?)e.Attribute("Value") == ""));
        Assert.Contains(hiddenBadge.Elements(w + "Setter"), e => (string?)e.Attribute("TargetName") == "PhaseBadge" &&
            (string?)e.Attribute("Value") == "Collapsed");
        // Without a badge the name keeps the Python dw+14 room: 10 DIP before the date.
        Assert.Contains(hiddenBadge.Elements(w + "Setter"), e => (string?)e.Attribute("TargetName") == "DocumentName" &&
            (string?)e.Attribute("Value") == "5,0,10,0");
        Assert.Equal("0,0,10,0", (string?)Named("PhaseBadge").Attribute("Margin"));
        // QCommonStyle: the year/object text is drawn 3 DIP inside its text rectangle on both sides.
        foreach (var key in new[] { "YearNavigationTemplate", "ObjectNavigationTemplate" })
            Assert.Equal("3,0,3,0", (string?)Assert.Single(Key(key).Descendants(w + "TextBlock")).Attribute("Margin"));
        var date = Assert.Single(doc.Descendants(w + "TextBlock").Where(e => (string?)e.Attribute("Text") == "{Binding Document.NavigationDate}"));
        Assert.Equal("76", (string?)date.Attribute("MaxWidth"));
        Assert.Equal("{Binding Document.NavigationDate, Converter={StaticResource NonBlankToolTip}}", (string?)date.Attribute("ToolTip"));
        var source = File.ReadAllText(Path.Combine(app, "MainWindow.xaml.cs"));
        // Qt ::item padding 7px over a 19px line: every navigation row is 33 DIP high.
        Assert.Contains("new(16 * Math.Max(0, depth), 8, 4, 8)", source);
        var navigationTree = File.ReadAllText(Path.Combine(app, "MainWindow.NavigationTree.cs"));
        Assert.Contains("FontWeight = FontWeights.SemiBold", navigationTree);
        Assert.Contains("FontStyle = header.IsItalic ? FontStyles.Italic : FontStyles.Normal", navigationTree);
        var metrics = XDocument.Load(Path.Combine(app, "Theme", "LayoutMetrics.xaml"));
        var icon = Assert.Single(metrics.Descendants(w + "Style").Where(e => (string?)e.Attribute(x + "Key") == "LayoutNavigationIcon"));
        foreach (var dimension in new[] { "Width", "Height" })
            Assert.Contains(icon.Elements(w + "Setter"), e => (string?)e.Attribute("Property") == dimension &&
                (string?)e.Attribute("Value") == "17");
    }

    [Fact]
    public void SidebarIconsUseOriginalCanvasAndDocumentRoles()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var view = XDocument.Load(Path.Combine(app, "MainWindow.xaml"));
        XElement Named(string name) => Assert.Single(view.Descendants().Where(e => (string?)e.Attribute(x + "Name") == name));
        XElement Key(string name) => Assert.Single(view.Descendants().Where(e => (string?)e.Attribute(x + "Key") == name));
        foreach (var (name, size, glyph) in new[] { ("SidebarBrandButton", "28", "Layers"), ("SidebarCollapseButton", "18", "ChevronLeft"), ("MainMenuItem", "20", "Menu") })
        {
            var control = Named(name);
            var icon = Assert.Single(control.Descendants(w + "Viewbox"));
            Assert.Equal(size, (string?)icon.Attribute("Width"));
            Assert.Equal(size, (string?)icon.Attribute("Height"));
            var canvas = Assert.Single(icon.Descendants(w + "Canvas"));
            Assert.Equal("24", (string?)canvas.Attribute("Width"));
            Assert.Equal("24", (string?)canvas.Attribute("Height"));
            Assert.Equal("{StaticResource Glyph" + glyph + "}", (string?)Assert.Single(canvas.Descendants(w + "Path")).Attribute("Data"));
        }
        Assert.Null(Named("SidebarBrandButton").Attribute("VerticalAlignment"));
        Assert.Equal("Center", (string?)Named("SidebarCollapseButton").Attribute("VerticalAlignment"));
        Assert.Equal("#D0D7E2", (string?)Named("SidebarImportButton").Attribute("BorderBrush"));
        Assert.Equal("{StaticResource IconLabelUpload}", (string?)Named("SidebarImportButton").Attribute("ContentTemplate"));
        // Measured in the Python application: QToolButton 39x33 with 10 between the brand row items,
        // the home button 32 high at the top of the 33-DIP row.
        foreach (var key in new[] { "SidebarIconButton", "SidebarMenuHeader" })
        {
            var setters = Key(key).Elements(w + "Setter").ToList();
            Assert.Contains(setters, s => (string?)s.Attribute("Property") == "Width" && (string?)s.Attribute("Value") == "39");
            Assert.Contains(setters, s => (string?)s.Attribute("Property") == "Height" && (string?)s.Attribute("Value") == "33");
        }
        Assert.Equal("10,0,10,0", (string?)Named("MainMenuItem").Parent!.Attribute("Margin"));
        var home = Key("SidebarHomeButton").Elements(w + "Setter").ToList();
        Assert.Contains(home, s => (string?)s.Attribute("Property") == "Height" && (string?)s.Attribute("Value") == "32");
        Assert.Contains(home, s => (string?)s.Attribute("Property") == "VerticalAlignment" && (string?)s.Attribute("Value") == "Top");
        Assert.Equal("0", (string?)Assert.Single(Key("SidebarHomeButton").Descendants(w + "Border")).Attribute("BorderThickness"));
        Assert.Equal("0,0,4,0", (string?)Assert.Single(Named("SidebarBrandButton").Descendants(w + "Viewbox")).Attribute("Margin"));
        // QLineEdit#Search: 33 high, its 16-DIP glyph 7 DIP inside, the text 37 DIP from the field edge.
        var searchStyle = Key("SidebarSearch").Elements(w + "Setter").ToList();
        Assert.Contains(searchStyle, s => (string?)s.Attribute("Property") == "MinHeight" && (string?)s.Attribute("Value") == "33");
        Assert.Equal("36,0,32,0", (string?)Named("PART_ContentHost").Attribute("Margin"));
        Assert.Equal("37,0,33,0", (string?)Named("NavigationSearchPlaceholder").Attribute("Margin"));
        // SegTrack: 32-DIP segments, the weights 11/7/8 with 2-DIP spacing (110/70/80 at 272).
        var track = Named("ContractsMode").Parent!.Parent!;
        Assert.Equal("3", (string?)track.Attribute("Padding"));
        Assert.Equal(new[] { "14*", "9*", "10*" }, track.Element(w + "Grid")!.Element(w + "Grid.ColumnDefinitions")!.Elements()
            .Select(e => (string?)e.Attribute("Width")));
        Assert.Contains(Key("SidebarSegment").Elements(w + "Setter"), s => (string?)s.Attribute("Property") == "MinHeight" &&
            (string?)s.Attribute("Value") == "32");
        foreach (var (name, glyph) in new[] { ("YearNavigationTemplate", "History"), ("ObjectNavigationTemplate", "Folder"), ("DocumentNavigationTemplate", "File") })
        {
            var canvas = Assert.Single(Key(name).Descendants(w + "Canvas"));
            Assert.Equal("24", (string?)canvas.Attribute("Width"));
            Assert.Equal("24", (string?)canvas.Attribute("Height"));
            Assert.Equal("{StaticResource Glyph" + glyph + "}", (string?)Assert.Single(canvas.Descendants(w + "Path")).Attribute("Data"));
        }
        var document = Key("DocumentNavigationTemplate");
        foreach (var (role, glyph, color) in new[] { ("Stage", "Stage", "#2563EB"), ("Remainder", "Stage", "#64748B"), ("Parent", "Layers", "#2563EB") })
        {
            var trigger = Assert.Single(document.Descendants(w + "DataTrigger").Where(e => (string?)e.Attribute("Value") == role));
            Assert.Contains(trigger.Elements(w + "Setter"), e => (string?)e.Attribute("Property") == "Data" &&
                (string?)e.Attribute("Value") == "{StaticResource Glyph" + glyph + "}");
            Assert.Contains(trigger.Elements(w + "Setter"), e => (string?)e.Attribute("Property") == "Stroke" &&
                (string?)e.Attribute("Value") == color);
        }
        var icons = XDocument.Load(Path.Combine(app, "Theme", "ToolbarIcons.xaml"));
        string? Geometry(string glyph) => (string?)icons.Descendants(w + "PathGeometry")
            .Single(e => (string?)e.Attribute(x + "Key") == "Glyph" + glyph).Attribute("Figures");
        Assert.Equal("M12 3 3 8l9 5 9-5z M3 13l9 5 9-5", Geometry("Layers"));
        Assert.Equal("M6 4v8a3 3 0 0 0 3 3h10 M15 11l4 4-4 4", Geometry("Stage"));
        Assert.Equal("M11 6l-6 6 6 6M19 6l-6 6 6 6", Geometry("ChevronLeft"));
        Assert.Equal("M4 6h16M4 12h16M4 18h16", Geometry("Menu"));
        var search = Named("ObjectSearch");
        var searchGlyph = Assert.Single(search.Parent!.Elements(w + "Viewbox"));
        Assert.Equal("False", (string?)searchGlyph.Attribute("IsHitTestVisible"));
        Assert.Equal("7,0,0,0", (string?)searchGlyph.Attribute("Margin"));
        // the size comes from LayoutSmallSearchIcon, not from a local value (ICON-07)
        Assert.Null(searchGlyph.Attribute("Width"));
        Assert.Equal(16d, SharedSmallSearchIconSize(app));
        Assert.Equal("{StaticResource GlyphSearch}", (string?)Assert.Single(searchGlyph.Descendants(w + "Path")).Attribute("Data"));
    }

    private static double SharedSmallSearchIconSize(string app)
    {
        var metrics = XDocument.Load(Path.Combine(app, "Theme", "LayoutMetrics.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var style = metrics.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "LayoutSmallSearchIcon");
        return (double)style.Elements().Single(e => (string?)e.Attribute("Property") == "Width").Attribute("Value");
    }
}
