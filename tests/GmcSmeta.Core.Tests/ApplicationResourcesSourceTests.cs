using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class ApplicationResourcesSourceTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static XDocument Load()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return AppResourceSource.Load(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "App.xaml"));
    }

    [Fact]
    public void ThematicDictionariesAreReachableExactlyOnce()
    {
        var document = Load();
        var sources = document.Descendants(W + "ResourceDictionary")
            .Select(e => (string?)e.Attribute("Source")).OfType<string>().ToArray();
        Assert.Equal(new[]
        {
            "Theme/DangerActionStyles.xaml",
            "Theme/ReportTableStyles.xaml",
            "Theme/GridAndTabStyles.xaml",
            "Theme/TileAndFilterStyles.xaml",
            "Theme/ActionStyles.xaml",
            "Theme/PaletteAndScrollStyles.xaml",
            "Theme/MenuStyles.xaml",
            "Theme/BaseControlStyles.xaml",
            "Theme/LayoutMetrics.xaml",
            "Theme/TypographyMetrics.xaml",
            "Theme/ToolbarIcons.xaml"
        }, sources);
    }

    [Fact]
    public void ResourceKeysAreUniqueAndStaticDependenciesAreDeclaredBeforeUse()
    {
        var document = Load();
        var dictionary = document.Root!.Element(W + "Application.Resources")!
            .Element(W + "ResourceDictionary")!;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in dictionary.Elements()
                     .Where(e => e.Name != W + "ResourceDictionary.MergedDictionaries"))
        {
            var key = AppResourceSource.ResourceKey(entry);
            foreach (var attribute in entry.DescendantsAndSelf().Attributes())
            foreach (Match reference in Regex.Matches(attribute.Value,
                         @"\{StaticResource\s+(\{x:Type\s+[^}]+\}|[^}]+)\}"))
                Assert.True(keys.Contains(reference.Groups[1].Value),
                    key + " requires an earlier resource: " + reference.Groups[1].Value);

            Assert.True(keys.Add(key), "Duplicate application resource: " + key);
        }

        // Include implicit controls, system selection resources and dependent report styles.
        Assert.Contains("{x:Type DataGrid}", keys);
        Assert.Contains("{x:Type Button}", keys);
        Assert.Contains("{x:Type ContextMenu}", keys);
        Assert.Contains("{x:Static SystemColors.HighlightBrushKey}", keys);
        Assert.Contains("GlyphCheck", keys);
        Assert.Contains("ReportGridHeader", keys);
        Assert.Contains("CompactCostMoneyEditor", keys);
        Assert.Contains("DangerButton", keys);
    }
}
