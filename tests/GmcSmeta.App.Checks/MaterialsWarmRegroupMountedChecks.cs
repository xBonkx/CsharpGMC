using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.App.EstimateView.MaterialsRow;

namespace GmcSmeta.App.Checks;

// #990: actual mounted warm regroup, with the established isolated native-data
// harness. The formatter and view publication are production; no database.
internal static class MaterialsWarmRegroupMountedChecks
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Need(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException("#990 " + detail);
    }

    internal static void Run()
    {
        Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1" &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")) &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_CONNECTION")),
            "requires a private desktop and no configured SQL target");
        // Independent detached control: 2600 unformatted members, exact canonical
        // shape, changed source, missing/duplicate matching and cancelled formatting.
        MaterialsWarmRegroupChecks.Run();
        Console.WriteLine("R990_DETACHED_CONTROL_PASS exact_placement_members=2600 per_mode missing_duplicate_changed_source_cancel=true");
        const int contract = 41, system = 7, count = 2601, singletonId = 1301;
        string Name(int id) => id == singletonId ? "Unique retained anchor" :
            $"Same material {((id < singletonId ? id - 1 : id - 2) / 65):D2}";
        var roots = Enumerable.Range(1, count).Select(i =>
        {
            decimal qty = i % 5 + 1m, price = 12.675m;
            return new EstimateRow(RowKind.Position, 1, i, i, false, i.ToString(), Name(i), "u", qty,
                price, Money.Round2(qty * price), i % 3 == 0 ? null : 8.115m, false, "") { SystemId = system };
        }).ToArray();
        decimal sale = roots.Sum(r => r.Amount);
        var doc = new EstimateDocument(contract, "KP", "KP", "", "", "kp", 0, false, false, "", 1, count,
            roots, roots, new(contract, "kp", "kp", 0, sale, 0, sale, sale, 0, count))
            { RoundRows = true, SmrMode = "sum", Statistics = new(sale, 0, 0) };
        var positions = roots.Select(r => new CostMaterialsPosition(r.Id, system, null, r.Name, r.Unit,
            r.Qty, r.Price, r.PurchasePrice, r.Id % 5 == 0 ? 2.45m : null,
            r.Id % 2 == 0 ? "A" : "B", "", r.Id.ToString(), false)).ToList();
        var data = new CostMaterialsData([(system, "Section", false, null)], positions, 0m, null, false);
        var originalData = positions.ToArray();
        var oldProfile = TableColumnMenu.TestProfileDirectory;
        string profile = Path.Combine(Path.GetTempPath(), "gmc-990-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        TableColumnMenu.TestProfileDirectory = profile;
        try
        {
            using var h = new ScopedEnterHarness(doc);
            object? Call(string method, params object?[] args) => typeof(EstimateView).GetMethod(method, Flags)!.Invoke(h.Page, args);
            Call("EnsureMaterialsView"); h.Set("_estimate", null); h.Page.RetentionCostMode("materials");
            var panel = (EstimateMaterialsPanel)((Border)h.Page.FindName("MaterialsPanel")).Child;
            var grid = panel.MaterialsGrid; h.WaitMountedCostGrid(grid); h.Set("_estimate", doc);
            h.Set("_scopedMaterialsCursor", h.Cursor); h.Set("_materialsFeedBasis", h.Cursor); h.Set("_materialsFeedObserved", h.Cursor);
            h.Set("_materialsFeedKinds", h.Get("_scopedFeedKinds")); h.Set("_materialsRevision", h.Get("_serverRevision"));
            h.Set("_materialsMode", "kp"); h.Set("_materialsSort", "kp"); h.Set("_materialsData", data);
            Call("MaterialsPrepareCache"); Call("MaterialsRebuild", false, false);
            h.Window.Activate(); h.Window.UpdateLayout();
            void Layout()
            {
                h.Window.UpdateLayout();
                h.Window.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                h.Window.UpdateLayout();
            }
            string Mode() => (string)h.Get("_materialsMode")!;
            string Sort() => (string)h.Get("_materialsSort")!;
            Row[] Built() => ((IEnumerable<Row>)h.Get("_materialsBuilt")!).ToArray();
            Row[] Mounted() => grid.Items.OfType<Row>().ToArray();
            Row Singleton() => Built().Single(r => r.PositionId == singletonId && !r.IsGroup);
            var labels = MaterialsProjection.SystemLabels(data.Systems);
            var originalCursor = h.Get("_scopedMaterialsCursor"); var revision = h.Get("_materialsRevision");
            var history = (System.Collections.IList)h.Get("_scopedUndo")!; int historyCount = history.Count;
            string[] Tiles() => [panel.MatTileRevValue.Text, panel.MatTileCostValue.Text, panel.MatTileMarginValue.Text];
            var tiles = Tiles();
            var column = grid.Columns.Single(c => c.ClipboardContentBinding is Binding b && b.Path?.Path == "PriceText");
            var oldById = Built().Where(r => r.PositionId > 0).ToDictionary(r => r.PositionId);
            Need(oldById.Count == count && grid.IsLoaded && grid.IsVisible && Call("MaterialsRowsPublished", data) is true &&
                oldById.All(pair => ReferenceEquals(pair.Value.Source, positions[(int)pair.Key - 1])), "genuine warm native row admission");
            static object Shape(Row r) => new { r.Num, r.Name, r.PositionId, r.SystemId, r.Unit, r.QtyText, r.QtyRaw,
                r.PriceText, r.PriceRaw, r.AmountText, r.CostText, r.CostRaw, r.CostSumText, r.MarkupText, r.MarginText,
                r.MarginNegative, r.Supplier, r.NoteText, r.SystemLabel, r.NameIndent, r.IsGroup, r.IsSystemHeader,
                Parent = r.Parent?.Name, Grandparent = r.Parent?.Parent?.Name, r.NoCostFlag, r.NoPriceFlag,
                Members = string.Join(",", r.MemberIds) };
            void NoWrite()
            {
                Need(h.Submitted.Length == 0 && ReferenceEquals(h.Get("_scopedUndo"), history) && history.Count == historyCount &&
                    ReferenceEquals(h.Get("_materialsData"), data) && positions.SequenceEqual(originalData, ReferenceEqualityComparer.Instance) &&
                    Equals(h.Get("_materialsRevision"), revision) && Equals(h.Get("_serverRevision"), revision) &&
                    ReferenceEquals(h.Get("_scopedMaterialsCursor"), originalCursor) && Tiles().SequenceEqual(tiles),
                    "view changed data/cursor/tile/history or submitted a write");
            }
            void Frame(string query = "")
            {
                var expected = Mode() == "kp" && Sort() == "kp"
                    ? EstimateView.MaterialsBuildKp(data, labels, () => MaterialsTileTotals.CountBySystem(data.Positions), default)
                    : EstimateView.MaterialsBuildOrderedRows(new MaterialsOrder().Order(contract, Mode(), Sort(),
                        MaterialsProjection.BuildLookup(data.Positions).Top, RowColorPalette.Colors), labels, Mode(), default);
                var actual = Built(); var leaves = actual.Where(r => r.PositionId > 0).ToArray();
                Need(leaves.Length == count && leaves.All(r => ReferenceEquals(r, oldById[r.PositionId]) &&
                    ReferenceEquals(r.Source, positions[(int)r.PositionId - 1])) && actual.All(r => !r.RegroupMember),
                    $"{Mode()}/{Sort()} exact 2601 canonical leaf identities and no placeholders");
                Need(actual.Select(Shape).SequenceEqual(expected.Select(Shape)), $"{Mode()}/{Sort()} full hierarchy, numbers and displayed amounts");
                var visible = MaterialsVisibleRows.PrepareDetached(expected, query, false, false, null, default).PreparedVisibleRows;
                Need(Mounted().Select(Shape).SequenceEqual(visible.Select(Shape)), $"{Mode()}/{Sort()} actual mounted projection");
                NoWrite();
            }
            void Settled(string mode, string sort)
            {
                ScopedEnterHarness.Wait(() => Mode() == mode && Sort() == sort && Call("MaterialsRowsPublished", data) is true &&
                    h.Get("_requestedMaterialsView") is null, $"#990 settled {mode}/{sort}"); Layout();
            }
            void Direct(string mode, string sort = "kp") => Call("MaterialsSetView", mode, sort);
            static IEnumerable<T> Walk<T>(DependencyObject root) where T : DependencyObject
            {
                if (root is T found) yield return found;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                    foreach (var item in Walk<T>(VisualTreeHelper.GetChild(root, i))) yield return item;
            }
            void ChooseGroup(string mode)
            {
                string[] modes = ["kp", "same", "sup", "sup_same"];
                var owner = panel.MaterialsGroupingButton;
                ContextMenu? Popup() => PresentationSource.CurrentSources.OfType<PresentationSource>()
                    .Where(s => s.RootVisual is not Window and not null).SelectMany(s => Walk<ContextMenu>(s.RootVisual))
                    .SingleOrDefault(m => m.IsOpen && ReferenceEquals(m.PlacementTarget, owner));
                Need(owner.IsLoaded && owner.IsVisible && owner.IsEnabled, "warm grouping menu owner unavailable");
                owner.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ScopedEnterHarness.Wait(() => Popup() is not null, "#990 actual mounted grouping popup");
                var menu = Popup()!;
                try
                {
                    var choices = menu.Items.OfType<MenuItem>().Where(i => i.IsCheckable).Take(4).ToArray();
                    Need(choices.Length == 4 && choices.Count(i => i.IsChecked) == 1 && choices[Array.IndexOf(modes, Mode())].IsChecked,
                        "actual selected grouping state");
                    var item = choices[Array.IndexOf(modes, mode)]; Need(item.IsEnabled, "actual warm grouping choice enabled");
                    int events = 0; RoutedEventHandler witness = (_, _) => events++; item.Click += witness;
                    try { item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); } finally { item.Click -= witness; }
                    Need(events == 1, "grouping command did not route exactly once");
                }
                finally { menu.IsOpen = false; }
            }
            var scroll = GridViewportOffsets.FindScrollViewer(grid) ?? throw new InvalidOperationException("#990 actual scroll viewer absent");
            double ActualY(Row r) => grid.ItemContainerGenerator.ContainerFromItem(r) is DataGridRow container &&
                GridViewportOffsets.FindViewport(scroll) is { } viewport ? GridViewportOffsets.RowY(container, viewport, requireIntersection: true) ?? double.NaN : double.NaN;
            double SelectAndCenter()
            {
                var row = Singleton(); grid.ScrollIntoView(row, column); Layout();
                grid.CurrentCell = new DataGridCellInfo(row, column); grid.SelectedCells.Clear(); grid.SelectedCells.Add(grid.CurrentCell); Layout();
                double y = ActualY(row); Need(double.IsFinite(y), "actual anchor is not realized");
                scroll.ScrollToVerticalOffset(Math.Clamp(scroll.VerticalOffset + y - scroll.ViewportHeight * .42, 0, scroll.ScrollableHeight)); Layout();
                y = ActualY(row);
                Need(double.IsFinite(y) && y >= 0 && scroll.VerticalOffset > 0, "anchor did not reach actual interior scroll viewport"); return y;
            }
            void Selected(double beforeY, double beforeX)
            {
                var row = Singleton();
                ScopedEnterHarness.Wait(() => GridViewportOffsets.VisibleItems(grid).Contains(row), "#990 restored actual anchor viewport"); Layout();
                Need(ReferenceEquals(grid.CurrentCell.Item, row) && ReferenceEquals(grid.CurrentCell.Column, column) &&
                    grid.SelectedCells.Count == 1 && grid.SelectedCells.Contains(grid.CurrentCell), "exact selected/current row & column lost");
                double afterY = ActualY(row), wanted = Math.Clamp(scroll.VerticalOffset + afterY - beforeY, 0, scroll.ScrollableHeight);
                Need(double.IsFinite(afterY) && Math.Abs(scroll.VerticalOffset - wanted) <= 2 &&
                    Math.Abs(scroll.HorizontalOffset - Math.Clamp(beforeX, 0, scroll.ScrollableWidth)) <= 2,
                    $"actual semantic anchor/offset not restored beforeY={beforeY:F1} afterY={afterY:F1} got={scroll.VerticalOffset:F1} wanted={wanted:F1}");
            }
            // Every changed member emits placement events from the exact production
            // method. Identity alone would also allow full reformat.
            var placements = new HashSet<long>(); var formatted = new HashSet<long>();
            foreach (var row in oldById.Values)
                row.PropertyChanged += (_, e) =>
                {
                    if (row.PositionId == singletonId || (e.PropertyName != nameof(Row.NameIndent) && e.PropertyName != nameof(Row.Num))) return;
                    var stack = new StackTrace(false).GetFrames();
                    if (stack.Any(f => f.GetMethod()?.Name == "ReuseMemberPlacement" && f.GetMethod()?.DeclaringType == typeof(Row))) placements.Add(row.PositionId);
                    if (stack.Any(f => f.GetMethod()?.Name == "ApplyPresentation" && f.GetMethod()?.DeclaringType == typeof(Row))) formatted.Add(row.PositionId);
                };
            Frame();
            foreach (var mode in new[] { "same", "sup_same" })
            {
                Direct("kp"); Settled("kp", "kp"); Frame(); double y = SelectAndCenter(), x = scroll.HorizontalOffset;
                placements.Clear(); formatted.Clear(); ChooseGroup(mode); Settled(mode, "kp"); Frame(); Selected(y, x);
                Need(placements.Count == 2600 && formatted.Count == 0,
                    $"{mode} actual optimized member placement count {placements.Count}/2600, full-format notifications {formatted.Count}");
                Console.WriteLine($"R990_MOUNTED_WARM_PASS mode={mode} actual_placement={placements.Count}/2600 full_member_format_events={formatted.Count} leaf_references=2601/2601 collection={Mounted().Length} viewport={ActualY(Singleton()):F1} exact_totals=true");
            }
            Direct("kp"); Settled("kp", "kp"); Frame();
            // Real TextChanged before debounce: dirty original must not use
            // incomplete formatted rows; the newest query wins.
            panel.MaterialsSearch.Text = "Unique retained anchor";
            Need(h.Get("_materialsSearchDirty") is true, "actual dirty search not observed before view preparation");
            placements.Clear(); formatted.Clear(); Direct("sup_same"); Settled("sup_same", "kp"); Frame(panel.MaterialsSearch.Text);
            Need(placements.Count == 0 && formatted.Count > 0, "dirty search reused incomplete warm members instead of full formatting");
            Console.WriteLine($"R990_DIRTY_FALLBACK_PASS actual_text_changed=true optimized={placements.Count} full_format_notifications={formatted.Count}");
            panel.MaterialsSearch.Text = "";
            ScopedEnterHarness.Wait(() => h.Get("_materialsSearchDirty") is false, "#990 clear dirty search"); Layout();
            Direct("kp"); Settled("kp", "kp"); Frame();
            // Hold the real coalesced projection callback at its owner-thread
            // posting boundary. The explicit synchronous fallback satisfies and
            // retires that ticket; its later callback must not republish anything.
            var slot = (GridProjectionSlot)h.Get("_materialsProjection")!;
            Action? deferred = null; int deferredPublishes = 0;
            slot.Schedule(action => deferred = action, () => { deferredPublishes++; Call("MaterialsRebuild", true, false); });
            Need(slot.IsPending && deferred is not null, "actual projection ticket not held at posting boundary");
            placements.Clear(); formatted.Clear(); Direct("sup_same"); Settled("sup_same", "kp"); Frame();
            Need(!slot.IsPending && placements.Count == 0 && formatted.Count > 0,
                "pending publication reused incomplete warm members or retained its satisfied ticket");
            var satisfiedSource = grid.ItemsSource; var satisfiedRows = h.Get("_materialsBuilt");
            deferred!(); Layout();
            Need(deferredPublishes == 0 && ReferenceEquals(grid.ItemsSource, satisfiedSource) &&
                ReferenceEquals(h.Get("_materialsBuilt"), satisfiedRows), "satisfied old queued callback republished its rows");
            Frame();
            Console.WriteLine($"R990_PENDING_FALLBACK_PASS actual_coalesced_ticket=true optimized={placements.Count} full_format_notifications={formatted.Count} obsolete_callbacks={deferredPublishes}");
            Direct("kp"); Settled("kp", "kp"); Frame();
            // Capture the real tasks without pumping Dispatcher: the first
            // worker cannot publish before the next request cancels it.
            var obsolete = (Task)Call("RequestMaterialsViewProjectionAsync", "same", "kp", null)!;
            Need(h.Get("_requestedMaterialsView") is not null, "first actual worker not pending");
            var latest = (Task)Call("RequestMaterialsViewProjectionAsync", "sup_same", "name", null)!;
            ScopedEnterHarness.Wait(() => obsolete.IsCompleted && latest.IsCompleted, "#990 actual superseded worker terminal");
            obsolete.GetAwaiter().GetResult(); latest.GetAwaiter().GetResult(); Settled("sup_same", "name"); Frame();
            Console.WriteLine("R990_CANCEL_PASS first_worker_terminal=true latest=sup_same/name exact_hierarchy=true");
            // Controlled reader boundary: invalidate only the displayed server
            // revision while the actual formatter is pending; no SQL result invented.
            var source = grid.ItemsSource; var built = h.Get("_materialsBuilt"); var priorOrder = h.Get("_materialsOrderVersion");
            var stale = (Task)Call("RequestMaterialsViewProjectionAsync", "same", "kp", null)!;
            Need(h.Get("_requestedMaterialsView") is not null, "stale worker not pending");
            h.Set("_serverRevision", "990-controlled-newer-revision");
            try
            {
                ScopedEnterHarness.Wait(() => stale.IsCompleted, "#990 stale revision worker terminal"); stale.GetAwaiter().GetResult(); Layout();
                Need(Mode() == "sup_same" && Sort() == "name" && ReferenceEquals(grid.ItemsSource, source) &&
                    ReferenceEquals(h.Get("_materialsBuilt"), built) && Equals(h.Get("_materialsOrderVersion"), priorOrder),
                    "stale worker published a replacement over newest accepted frame");
            }
            finally { h.Set("_serverRevision", revision); }
            Frame();
            Console.WriteLine("R990_STALE_REJECTION_PASS controlled_revision_change=true old_worker_no_publish=true");
            Console.WriteLine("R990_MOUNTED_MATRIX_PASS actual_warm_groups=2 real_dirty_pending_cancel_stale=true detached_missing_duplicate_fallback=true sql=false submitted=0");
        }
        finally
        {
            TableColumnMenu.TestProfileDirectory = oldProfile;
            Directory.Delete(profile, true);
        }
    }
}
