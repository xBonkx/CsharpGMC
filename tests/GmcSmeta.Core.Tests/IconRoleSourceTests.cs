using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

/// <summary>ICON-07/11/12/13: icon roles, colour inheritance and no text pseudo-icons on actions.</summary>
public sealed class IconRoleSourceTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string AppPath(params string[] parts)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine([root!.FullName, "src", "GmcSmeta.App", .. parts]);
    }

    [Fact]
    public void EveryLeadingSearchIconUsesTheSixteenDipRole()
    {
        // QLineEdit leading action: QStyle PM_SmallIconSize = 16 DIP on the Python reference.
        var files = Directory.GetFiles(AppPath(), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Theme{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).ToList();
        var checkedIcons = 0;
        foreach (var file in files)
        {
            foreach (var viewbox in XDocument.Load(file).Descendants(W + "Viewbox")
                         .Where(v => v.Descendants(W + "Path").Any(p => (string?)p.Attribute("Data") == "{StaticResource GlyphSearch}")))
            {
                checkedIcons++;
                var style = (string?)viewbox.Attribute("Style");
                var width = (string?)viewbox.Attribute("Width");
                Assert.True(style == "{StaticResource LayoutSmallSearchIcon}" ? width is null : width == "16",
                    $"{Path.GetFileName(file)}: search icon {style ?? width}");
            }
        }
        // Opt-in search fields now share a single icon in the theme, not a local Viewbox.
        XNamespace local = "clr-namespace:GmcSmeta.App";
        var sharedConsumers = files.Sum(file => XDocument.Load(file).Descendants(W + "TextBox")
            .Count(e => (string?)e.Attribute(local + "GridSearchChrome.Enabled") == "True"));
        Assert.True(sharedConsumers >= 3);
        var sharedIcon = XDocument.Load(AppPath("Theme", "ActionStyles.xaml")).Descendants(W + "Viewbox")
            .Single(v => v.Descendants(W + "Path").Any(p => (string?)p.Attribute("Data") == "{StaticResource GlyphSearch}"));
        Assert.Equal("{StaticResource LayoutSmallSearchIcon}", (string?)sharedIcon.Attribute("Style"));
        Assert.True(checkedIcons + sharedConsumers >= 15, "Expected the leading search icons of the windows and panes.");
        var metrics = XDocument.Load(AppPath("Theme", "LayoutMetrics.xaml"));
        var role = metrics.Descendants().Single(e => (string?)e.Attribute(X + "Key") == "LayoutSmallSearchIcon");
        Assert.Equal("16", (string?)role.Elements(W + "Setter").Single(e => (string?)e.Attribute("Property") == "Width").Attribute("Value"));
    }

    [Fact]
    public void SharedIconTemplatesInheritColourAndKeepTheirDocumentedSizes()
    {
        var icons = XDocument.Load(AppPath("Theme", "ToolbarIcons.xaml"));
        var templates = icons.Descendants(W + "DataTemplate")
            .Where(t => ((string?)t.Attribute(X + "Key"))!.StartsWith("Icon", StringComparison.Ordinal)).ToList();
        Assert.Equal(templates.Count, templates.Select(t => (string?)t.Attribute(X + "Key")).Distinct().Count());
        Assert.True(templates.Count >= 40);
        foreach (var template in templates)
        {
            var key = (string)template.Attribute(X + "Key")!;
            var viewbox = template.Descendants(W + "Viewbox").Single();
            var expected = key == "IconLabelMenu" ? "20" : key == "IconOnlyX" ? "14" : key == "IconOnlyChevronDown" ? "12" : "18";
            Assert.Equal(expected, (string?)viewbox.Attribute("Width"));
            Assert.Equal(expected, (string?)viewbox.Attribute("Height"));
            // the glyph is painted with the colour of its own button, chip or menu item
            foreach (var path in template.Descendants(W + "Path"))
                Assert.Equal("{Binding Foreground, RelativeSource={RelativeSource AncestorType={x:Type ContentControl}}}",
                    (string?)path.Attribute("Stroke"));
        }
    }

    [Fact]
    public void CostSummaryActionsAndFiltersCarryTheirGlyphs()
    {
        foreach (var (file, name, glyph) in new[] {
                     ("EstimateMaterialsPanel.xaml", "MaterialsNoCostToggle", "Alert"),
                     ("EstimateMaterialsPanel.xaml", "MaterialsNoPriceToggle", "Alert"),
                     ("EstimateSummaryPanel.xaml", "SummaryMissingToggle", "Alert"),
                     ("EstimateSummaryPanel.xaml", "SummaryMissingArrow", "ChevronDown") })
        {
            var pane = XDocument.Load(AppPath(file));
            var chip = Assert.Single(pane.Descendants().Where(e => (string?)e.Attribute(X + "Name") == name));
            Assert.Contains(chip.Descendants(W + "Path"), e => (string?)e.Attribute("Data") == "{StaticResource Glyph" + glyph + "}");
        }
    }

    [Fact]
    public void StageBatchRemoveUsesTheVectorGlyphOfTheReference()
    {
        var source = File.ReadAllText(AppPath("EstimateView.InlineStages.Batch.cs"));
        // stage_mode.py:382 button("Убрать из этапов", "x")
        Assert.DoesNotContain("✕ Убрать", source);
        Assert.Contains("Content = \"Убрать из этапов\",", source);
        Assert.Contains("FindResource(\"IconLabelX\")", source);
    }
}
