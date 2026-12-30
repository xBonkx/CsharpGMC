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
        var app = AppResourceSource.AppDirectory();
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace local = "clr-namespace:GmcSmeta.App";
        var profiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var specials = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var file in AppResourceSource.EnumerateSources(app, "*.xaml"))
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
                else if (location == "EstimateView.xaml:EstimateGrid")
                    specials.Add(location);
                else missing.Add(location + ": no column menu route");
            }
        }
        Assert.Empty(missing);
        Assert.Equal("EstimateView.xaml:EstimateGrid", Assert.Single(specials));
        Assert.NotEmpty(profiles);
        Assert.Contains("TableColumnMenu.InstallHeaderMenu(EstimateGrid", File.ReadAllText(Path.Combine(app, "EstimateView.xaml.cs")));
        Assert.False(File.Exists(Path.Combine(app, "StagesDialog.xaml"))); // retired standalone; inline stages share EstimateGrid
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
        Assert.Contains("ApplyOrder(latest.Order, Current);", code);
        Assert.Contains("generation == _profileGeneration", code);
        Assert.Contains("grid.IsEnabled &&", code);
        Assert.Contains("private bool Ready() => !_applying && CanChange(grid) && SameColumns();", code);
        Assert.Contains("snapshot.Where(x => !x.Excluded)", code);
        Assert.Contains("if (!protectedColumn && canSet(item.IsChecked))", code);
        Assert.Contains("visible => Current() && (visible || CanHide(entry.Column))", code);
        Assert.Contains("var retained = _entries.Where(e => grid.Columns.Contains(e.Column)).ToArray();", code);
        Assert.Contains("foreach (var entry in retained.Where(x => !x.Excluded))", code);
        Assert.Contains("ApplyProfile(Read(), restoreDefaults: retained is { Length: > 0 });", code);
    }

    [Fact]
    public void ColumnCommandsRejectARealizedEditorEvenWithoutAPendingCollectionTransaction()
    {
        var app = AppResourceSource.AppDirectory();
        var menu = File.ReadAllText(Path.Combine(app, "TableColumnMenu.cs"));
        var gateStart = menu.IndexOf("bool CanChange(DataGrid grid)", StringComparison.Ordinal);
        var gateEnd = menu.IndexOf("internal static string Title", gateStart, StringComparison.Ordinal);
        var gate = menu[gateStart..gateEnd];
        Assert.Contains("grid.IsEnabled", gate);
        Assert.Contains("!GridEditInteraction.HasLayoutBlockingEdit(grid)", gate);
        var shared = File.ReadAllText(Path.Combine(app, "GridEditInteraction.cs"));
        var sharedStart = shared.IndexOf("bool HasLayoutBlockingEdit", StringComparison.Ordinal);
        Assert.True(sharedStart >= 0);
        var sharedEnd = shared.IndexOf("internal static bool HasActiveCellEditor", sharedStart, StringComparison.Ordinal);
        var guard = shared[sharedStart..sharedEnd];
        Assert.Contains("HasPendingEdit(grid) || EditingCellContent(grid) is not null", guard);
        Assert.DoesNotContain("IsKeyboardFocusWithin", guard);
        Assert.Contains("if (CanChange(grid)) open(header, placement);", menu);
        Assert.Contains("private bool Ready() => !_applying && CanChange(grid) && SameColumns();", menu);

        var estimate = File.ReadAllText(Path.Combine(app, "EstimateView.xaml.cs"));
        var entry = estimate.IndexOf("private void ShowEstimateColumns(", StringComparison.Ordinal);
        var end = estimate.IndexOf("private void ToggleTotals_Click(", entry, StringComparison.Ordinal);
        var route = estimate[entry..end];
        Assert.Contains("if (_detached || !TableColumnMenu.CanChange(EstimateGrid)) return;", route);
        Assert.Contains("bool Current() => !_detached && TableColumnMenu.CanChange(EstimateGrid)", route);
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
        Assert.Contains("TableColumnMenu.ApplyVisibilityChanges(items, Editable", estimate);
        Assert.Contains("ApplyVisibilityChanges(editable.Select", common);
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
    public void OrdinaryVisibilityCommandsRecheckProfileAfterSynchronousColumnChange()
    {
        var common = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "TableColumnMenu.cs"));
        var apply = common[common.IndexOf("ApplyVisibilityChanges(", StringComparison.Ordinal)..
            common.IndexOf("internal enum LayoutCommand", StringComparison.Ordinal)];
        var mutate = apply.IndexOf("if (allowed(column)) apply(column);", StringComparison.Ordinal);
        Assert.True(mutate >= 0);
        Assert.Contains("if (current?.Invoke() == false) return false;", apply[..mutate]);
        Assert.Contains("if (current?.Invoke() == false) return false;", apply[mutate..]);
        var menu = common[common.IndexOf("internal bool Populate(", StringComparison.Ordinal)..
            common.IndexOf("private void SaveVisibility(", StringComparison.Ordinal)];
        Assert.Contains("if (Current()) SaveVisibility(new[] { entry });", menu);
        Assert.Contains("column => column.Visibility = Visibility.Visible, Current))", menu);
        Assert.Contains("column => column.Visibility = Visibility.Collapsed, Current))", menu);
    }

    [Fact]
    public void OrdinaryWidthResetDoesNotPersistAReboundProfile()
    {
        var common = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "TableColumnMenu.cs"));
        var start = common.IndexOf("AddLayoutCommand(menu, LayoutCommand.ResetWidths, Current", StringComparison.Ordinal);
        var end = common.IndexOf("AddLayoutCommand(menu, LayoutCommand.ResetOrder", start, StringComparison.Ordinal);
        var body = common[start..end];
        var set = body.IndexOf("entry.Column.Width = entry.Width;", StringComparison.Ordinal);
        var save = body.IndexOf("Save(prefs => { prefs.Widths.Clear(); prefs.SummaryWidthPriority = null; });", StringComparison.Ordinal);
        Assert.True(set >= 0 && save > set);
        Assert.Contains("if (!Current()) return;", body[..set]);
        Assert.Contains("if (!Current()) return;", body[set..save]);
        var flex = body.IndexOf("flex.Column.Width = flex.Width;", StringComparison.Ordinal);
        var saveFlex = body.IndexOf("Save(prefs => prefs.Widths.Remove(flex.Id));", StringComparison.Ordinal);
        Assert.True(flex > save && saveFlex > flex);
        Assert.Contains("if (!Current()) return;", body[flex..saveFlex]);
    }

    [Fact]
    public void ProgrammaticallyCreatedTablesHaveExplicitColumnLayoutRoutes()
    {
        var app = AppResourceSource.AppDirectory();
        // One registry owns direct constructors, factory consumers and menu routes.
        // Keep both discovery patterns: the wider direct pattern catches qualified
        // constructors; the route pattern also recognizes typed factory consumers.
        var routes = new Dictionary<string, (int Direct, int Workspace, int People, string[] Markers)>(StringComparer.Ordinal)
        {
            ["PtoVorWindow.cs"] = (1, 0, 0, ["EnableAutoGenerated(_preview,"]),
            ["MetalDialogs.cs"] = (1, 0, 0, ["SetKey(grid,"]),
            ["MainWindow.KpArchive.cs"] = (1, 0, 0, ["SetKey(grid,"]),
            ["MainWindow.AccessListHistory.cs"] = (0, 1, 0, ["SetKey(grid, showOrders ? \"issued-orders-history\" : \"access-list-history\")"]),
            ["MainWindow.ObjectLetterHeaders.cs"] = (0, 1, 0, ["SetKey(grid, showObject ? \"letters-all-objects\" : \"letters-in-object\")"]),
            ["CatalogPickerWindow.cs"] = (0, 1, 0, ["SetKey(_items,"]),
            ["PtoCertificatesWindow.cs"] = (1, 0, 0, ["SetKey(_grid,"]),
            ["ActSectionAmountsDialog.cs"] = (1, 0, 0, ["SetKey(_grid,"]),
            ["EstimateView.SpecUpdate.cs"] = (2, 0, 0, ["SetKey(grid,", "SetKey(table,"]),
            ["ProcurementRequestDialog.cs"] = (1, 0, 0, ["SetKey(_grid,"]),
            ["AttachmentWindow.cs"] = (1, 0, 0, ["SetKey(_grid,"]),
            ["ProcurementMovementDialog.cs"] = (1, 0, 0, ["SetKey(_grid,"]),
            ["PeopleImportPreviewWindow.cs"] = (1, 0, 2, ["EnableAutoGenerated(_people,", "EnableAutoGenerated(_cars,"]),
            ["ProcurementShopOrderPreview.cs"] = (1, 0, 0, ["SetKey(_grid,"]),
            ["SummaryRoundTripUi.cs"] = (1, 0, 0, ["SetKey(grid,"]),
            ["ExcelImportPreviewWindow.cs"] = (1, 0, 0, ["SetKey(_table,"]),
            ["WorkspaceQueryWindows.cs"] = (1, 2, 0, ["SetKey(_items,", "SetKey(_history,"]),
            ["MetalRegisterWindow.cs"] = (1, 0, 0, ["RefreshDynamic(_table,"]),
            ["ExcelExistingUpdatePreviewWindow.cs"] = (1, 0, 0, ["SetKey(_grid,"])
        };
        var direct = new System.Text.RegularExpressions.Regex(
            @"\bnew\s+(?:System\.Windows\.Controls\.)?DataGrid\b|\bDataGrid\s+\w+\s*=\s*new\s*\(");
        var workspace = new System.Text.RegularExpressions.Regex(@"\bWorkspaceWindowUi\.Table\s*\(");
        var people = new System.Text.RegularExpressions.Regex(@"\bDataGrid\s+\w+\s*=\s*NewGrid\s*\(");
        var constructor = new System.Text.RegularExpressions.Regex(
            @"\bnew\s+DataGrid\b\s*(?:\(|\{|\r?\n)|\bDataGrid\s+\w+\s*=\s*(?:new\s*\(|WorkspaceWindowUi\.Table\s*\(|NewGrid\s*\()|\bvar\s+\w+\s*=\s*WorkspaceWindowUi\.Table\s*\(",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var found = new HashSet<string>(StringComparer.Ordinal);
        var errors = new List<string>();
        foreach (var file in AppResourceSource.EnumerateSources(app, "*.cs"))
        {
            var code = File.ReadAllText(file);
            var d = direct.Matches(code).Count;
            var w = workspace.Matches(code).Count;
            var p = people.Matches(code).Count;
            var c = constructor.Matches(code).Count;
            if (d + w + p + c == 0) continue;
            var name = Path.GetRelativePath(app, file).Replace('\\', '/');
            if (!routes.TryGetValue(name, out var route))
            {
                errors.Add(name + ": unreviewed programmatic DataGrid or factory consumer");
                continue;
            }
            found.Add(name);
            if ((d, w, p) != (route.Direct, route.Workspace, route.People))
                errors.Add($"{name}: direct/factory sites {d}/{w}/{p}, expected {route.Direct}/{route.Workspace}/{route.People}");
            if (c != route.Direct + route.Workspace + route.People)
                errors.Add($"{name}: constructor/consumer sites {c}, expected {route.Direct + route.Workspace + route.People}");
            var factorySites = name is "PeopleImportPreviewWindow.cs" or "WorkspaceQueryWindows.cs" ? 1 : 0;
            if (c != route.Markers.Length + factorySites)
                errors.Add($"{name}: creation sites do not match menu routes");
            foreach (var marker in route.Markers)
                if (!code.Contains("TableColumnMenu." + marker, StringComparison.Ordinal))
                    errors.Add(name + ": missing menu route " + marker);
        }
        foreach (var missing in routes.Keys.Except(found, StringComparer.Ordinal))
            errors.Add(missing + ": registered grid no longer found");
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }
    [Fact]
    public void ManualReorderDoesNotPersistAReboundProfile()
    {
        var common = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "TableColumnMenu.cs"));
        var start = common.IndexOf("internal void SaveOrder()", StringComparison.Ordinal);
        var end = common.IndexOf("internal void ResizeStarted(", start, StringComparison.Ordinal);
        var save = common[start..end];
        var capture = save.IndexOf("var snapshot = _entries;", StringComparison.Ordinal);
        var generation = save.IndexOf("var generation = _profileGeneration;", StringComparison.Ordinal);
        var guard = save.IndexOf("bool SameProfile() => MatchesProfile(snapshot, generation);", StringComparison.Ordinal);
        var apply = save.IndexOf("if (!ApplyOrder(preferred, SameProfile)) return;", StringComparison.Ordinal);
        var persist = save.IndexOf("Save(prefs => prefs.Order = order);", StringComparison.Ordinal);
        Assert.True(capture >= 0 && generation > capture && guard > generation && apply > guard && persist > apply);
        Assert.Contains("ReferenceEquals(snapshot, _entries) && generation == _profileGeneration", common);
    }

    [Fact]
    public void OrdinaryOrderResetStopsBetweenDisplayIndexWritesAndDoesNotSaveAnotherProfile()
    {
        var common = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "TableColumnMenu.cs"));
        Assert.Contains("bool SameProfile() => MatchesProfile(snapshot, generation);", common);
        Assert.Contains("ReferenceEquals(snapshot, _entries) && generation == _profileGeneration", common);
        var apply = common.IndexOf("private bool ApplyOrder", StringComparison.Ordinal);
        Assert.True(apply >= 0);
        var end = common.IndexOf("private bool SameColumns()", apply, StringComparison.Ordinal);
        var body = common[apply..end];
        var guard = body.IndexOf("if (stillBound?.Invoke() == false) return false;", StringComparison.Ordinal);
        var set = body.IndexOf(".DisplayIndex = i;", StringComparison.Ordinal);
        var lastGuard = body.IndexOf("return stillBound?.Invoke() != false;", StringComparison.Ordinal);
        Assert.True(guard >= 0 && set > guard && lastGuard > set);
        var reset = common.IndexOf("AddLayoutCommand(menu, LayoutCommand.ResetOrder, () => Current()", StringComparison.Ordinal);
        Assert.True(reset >= 0);
        var check = common.IndexOf("if (!ApplyOrder(Array.Empty<string>(), SameProfile)) return;", reset, StringComparison.Ordinal);
        var save = common.IndexOf("Save(prefs => prefs.Order.Clear());", reset, StringComparison.Ordinal);
        Assert.True(check > reset && save > check);
    }

    [Fact]
    public void WidthResetRetiresPendingResizeOfTheSameProfileWithoutInvalidatingOtherSettings()
    {
        var common=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"TableColumnMenu.cs"));
        var reset=common[common.IndexOf("AddLayoutCommand(menu, LayoutCommand.ResetWidths, Current",StringComparison.Ordinal)..
            common.IndexOf("// Restore only the flexible KS name column",StringComparison.Ordinal)];
        var retire=reset.IndexOf("++_widthResetGeneration;",StringComparison.Ordinal);
        var setters=reset.IndexOf("entry.Column.Width = entry.Width;",StringComparison.Ordinal);
        var save=reset.IndexOf("prefs.Widths.Clear(); prefs.SummaryWidthPriority = null;",StringComparison.Ordinal);
        Assert.True(retire>=0 && retire<setters && setters<save);
        Assert.Contains("_resizeStart = null;",reset);
        Assert.Contains("_summaryFit.Suspended = false;",reset);
        Assert.Contains("_documentFit.Suspended = false;",reset);
        Assert.DoesNotContain("++_profileGeneration",reset);
        Assert.DoesNotContain("prefs.Hidden",reset);
        Assert.DoesNotContain("prefs.Order",reset);
        var complete=common[common.IndexOf("private void CompleteResize(ResizeStart? before)",StringComparison.Ordinal)..];
        Assert.Contains("var widthResetGeneration = _widthResetGeneration;",complete);
        Assert.Contains("widthResetGeneration != _widthResetGeneration) return;",complete);
        Assert.Contains("SaveWidths(before, widthResetGeneration)",complete);
        Assert.Contains("if (!ProfileStillBound(entries, generation) || widthResetGeneration != _widthResetGeneration) return;",complete);
    }

    [Fact]
    public void ApplyingPersistedProfileCannotContinueAfterAProfileRebind()
    {
        var common = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "TableColumnMenu.cs"));
        var start = common.IndexOf("private void ApplyProfile(Preferences latest", StringComparison.Ordinal);
        var end = common.IndexOf("private bool CanHide(", start, StringComparison.Ordinal);
        var apply = common[start..end];
        Assert.Contains("var snapshot = _entries;", apply);
        Assert.Contains("var generation = ++_profileGeneration;", apply);
        Assert.Contains("bool Current() => ProfileStillBound(snapshot, generation);", apply);
        Assert.Equal(4, apply.Split("if (!Current()) return;", StringSplitOptions.None).Length - 1);
        Assert.Contains("ApplyOrder(latest.Order, Current);", apply);
        Assert.Contains("finally { _applying = wasApplying; }", apply);
    }

}
