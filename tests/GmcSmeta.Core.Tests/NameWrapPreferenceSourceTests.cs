using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class NameWrapPreferenceSourceTests
{
    private static string AppDirectory()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "NameWrapPreference.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "src", "GmcSmeta.App");
    }

    [Theory]
    [InlineData("EstimateView.TemporaryView.cs", "GroupMenu_Click")]
    [InlineData("EstimateView.Materials.cs", "MaterialsGrouping_Click")]
    [InlineData("ProcurementPane.Navigation.cs", "ProcurementGroupMenu_Click")]
    public void GroupingMenuUsesSharedPreference(string path, string handler)
    {
        var code = File.ReadAllText(Path.Combine(AppDirectory(), path));
        var start = code.IndexOf("private void " + handler + "(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = code.IndexOf("\n    }", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var body = code[start..end];
        Assert.Contains("GridSortMenu.ShowGrouping(", body);
        Assert.True(body.Contains("nameWrap: true") || body.Contains("CollapseNestedRows") ||
            body.Contains("MaterialsSetNestedExpanded"));
        var shared = AppResourceSource.ReadSource("GridSortMenu.cs");
        Assert.Contains("if (nameWrap || collapse is not null || expand is not null)", shared);
        Assert.Contains("NameWrapPreference.AddMenuItem(menu, ", shared);
    }

    [Fact]
    public void DelayedGroupingWrapToggleUsesTheSameLiveOwnerAsGrouping()
    {
        var menu = AppResourceSource.ReadSource("GridSortMenu.cs");
        Assert.Contains("NameWrapPreference.AddMenuItem(menu, () => CanInvoke(owner, isCurrent));", menu);
        var preference = AppResourceSource.ReadSource("NameWrapPreference.cs");
        var builder = preference[preference.IndexOf("internal static void AddMenuItem", StringComparison.Ordinal)..];
        Assert.Contains("if (isCurrent()) Current.SetEnabled(item.IsChecked);", builder);
    }

    [Theory]
    [InlineData("EstimateView.xaml", 1)]
    [InlineData("EstimateMaterialsPanel.xaml", 1)]
    [InlineData("ProcurementPane.xaml", 1)]
    public void NameDisplayHasSharedWrapAndEllipsis(string path, int expectedNames)
    {
        var xaml = AppResourceSource.Load(Path.Combine(AppDirectory(), path));
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var source = path == "ProcurementPane.xaml" ? xaml :
            AppResourceSource.Load(Path.Combine(AppDirectory(), "App.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var styleSource = path == "ProcurementPane.xaml" ? source.Root! :
            Assert.Single(source.Descendants(ns + "Style").Where(s =>
                (string?)s.Attribute(x + "Key") == "DocumentNameDisplay"));
        var trigger = Assert.Single(styleSource.Descendants(ns + "DataTrigger").Where(t =>
            (string?)t.Attribute("Binding") == "{Binding IsEnabled, Source={x:Static local:NameWrapPreference.Current}}"));
        Assert.Equal("False", (string?)trigger.Attribute("Value"));
        Assert.Contains(trigger.Elements(ns + "Setter"), s =>
            (string?)s.Attribute("Property") == "TextWrapping" && (string?)s.Attribute("Value") == "NoWrap");
        Assert.Contains(trigger.Elements(ns + "Setter"), s =>
            (string?)s.Attribute("Property") == "TextTrimming" && (string?)s.Attribute("Value") == "CharacterEllipsis");
        var style = trigger.Parent!.Parent!;
        Assert.Contains(style.Elements(ns + "Setter"), s =>
            (string?)s.Attribute("Property") == "TextWrapping" && (string?)s.Attribute("Value") == "Wrap");
        Assert.Contains(style.Elements(ns + "Setter"), s =>
            (string?)s.Attribute("Property") == "Text" && (string?)s.Attribute("Value") == "{Binding Name}");
        Assert.Contains(trigger.Elements(ns + "Setter"), s =>
            (string?)s.Attribute("Property") == "Text" &&
            (string?)s.Attribute("Value") == "{Binding Name, Converter={StaticResource SingleLineName}}");
        var nameBlocks = xaml.Descendants(ns + "TextBlock").Where(t =>
            (string?)t.Attribute("Style") == "{StaticResource DocumentNameDisplay}" || t.Descendants(ns + "DataTrigger").Contains(trigger)).ToArray();
        Assert.Equal(expectedNames, nameBlocks.Length);
        // A local Text binding would override both style setters.
        Assert.All(nameBlocks, t => Assert.Null(t.Attribute("Text")));
    }

    [Theory]
    [InlineData("EstimateView.xaml", "EstimateGrid")]
    [InlineData("EstimateMaterialsPanel.xaml", "MaterialsGrid")]
    [InlineData("ProcurementPane.xaml", "BuyGrid")]
    [InlineData("EstimateSummaryPanel.xaml", "SummaryGrid")]
    public void CompactModeConstrictsEveryRowAndWrapModeRestoresAutoHeight(string path, string gridName)
    {
        var xaml = AppResourceSource.Load(Path.Combine(AppDirectory(), path));
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = Assert.Single(xaml.Descendants(ns + "DataGrid")
            .Where(e => (string?)e.Attribute(x + "Name") == gridName));
        Assert.Equal("True", (string?)grid.Attribute(XName.Get("AdaptiveGridRowHeight.Enabled", "clr-namespace:GmcSmeta.App")));
        Assert.Null(grid.Attribute("RowHeight"));
        Assert.Null(grid.Attribute("MinRowHeight"));
        var code = File.ReadAllText(Path.Combine(AppDirectory(), "NameWrapPreference.cs"));
        var behavior = File.ReadAllText(Path.Combine(AppDirectory(), "AdaptiveGridRowHeight.cs"));
        Assert.Contains("DataGrid.MinRowHeightProperty", behavior);
        Assert.Contains("DataGrid.RowHeightProperty", behavior);
        Assert.Contains("nameof(Control.FontSize)", behavior);
        Assert.Contains("nameof(NameWrapPreference.IsEnabled)", behavior);
        Assert.Contains("TableRowHeightPolicy.RowHeight", behavior);
        Assert.Contains("NameDisplayText.SingleLine(value as string)", code);
    }

    [Fact]
    public void SummaryToggleFlattensExplicitNewlinesWithoutChangingRawName()
    {
        var path = Path.Combine(AppDirectory(), "EstimateSummaryPanel.xaml");
        var xaml = AppResourceSource.Load(path);
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var toggle = Assert.Single(xaml.Descendants(ns + "ToggleButton").Where(e =>
            (string?)e.Attribute(x + "Name") == "SummaryNameWrapToggle"));
        Assert.Equal("{Binding IsEnabled, Source={x:Static local:NameWrapPreference.Current}, Mode=OneWay}",
            (string?)toggle.Attribute("IsChecked"));
        var column = Assert.Single(xaml.Descendants(ns + "DataGridTemplateColumn").Where(e =>
            (string?)e.Attribute("SortMemberPath") == "name"));
        Assert.Equal("{Binding Name}", (string?)column.Attribute("ClipboardContentBinding"));
        var global = AppResourceSource.Load(Path.Combine(AppDirectory(), "App.xaml"));
        var shared = Assert.Single(global.Descendants(ns + "Style").Where(s =>
            (string?)s.Attribute(x + "Key") == "DocumentNameDisplay"));
        var trigger = Assert.Single(shared.Descendants(ns + "DataTrigger").Where(e =>
            (string?)e.Attribute("Binding") == "{Binding IsEnabled, Source={x:Static local:NameWrapPreference.Current}}"));
        Assert.Equal("False", (string?)trigger.Attribute("Value"));
        Assert.Contains(trigger.Elements(ns + "Setter"), s =>
            (string?)s.Attribute("Property") == "Text" &&
            (string?)s.Attribute("Value") == "{Binding Name, Converter={StaticResource SingleLineName}}");
        Assert.Contains(trigger.Elements(ns + "Setter"), s =>
            (string?)s.Attribute("Property") == "TextWrapping" && (string?)s.Attribute("Value") == "NoWrap");
        Assert.Contains(trigger.Elements(ns + "Setter"), s =>
            (string?)s.Attribute("Property") == "TextTrimming" && (string?)s.Attribute("Value") == "CharacterEllipsis");
        var block = Assert.Single(column.Descendants(ns + "TextBlock").Where(e =>
            e.Descendants(ns + "Style").Any(s =>
                (string?)s.Attribute("BasedOn") == "{StaticResource DocumentNameDisplay}")));
        Assert.Null(block.Attribute("Text"));
        Assert.Equal("{Binding PreviewIdentityName, Converter={StaticResource NonBlankToolTip}}", (string?)block.Attribute("ToolTip"));
        var display = Assert.Single(block.Element(ns + "TextBlock.Text")!.Elements(ns + "MultiBinding"));
        Assert.Equal("{StaticResource KsWrapAwareName}", (string?)display.Attribute("Converter"));
        Assert.Equal("OneWay", (string?)display.Attribute("Mode"));
        Assert.Contains(display.Elements(ns + "Binding"), entry =>
            (string?)entry.Attribute("Path") == "PreviewIdentityName");
        Assert.Contains(display.Elements(ns + "Binding"), entry =>
            (string?)entry.Attribute("Path") == "IsEnabled" &&
            (string?)entry.Attribute("Source") == "{x:Static local:NameWrapPreference.Current}");
        var handler = File.ReadAllText(Path.Combine(AppDirectory(), "EstimateSummaryPanel.xaml.cs"));
        Assert.Contains("NameWrapPreference.Current.SetEnabled(SummaryNameWrapToggle.IsChecked == true)", handler);
    }

    [Theory]
    [InlineData("EstimateMaterialsPanel.xaml")]
    [InlineData("EstimateSummaryPanel.xaml")]
    public void CostNameEditorsShareWrapStyle(string path)
    {
        var global = AppResourceSource.Load(Path.Combine(AppDirectory(), "App.xaml"));
        XNamespace ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var style = Assert.Single(global.Descendants(ns + "Style").Where(s =>
            (string?)s.Attribute(x + "Key") == "DocumentNameCostEditor"));
        Assert.Equal("{StaticResource CompactCostEditor}", (string?)style.Attribute("BasedOn"));
        Assert.Contains(style.Elements(ns + "Setter"), s =>
            (string?)s.Attribute("Property") == "TextWrapping" &&
            (string?)s.Attribute("Value") == "{Binding EditorWrapping, Source={x:Static local:NameWrapPreference.Current}}");
        var panel = AppResourceSource.Load(Path.Combine(AppDirectory(), path));
        var editor = Assert.Single(panel.Descendants(ns + "TextBox").Where(e =>
            (string?)e.Attribute("Style") == "{StaticResource DocumentNameCostEditor}"));
        Assert.Null(editor.Attribute("TextWrapping"));
    }

    [Fact]
    public void PreferenceIsLocalAndRetainsLegacyDefault()
    {
        var code = File.ReadAllText(Path.Combine(AppDirectory(), "NameWrapPreference.cs"));
        Assert.Contains("В несколько строк (строка становится выше)", code);
        Assert.Contains("return EstimateUiSettings.Load().WrapNames;", code);
        Assert.Contains("PropertyChanged?.Invoke", code);
        Assert.Contains("IsolatedProfile.ProfilePath(path), overwrite: true);", code);
        Assert.DoesNotContain("SqlServer", code);
    }
}
