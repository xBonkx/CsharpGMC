using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateViewResourceDictionarySourceTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static string AppDirectory()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "src", "GmcSmeta.App");
    }

    [Fact]
    public void AllEstimateResourcesAreOwnedByTheViewAndLoadedExactlyOnce()
    {
        var app = AppDirectory();
        var viewPath = Path.Combine(app, "EstimateView.xaml");
        var rawView = XDocument.Load(viewPath);
        var owner = Assert.Single(rawView.Root!.Element(W + "UserControl.Resources")!.Elements());
        Assert.Equal(W + "ResourceDictionary", owner.Name);
        var merged = Assert.Single(owner.Elements());
        Assert.Equal(W + "ResourceDictionary.MergedDictionaries", merged.Name);
        var source = Assert.Single(merged.Elements());
        Assert.Equal(W + "ResourceDictionary", source.Name);
        Assert.Equal("EstimateViewResources.xaml", (string?)source.Attribute("Source"));

        var dictionary = XDocument.Load(Path.Combine(app, "EstimateViewResources.xaml")).Root!;
        Assert.Equal(W + "ResourceDictionary", dictionary.Name);
        Assert.Equal(new[]
        {
            "SingleLineName", "Indent", "OnlySystems", "DocumentNameDisplay",
            "ContractCostSubTab", "DocumentMainTab", "DocumentEstimateTool", "DocumentFlatTool",
            "DocumentTitleEdit", "DocumentPhaseTool", "DocumentSplitLeft", "DocumentSplitRight",
            "Money", "EstimateGridEditor", "EstimateCenteredEditor", "EstimateMoneyEditor",
            "EstimateStageEditor", "PythonMoneyEdit", "CenterCell", "EstimateTextCell",
            "EstimateNoteDisplay", "Price", "WorkPrice", "{x:Type DataGridColumnHeader}",
            "EstimateCenteredHeader", "EstimateMoneyHeader", "EstimateCell", "EstimateFrozenNumberCell", "{x:Type DataGridCell}",
            "EstimatePriceCell", "EstimateWorkPriceCell", "EstimateRow", "Card", "CardCaption",
            "CardValue", "PythonToolbarToggle"
        }, dictionary.Elements().Select(AppResourceSource.ResourceKey).ToArray());

        var effective = AppResourceSource.Load(viewPath).Root!
            .Element(W + "UserControl.Resources")!.Element(W + "ResourceDictionary")!;
        var effectiveEntries = effective.Elements()
            .Where(e => e.Name != W + "ResourceDictionary.MergedDictionaries").ToArray();
        Assert.Equal(dictionary.Elements().Count(), effectiveEntries.Length);
        Assert.True(dictionary.Elements().Zip(effectiveEntries).All(pair => XNode.DeepEquals(pair.First, pair.Second)));

        var global = AppResourceSource.Load(Path.Combine(app, "App.xaml"));
        Assert.DoesNotContain(global.Descendants(W + "ResourceDictionary"),
            element => ((string?)element.Attribute("Source"))?.EndsWith("EstimateViewResources.xaml", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void EstimateStaticResourcesResolveToEarlierLocalEntriesOrApplicationResources()
    {
        var app = AppDirectory();
        var global = AppResourceSource.Load(Path.Combine(app, "App.xaml")).Root!
            .Element(W + "Application.Resources")!.Element(W + "ResourceDictionary")!;
        var globalKeys = global.Elements().Where(e => e.Name != W + "ResourceDictionary.MergedDictionaries")
            .Select(AppResourceSource.ResourceKey).ToHashSet(StringComparer.Ordinal);
        var entries = XDocument.Load(Path.Combine(app, "EstimateViewResources.xaml")).Root!.Elements().ToArray();
        var localKeys = entries.Select(AppResourceSource.ResourceKey).ToHashSet(StringComparer.Ordinal);
        var earlierLocal = new HashSet<string>(StringComparer.Ordinal);
        Assert.Equal(entries.Length, localKeys.Count);
        foreach (var entry in entries)
        {
            var key = AppResourceSource.ResourceKey(entry);
            foreach (var attribute in entry.DescendantsAndSelf().Attributes())
            {
                foreach (Match match in Regex.Matches(attribute.Value, @"\{StaticResource\s+(\{x:Type\s+[^}]+\}|[^}]+)\}"))
                {
                    var dependency = match.Groups[1].Value;
                    Assert.True(localKeys.Contains(dependency) ? earlierLocal.Contains(dependency) : globalKeys.Contains(dependency),
                        key + " references missing or later resource " + dependency);
                }
            }
            Assert.True(earlierLocal.Add(key));
        }
    }
}
