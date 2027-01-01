using System.Data;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.App.EstimateView.MaterialsRow;

namespace GmcSmeta.App.Checks;

// The mounted WPF toolbar and production view projector use an ordinary
// private profile and the existing synthetic writer. No SQL instance.
internal static class MaterialsViewMenuChecks
{
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")))
            throw new InvalidOperationException("CTX-026 requires private desktop and no SQL target");
        const int contract = 41, obj = 14, firstSystem = 7, secondSystem = 8, count = 2601;
        const string uniqueName = "Unique-edit long name for the actual WPF viewport\r\nSecond line of the same raw name";
        var roots = Enumerable.Range(1, count).Select(i =>
        {
            int system = i % 2 == 0 ? secondSystem : firstSystem;
            decimal price = i == 1 || i % 19 != 0 ? 10m : 0m;
            decimal? plan = i == 1 || i % 17 != 0 ? 3m : null;
            return new EstimateRow(RowKind.Position, 1, i, i, false, i.ToString(),
                i == 1 ? uniqueName : $"Material {i % 201:D3}", "u", 2m, price, price * 2m,
                plan, false, "") { SystemId = system };
        }).ToArray();
        var sale = roots.Sum(r => r.Amount);
        var doc = new EstimateDocument(contract, "KP", "KP", "", "", "kp", 0, false, false, "",
            2, count, roots, roots, new(contract, "kp", "kp", 0, sale, 0, sale, sale, 0, count))
            { RoundRows = true, SmrMode = "sum", Statistics = new(sale, 0, 0) };
        var positions = roots.Select(r => new CostMaterialsPosition(r.Id, r.SystemId, null, r.Name, r.Unit,
            r.Qty, r.Price, r.PurchasePrice, null, r.Id % 2 == 0 ? "Supplier B" : "Supplier A",
            r.Id % 5 == 0 ? "#FDE68A" : "", "", false) { IsAreaSummary = r.Id == 3 }).ToList();
        positions.Add(new(6001, secondSystem, 2, "Ordinary component", "u", 1m, 0m, 2m, null, "", "", "", false));
        positions.Add(new(6002, firstSystem, 3, "Area component", "u", 1m, 0m, 2m, null, "", "", "", false));
        var data = new CostMaterialsData([(firstSystem, "Section A", false, null),
            (secondSystem, "Section B", false, null)], positions, 0m, null, false);
        var originalData = positions.ToArray();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var oldTableProfile = TableColumnMenu.TestProfileDirectory;
        string profile = Path.Combine(Path.GetTempPath(), "gmc-ctx026-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        TableColumnMenu.TestProfileDirectory = profile;
        try
        {
            using var h = new ScopedEnterHarness(doc);
            var priorWrap = NameWrapPreference.Current.IsEnabled;
            object? Call(string name, params object?[] args) =>
                typeof(EstimateView).GetMethod(name, flags)!.Invoke(h.Page, args);
            void Need(bool ok, string detail)
            {
                if (!ok) throw new InvalidOperationException("CTX-026 " + detail);
            }
            Call("EnsureMaterialsView");
            h.Set("_estimate", null);
            h.Page.RetentionCostMode("materials");
            var view = (EstimateMaterialsPanel)((Border)h.Page.FindName("MaterialsPanel")).Child;
            var grid = view.MaterialsGrid;
            h.WaitMountedCostGrid(grid);
            h.Set("_estimate", doc);
            var edited = roots[0];
            var numbers = new Dictionary<(long,string), SqlScopedNumericCell>();
            foreach (var (field, value) in new (string,double?)[] {
                ("qty", 2d), ("price", 10d), ("purchase_price", 3d), ("work_price", null), ("area_manual", null) })
                numbers.Add((edited.Id, field), ScopedEnterHarness.Number(h.Cursor, contract, obj, edited, field, value));
            var cellFactory = typeof(EstimateView).GetNestedType("ScopedCells", BindingFlags.NonPublic)!
                .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .Single(c => c.GetParameters().Length == 3);
            var cells = cellFactory.Invoke([new Dictionary<long,SqlNoteWriteBaseline>(), numbers,
                new Dictionary<(long,string),SqlNoteWriteBaseline>()]);
            h.Set("_scopedMaterialsCells", cells);
            h.Set("_scopedCells", cells);
            h.Set("_scopedMaterialsCursor", h.Cursor);
            h.Set("_materialsFeedBasis", h.Cursor);
            h.Set("_materialsFeedObserved", h.Cursor);
            h.Set("_materialsFeedKinds", h.Get("_scopedFeedKinds"));
            h.Set("_materialsRevision", h.Get("_serverRevision"));
            h.Set("_materialsMode", "kp");
            h.Set("_materialsSort", "kp");
            h.Set("_materialsData", data);
            Call("MaterialsPrepareCache");
            Call("MaterialsRebuild", false, false);
            h.Window.Activate();
            h.Window.UpdateLayout();

            string Mode() => (string)h.Get("_materialsMode")!;
            string Sort() => (string)h.Get("_materialsSort")!;
            Row[] Rows() => grid.Items.OfType<Row>().ToArray();
            Row Target() => Rows().Single(r => r.PositionId == edited.Id && !r.IsGroup && !r.IsSystemHeader);
            DataGridColumn Column(string path) => grid.Columns.Single(c => c.ClipboardContentBinding is
                Binding b && b.Path?.Path == path);
            var valueColumn = Column("PriceText");
            void Select(Row row, DataGridColumn column)
            {
                grid.ScrollIntoView(row, column);
                h.Window.UpdateLayout();
                grid.CurrentCell = new DataGridCellInfo(row, column);
                grid.SelectedCells.Clear();
                grid.SelectedCells.Add(grid.CurrentCell);
                h.Window.UpdateLayout();
            }
            void Current()
            {
                var cell = grid.CurrentCell;
                Need(cell.IsValid && cell.Item is Row current && current.PositionId == edited.Id &&
                    ReferenceEquals(cell.Column, valueColumn) && grid.SelectedCells.Contains(cell) &&
                    Rows().Any(r => ReferenceEquals(r, current)), "current/selected logical root or column lost");
            }
            var rev = h.Get("_materialsRevision");
            var originalCursor = h.Get("_scopedMaterialsCursor");
            var history = (System.Collections.IList)h.Get("_scopedUndo")!;
            int initialHistory = history.Count;
            string[] Tiles() => [view.MatTileRevValue.Text, view.MatTileCostValue.Text, view.MatTileMarginValue.Text];
            var originalTiles = Tiles();
            void NoWrite()
            {
                var currentHistory = h.Get("_scopedUndo") as System.Collections.IList;
                Need(h.Submitted.Length == 0 && ReferenceEquals(currentHistory, history) &&
                    currentHistory!.Count == initialHistory &&
                    ReferenceEquals(h.Get("_materialsData"), data) && positions.SequenceEqual(originalData, ReferenceEqualityComparer.Instance) &&
                    Equals(h.Get("_materialsRevision"), rev) && ReferenceEquals(h.Get("_scopedMaterialsCursor"), originalCursor) &&
                    Tiles().SequenceEqual(originalTiles), "view-only action changed raw source, cursor, journal or amounts");
            }
            var groupButton = view.MaterialsGroupingButton;
            var sortButton = view.MaterialsSortingButton;
            var resetButton = view.MaterialsResetViewButton;
            string[] modes = ["kp", "same", "sup", "sup_same"];
            string[] sorts = ["kp", "name", "cost_up", "cost_down", "costsum", "markup", "color"];
            static IEnumerable<T> Walk<T>(DependencyObject root) where T : DependencyObject
            {
                if (root is T found) yield return found;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                    foreach (var item in Walk<T>(VisualTreeHelper.GetChild(root, i))) yield return item;
            }
            void Menu(Button owner, Action<MenuItem[]> use)
            {
                Need(owner.IsLoaded && owner.IsVisible && owner.IsEnabled, "toolbar owner unavailable");
                ContextMenu? Find() => PresentationSource.CurrentSources.OfType<PresentationSource>()
                    .Where(s => s.RootVisual is not Window and not null)
                    .SelectMany(s => Walk<ContextMenu>(s.RootVisual))
                    .SingleOrDefault(m => m.IsOpen && ReferenceEquals(m.PlacementTarget, owner));
                owner.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ScopedEnterHarness.Wait(() => Find() is not null, "actual CTX-026 popup");
                var popup = Find()!;
                try { use(popup.Items.OfType<MenuItem>().ToArray()); }
                finally { popup.IsOpen = false; }
            }
            void Click(MenuItem item)
            {
                Need(item.IsEnabled, "menu entry disabled");
                int routed = 0;
                RoutedEventHandler witness = (_, _) => routed++;
                item.Click += witness;
                try { item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); }
                finally { item.Click -= witness; }
                Need(routed == 1, "menu click did not route exactly once");
            }
            void Settled(string mode, string sort)
            {
                ScopedEnterHarness.Wait(() => Mode() == mode && Sort() == sort &&
                    Call("MaterialsRowsPublished", data) is true &&
                    h.Get("_requestedMaterialsView") is null, $"CTX-026 settle {mode}/{sort}");
                h.Window.UpdateLayout();
            }
            void Chrome()
            {
                bool Blue(Button button) => button.BorderBrush is SolidColorBrush brush &&
                    brush.Color == Color.FromRgb(0x25, 0x63, 0xEB);
                Need(Blue(groupButton) == (Mode() != "kp") && Blue(sortButton) == (Sort() != "kp") &&
                    (resetButton.Visibility == Visibility.Visible) == (Mode() != "kp" || Sort() != "kp"),
                    "active blue borders or reset visibility wrong");
            }
            static object Shape(Row row) => (row.PositionId, row.SystemId, row.Parent?.PositionId,
                row.Parent?.Name, row.IsSystemHeader, row.IsGroup, row.IsSub, row.Name, row.Num,
                row.QtyText, row.AmountText, row.CostSumText, row.MarginText, string.Join(",", row.MemberIds));
            void Frame()
            {
                var labels = MaterialsProjection.SystemLabels(data.Systems);
                var canonical = Mode() == "kp" && Sort() == "kp"
                    ? EstimateView.MaterialsBuildKp(data, labels, () => MaterialsTileTotals.CountBySystem(data.Positions), default)
                    : EstimateView.MaterialsBuildOrderedRows(new MaterialsOrder().Order(contract, Mode(), Sort(),
                        MaterialsProjection.BuildLookup(data.Positions).Top, RowColorPalette.Colors), labels, Mode(), default);
                var expected = MaterialsVisibleRows.PrepareDetached(canonical, "", false, false, null, default).PreparedVisibleRows;
                Need(Rows().Select(Shape).SequenceEqual(expected.Select(Shape)), $"actual frame differs for {Mode()}/{Sort()}");
                Current(); Chrome(); NoWrite();
            }
            void ChooseGroup(string mode)
            {
                var sort = Sort();
                Menu(groupButton, all =>
                {
                    var choices = all.Where(i => i.IsCheckable).ToArray();
                    Need(choices.Length == 5 && choices.Take(4).Count(i => i.IsChecked) == 1 &&
                        choices[Array.IndexOf(modes, Mode())].IsChecked, "four actual grouping choices and wrap checkbox");
                    Click(choices[Array.IndexOf(modes, mode)]);
                });
                Settled(mode, sort); Frame();
            }
            void ChooseSort(string sort)
            {
                var mode = Mode();
                Menu(sortButton, all =>
                {
                    var choices = all.Where(i => i.IsCheckable).ToArray();
                    Need(choices.Length == 7 && choices.Count(i => i.IsChecked) == 1 &&
                        choices[Array.IndexOf(sorts, Sort())].IsChecked &&
                        all.Count(i => !i.IsEnabled && !i.IsCheckable) == 2,
                        "seven actual sorts and disabled frozen-sort explanation");
                    Click(choices[Array.IndexOf(sorts, sort)]);
                });
                Settled(mode, sort); Frame();
            }
            void Reset()
            {
                Need(resetButton.IsVisible && resetButton.IsEnabled, "reset not exposed");
                resetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Settled("kp", "kp"); Frame();
            }
            try
            {
                Need(Rows().Count(r => r.PositionId > 0) >= count, "large actual mounted table absent");
                var last = Rows().Single(r => r.PositionId == count);
                grid.ScrollIntoView(last, valueColumn);
                h.Window.UpdateLayout();
                Need(GridViewportOffsets.VisibleItems(grid).Contains(last), "last physical row not realized");
                Select(Target(), valueColumn);
                Need(GridViewportOffsets.VisibleItems(grid).Contains(Target()), "edited physical root not realized");
                Frame();

                // A genuine editor enters unchanged; there must be no writer,
                // and subsequent actual toolbar/filter actions keep its cell.
                var box = ScopedEnterHarness.Begin(grid, Target(), valueColumn)
                    ?? throw new Exception("CTX-026 unchanged editor unavailable");
                ScopedEnterHarness.Enter(grid);
                ScopedEnterHarness.Wait(() => !GridEditInteraction.HasLayoutBlockingEdit(grid), "CTX-026 edit retired");
                Select(Target(), valueColumn);
                Current(); NoWrite();
                foreach (var mode in modes.Skip(1)) ChooseGroup(mode);
                foreach (var sort in sorts.Skip(1)) ChooseSort(sort);
                Reset();

                // The actual menu reset, collapse and expand are commands,
                // not extra checked grouping choices. Check component membership.
                void GroupCommand(int index) => Menu(groupButton, all =>
                {
                    var actions = all.Where(i => i.IsEnabled && !i.IsCheckable).ToArray();
                    Need(actions.Length == 3 && actions.All(i => i.Icon is not null), "reset/collapse/expand commands");
                    Click(actions[index]);
                });
                ChooseGroup("sup");
                GroupCommand(0);
                Settled("kp", "kp"); Frame();
                bool Collapsed() => Rows().All(r => r.PositionId != 6001 && r.PositionId != 6002);
                bool Expanded() => Rows().Any(r => r.PositionId == 6001) && Rows().Any(r => r.PositionId == 6002);
                GroupCommand(1);
                ScopedEnterHarness.Wait(Collapsed, "actual collapse of both components");
                NoWrite();
                GroupCommand(2);
                ScopedEnterHarness.Wait(Expanded, "actual expansion of both components");
                NoWrite(); Current();
                GroupCommand(1);
                ScopedEnterHarness.Wait(Collapsed, "actual collapse before filter");

                void FilterSettled(Func<bool> ready, string detail)
                {
                    ScopedEnterHarness.Wait(ready, detail);
                    h.Window.UpdateLayout(); NoWrite();
                }
                view.MaterialsSearch.Text = "Unique-edit";
                FilterSettled(() => Rows().Where(r => r.PositionId > 0).Select(r => r.PositionId).SequenceEqual([1L]), "actual search filter");
                Current();
                view.MaterialsSearch.Text = "";
                FilterSettled(() => Rows().Count(r => r.PositionId > 0) == count, "search reset");
                view.MaterialsNoCostToggle.IsChecked = true;
                FilterSettled(() => Rows().Any(r => r.PositionId > 0) &&
                    Rows().Where(r => r.PositionId > 0).All(r => r.NoCostFlag), "actual missing-cost toggle");
                view.MaterialsNoCostToggle.IsChecked = false;
                FilterSettled(() => Rows().Count(r => r.PositionId > 0) == count, "missing-cost reset");
                view.MaterialsNoPriceToggle.IsChecked = true;
                FilterSettled(() => Rows().Any(r => r.PositionId > 0) &&
                    Rows().Where(r => r.PositionId > 0).All(r => r.NoPriceFlag), "actual missing-price toggle");
                view.MaterialsNoPriceToggle.IsChecked = false;
                FilterSettled(() => Rows().Count(r => r.PositionId > 0) == count, "missing-price reset");
                object? SystemId(object o) => o.GetType().GetProperty("Id")!.GetValue(o);
                var picker = view.MaterialsSystemFilter;
                var section = picker.Items.Cast<object>().Single(o => Equals(SystemId(o), (long)firstSystem));
                var allSections = picker.Items.Cast<object>().Single(o => SystemId(o) is null);
                Select(Target(), valueColumn);
                picker.SelectedItem = section;
                FilterSettled(() => Rows().Any(r => r.PositionId > 0) &&
                    Rows().Where(r => r.PositionId > 0).All(r => r.SystemId == firstSystem), "actual system filter");
                Current();
                picker.SelectedItem = allSections;
                FilterSettled(() => Rows().Count(r => r.PositionId > 0) == count, "system reset");
                Current();

                // Change only the real name-display preference in the private
                // profile, no OS DPI changes or edits to the underlying name.
                void Wrap(bool wrap) => Menu(groupButton, all =>
                {
                    var item = all.Where(i => i.IsCheckable).Last();
                    Need(item.IsChecked == NameWrapPreference.Current.IsEnabled, "wrap checkbox does not reflect its preference");
                    if (item.IsChecked == wrap) return;
                    int routed = 0;
                    RoutedEventHandler witness = (_, _) => routed++;
                    item.Click += witness;
                    try
                    {
                        var peer = new MenuItemAutomationPeer(item);
                        string provider;
                        if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
                        {
                            provider = "Invoke";
                            invoke.Invoke();
                        }
                        else if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle)
                        {
                            provider = "Toggle";
                            toggle.Toggle();
                        }
                        else throw new InvalidOperationException("CTX-026 actual wrap menu has no automation action");
                        Console.WriteLine($"CTX026_WRAP_ACTION provider={provider} requested={wrap} routed={routed} checked={item.IsChecked} preference={NameWrapPreference.Current.IsEnabled}");
                        ScopedEnterHarness.Wait(() => routed == 1 && item.IsChecked == wrap &&
                            NameWrapPreference.Current.IsEnabled == wrap, "actual CTX-026 wrap checkbox toggle");
                    }
                    finally { item.Click -= witness; }
                });
                var nameColumn = Column("Name");
                double RequireWrappedName(bool wrapped)
                {
                    var row = Target();
                    var mountedSource = grid.ItemsSource;
                    Need(row.Name == uniqueName && row.PreviewIdentityName == uniqueName &&
                        row.Source?.Name == uniqueName && ReferenceEquals(row.Source, originalData[0]) &&
                        originalData[0].Name == uniqueName, "raw multiline source changed");
                    // Materials also wrap unusually wide numeric values. Its
                    // adaptive row height remains Auto in both name modes.
                    Need(AdaptiveGridRowHeight.GetEnabled(grid) &&
                        AdaptiveGridRowHeight.GetAutoForWrappedValues(grid) && double.IsNaN(grid.RowHeight),
                        "Materials adaptive row-height policy changed");
                    var expected = wrapped ? uniqueName : uniqueName.Replace("\r\n", " ", StringComparison.Ordinal);
                    var wrapping = wrapped ? TextWrapping.Wrap : TextWrapping.NoWrap;
                    var trimming = wrapped ? TextTrimming.None : TextTrimming.CharacterEllipsis;
                    grid.ScrollIntoView(row, nameColumn);
                    grid.UpdateLayout();
                    h.Window.UpdateLayout();
                    TextBlock? Display()
                    {
                        var content = nameColumn.GetCellContent(row);
                        return content is null ? null : Walk<TextBlock>(content).SingleOrDefault(t =>
                            ReferenceEquals(t.DataContext, row) && t.Text == expected &&
                            t.TextWrapping == wrapping && t.TextTrimming == trimming && t.IsVisible &&
                            t.ActualHeight > 0 && t.ActualWidth > 0);
                    }
                    ScopedEnterHarness.Wait(() => Display() is not null, "actual CTX-026 wrapped/compact name display");
                    var display = Display()!;
                    Need(ReferenceEquals(grid.ItemsSource, mountedSource) && Rows().Any(r => ReferenceEquals(r, row)),
                        "mounted raw row retired while changing name display");
                    return display.ActualHeight;
                }
                Wrap(false);
                var compactHeight = RequireWrappedName(false);
                Wrap(true);
                var wrappedHeight = RequireWrappedName(true);
                Need(wrappedHeight > compactHeight, "actual multiline name layout did not grow");
                Wrap(priorWrap);
                RequireWrappedName(priorWrap); NoWrite(); Current();
                var dpi = VisualTreeHelper.GetDpi(grid);
                Console.WriteLine($"CTX026_MENU_PASS roots={count} menu_groups=4 menu_sorts=7 filters=4 selection=true reset=true disclosure=true wrap=true raw_exact=true submitted=0 dpi={dpi.PixelsPerInchX:0}");

                // Positive routed edit alone generates one synthetic command.
                // Keep the native terminal explicitly out of this fixture.
                box = ScopedEnterHarness.Begin(grid, Target(), valueColumn)
                    ?? throw new Exception("CTX-026 changed editor unavailable");
                box.Text = "11";
                ScopedEnterHarness.Enter(grid);
                ScopedEnterHarness.Wait(() => h.Submitted.Length == 1, "CTX-026 one synthetic writer");
                var command = h.Submitted.Single();
                static string NativeValue(SqlWriteValue v) => v.Value switch
                {
                    null => "NULL",
                    double d => $"double:{d.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}/0x{BitConverter.DoubleToInt64Bits(d):X16}",
                    _ => v.Value.GetType().Name
                };
                var operands = command.Intent.Changes.Select(c =>
                    $"{c.Target.Entity}:{(c.Target.GuidId is null ? c.Target.Id.ToString() : "GUID")}:{c.Target.Field}:{NativeValue(c.Expected)}->{NativeValue(c.Desired)}");
                Console.WriteLine($"CTX026_EDIT_INTENT adapter={command.Adapter.GetType().Name} kind={command.Intent.Kind} count={command.Intent.Changes.Count} changes={string.Join("|", operands)}");
                // The scalar price writer always owns the exact formula-key
                // guard as well as the native price. A literal must leave that
                // absent key NULL, not silently ignore the second change.
                Need(command.Adapter is SqlPurchasePriceKeyCommand {
                        Field: SqlPositionNumericField.SalePrice, IsDirectMaterialsSalePrice: true } &&
                    command.Intent.ClientSessionId == h.Session && command.Intent.ProtocolEpoch == h.Cursor.ProtocolEpoch &&
                    command.Intent.OperationId != Guid.Empty && command.Intent.AtomicGroupId is null &&
                    command.Intent.Changes is [var formula, var nativePrice] &&
                    formula.Target == new SqlWriteTarget(SqlWriteEntity.Position, edited.Id, "formula_price") &&
                    formula.Expected.Value is null && formula.Desired.Value is null &&
                    nativePrice.Target == new SqlWriteTarget(SqlWriteEntity.Position, edited.Id, "price") &&
                    nativePrice.Expected.MatchesNative(10d) && nativePrice.Desired.MatchesNative(11d),
                    "changed editor wrong exact native price/formula ticket");
                Select(Target(), valueColumn);
                Current();
                h.AckNext();
                ScopedEnterHarness.AwaitSettledReceiptFence(h.Page);
                var currentHistory = h.Get("_scopedUndo") as System.Collections.IList;
                Need(h.Submitted.Length == 1 && ReferenceEquals(currentHistory, history) &&
                    currentHistory!.Count == initialHistory + 1, "own synthetic receipt missing or writer replayed");
                Current();
                Console.WriteLine("CTX026_EDIT_ROUTE_PASS submitted=1 receipt=1 selection=true terminal=HOLD sql=NONE");
            }
            finally
            {
                if (GridEditInteraction.HasLayoutBlockingEdit(grid)) grid.CancelEdit();
                NameWrapPreference.Current.SetEnabled(priorWrap);
            }
        }
        finally
        {
            TableColumnMenu.TestProfileDirectory = oldTableProfile;
            // Delete only the generated private test profile, never a user path.
            if (Directory.Exists(profile) && Path.GetFileName(profile).StartsWith("gmc-ctx026-", StringComparison.Ordinal))
                Directory.Delete(profile, true);
        }
    }
}
