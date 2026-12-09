using System.Xml.Linq;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

/// <summary>Source-level coverage guard. Runtime and physical mouse acceptance
/// are separate checks; new XAML tables must not silently miss a layout route.</summary>
public sealed class ColumnMenuCoverageTests
{
    [Fact]
    public void EveryDeclaredDataGridHasUniqueProfileOrExplicitSpecialRoute()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace local = "clr-namespace:GmcSmeta.App";
        var profiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var specials = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories)
                     .Where(f => !Path.GetRelativePath(app, f).Split(Path.DirectorySeparatorChar)
                         .Any(p => p is "obj" or "bin")))
        {
            foreach (var grid in XDocument.Load(file).Descendants(presentation + "DataGrid"))
            {
                var name = (string?)grid.Attribute(xaml + "Name") ?? "(unnamed)";
                var key = (string?)grid.Attribute(local + "TableColumnMenu.Key");
                var location = Path.GetFileName(file) + ":" + name;
                if (!string.IsNullOrWhiteSpace(key))
                {
                    if (!ColumnLayoutKeyPolicy.IsValid(key)) missing.Add(location + ": invalid profile " + key);
                    if (!profiles.Add(key)) missing.Add(location + ": duplicate profile " + key);
                }
                else if (location is "EstimateView.xaml:EstimateGrid" or "StagesDialog.xaml:StagesGrid")
                    specials.Add(location);
                else missing.Add(location + ": no column menu route");
            }
        }
        Assert.Empty(missing);
        Assert.Equal(2, specials.Count);
        Assert.NotEmpty(profiles);
        Assert.Contains("TableColumnMenu.InstallHeaderMenu(EstimateGrid", File.ReadAllText(Path.Combine(app, "EstimateView.xaml.cs")));
        Assert.Contains("TableColumnMenu.AppendDynamicMenu(StagesGrid, StageMenu)", File.ReadAllText(Path.Combine(app, "StagesDialog.xaml.cs")));
    }

    [Theory]
    [InlineData("agreement.sources", true)]
    [InlineData("stage-distribution-42", true)]
    [InlineData("estimate_summary", true)]
    [InlineData("a.b.c", true)]
    [InlineData("../other", false)]
    [InlineData("a..b", false)]
    [InlineData(".a", false)]
    [InlineData("a.", false)]
    [InlineData("a/b", false)]
    [InlineData("a\\b", false)]
    [InlineData("C:drive", false)]
    [InlineData("", false)]
    public void ProfileKeyAcceptsNamespacedKeysButRejectsPathSyntax(string key, bool expected) =>
        Assert.Equal(expected, ColumnLayoutKeyPolicy.IsValid(key));

    [Fact]
    public void CachedGridReloadsLatestProfileWithoutRecapturingDefaults()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "TableColumnMenu.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "TableColumnMenu.cs"));
        Assert.Contains("grid.Loaded += (_, _) => layout.OnLoaded();", code);
        Assert.Contains("ApplyProfile(Read(), restoreDefaults: true);", code);
        Assert.Contains("entry.Column.Width = entry.Width;", code);
        Assert.Contains("ApplyOrder(latest.Order);", code);
        Assert.Contains("generation == _profileGeneration", code);
        Assert.Contains("_entries.Where(x => !x.Excluded)", code);
        Assert.Contains("if (!protectedColumn && canSet(item.IsChecked))", code);
        Assert.Contains("visible => Current() && (visible || CanHide(entry.Column))", code);
        Assert.Contains("var retained = _entries.Where(e => grid.Columns.Contains(e.Column)).ToArray();", code);
        Assert.Contains("foreach (var entry in retained.Where(x => !x.Excluded))", code);
        Assert.Contains("ApplyProfile(Read(), restoreDefaults: retained is { Length: > 0 });", code);
    }

    [Fact]
    public void EstimateAndOrdinaryTablesShareMenuPresentationButKeepTheirOwnPolicies()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "TableColumnMenu.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var common = File.ReadAllText(Path.Combine(app, "TableColumnMenu.cs"));
        var code = File.ReadAllText(Path.Combine(app, "EstimateView.xaml.cs"));
        var start = code.IndexOf("private void ShowEstimateColumns(", StringComparison.Ordinal);
        var end = code.IndexOf("private void ToggleTotals_Click(", start, StringComparison.Ordinal);
        var estimate = code[start..end];
        Assert.Contains("TableColumnMenu.AddVisibilityHeading(menu)", estimate);
        Assert.Contains("TableColumnMenu.AddVisibilityToggle(menu, column", estimate);
        Assert.Contains("AddVisibilityToggle(menu, entry.Column", common);
        Assert.Contains("StaysOpenOnClick = true", common);
        Assert.Contains("item.IsChecked = column.Visibility == Visibility.Visible;", common);
        Assert.DoesNotContain("new MenuItem", estimate);
        foreach (var command in new[] { "ShowAll", "ResetVisibility", "ResetWidths", "ResetOrder" })
        {
            Assert.Contains("TableColumnMenu.LayoutCommand." + command, estimate);
            Assert.Contains("AddLayoutCommand(menu, LayoutCommand." + command, common);
        }
        Assert.Contains("protectedSnapshot.SetEquals(snapshot.Where(Protected))", estimate);
        Assert.Contains("_uiSettings.ResetPurchaseVisibility();", estimate);
        Assert.Contains("SetInlineStageColumnVisibility(column, visible)", estimate);
        Assert.Contains("ResetEstimateOrder();", estimate);
        Assert.Contains("SaveEstimateUiSettings();", estimate);
    }

    [Fact]
    public void ProgrammaticallyCreatedTablesHaveExplicitColumnLayoutRoutes()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        // New programmatically created grids must be reviewed as well as XAML.
        // Match direct or target-typed creation and the shared factory.
        var routes = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["PtoVorWindow.cs"] = ["EnableAutoGenerated(_preview,"],
            ["MetalDialogs.cs"] = ["SetKey(grid,"],
            ["MainWindow.KpArchive.cs"] = ["SetKey(grid,"],
            ["CatalogPickerWindow.cs"] = ["SetKey(_items,"],
            ["PtoCertificatesWindow.cs"] = ["SetKey(_grid,"],
            ["ActSectionAmountsDialog.cs"] = ["SetKey(_grid,"],
            ["EstimateView.SpecUpdate.cs"] = ["SetKey(grid,", "SetKey(table,"],
            ["ProcurementRequestDialog.cs"] = ["SetKey(_grid,"],
            ["AttachmentWindow.cs"] = ["SetKey(_grid,"],
            ["ProcurementMovementDialog.cs"] = ["SetKey(_grid,"],
            ["PeopleImportPreviewWindow.cs"] = ["EnableAutoGenerated(_people,", "EnableAutoGenerated(_cars,"],
            ["ProcurementShopOrderPreview.cs"] = ["SetKey(_grid,"],
            ["SummaryRoundTripUi.cs"] = ["SetKey(grid,"],
            ["ExcelImportPreviewWindow.cs"] = ["SetKey(_table,"],
            ["WorkspaceQueryWindows.cs"] = ["SetKey(_items,", "SetKey(_history,"],
            ["MetalRegisterWindow.cs"] = ["RefreshDynamic(_table,"],
            ["ExcelExistingUpdatePreviewWindow.cs"] = ["SetKey(_grid,"]
        };
        var constructor = new System.Text.RegularExpressions.Regex(
            @"\bnew\s+DataGrid\b\s*(?:\(|\{|\r?\n)|\bDataGrid\s+\w+\s*=\s*(?:new\s*\(|WorkspaceWindowUi\.Table\s*\(|NewGrid\s*\()",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
                     .Where(f => !Path.GetRelativePath(app, f).Split(Path.DirectorySeparatorChar)
                         .Any(p => p is "obj" or "bin")))
        {
            var code = File.ReadAllText(file);
            if (!constructor.IsMatch(code)) continue;
            var name = Path.GetFileName(file);
            Assert.True(routes.TryGetValue(name, out var markers), "Unreviewed programmatic DataGrid: " + name);
            found.Add(name);
            // Count creation sites as well as file-level markers. Otherwise a
            // second unregistered table in an already reviewed file passes.
            // These two files contain one shared factory each, in addition to
            // the two registered consumers of that factory.
            var factorySites = name is "PeopleImportPreviewWindow.cs" or "WorkspaceQueryWindows.cs" ? 1 : 0;
            Assert.Equal(markers!.Length + factorySites, constructor.Matches(code).Count);
            foreach (var marker in markers)
                Assert.Contains("TableColumnMenu." + marker, code);
        }
        Assert.Equal(routes.Keys.Order(), found.Order());
    }
}
