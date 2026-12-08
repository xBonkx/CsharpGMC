using System.Globalization;
using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// SPACE-03: one level owns the outer page inset. SPACE-04: no ancestor/child
/// pair repeats the page inset, and offsets the Python reference defines are
/// kept instead of being deleted as "duplicates".
/// </summary>
public sealed class PageInsetOwnershipTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] PageRoles =
    {
        "LayoutPageMargin", "LayoutEmbeddedPageMargin", "LayoutSummaryPageMargin",
        "LayoutCostPaneMargin", "LayoutProcurementPaneMargin", "LayoutShipmentsPaneMargin",
    };

    private static readonly string[] ContainerTypes =
    {
        "Grid", "Border", "DockPanel", "StackPanel", "ScrollViewer", "ContentControl", "WrapPanel",
    };

    private static string RepoRoot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return root!.FullName;
    }

    private static IEnumerable<string> XamlFiles() =>
        Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src", "GmcSmeta.App"), "*.xaml", SearchOption.AllDirectories);

    private static XDocument Load(string file) =>
        XDocument.Load(Path.Combine(RepoRoot(), "src", "GmcSmeta.App", file));

    private static Dictionary<string, string> Metrics()
    {
        var metrics = Load("Theme/LayoutMetrics.xaml");
        return metrics.Descendants()
            .Where(e => e.Attribute(X + "Key") is not null && e.Name.LocalName is "Thickness" or "CornerRadius")
            .ToDictionary(e => (string)e.Attribute(X + "Key")!, e => e.Value.Trim());
    }

    private static (double Left, double Right)? HorizontalInset(string? raw, IReadOnlyDictionary<string, string> metrics)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var value = raw.Trim();
        foreach (var prefix in new[] { "{StaticResource ", "{DynamicResource " })
        {
            if (!value.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var key = value[prefix.Length..].TrimEnd('}').Trim();
            if (!metrics.TryGetValue(key, out value)) return null;
        }
        var parts = value.Split(',', StringSplitOptions.TrimEntries);
        if (!parts.All(part => double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
            return null;
        var numbers = parts.Select(part => double.Parse(part, CultureInfo.InvariantCulture)).ToArray();
        return numbers.Length switch
        {
            1 => (numbers[0], numbers[0]),
            2 => (numbers[0], numbers[0]),
            4 => (numbers[0], numbers[2]),
            _ => null,
        };
    }

    [Fact]
    public void PageRoleHasOneOwnerAndNeverNests()
    {
        var metrics = Metrics();
        foreach (var file in XamlFiles())
        {
            var doc = XDocument.Load(file);
            var name = Path.GetFileName(file);
            foreach (var role in PageRoles)
            {
                var owners = doc.Descendants()
                    .Where(e => (string?)e.Attribute("Margin") == "{StaticResource " + role + "}"
                                || (string?)e.Attribute("Margin") == "{DynamicResource " + role + "}")
                    .ToArray();
                Assert.True(owners.Length <= 1,
                    $"{name} applies {role} {owners.Length} times; a page has one owner for its outer inset.");
            }

            var parents = doc.Descendants().ToDictionary(e => e, e => e.Parent);
            foreach (var element in doc.Descendants())
            {
                var margin = (string?)element.Attribute("Margin");
                var isPageRole = PageRoles.Any(role => margin == "{StaticResource " + role + "}");
                if (!isPageRole && !(element.Name.LocalName is { } type && ContainerTypes.Contains(type))) continue;
                if (!isPageRole)
                {
                    var own = HorizontalInset(margin, metrics);
                    if (own is null || Math.Max(own.Value.Left, own.Value.Right) < 20) continue;
                }
                for (var ancestor = parents.GetValueOrDefault(element); ancestor is not null;
                     ancestor = parents.GetValueOrDefault(ancestor))
                {
                    var ancestorMargin = (string?)ancestor.Attribute("Margin");
                    var ancestorRole = PageRoles.Any(role => ancestorMargin == "{StaticResource " + role + "}");
                    if (!ancestorRole)
                    {
                        if (!ContainerTypes.Contains(ancestor.Name.LocalName)) continue;
                        var inset = HorizontalInset(ancestorMargin, metrics);
                        if (inset is null || Math.Max(inset.Value.Left, inset.Value.Right) < 20) continue;
                    }
                    Assert.Fail(
                        $"{name}: {(string?)element.Attribute(X + "Name") ?? element.Name.LocalName} repeats the page inset inside " +
                        $"{(string?)ancestor.Attribute(X + "Name") ?? ancestor.Name.LocalName}.");
                }
            }
        }
    }

    [Fact]
    public void PageAndDialogMarginsMatchThePythonReference()
    {
        var metrics = Metrics();
        // Python object_view.ObjectPage and director_view.DirectorPage roots.
        Assert.Equal("24,18,24,14", metrics["LayoutPageMargin"]);
        Assert.Equal("24,6,24,14", metrics["LayoutEmbeddedPageMargin"]);
        // Python cost_view.CostView has 0 margins because its page already owns them;
        // the WPF pane is also hosted standalone, so the pane owns the 24-DIP inset.
        Assert.Equal("24,6,24,14", metrics["LayoutCostPaneMargin"]);
        Assert.StartsWith("0,", metrics["LayoutCostTabBodyMargin"]);
        // Python history_dialog / orders_dialog / replace_dialog / trash_dialog.
        Assert.Equal("22,18,22,16", metrics["LayoutDialogMargin"]);
        // Python dialogs._form and proc_dialogs.
        Assert.Equal("22,18,22,18", metrics["LayoutFormDialogMargin"]);

        var people = Load("PeopleWindow.xaml").Descendants(W + "DockPanel")
            .First(e => (string?)e.Attribute("Margin") == "22,16,22,14");
        Assert.NotNull(people); // Python people_dialog.PeopleDialog margins.

        var summaryHost = Load("EstimateView.xaml").Descendants()
            .Single(e => (string?)e.Attribute(X + "Name") == "SummaryPanel");
        Assert.Equal("{StaticResource LayoutSummaryPageMargin}", (string?)summaryHost.Attribute("Margin"));
        // Python cost_summary_view.SummaryView adds 12/8/20/16 inside the page margin,
        // so the composed WPF value is intentional and must stay documented.
        Assert.Equal("36,14,44,30", metrics["LayoutSummaryPageMargin"]);
        var matrix = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "WPF_VISUAL_AUDIT.md"));
        Assert.Contains("Намеренно составной Python 24/6/24/14 + 12/8/20/16", matrix);
    }

    [Fact]
    public void EmbeddedPaneHostsLeaveTheInsetToThePane()
    {
        var estimate = Load("EstimateView.xaml");
        foreach (var name in new[] { "ContractCostsPanel", "ContractProcurementPanel", "ContractShipmentsPanel", "ContractActsPanel" })
        {
            var host = estimate.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);
            Assert.Null(host.Attribute("Margin"));
            Assert.True(host.Attribute("Padding") is null || (string?)host.Attribute("Padding") == "0");
        }
        var materials = estimate.Descendants().Single(e => (string?)e.Attribute(X + "Name") == "MaterialsPanel");
        Assert.Equal("{StaticResource LayoutEmbeddedPageMargin}", (string?)materials.Attribute("Margin"));
        var totals = Load("EstimateTotalsPanel.xaml").Descendants()
            .Single(e => (string?)e.Attribute(X + "Name") == "TotalsScroll");
        Assert.Equal("{StaticResource LayoutEmbeddedPageMargin}", (string?)totals.Attribute("Margin"));
    }
}
