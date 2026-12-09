using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class SharedSpacingOwnershipTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument Load(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file))) root = root.Parent;
        Assert.NotNull(root);
        return XDocument.Load(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    private static XElement Named(XDocument doc, string name) =>
        Assert.Single(doc.Descendants().Where(e => (string?)e.Attribute(X + "Name") == name));

    [Fact]
    public void ShellLeavesPageEdgesToPage()
    {
        var shell = Load("MainWindow.xaml");
        var host = Named(shell, "PageHost");
        Assert.Equal("0", (string?)host.Attribute("Padding"));
        Assert.Null(host.Attribute("Margin"));
        Assert.Equal("Stretch", (string?)host.Attribute("HorizontalContentAlignment"));
        Assert.Equal("{StaticResource LayoutPageMargin}", (string?)Named(shell, "ObjectPage").Attribute("Margin"));
    }

    [Theory]
    [InlineData("ContractCostsPanel")]
    [InlineData("ContractProcurementPanel")]
    [InlineData("ContractShipmentsPanel")]
    [InlineData("ContractActsPanel")]
    [InlineData("TotalsPanel")]
    public void EmbeddedHostsDoNotRepeatPageInsets(string name)
    {
        var host = Named(Load("EstimateView.xaml"), name);
        Assert.Null(host.Attribute("Margin"));
        Assert.True(host.Attribute("Padding") is null || (string?)host.Attribute("Padding") == "0");
    }

    [Fact]
    public void PaneMarginIsDynamicAndHostScopedForEmbeddedAndStandalone()
    {
        var values = Load("Theme/LayoutMetrics.xaml").Descendants()
            .Where(e => e.Attribute(X + "Key") is not null)
            .ToDictionary(e => (string)e.Attribute(X + "Key")!, e => e.Value);

        foreach (var key in new[]
                 {
                     "LayoutEmbeddedPageMargin", "LayoutCostPaneMargin",
                     "LayoutProcurementPaneMargin", "LayoutShipmentsPaneMargin",
                 })
            Assert.Equal("24,6,24,14", values[key]);
        Assert.Equal("22,18,22,16", values["LayoutDialogMargin"]);

        var cases = new[]
        {
            ("CostSummaryPane.xaml", "LayoutCostPaneMargin", "CostSummaryWindow.xaml"),
            ("ProcurementPane.xaml", "LayoutProcurementPaneMargin", "ProcurementWindow.xaml"),
            ("ShipmentsPane.xaml", "LayoutShipmentsPaneMargin", "ShipmentsWindow.xaml"),
        };

        var metricDocument = Load("Theme/LayoutMetrics.xaml");
        foreach (var (paneFile, key, windowFile) in cases)
        {
            // Verify the typed resource once, not the formatting of its XAML.
            var metric = Assert.Single(metricDocument.Descendants(W + "Thickness")
                .Where(e => (string?)e.Attribute(X + "Key") == key));
            Assert.Equal("24,6,24,14", metric.Value);

            // The pane root must consume the mode-scoped margin dynamically; a
            // StaticResource would freeze the embedded value and ignore the host.
            var root = Assert.Single(Load(paneFile).Root!.Elements(W + "Grid"));
            Assert.Equal($"{{DynamicResource {key}}}", (string?)root.Attribute("Margin"));

            // The standalone window overrides the same key to the dialog margin.
            var resources = Load(windowFile).Root!.Element(W + "Window.Resources");
            Assert.NotNull(resources);
            var overrideMetric = Assert.Single(resources!.Elements(W + "Thickness")
                .Where(e => (string?)e.Attribute(X + "Key") == key));
            Assert.Equal("22,18,22,16", overrideMetric.Value);
        }

        // Acts: the embedded workspace owns the page margin once, while the
        // shared editor root adds none, so reuse in ActsWindow cannot double it.
        var editor = Load("ActsEditorView.xaml");
        var editorRoot = editor.Root!.Elements().First(e => e.Name.LocalName == "Grid");
        Assert.Null(editorRoot.Attribute("Margin"));
        Assert.DoesNotContain(editor.Descendants(W + "Grid"),
            e => ((string?)e.Attribute("Margin"))?.Contains("LayoutEmbeddedPageMargin") == true);

        var workspace = Load("ContractActsWorkspace.xaml");
        Assert.Single(workspace.Descendants(W + "Grid")
            .Where(e => (string?)e.Attribute("Margin") == "{StaticResource LayoutEmbeddedPageMargin}"));
        Assert.Null(Assert.Single(workspace.Descendants()
            .Where(e => e.Name.LocalName == "ActsEditorView")).Attribute("Margin"));
    }

    [Fact]
    public void CostTabsSharePageEdgesAndHeaderTemplate()
    {
        var doc = Load("CostSummaryPane.xaml");
        var tabs = Named(doc, "CostTabs");
        Assert.Equal("{StaticResource PythonTabbedPane}", (string?)tabs.Attribute("Style"));
        Assert.Equal("0", (string?)tabs.Attribute("Padding"));
        Assert.Equal(4, tabs.Elements(W + "TabItem").Count());
        foreach (var item in tabs.Elements(W + "TabItem"))
            Assert.Equal("{StaticResource LayoutCostTabBodyMargin}", (string?)Assert.Single(item.Elements(W + "Grid")).Attribute("Margin"));
        var metric = Assert.Single(Load("Theme/LayoutMetrics.xaml").Descendants().Where(e =>
            (string?)e.Attribute(X + "Key") == "LayoutCostTabBodyMargin"));
        Assert.Equal("0,8,0,6", metric.Value);
        Assert.DoesNotContain(doc.Descendants(W + "ComboBox"), e => (string?)e.Attribute("Margin") == "6,0,6,0");
    }

    [Fact]
    public void CostToolbarsUseSingleTrailingMargins()
    {
        var doc = Load("CostSummaryPane.xaml");
        var metrics = Load("Theme/LayoutMetrics.xaml");
        var resources = metrics.Descendants()
            .Where(e => e.Name.LocalName == "Thickness" && e.Attribute(X + "Key") is not null)
            .ToDictionary(e => (string)e.Attribute(X + "Key")!, e => e.Value);
        var toolbars = doc.Descendants(W + "WrapPanel")
            .Where(panel => panel.Parent?.Name == W + "Grid")
            .ToArray();
        Assert.NotEmpty(toolbars);
        foreach (var panel in toolbars)
        {
            var children = panel.Elements().ToArray();
            for (var i = 0; i + 1 < children.Length; i++)
            {
                var left = Margin(children[i], resources);
                var right = Margin(children[i + 1], resources);
                Assert.False(left.Right > 0 && right.Left > 0,
                    $"{Describe(children[i])} -> {Describe(children[i + 1])} doubles the horizontal interval");
                Assert.False(left.Bottom > 0 && right.Top > 0,
                    $"{Describe(children[i])} -> {Describe(children[i + 1])} doubles the wrap interval");
            }
        }
    }

    private static (double Left, double Top, double Right, double Bottom) Margin(
        XElement element, IReadOnlyDictionary<string, string> resources)
    {
        var value = (string?)element.Attribute("Margin");
        if (string.IsNullOrWhiteSpace(value)) return (0, 0, 0, 0);
        if (value.StartsWith("{StaticResource ", StringComparison.Ordinal))
        {
            var key = value["{StaticResource ".Length..].TrimEnd('}').Trim();
            Assert.True(resources.TryGetValue(key, out var resolved), "Unknown margin resource " + key);
            value = resolved!;
        }
        var parts = value.Split(',').Select(part =>
            double.Parse(part.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return parts.Length switch
        {
            1 => (parts[0], parts[0], parts[0], parts[0]),
            2 => (parts[0], parts[1], parts[0], parts[1]),
            4 => (parts[0], parts[1], parts[2], parts[3]),
            _ => throw new InvalidOperationException("Unexpected Margin " + value),
        };
    }

    private static string Describe(XElement element) =>
        (string?)element.Attribute(X + "Name") ??
        (string?)element.Attribute("Content") ??
        (string?)element.Attribute("Text") ??
        element.Name.LocalName;

    [Fact]
    public void RequisitesOwnOneScrollInsetAndSharedFormSpacing()
    {
        var doc = Load("KsRequisitesWindow.xaml");
        var fields = Named(doc, "RequisitesFields");
        var scroll = Assert.Single(fields.Ancestors(W + "ScrollViewer"));
        Assert.Equal("0", (string?)scroll.Attribute("Padding"));
        Assert.Equal("Disabled", (string?)scroll.Attribute("HorizontalScrollBarVisibility"));
        Assert.Equal("Auto", (string?)scroll.Attribute("VerticalScrollBarVisibility"));
        Assert.Equal("{StaticResource LayoutFormScrollInset}", (string?)fields.Attribute("Margin"));
        var inset = Assert.Single(Load("Theme/LayoutMetrics.xaml").Descendants().Where(e =>
            (string?)e.Attribute(X + "Key") == "LayoutFormScrollInset"));
        Assert.Equal("12", inset.Value);
        foreach (var field in new[] { "CustomerFullBox", "SiteFullBox", "SitePartBox", "SecondRoleBox", "WorkTitleBox", "WorksStartBox" })
            Assert.Equal("{StaticResource LayoutFormStackedFieldGap}", (string?)Named(doc, field).Attribute("Margin"));
        Assert.All(fields.Descendants(W + "Separator"), e =>
            Assert.Equal("{StaticResource LayoutFormGroupSeparatorGap}", (string?)e.Attribute("Margin")));
        Assert.Empty(Named(doc, "SaveButton").Ancestors(W + "ScrollViewer"));
    }

    [Fact]
    public void RequisitesFieldGroupsUseSharedVerticalRhythm()
    {
        var doc = Load("KsRequisitesWindow.xaml");
        foreach (var row in new[] { "CustomerSignerRow", "SecondSignerRow" })
            Assert.Equal("{StaticResource LayoutFormFieldMargin}", (string?)Named(doc, row).Attribute("Margin"));
        Assert.Equal("{StaticResource LayoutFormFooterGap}", (string?)Named(doc, "RequisitesFooter").Attribute("Margin"));
        Assert.Null(Named(doc, "RequisitesNote").Attribute("Margin"));
        Assert.Equal("{StaticResource LayoutDialogActionGap}", (string?)Named(doc, "CloseButton").Attribute("Margin"));
        foreach (var box in new[]
                 {
                     "CustOrgBox", "CustPostBox", "CustNameBox",
                     "SecondOrgBox", "SecondPostBox", "SecondNameBox",
                 })
            Assert.Equal("{StaticResource LayoutFormLabelFieldGap}", (string?)Named(doc, box).Attribute("Margin"));
        foreach (var heading in doc.Descendants(W + "TextBlock")
                     .Where(e => (string?)e.Attribute("FontWeight") == "Bold"))
            Assert.Equal("{StaticResource LayoutFormGroupHeadingGap}", (string?)heading.Attribute("Margin"));
        var legacy = new[] { "0,0,0,9", "0,12,0,0", "0,7,0,0", "0,0,9,0" };
        Assert.DoesNotContain(doc.Descendants(), e => legacy.Contains((string?)e.Attribute("Margin")));
    }

    [Fact]
    public void ScrollViewersDoNotAddInnerPadding()
    {
        var root = RepoRoot();
        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(root, "src", "GmcSmeta.App"), "*.xaml", SearchOption.AllDirectories))
        {
            var doc = XDocument.Load(file);
            foreach (var scroll in doc.Descendants(W + "ScrollViewer"))
            {
                var padding = (string?)scroll.Attribute("Padding");
                Assert.True(padding is null or "0",
                    $"{Path.GetFileName(file)} ScrollViewer has Padding={padding}; the inner container must own the single inset.");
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
