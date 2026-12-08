using System.Globalization;
using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// FONT-13: the toolbar, chip, tree and menu surfaces centre the icon and its
/// caption on one vertical axis and never shift text with a negative Margin.
/// SPACE-02: page, embedded page, dialog, form, card, toolbar, table cell and
/// form inset each own a separate semantic metric; equal numbers are not merged
/// into one role.
/// </summary>
public sealed class TextAndIconBaselineSourceTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument Load(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return XDocument.Load(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void SharedToolbarIconTemplatesCentreGlyphAndCaption()
    {
        var templates = Load("Theme/ToolbarIcons.xaml").Descendants(W + "DataTemplate")
            .Where(e => ((string?)e.Attribute(X + "Key"))?.StartsWith("IconLabel", StringComparison.Ordinal) == true)
            .ToArray();
        Assert.True(templates.Length >= 30, $"Expected the shared IconLabel templates, found {templates.Length}.");
        foreach (var template in templates)
        {
            var key = (string)template.Attribute(X + "Key")!;
            var glyph = Assert.Single(template.Descendants(W + "Viewbox"));
            var caption = Assert.Single(template.Descendants(W + "TextBlock"));
            Assert.Equal("Center", (string?)glyph.Attribute("VerticalAlignment"));
            Assert.Equal("Center", (string?)caption.Attribute("VerticalAlignment"));
            AssertNoNegativeOffsets(key, template);
        }
    }

    [Theory]
    [InlineData("YearNavigationTemplate")]
    [InlineData("ObjectNavigationTemplate")]
    public void NavigationTemplatesCentreGlyphAndCaption(string key)
    {
        var template = Assert.Single(Load("MainWindow.xaml").Descendants(W + "DataTemplate")
            .Where(e => (string?)e.Attribute(X + "Key") == key));
        var glyph = Assert.Single(template.Descendants(W + "Viewbox"));
        var caption = Assert.Single(template.Descendants(W + "TextBlock"));
        Assert.Equal("Center", (string?)glyph.Attribute("VerticalAlignment"));
        Assert.Equal("Center", (string?)caption.Attribute("VerticalAlignment"));
        AssertNoNegativeOffsets(key, template);
    }

    [Fact]
    public void MenuItemTemplateCentresEveryCell()
    {
        var style = Assert.Single(Load("Theme/MenuStyles.xaml").Descendants(W + "Style")
            .Where(e => (string?)e.Attribute("TargetType") == "MenuItem"));
        foreach (var name in new[] { "CheckGlyph", "IconHost", "HeaderHost", "ShortcutText", "ArrowGlyph" })
        {
            var element = Assert.Single(style.Descendants().Where(e => (string?)e.Attribute(X + "Name") == name));
            Assert.Equal("Center", (string?)element.Attribute("VerticalAlignment"));
        }
        AssertNoNegativeOffsets("MenuItem", style);
    }

    [Fact]
    public void HeaderChipsCentreCaptionAndGlyph()
    {
        var doc = Load("EstimateView.xaml");
        var chips = doc.Descendants(W + "Border")
            .Where(e => (string?)e.Attribute("Padding") == "{StaticResource LayoutHeaderChipPadding}")
            .ToArray();
        Assert.True(chips.Length >= 4, $"Expected the header chips, found {chips.Length}.");
        foreach (var chip in chips)
        {
            var name = (string?)chip.Attribute(X + "Name") ?? "chip";
            Assert.Equal("Center", (string?)chip.Attribute("VerticalAlignment"));
            foreach (var text in chip.Descendants(W + "TextBlock"))
                Assert.Equal("Center", (string?)text.Attribute("VerticalAlignment"));
            foreach (var glyph in chip.Descendants(W + "Viewbox"))
                Assert.Equal("Center", (string?)glyph.Attribute("VerticalAlignment"));
            AssertNoNegativeOffsets(name, chip);
        }
    }

    [Fact]
    public void SemanticMetricsKeepOneRolePerSurface()
    {
        var metrics = Load("Theme/LayoutMetrics.xaml");
        var expected = new Dictionary<string, string>
        {
            ["LayoutPageMargin"] = "24,18,24,14",
            ["LayoutEmbeddedPageMargin"] = "24,6,24,14",
            ["LayoutDialogMargin"] = "22,18,22,16",
            ["LayoutFormDialogMargin"] = "22,18,22,18",
            ["LayoutCardPadding"] = "18,14,18,14",
            ["LayoutToolbarPadding"] = "10,4,10,4",
            ["LayoutCellPadding"] = "4,3,4,3",
            ["LayoutFormFieldMargin"] = "0,0,0,9",
            ["LayoutFormScrollInset"] = "12",
        };
        foreach (var (key, value) in expected)
        {
            var resource = Assert.Single(metrics.Descendants().Where(e => (string?)e.Attribute(X + "Key") == key));
            Assert.Equal(value, resource.Value);
        }

        // A page, an embedded page, a dialog, a card, a toolbar, a table cell and a form
        // inset are different surfaces; the roles must not be aliases of one another.
        Assert.NotEqual(expected["LayoutPageMargin"], expected["LayoutEmbeddedPageMargin"]);
        Assert.NotEqual(expected["LayoutCardPadding"], expected["LayoutCellPadding"]);
        Assert.NotEqual(expected["LayoutDialogMargin"], expected["LayoutFormDialogMargin"]);
        Assert.NotEqual(expected["LayoutToolbarPadding"], expected["LayoutCellPadding"]);

        Assert.Equal("{StaticResource LayoutPageMargin}", (string?)Load("MainWindow.xaml")
            .Descendants().Single(e => (string?)e.Attribute(X + "Name") == "ObjectPage").Attribute("Margin"));
        foreach (var page in new[] { "EstimateView.xaml", "ContractActsWorkspace.xaml", "EstimateTotalsPanel.xaml" })
            Assert.Contains("Margin=\"{StaticResource LayoutEmbeddedPageMargin}\"", Load(page).ToString());
        Assert.Contains("{StaticResource LayoutCellPadding}", Load("Theme/GridAndTabStyles.xaml").ToString());
        Assert.Contains("{StaticResource LayoutToolbarPadding}", Load("Theme/ActionStyles.xaml").ToString());
        Assert.Contains("Padding=\"{StaticResource LayoutCardPadding}\"", Load("MainWindow.xaml").ToString());
        Assert.Contains("{StaticResource LayoutFormFieldMargin}", Load("ContractDialog.xaml").ToString());
        Assert.Contains("{StaticResource LayoutFormScrollInset}", Load("KsRequisitesWindow.xaml").ToString());

        // A window is a dialog surface: it never borrows the page or cell inset.
        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(RepoRoot(), "src", "GmcSmeta.App"), "*.xaml", SearchOption.AllDirectories))
        {
            var doc = XDocument.Load(file);
            if (doc.Root?.Name != W + "Window") continue;
            var margin = (string?)doc.Root.Attribute("Margin");
            Assert.False(margin is "{StaticResource LayoutPageMargin}" or "{StaticResource LayoutEmbeddedPageMargin}"
                    or "{StaticResource LayoutCellPadding}" or "{StaticResource LayoutToolbarPadding}",
                $"{Path.GetFileName(file)} uses the {margin} role instead of its own dialog metric.");
        }
    }

    private static void AssertNoNegativeOffsets(string surface, XElement element)
    {
        foreach (var descendant in element.DescendantsAndSelf())
        {
            foreach (var attribute in new[] { "Margin", "Padding" })
            {
                var raw = (string?)descendant.Attribute(attribute);
                if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("{", StringComparison.Ordinal)) continue;
                foreach (var part in raw.Split(',', StringSplitOptions.TrimEntries))
                {
                    Assert.True(double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value),
                        $"{surface}: unexpected {attribute} value {raw}.");
                    Assert.True(value >= 0, $"{surface}: {attribute}={raw} shifts the content with a negative offset.");
                }
            }
        }
    }

    private static string RepoRoot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return root!.FullName;
    }
}
