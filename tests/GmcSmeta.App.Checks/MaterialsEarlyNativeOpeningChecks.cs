using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.App.EstimateView.MaterialsRow;

namespace GmcSmeta.App.Checks;

// A delayed/failing native-read task, not a connection. Observe the actual ItemsSource
// notification, before the Dispatcher can append its first background batch.
internal static class MaterialsEarlyNativeOpeningChecks
{
    internal static void Run(EstimateView page, Border panel)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(EstimateView);
        object? Call(string name, params object?[] args) => type.GetMethod(name, flags)!.Invoke(page, args);
        var mode = type.GetField("_visibleEstimateMode", flags)!;
        var loading = type.GetField("_materialsLoading", flags)!;
        var group = type.GetField("_materialsMode", flags)!;
        var sort = type.GetField("_materialsSort", flags)!;
        var dirty = type.GetField("_materialsSearchDirty", flags)!;
        var visibleIndex = type.GetField("_materialsVisibleRows", flags)!;
        var pending = type.GetField("_prewarmedMaterialsOpening", flags)!;
        var generation = (int)type.GetField("_materialsLoadVersion", flags)!.GetValue(page)!;
        var previousChild = panel.Child;
        var previousMode = mode.GetValue(page);
        var previousLoading = loading.GetValue(page);
        var previousGroup = group.GetValue(page);
        var previousSort = sort.GetValue(page);
        var order = type.GetField("_materialsOrder", flags)!;
        var orderVersion = type.GetField("_materialsOrderVersion", flags)!;
        var previousOrder = order.GetValue(page);
        var previousOrderVersion = orderVersion.GetValue(page);
        var previousDirty = dirty.GetValue(page);
        var previousIndex = visibleIndex.GetValue(page);
        var previousVisibility = panel.Visibility;
        var previousContext = SynchronizationContext.Current;
        var dispatcher = page.Dispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        static void Until(Func<bool> done)
        {
            if (done()) return;
            var frame = new DispatcherFrame();
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) => { if (done() || deadline.Elapsed.TotalSeconds > 10) frame.Continue = false; };
            timer.Start();
            try { Dispatcher.PushFrame(frame); } finally { timer.Stop(); }
            if (!done()) throw new TimeoutException("Timed out waiting for the synthetic Materials opening.");
        }
        try
        {
            panel.Child = null; // use a fresh, independent table for both synthetic native results
            Call("EnsureMaterialsView");
            var view = (EstimateMaterialsPanel)panel.Child;
            var grid = view.MaterialsGrid;
            var raw = Enumerable.Range(1, 6204).Select(i =>
                new CostMaterialsPosition(i, 1, null, $"P{i}", "шт", 2m, 5m, 3m, null, "", "", "", false)).ToArray();
            var data = new CostMaterialsData([(1L, "Система", false, null)], raw, 0m, null, false);
            var labels = MaterialsProjection.SystemLabels(data.Systems);
            foreach (var (grouping, sorting, query, outcome, changeFilter) in new[] {
                ("kp", "kp", "", "complete", false), ("kp", "kp", "", "fault", false),
                ("kp", "kp", "", "cancel", false), ("kp", "kp", "", "replace", false),
                ("sup", "name", "P2", "complete", false), ("kp", "name", "P2", "complete", false), ("kp", "kp", "P2", "complete", false),
                ("kp", "kp", "", "complete", true), ("kp", "kp", "P2", "complete", true), ("same", "name", "P2", "complete", false) })
            {
                bool fail = outcome == "fault", cancel = outcome == "cancel", replace = outcome == "replace";
                bool ownerCurrent = true;
                bool changeSort = changeFilter && query == "P2";
                loading.SetValue(page, false);
                dirty.SetValue(page, false);
                group.SetValue(page, grouping);
                sort.SetValue(page, sorting);
                var changingBeforeMount = grouping == "same";
                view.MaterialsSearch.Text = changingBeforeMount ? "obsolete" : query;
                var capturedFilter = Call("CaptureMaterialsFilter");
                view.MaterialsSearch.Text = query;
                var baseline = grouping == "kp" && sorting == "kp"
                    ? EstimateView.MaterialsBuildKp(data, labels, () => MaterialsTileTotals.CountBySystem(data.Positions), default)
                    : EstimateView.MaterialsBuildOrderedRows(new MaterialsOrder().Order(1, grouping, sorting, raw, RowColorPalette.Colors),
                        labels, grouping, default);
                var expected = MaterialsVisibleRows.PrepareDetached(baseline, query, false, false, null, default).PreparedVisibleRows;
                // Synthetic fixed/auto-height views; do not change the saved wrap preference.
                grid.SetCurrentValue(DataGrid.RowHeightProperty,fail ? double.NaN : Math.Max(30d,grid.MinRowHeight));
                mode.SetValue(page, "estimate");
                panel.Visibility = Visibility.Collapsed;
                loading.SetValue(page, true);
                if (changingBeforeMount) dirty.SetValue(page, true);
                var native = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var stop = new CancellationTokenSource();
                var descriptor = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid))!;
                ObservableCollection<Row>? source = null;
                int firstCount = 0, firstTailCount = -1, firstTailShown = -1;
                int rowsAtSignal = -1, addsAfterSignal = 0;
                bool mountedAtSignal = false, ownedAtSignal = false, noEditorAtSignal = false, pendingAtSignal = false;
                var newerRow = new Row { PositionId = 99999, SystemId = 1, Name = "replacement witness" };
                ObservableCollection<Row>? replacement = null;
                void Signal()
                {
                    if (source is null || rowsAtSignal >= 0)
                        throw new Exception("Controlled owner signal did not own a unique source.");
                    rowsAtSignal = source.Count;
                    mountedAtSignal = grid.IsLoaded && grid.IsVisible;
                    ownedAtSignal = ReferenceEquals(grid.ItemsSource, source);
                    noEditorAtSignal = GridEditInteraction.EditingCellContent(grid) is null;
                    pendingAtSignal = !native.Task.IsCompleted;
                }
                void ObserveRows(object? sender, NotifyCollectionChangedEventArgs e)
                {
                    if (e.Action != NotifyCollectionChangedAction.Add) return;
                    if (rowsAtSignal >= 0) { addsAfterSignal += e.NewItems!.Count; return; }
                    if (firstTailCount < 0)
                    {
                        firstTailCount = source!.Count - 1;
                        firstTailShown = GridViewportOffsets.VisibleItems(grid).Count();
                    }
                    if (replace)
                    {
                        // Retire this real mounted source during its first tail
                        // callback while the independent native task is held.
                        Signal();
                        ownerCurrent = false;
                        replacement = new ObservableCollection<Row> { newerRow };
                        grid.ItemsSource = replacement;
                    }
                }
                void Observe(object? sender, EventArgs e)
                {
                    if (source is null && grid.ItemsSource is ObservableCollection<Row> rows)
                    { source = rows; firstCount = rows.Count; rows.CollectionChanged += ObserveRows; }
                }
                descriptor.AddValueChanged(grid, Observe);
                try
                {
                    var projection = (Task)Call("PrepareCheckedMaterialsGridAsync", data,
                        Call("CaptureMaterialsProjectionOptions"), capturedFilter, generation,
                        (Func<bool>)(() => ownerCurrent && !native.Task.IsFaulted && !native.Task.IsCanceled), stop.Token, true, native.Task)!;
                    Until(() => pending.GetValue(page) is not null || projection.IsCompleted);
                    if (grid.ItemsSource is not null || projection.IsCompleted)
                        throw new Exception("Hidden prewarm mounted rows or dropped its first-click handoff");
                    mode.SetValue(page, "materials");
                    panel.Visibility = Visibility.Visible;
                    page.UpdateLayout();
                    var budget = OpeningGridRows.MeasuredViewportBudget(grid);
                    Call("ShowPrewarmedMaterialsOpening");
                    Until(() => source is not null);
                    if (source is null || firstCount != budget || firstCount <= 4 ||
                        source[0].Name != expected[0].Name || source[0].AmountText != expected[0].AmountText ||
                        source[0].CostSumText != expected[0].CostSumText || !source[0].MemberIds.SequenceEqual(expected[0].MemberIds) ||
                        projection.IsCompleted || type.GetField("_materialsData", flags)!.GetValue(page) is not null)
                        throw new Exception("Wrong first-frame height, money or premature writable publication");
                    if(fail)
                    {
                        var shown=firstTailShown>=0?firstTailShown:GridViewportOffsets.VisibleItems(grid).Count();
                        var mounted=firstTailCount>=0?firstTailCount:source.Count;
                        if(shown<=0 || mounted<shown || mounted>shown+4)
                            throw new Exception($"Automatic-height Materials must use real visible rows + 4: {mounted}/{shown}.");
                    }
                    var first = source[1];
                    DataGridColumn FocusNameColumn()=>grid.Columns.Single(c=>c.ClipboardContentBinding is System.Windows.Data.Binding { Path: { Path: "Name" } });
                    var stableFocus = !fail && !cancel && !replace && !changeFilter && grouping=="kp" && query=="" &&
                        A1358FocusWitness.Enabled ? A1358FocusWitness.Capture(grid, first,FocusNameColumn(), "Materials") : null;
                    stableFocus?.ArmA1359("checked-opening",true);
                    A1358FocusWitness? filterFocus = null;
                    DataGridCellInfo held = default;
                    var retainedCount = source.Count;
                    if (changeFilter)
                    {
                        var row = source[Math.Min(6, source.Count - 1)];
                        held = new DataGridCellInfo(row, A1358FocusWitness.Enabled ? FocusNameColumn() : grid.Columns.First(c => c.Visibility == Visibility.Visible));
                        grid.CurrentCell = held;
                        if (!grid.SelectedCells.Contains(held)) grid.SelectedCells.Add(held);
                        grid.ScrollIntoView(row);
                        page.UpdateLayout();
                        retainedCount = source.Count;
                        if (grid.BeginEdit()) throw new Exception("Read-only first frame admitted an edit.");
                        if (!fail) filterFocus = A1358FocusWitness.Capture(grid, row, held.Column, "Materials");
                        filterFocus?.ArmA1359(changeSort ? "confirmed-sort" : "confirmed-filter",false);
                        view.MaterialsSearch.Text = row.Name;
                        view.MaterialsSearch.Text = "нет такой детали";
                        view.MaterialsSearch.Text = row.Name;
                        if (changeSort)
                        {
                            Call("MaterialsSetView", "sup", "costsum");
                            Call("MaterialsSetView", "kp", "name");
                            view.MaterialsSearch.Text = "P2";
                            var lease = type.GetField("_checkedMaterialsOpening", flags)!.GetValue(page)!;
                            var sorted = (Task)lease.GetType().GetField("Sorted", flags)!.GetValue(lease)!;
                            Until(() => sorted.IsCompleted);
                            if (native.Task.IsCompleted || sorted.IsFaulted || grid.BeginEdit() ||
                                !Equals(sort.GetValue(page), sorting))
                                throw new Exception("A presentation sort waited for SQL or admitted a write.");
                        }
                        if (!ReferenceEquals(grid.ItemsSource, source) || !grid.SelectedCells.Contains(held) ||
                            !ReferenceEquals(grid.CurrentCell.Item, row))
                            throw new Exception("Changing the cold filter discarded real rows or the selected cell.");
                    }
                    if (fail || cancel) Signal();
                    if (replace) Until(() => replacement is not null);
                    if (fail) native.SetException(new InvalidOperationException("Synthetic read failure"));
                    else if (cancel)
                    {
                        stop.Cancel();
                        native.TrySetCanceled(stop.Token);
                    }
                    else native.SetResult(true);
                    Until(() => projection.IsCompleted);
                    if (fail || cancel || replace)
                    {
                        // Drain WPF callbacks before recording the stale source's
                        // final row count. The fault/cancel is a controlled task,
                        // not an injected failure of any real SQL connection.
                        page.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                        page.UpdateLayout();
                        bool terminal = fail ? native.Task.IsFaulted && projection.IsFaulted &&
                            projection.Exception?.GetBaseException().Message == "Synthetic read failure" :
                            cancel ? native.Task.IsCanceled && projection.IsCanceled :
                            native.Task.IsCompletedSuccessfully && projection.IsCompletedSuccessfully;
                        bool exactCleanup = type.GetField("_checkedMaterialsOpening", flags)!.GetValue(page) is null &&
                            pending.GetValue(page) is null && GridEditInteraction.EditingCellContent(grid) is null &&
                            (replace ? replacement is { Count: 1 } && ReferenceEquals(grid.ItemsSource, replacement) &&
                                ReferenceEquals(replacement[0], newerRow) : grid.ItemsSource is null);
                        RuntimeCostOpeningReadOnlyChecks.RecordControlledOwner(new(
                            outcome, "mounted-materials", firstCount, rowsAtSignal, source.Count,
                            addsAfterSignal, mountedAtSignal, ownedAtSignal, noEditorAtSignal,
                            pendingAtSignal, terminal, exactCleanup, !page.HasUnsettledCacheWrites));
                    }
                    else if (changeFilter)
                    {
                        projection.GetAwaiter().GetResult();
                        if (!ReferenceEquals(grid.ItemsSource, source) || source.Count != retainedCount)
                            throw new Exception("Obsolete cold filter appended more rows or discarded its prefix.");
                        var prepared = projection.GetType().GetProperty("Result")!.GetValue(projection)!;
                        var latest = (Task)Call("LatestMaterialsOpeningAsync", prepared, (Func<bool>)(() => true), stop.Token)!;
                        Until(() => latest.IsCompleted);
                        latest.GetAwaiter().GetResult();
                        var accepted = latest.GetType().GetProperty("Result")!.GetValue(latest)!;
                        var index = (MaterialsVisibleRows)accepted.GetType().GetProperty("InitialVisibility")!.GetValue(accepted)!;
                        if (changeSort)
                        {
                            var canonical = EstimateView.MaterialsBuildOrderedRows(new MaterialsOrder().Order(1, "kp", "name",
                                raw, RowColorPalette.Colors), labels, "kp", default);
                            var expectedSorted = MaterialsVisibleRows.PrepareDetached(canonical, "P2", false, false, null, default);
                            if (Equals(sort.GetValue(page), "name") == false ||
                                !index.PreparedVisibleRows.Select(r => r.PositionId).SequenceEqual(expectedSorted.PreparedVisibleRows.Select(r => r.PositionId)))
                                throw new Exception("Latest sort used stale membership or ranked only the displayed portion.");
                        }
                        else if (!index.PreparedVisibleRows.Any(row => ReferenceEquals(row, held.Item)))
                            throw new Exception("Latest filter did not reuse the selected actual row.");
                        visibleIndex.SetValue(page, index);
                        Call("PublishMaterialsFilter", index, index.PreparedVisibleRows.ToList(), true);
                        page.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                        page.UpdateLayout();
                        if (!ReferenceEquals(grid.ItemsSource, source) || grid.CurrentCell.Item is not Row current ||
                            current.PositionId != ((Row)held.Item).PositionId || !grid.SelectedCells.Contains(grid.CurrentCell) ||
                            (!changeSort && !GridViewportOffsets.VisibleItems(grid).Any(row => ReferenceEquals(row, held.Item))))
                            throw new Exception("Confirmed filter lost the surviving cell or viewport anchor.");
                        filterFocus?.Rebuilt(item=>((Row)item).PositionId, "confirmed-filter-or-sort");
                    }
                    else
                    {
                        projection.GetAwaiter().GetResult();
                        if (!ReferenceEquals(grid.ItemsSource, source) || source.Count != expected.Count || !ReferenceEquals(first, source[1]) ||
                            !source.Select(r => r.PositionId).SequenceEqual(expected.Select(r => r.PositionId)))
                            throw new Exception("The completed read replaced the first rows or their collection");
                        stableFocus?.Retained("opening-tail");
                    }
                }
                finally
                {
                    stop.Cancel(); native.TrySetCanceled();
                    descriptor.RemoveValueChanged(grid, Observe);
                    if(source is not null) source.CollectionChanged -= ObserveRows;
                    Call("HideMaterialsOpeningViewport", generation);
                    if (changeFilter)
                        visibleIndex.SetValue(page, previousIndex);
                    if (changeFilter || replace)
                        grid.ItemsSource = null;
                }
            }
            CheckPublicationEditorFence(page, view);
            if (Environment.GetEnvironmentVariable("GMC_MAT_VIEWPORT_MATRIX") == "1")
                CheckGroupedViewportMatrix(page, panel, view, Until);
        }
        finally
        {
            mode.SetValue(page, previousMode);
            loading.SetValue(page, previousLoading);
            group.SetValue(page, previousGroup);
            sort.SetValue(page, previousSort);
            order.SetValue(page, previousOrder);
            orderVersion.SetValue(page, previousOrderVersion);
            dirty.SetValue(page, previousDirty);
            visibleIndex.SetValue(page, previousIndex);
            panel.Visibility = previousVisibility;
            panel.Child = previousChild;
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    // #794: real MaterialsBuildKp + the real mounted opening collection. Hold
    // the existing producer callback before deferred formatting, not the native
    // readback task (which does not prove that the formatting is still pending).
    internal static void RunCollapsedFamily794(EstimateView page, Border panel)
    {
        if (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")))
            throw new InvalidOperationException("#794 requires an isolated desktop without a SQL target.");
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(EstimateView);
        object? State(string field) => type.GetField(field, flags)!.GetValue(page);
        void Set(string field, object? value) => type.GetField(field, flags)!.SetValue(page, value);
        object? Call(string name, params object?[] args) => type.GetMethod(name, flags)!.Invoke(page, args);
        void Need(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException("#794 " + reason);
        }
        var window = Window.GetWindow(page);
        Need(window is { IsVisible: true } && State("_estimate") is null, "offline mounted window required");
        var priorContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(page.Dispatcher));
        var oldPanel = panel.Child;
        var oldFields = new[] { "_materialsLoading", "_materialsMode", "_materialsSort", "_materialsData",
            "_materialsBuilt", "_materialsVisibleRows", "_materialsSearchDirty" }.ToDictionary(f => f, State);
        try
        {
            panel.Child = null;
            Set("_materialsLoading", false); Set("_materialsMode", "kp"); Set("_materialsSort", "kp");
            Set("_materialsData", null); Set("_materialsBuilt", new List<Row>());
            Set("_materialsVisibleRows", new MaterialsVisibleRows(Array.Empty<Row>()));
            Call("EnsureMaterialsView");
            var view = (EstimateMaterialsPanel)panel.Child;
            var grid = view.MaterialsGrid;
            page.RetentionCostMode("materials");
            void Layout()
            {
                window!.UpdateLayout(); grid.UpdateLayout();
                page.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                window.UpdateLayout();
            }
            Layout();
            Need(grid.IsVisible && grid.IsLoaded && ReferenceEquals(Window.GetWindow(grid), window) &&
                grid.ItemsSource is null, "actual empty Materials grid required");
            long areaId = 500;
            var childIds = Enumerable.Range(10000, 3000).Select(id => (long)id).ToArray();
            var tailIds = Enumerable.Range(1000, 100).Select(id => (long)id).ToArray();
            var collapsedIds = new[] { areaId }.Concat(tailIds).ToArray();
            var fullIds = new[] { areaId }.Concat(childIds).Concat(tailIds).ToArray();
            CostMaterialsPosition Position(long id, long? parent = null, decimal price = 7m) =>
                new(id, 1, parent, $"Row {id}", "m", 2m, price, 3m, null, "", "", "", false)
                { IsAreaSummary = id == areaId };
            // A hidden child does not contribute its selling amount to header
            // totals, but its own MaterialsPositionRow formats Qty * Price.
            // This legal decimal DTO intentionally overflows only at that
            // deferred formatting step. If an eager regression processes the
            // child before the offered frame, the poison run never mounts.
            CostMaterialsData Data(bool poison) => new([(1L, "Section", false, null)],
                new[] { Position(areaId) }.Concat(childIds.Select((id,i) =>
                    Position(id, areaId, poison && i == 0 ? decimal.MaxValue : 7m)))
                    .Concat(tailIds.Select(id => Position(id))).ToArray(), 0m, null, false);
            static IEnumerable<Button> Buttons(DependencyObject root)
            {
                if (root is Button b) yield return b;
                for (int i=0; i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
                    foreach (var child in Buttons(System.Windows.Media.VisualTreeHelper.GetChild(root,i))) yield return child;
            }
            void Exercise(string outcome)
            {
                var data = Data(outcome == "poison");
                var labels = MaterialsProjection.SystemLabels(data.Systems);
                // The independent exact header computation must succeed even
                // for the poison test; otherwise it is not a tail-only witness.
                var grouped = MaterialsTileTotals.CountBySystem(data.Positions);
                var expectedRev = (tailIds.Length + 1) * 2m * 7m;
                var expectedCost = (childIds.Length + tailIds.Length + 1) * 2m * 3m;
                Need(grouped.Total.Rev == expectedRev && grouped.Total.Cost == expectedCost,
                    outcome + " incorrect independently checked header sums");
                Set("_materialsLoading", true); grid.ItemsSource = null; Layout();
                var budget = OpeningGridRows.MeasuredViewportBudget(grid);
                Need(budget > 4 && budget < collapsedIds.Length, outcome + " unusable viewport budget");
                using var cancel = new CancellationTokenSource();
                using var release = new ManualResetEventSlim();
                var offered = new TaskCompletionSource<Row[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                int callbacks = 0;
                var worker = Task.Run(() =>
                {
                    var rows = EstimateView.MaterialsBuildKp(data, labels, () => grouped, cancel.Token,
                        openingRows: budget, gridOpening: prefix =>
                        {
                            Interlocked.Increment(ref callbacks);
                            offered.TrySetResult(prefix);
                            // Same synchronous callback used by the product's
                            // checked opening. Test barrier blocks the producer
                            // BEFORE returning to populate the deferred slots.
                            release.Wait(cancel.Token);
                        });
                    return (Rows: rows, Index: MaterialsVisibleRows.PrepareDetached(rows, "", false, false, null,
                        cancel.Token, linked:true));
                }, cancel.Token);
                var undo = new Stack<Action>();
                bool retained = false;
                ObservableCollection<Row>? source = null;
                Task<bool>? paint = null;
                try
                {
                    Program.PumpUntil(() => offered.Task.IsCompleted || worker.IsCompleted, outcome + " offered prefix");
                    Need(offered.Task.IsCompletedSuccessfully && !worker.IsCompleted && Volatile.Read(ref callbacks) == 1,
                        outcome + " formatter completed/failed before offering collapsed prefix");
                    var prefix = offered.Task.Result;
                    Need(prefix.Length == budget && prefix[0].IsSystemHeader && prefix[1].PositionId == areaId &&
                        prefix[1].HasChildren && !prefix[1].IsExpanded &&
                        prefix.Skip(1).Select(r=>r.PositionId).SequenceEqual(collapsedIds.Take(budget-1)),
                        outcome + " prefix exposes hidden children or changes canonical visible order");
                    paint = page.BindOpeningRows(grid, prefix, () => !cancel.IsCancellationRequested && grid.IsVisible &&
                        State("_materialsLoading") is true, undo,
                        completed: async () => (await worker).Index.PreparedVisibleRows,
                        retained: () => retained,
                        collection: rows => new EstimateGridRowUpdates.BatchRows<Row>(rows),
                        measuredPrefix: budget, mounted: value => source = value);
                    Layout();
                    var shown=GridViewportOffsets.VisibleItems(grid).OfType<Row>().ToArray();
                    Need(source is not null && ReferenceEquals(grid.ItemsSource,source) && source.Count==prefix.Length &&
                        source.SequenceEqual(prefix,ReferenceEqualityComparer.Instance) &&
                        shown.Any(r=>ReferenceEquals(r,prefix[1])) &&
                        shown.All(r=>prefix.Contains(r,ReferenceEqualityComparer.Instance)) &&
                        !worker.IsCompleted && !release.IsSet && !paint.IsCompleted,
                        outcome + " prefix was not realized in the actual grid while hidden formatting was blocked");
                    Need(State("_materialsData") is null && State("_estimate") is null,
                        outcome + " prefix acquired a writable original");
                    Console.WriteLine($"794_FIRST outcome={outcome} children={childIds.Length} prefix={prefix.Length} realized={shown.Length} worker_blocked=true exact_ids=true sql=NONE");
                    if (outcome == "cancel") cancel.Cancel(); else release.Set();
                    Program.PumpUntil(() => paint.IsCompleted && worker.IsCompleted, outcome + " tail terminal");
                    if (outcome != "valid")
                    {
                        bool refused = false;
                        try { _ = paint.GetAwaiter().GetResult(); }
                        catch (OverflowException) when (outcome == "poison") { refused=true; }
                        catch (OperationCanceledException) when (outcome == "cancel") { refused=true; }
                        Need(refused && (outcome == "cancel" ? worker.IsCanceled : worker.IsFaulted) &&
                            ReferenceEquals(grid.ItemsSource,source) && source!.SequenceEqual(prefix,ReferenceEqualityComparer.Instance),
                            outcome + " hidden tail fault/cancel was not the actual terminal or appended rows");
                        // The same opening undo used by an abandoned visit must
                        // remove its own prefix; nothing is published or edited.
                        while (undo.TryPop(out var close)) close();
                        Need(grid.ItemsSource is null && State("_materialsData") is null,
                            outcome + " abandoned prefix retained an editable source");
                        Console.WriteLine($"794_{outcome.ToUpperInvariant()}_PASS prefix_before_deferred=true discarded=true sql=NONE");
                        return;
                    }
                    Need(paint.GetAwaiter().GetResult(), "valid tail denied");
                    var completed = worker.GetAwaiter().GetResult();
                    Need(ReferenceEquals(grid.ItemsSource, source) && source!.Skip(1).Select(r=>r.PositionId).SequenceEqual(collapsedIds) &&
                        prefix.SequenceEqual(source.Take(prefix.Length),ReferenceEqualityComparer.Instance) &&
                        completed.Rows.Skip(1).Select(r=>r.PositionId).SequenceEqual(fullIds),
                        "valid tail lost prefix identity or canonical full order");
                    var area=prefix[1];
                    var nativeById=data.Positions.ToDictionary(p=>p.Id);
                    Need(completed.Rows.Where(r=>!r.IsSystemHeader).All(r=>ReferenceEquals(r.Source,nativeById[r.PositionId])) &&
                        completed.Rows.Where(r=>childIds.Contains(r.PositionId)).All(r=>ReferenceEquals(r.Parent,area)),
                        "full tail changed source IDs or collapsed parent references");
                    retained=true;
                    while(undo.TryPop(out var close)) close();
                    // Offer the exact completed native-shaped read-only fixture
                    // to the normal disclosure route, without a SQL connection.
                    Set("_materialsData", data); Set("_materialsBuilt", completed.Rows);
                    Set("_materialsVisibleRows", completed.Index); Set("_materialsLoading", false);
                    grid.ScrollIntoView(area); Layout();
                    var container=grid.ItemContainerGenerator.ContainerFromItem(area) as DataGridRow;
                    Need(container is { IsLoaded:true }, "area row not realized for real disclosure");
                    var disclosure=Buttons(container!).Single(b=>ReferenceEquals(b.DataContext,area) &&
                        System.Windows.Automation.AutomationProperties.GetName(b)=="Свернуть или развернуть строки");
                    Need(disclosure.IsVisible && disclosure.IsEnabled, "actual area disclosure button unavailable");
                    disclosure.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,disclosure));
                    Layout();
                    var expanded=grid.Items.OfType<Row>().ToArray();
                    Need(area.IsExpanded && expanded.Length==fullIds.Length+1 &&
                        expanded.Skip(1).Select(r=>r.PositionId).SequenceEqual(fullIds) &&
                        expanded.SequenceEqual(completed.Rows,ReferenceEqualityComparer.Instance) &&
                        expanded.Where(r=>childIds.Contains(r.PositionId)).All(r=>ReferenceEquals(r.Parent,area)),
                        "actual disclosure changed child count, IDs/order, or parent identity");
                    var expandedSource=grid.ItemsSource;
                    page.RetentionCostMode("estimate"); Layout();
                    Need(!panel.IsVisible && ReferenceEquals(grid.ItemsSource,expandedSource), "tab away discarded expanded rows");
                    page.RetentionCostMode("materials"); Layout();
                    Need(panel.IsVisible && grid.IsVisible && ReferenceEquals(grid.ItemsSource,expandedSource) &&
                        grid.Items.OfType<Row>().SequenceEqual(expanded,ReferenceEqualityComparer.Instance) && area.IsExpanded &&
                        State("_estimate") is null && !page.HasUnsettledCacheWrites,
                        "tab return lost disclosed rows/identity or admitted a write");
                    Console.WriteLine($"794_VALID_PASS hidden={childIds.Length} collapsed={collapsedIds.Length} expanded={fullIds.Length} same_prefix=true exact_parent=true actual_disclosure=true actual_tab_switch=true sql=NONE");
                }
                finally
                {
                    cancel.Cancel(); release.Set();
                    Program.PumpUntil(()=>worker.IsCompleted && (paint is null || paint.IsCompleted),outcome + " cleanup");
                    // Observe the worker exception even if a prior assertion
                    // failed, and release only this test's binding ownership.
                    _=worker.Exception;
                    if(paint is not null)_=paint.Exception;
                    while(undo.TryPop(out var close)) close();
                    grid.ItemsSource=null;
                    Set("_materialsLoading",false); Set("_materialsData",null);
                    Set("_materialsBuilt",new List<Row>());
                    Set("_materialsVisibleRows",new MaterialsVisibleRows(Array.Empty<Row>()));
                }
            }
            Exercise("poison"); Exercise("cancel"); Exercise("valid");
            Console.WriteLine("PASS #794 actual measured collapsed prefix before deferred hidden formatting, disclosure and tab switch, cancellation/fault; no SQL");
        }
        finally
        {
            page.RetentionCostMode("estimate");
            foreach(var pair in oldFields)Set(pair.Key,pair.Value);
            panel.Child=oldPanel;
            SynchronizationContext.SetSynchronizationContext(priorContext);
        }
    }

    // Acceptance of the presentation-only path: mount the real product grid
    // with an immutable heterogeneous input and a deliberately pending read.
    // The test has no SQL connection or writable original.
    private static void CheckGroupedViewportMatrix(EstimateView page, Border panel,
        EstimateMaterialsPanel view, Action<Func<bool>> until)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(EstimateView);
        FieldInfo Field(string name) => type.GetField(name, flags)!;
        object? Call(string name, params object?[] args) => type.GetMethod(name, flags)!.Invoke(page, args);
        void Set(string name, object? value) => Field(name).SetValue(page, value);
        var generation = (int)Field("_materialsLoadVersion").GetValue(page)!;
        var grid = view.MaterialsGrid;
        var oldPicker = view.MaterialsSystemFilter.ItemsSource;
        var oldSelected = view.MaterialsSystemFilter.SelectedItem;
        var oldNoCost = view.MaterialsNoCostToggle.IsChecked;
        var oldNoPrice = view.MaterialsNoPriceToggle.IsChecked;
        var oldQuery = view.MaterialsSearch.Text;
        var oldHeight = grid.RowHeight;
        bool a1252 = Environment.GetEnvironmentVariable("GMC_A1252_VIEWPORT_MATRIX") == "1";
        bool originalWrap = NameWrapPreference.Current.IsEnabled;
        if (a1252 && (EstimateUiSettings.CheckProfileDirectory is null ||
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION"))))
            throw new InvalidOperationException("A1252 requires private Materials preferences and no SQL target.");
        var oldUpdating = Field("_materialsUpdatingSystemFilter").GetValue(page);
        var pickerType = type.GetNestedType("MatSystemOption", BindingFlags.NonPublic)!;
        var pickerCtor = pickerType.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [typeof(long?), typeof(string)], null)!;
        object Option(long? id, string label) => pickerCtor.Invoke([id, label]);
        CostMaterialsPosition P(long id, long system, string name, string supplier,
            decimal price = 7m, decimal? plan = 3m, decimal? fact = null,
            long? parent = null, bool area = false, bool work = false) =>
            new(id, system, parent, a1252 ? name + " A long wrapped position name for the actual opening row" : name,
                "m", 2m, price, plan, fact, supplier, "", "", work) { IsAreaSummary = area };

        var raw = new List<CostMaterialsPosition>();
        var hierarchy = new List<CostMaterialsPosition> {
            P(90001, 0, "Other without section", ""),
            P(90002, 1, "Foreign parent", ""), P(90003, 2, "Target cross-system child", "", parent: 90002),
            P(90004, 2, "Orphan child", "", parent: 99999)
        };
        for (int i = 0; i < 180; i++)
        {
            long id = 10000 + i * 10L;
            string name = $"Target {i:D3}";
            // The first same-key member explicitly fails the selected-system
            // and missing/no-price filters. Only a later member qualifies.
            raw.Add(P(id + 1, 1, name, "ZZ-Eligible", price: 8m, plan: 2m, fact: 0m));
            raw.Add(P(id, 2, name, "ZZ-Eligible", price: i % 2 == 0 ? 0m : 7m, plan: null));
            raw.Add(P(id + 2, 2, name, "YY-Eligible", plan: 5m));
            raw.Add(P(id + 3, 2, $"Other {i:D3}", "ZZ-Eligible"));
            raw.Add(P(id + 4, 1, $"Other {i:D3}", "AA-Hidden"));
            raw.Add(P(id + 5, 2, $"Target Work {i:D3}", "ZZ-Eligible", plan: null, work: true));
            raw.Add(P(id + 6, 2, $"Target Fact {i:D3}", "ZZ-Eligible", plan: null, fact: 0m));
            raw.Add(P(id + 7, 2, $"Target Component {i:D3}", "ZZ-Eligible", parent: id));

            long root = 100000 + i * 10L;
            hierarchy.Add(P(root + 1, 2, $"Target child {i:D3}", "", parent: root));
            hierarchy.Add(P(root, 2, $"Parent {i:D3}", "", area: i % 2 == 0));
            hierarchy.Add(P(root + 2, 2, $"Other child {i:D3}", "", parent: root));
            hierarchy.Add(P(root + 3, 1, $"Other root {i:D3}", ""));
            hierarchy.Add(P(root + 4, 2, $"Target root {i:D3}", "", price: 0m));
        }
        // Single real leaf per missing/no-price case in the first sorted
        // viewport, so the pre-ACK edit guard is not tested only on headers.
        raw.Add(P(80000, 2, "Target 000 Single Missing", "ZZ-Eligible", price: 8m, plan: null));
        raw.Add(P(80001, 2, "Target 000 Single Zero", "ZZ-Eligible", price: 0m, plan: 5m));
        var systems = new List<(long, string, bool, long?)> {
            (3L, "Empty section", false, null), (0L, "Without section", false, null),
            (1L, "Foreign section", false, null), (2L, "Selected section", true, 1L)
        };
        var groupedData = new CostMaterialsData(systems, raw, 0m, null, false);
        var hierarchyData = new CostMaterialsData(systems, hierarchy, 0m, null, false);
        // Full signature rather than PositionId alone (headers have no row ID).
        static object Signature(Row r) => (r.PositionId, r.SystemId, r.Parent?.PositionId,
            r.Parent?.SystemId, r.Parent?.Name, r.IsSystemHeader, r.IsGroup, r.IsSub,
            r.HasChildren, r.IsExpanded, r.IsWork, r.NoCostFlag, r.NoPriceFlag,
            r.Name, r.Num, r.Unit, r.QtyText, r.PriceText, r.AmountText, r.CostText,
            r.CostSumText, r.MarginText, r.SupplierBranch, string.Join(",", r.MemberIds));
        var cases = new (string Label, CostMaterialsData Data, string Mode, string Sort,
            string Query, bool Missing, bool NoPrice, long? System, bool AutoHeight)[] {
            ("A1277-flat-missing", groupedData, "kp", "name", "Target", true, false, 2, false),
            ("A1277-flat-stale-system", groupedData, "kp", "costsum", "Target", false, true, 999, false),
            ("A1282-supplier-missing", groupedData, "sup", "name", "Target", true, false, 2, true),
            ("A1282-supplier-no-price", groupedData, "sup", "costsum", "Target", false, true, 2, false),
            ("A1286-same-any-member", groupedData, "same", "name", "Target", true, false, 2, false),
            ("A1286-sup-same-any-member", groupedData, "sup_same", "name", "Target", false, true, 2, true),
            ("A1293-child-only-hierarchy", hierarchyData, "kp", "kp", "Target", false, false, 2, false)
        };
        try
        {
            if (a1252) NameWrapPreference.Current.SetEnabled(true);
            foreach (var c in cases)
            {
                Set("_materialsLoading", false);
                Set("_visibleEstimateMode", "estimate");
                panel.Visibility = Visibility.Collapsed;
                grid.ItemsSource = null;
                Set("_materialsOrder", new MaterialsOrder());
                Set("_materialsMode", c.Mode);
                Set("_materialsSort", c.Sort);
                // Populate the real filter controls without an intermediate
                // synchronous filter publication while their cold view is empty.
                Set("_materialsUpdatingSystemFilter", true);
                try
                {
                    view.MaterialsSearch.Text = c.Query;
                    view.MaterialsNoCostToggle.IsChecked = c.Missing;
                    view.MaterialsNoPriceToggle.IsChecked = c.NoPrice;
                    var picker = Option(c.System, "Test selection");
                    view.MaterialsSystemFilter.ItemsSource = new[] { Option(null, "All"), picker };
                    view.MaterialsSystemFilter.SelectedItem = picker;
                }
                finally { Set("_materialsUpdatingSystemFilter", oldUpdating); }
                grid.ItemsSource = null;
                Set("_materialsSearchDirty", false);
                // Materials naturally stays automatic even without name wrapping.
                // The finite branch is an explicit legacy/helper regression, not a user toggle.
                if (a1252 && c.AutoHeight)
                {
                    // Re-evaluate the real binding after the finite fixture.
                    NameWrapPreference.Current.SetEnabled(false);
                    NameWrapPreference.Current.SetEnabled(true);
                    if (!double.IsNaN(grid.RowHeight))
                        throw new Exception("A1252 Materials natural automatic row policy did not return.");
                }
                else grid.SetCurrentValue(DataGrid.RowHeightProperty, c.AutoHeight ? double.NaN : Math.Max(30d, grid.MinRowHeight));
                var labels = MaterialsProjection.SystemLabels(c.Data.Systems);
                var actualSystem = c.System is long id && !c.Data.Systems.Any(s => s.Id == id) ? null : c.System;
                var canonical = c.Mode == "kp" && c.Sort == "kp"
                    ? EstimateView.MaterialsBuildKp(c.Data, labels, () => MaterialsTileTotals.CountBySystem(c.Data.Positions), default)
                    : EstimateView.MaterialsBuildOrderedRows(new MaterialsOrder().Order(1, c.Mode, c.Sort,
                        MaterialsProjection.BuildLookup(c.Data.Positions).Top, RowColorPalette.Colors), labels, c.Mode, default);
                var expected = MaterialsVisibleRows.PrepareDetached(canonical, c.Query, c.Missing, c.NoPrice, actualSystem, default)
                    .PreparedVisibleRows.ToArray();
                var expectedSignatures = expected.Select(Signature).ToArray();
                var descriptor = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid))!;
                ObservableCollection<Row>? source = null;
                Row[]? mountedRows = null;
                object[]? mountedSignatures = null;
                int beforeTail = -1, shownBeforeTail = -1;
                double beforeTailHeight = 0, beforeTailBound = 0;
                long firstPaintMs = -1;
                bool firstNativeHeld = false;
                var openingClock = new System.Diagnostics.Stopwatch();
                using var stop = new CancellationTokenSource();
                var native = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void ObserveRows(object? sender, NotifyCollectionChangedEventArgs e)
                {
                    if (e.Action != NotifyCollectionChangedAction.Add || beforeTail >= 0) return;
                    beforeTail = source!.Count - (e.NewItems?.Count ?? 1);
                    var realized = GridViewportOffsets.VisibleItems(grid).ToArray();
                    shownBeforeTail = realized.Length;
                    if (a1252)
                    {
                        beforeTailBound = OpeningGridRows.RowHeightBound(grid);
                        beforeTailHeight = realized.OfType<Row>().Where(row =>
                            row.Name.Contains("actual opening row", StringComparison.Ordinal))
                            .Select(row => grid.ItemContainerGenerator.ContainerFromItem(row) as DataGridRow)
                            .Where(row => row is { IsLoaded: true }).Select(row => row!.ActualHeight).DefaultIfEmpty().Max();
                        firstPaintMs = openingClock.ElapsedMilliseconds;
                        firstNativeHeld = !native.Task.IsCompleted;
                    }
                }
                void Observe(object? sender, EventArgs e)
                {
                    if (source is not null || grid.ItemsSource is not ObservableCollection<Row> rows) return;
                    source = rows; mountedRows = rows.ToArray(); mountedSignatures = rows.Select(Signature).ToArray();
                    rows.CollectionChanged += ObserveRows;
                }
                descriptor.AddValueChanged(grid, Observe);
                Set("_materialsLoading", true);
                try
                {
                    var projection = (Task)Call("PrepareCheckedMaterialsGridAsync", c.Data,
                        Call("CaptureMaterialsProjectionOptions"), Call("CaptureMaterialsFilter"), generation,
                        (Func<bool>)(() => !native.Task.IsFaulted), stop.Token, true, native.Task)!;
                    until(() => Field("_prewarmedMaterialsOpening").GetValue(page) is not null || projection.IsCompleted);
                    if (grid.ItemsSource is not null || projection.IsCompleted)
                        throw new Exception($"{c.Label}: hidden prefix lost its pending read.");
                    Set("_visibleEstimateMode", "materials");
                    panel.Visibility = Visibility.Visible;
                    page.UpdateLayout();
                    int budget = OpeningGridRows.MeasuredViewportBudget(grid);
                    openingClock.Start();
                    Call("ShowPrewarmedMaterialsOpening");
                    until(() => source is not null);
                    if (source is null || mountedRows is null || mountedSignatures is null || budget <= 4 ||
                        expected.Length <= budget || mountedRows.Length != budget || !mountedSignatures.SequenceEqual(expectedSignatures.Take(budget)) ||
                        !ReferenceEquals(grid.ItemsSource, source) || projection.IsCompleted || native.Task.IsCompleted ||
                        Field("_materialsData").GetValue(page) is not null)
                        throw new Exception($"{c.Label}: wrong actual mounted viewport or writable early publication.");
                    var editColumn = grid.Columns.Single(col => col.ClipboardContentBinding is
                        System.Windows.Data.Binding { Path: { Path: "PriceText" } });
                    var editRow = mountedRows.FirstOrDefault(row => !row.IsGroup && !row.IsSystemHeader &&
                        row.Source is { ParentId: null, IsAreaSummary: false, Work: false })
                        ?? throw new Exception($"{c.Label}: actual individual ordinary root absent from the mounted viewport.");
                    if (editColumn.Visibility != Visibility.Visible || editColumn.IsReadOnly || !grid.IsVisible)
                        throw new Exception($"{c.Label}: actual editable column/grid not visible.");
                    grid.CurrentCell = new DataGridCellInfo(editRow, editColumn);
                    if (!grid.SelectedCells.Contains(grid.CurrentCell)) grid.SelectedCells.Add(grid.CurrentCell);
                    page.UpdateLayout();
                    if (grid.BeginEdit())
                    {
                        grid.CancelEdit();
                        throw new Exception($"{c.Label}: read-only prefix accepted an edit before ACK.");
                    }
                    native.SetResult(true);
                    until(() => projection.IsCompleted);
                    projection.GetAwaiter().GetResult();
                    var prepared = projection.GetType().GetProperty("Result")!.GetValue(projection)!;
                    var actualCounts = ((decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice))
                        prepared.GetType().GetProperty("Counts")!.GetValue(prepared)!;
                    var positions = c.Data.Positions;
                    var expectedCounts = (
                        Rev: positions.Where(p => p.ParentId is null && !p.Work).Sum(p => p.Qty * p.Price),
                        Cost: positions.Sum(p => (p.Fact ?? p.Plan ?? 0m) * p.Qty),
                        Cov: positions.Where(p => p.ParentId is null && (p.Fact ?? p.Plan) is not null && p.Price != 0m)
                            .Sum(p => p.Qty * p.Price),
                        Missing: positions.Count(p => p.ParentId is null && !p.Work && (p.Fact ?? p.Plan) is null && p.Price != 0m),
                        NoPrice: positions.Count(p => p.ParentId is null && p.Price == 0m));
                    if (actualCounts != expectedCounts)
                        throw new Exception($"{c.Label}: aggregate differs from independent raw operands.");
                    if (!ReferenceEquals(grid.ItemsSource, source) || source.Count != expected.Length ||
                        !source.Select(Signature).SequenceEqual(expectedSignatures) ||
                        !mountedRows.SequenceEqual(source.Take(mountedRows.Length), ReferenceEqualityComparer.Instance))
                        throw new Exception($"{c.Label}: tail changed membership, amount, order or first-row identity.");
                    if (shownBeforeTail <= 0 || beforeTail < shownBeforeTail || beforeTail > shownBeforeTail + 4)
                        throw new Exception($"{c.Label}: viewport before tail {beforeTail}/{shownBeforeTail}.");
                    if (a1252)
                    {
                        if (!AdaptiveGridRowHeight.GetEnabled(grid) || !AdaptiveGridRowHeight.GetAutoForWrappedValues(grid) ||
                            beforeTailHeight <= 0 || (c.AutoHeight ? !double.IsNaN(grid.RowHeight) ||
                                beforeTailHeight <= beforeTailBound + 1 || beforeTail != shownBeforeTail + 4 || beforeTail >= budget :
                                !(double.IsFinite(grid.RowHeight) && grid.RowHeight > 0) ||
                                Math.Abs(beforeTailHeight - beforeTailBound) > 1 || beforeTail != budget))
                            throw new Exception($"A1252 Materials actual height/prefix {c.Label} row={beforeTailHeight:F1} bound={beforeTailBound:F1} offered={budget} shown={shownBeforeTail} prefix={beforeTail}.");
                        Console.WriteLine($"A1252_MATERIALS_FIRST case={c.Label} height={(c.AutoHeight ? "auto-policy" : "fixed-helper")} row={beforeTailHeight:F1} bound={beforeTailBound:F1} offered={budget} shown={shownBeforeTail} prefix={beforeTail} native_pending_at_mount=true native_held_at_first_add={firstNativeHeld} elapsed_ms={firstPaintMs} exact_tail=true");
                    }
                    static string MoneyText(decimal v) => GmcSmeta.Core.Money.Format(v);
                    static decimal RoundMoney(decimal v) => decimal.Round(v, 2, MidpointRounding.AwayFromZero);
                    if (c.Mode is "sup" or "sup_same")
                    {
                        if (source.Any(r => r.SupplierBranch == "AA-Hidden") ||
                            !source.Any(r => r.SupplierBranch == "ZZ-Eligible" && r.MemberIds.Length > 180))
                            throw new Exception($"{c.Label}: supplier header lost its full group or exposed a nonmatch.");
                        foreach (var header in source.Where(r => r.SupplierBranch is not null))
                        {
                            var members = positions.Where(p => p.ParentId is null && p.Supplier == header.SupplierBranch).ToArray();
                            var sum = members.Sum(p => (p.Fact ?? p.Plan ?? 0m) * p.Qty);
                            if (members.Length != header.MemberIds.Length ||
                                !header.MemberIds.ToHashSet().SetEquals(members.Select(p => p.Id)) ||
                                header.CostSumText != (sum == 0m ? "" : MoneyText(RoundMoney(sum))))
                                throw new Exception($"{c.Label}: supplier full native membership or raw sum lost.");
                        }
                    }
                    if (c.Mode is "same" or "sup_same")
                    {
                        var merged = source.Where(r => r.IsGroup && !r.IsSystemHeader && r.MemberIds.Length > 1).ToArray();
                        if (merged.Length == 0 || merged.Any(r => r.IsExpanded) ||
                            source.Any(r => r.Parent is { IsGroup: true, IsSystemHeader: false }))
                            throw new Exception($"{c.Label}: no real collapsed duplicate group or a hidden child escaped.");
                        bool RawMatch(CostMaterialsPosition p) => p.SystemId == c.System &&
                            p.Name.Contains(c.Query, StringComparison.OrdinalIgnoreCase) &&
                            (!c.Missing || (p.Fact ?? p.Plan) is null && p.Price != 0m && !p.Work) &&
                            (!c.NoPrice || p.Price == 0m);
                        bool provedLaterMember = false;
                        foreach (var header in merged)
                        {
                            var originals = positions.Where(p => p.ParentId is null && p.Name == header.Name &&
                                p.Unit == header.Unit && (c.Mode == "same" || p.Supplier == header.Parent?.SupplierBranch)).ToArray();
                            var orderedOriginals = header.MemberIds.Select(id => originals.Single(p => p.Id == id)).ToArray();
                            var qty = originals.Sum(p => p.Qty);
                            var revenue = originals.Sum(p => RoundMoney(p.Qty * p.Price));
                            var cost = originals.Sum(p => (p.Fact ?? p.Plan ?? 0m) * p.Qty);
                            var covered = originals.Where(p => (p.Fact ?? p.Plan) is not null && p.Price != 0m)
                                .Sum(p => RoundMoney(p.Qty * p.Price));
                            if (originals.Length != header.MemberIds.Length ||
                                !header.MemberIds.ToHashSet().SetEquals(originals.Select(p => p.Id)) ||
                                !orderedOriginals.Any(RawMatch) || header.QtyText != GmcSmeta.Core.NumberText.QtyText(qty) ||
                                header.AmountText != MoneyText(revenue) ||
                                header.CostSumText != (cost == 0m ? "" : MoneyText(RoundMoney(cost))) ||
                                header.MarginText != (cost == 0m ? "" : MoneyText(RoundMoney(covered - cost))))
                                throw new Exception($"{c.Label}: merged exact raw membership or sums differ.");
                            provedLaterMember |= !RawMatch(orderedOriginals[0]) && orderedOriginals.Skip(1).Any(RawMatch) &&
                                originals.Select(p => p.SystemId).Distinct().Count() > 1;
                        }
                        if (!provedLaterMember)
                            throw new Exception($"{c.Label}: no selected merged group whose first member fails and later member qualifies.");
                    }
                    if (c.Label == "A1293-child-only-hierarchy" &&
                        (source.Any(r => r.IsSystemHeader && r.SystemId != 2) ||
                         !source.Any(r => r.PositionId == 100000 && !r.IsExpanded) ||
                         source.Any(r => r.PositionId == 100001 || r.PositionId == 90003) ||
                         !source.Any(r => r.PositionId == 100010 && r.IsExpanded) ||
                         !source.Any(r => r.PositionId == 100011)))
                        throw new Exception($"{c.Label}: collapsed/expanded parent or cross-section boundary changed.");
                    Console.WriteLine($"MAT_VIEWPORT_PASS case={c.Label} mode={c.Mode} prefix={mountedRows.Length} visible={shownBeforeTail} before_tail={beforeTail} full={source.Count} exact=true retained=true raw_totals=true preack_edit_refused=true sql=NONE");
                }
                finally
                {
                    stop.Cancel(); native.TrySetCanceled();
                    descriptor.RemoveValueChanged(grid, Observe);
                    if (source is not null) source.CollectionChanged -= ObserveRows;
                    Call("HideMaterialsOpeningViewport", generation);
                    Set("_materialsLoading", false);
                    Set("_visibleEstimateMode", "estimate");
                    panel.Visibility = Visibility.Collapsed;
                    grid.ItemsSource = null;
                }
            }
        }
        finally
        {
            Set("_materialsUpdatingSystemFilter", true);
            try
            {
                view.MaterialsSystemFilter.ItemsSource = oldPicker;
                view.MaterialsSystemFilter.SelectedItem = oldSelected;
                view.MaterialsNoCostToggle.IsChecked = oldNoCost;
                view.MaterialsNoPriceToggle.IsChecked = oldNoPrice;
                view.MaterialsSearch.Text = oldQuery;
                grid.SetCurrentValue(DataGrid.RowHeightProperty, oldHeight);
                if (a1252) NameWrapPreference.Current.SetEnabled(originalWrap);
            }
            finally { Set("_materialsUpdatingSystemFilter", oldUpdating); }
        }
    }

    private static void CheckPublicationEditorFence(EstimateView page, EstimateMaterialsPanel view)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(EstimateView);
        void Call(string method, params object?[] args) => type.GetMethod(method, flags)!.Invoke(page, args);
        var indexField = type.GetField("_materialsVisibleRows", flags)!;
        var deferredField = type.GetField("_materialsFilterDeferred", flags)!;
        var oldDeferred = deferredField.GetValue(page);
        var grid = view.MaterialsGrid;
        var header = new Row { IsSystemHeader = true, SystemId = 1, Name = "Система", IsExpanded = false };
        var held = new Row { Parent = header, PositionId = 1, SystemId = 1, Name = "Редактирование" };
        var match = new Row { Parent = header, PositionId = 2, SystemId = 1, Name = "Клапан" };
        var rows = new[] { header, held, match };
        var index = new MaterialsVisibleRows(rows);
        indexField.SetValue(page, index);
        view.MaterialsSearch.Text = "клапан";
        var filtered = index.FilterCurrent("клапан", false, false, null);
        var source = new ObservableCollection<Row>(rows);
        grid.ItemsSource = source;
        var editView = (IEditableCollectionView)grid.Items;
        bool began = false;
        // The chevron notification is part of publishing a prepared filter.
        // Another input transaction may start there, after the initial guard.
        header.PropertyChanged += (_, _) =>
        {
            if (began) return;
            began = true;
            editView.EditItem(held);
        };
        try
        {
            // Even the correct row references are not authority from a stale
            // projection. The new index-owner guard must refuse before any
            // disclosure change (which would itself start an edit).
            var staleIndex = new MaterialsVisibleRows(rows);
            Call("PublishMaterialsFilter", staleIndex, filtered, false);
            if (began || !ReferenceEquals(grid.ItemsSource, source) || source.Count != 3)
                throw new Exception("A stale Materials index changed the current source or disclosure.");
            Call("PublishMaterialsFilter", index, filtered, false);
            if (!began || !editView.IsEditingItem || !ReferenceEquals(editView.CurrentEditItem, held) ||
                !ReferenceEquals(grid.ItemsSource, source) || source.Count != 3 || !(bool)deferredField.GetValue(page)!)
                throw new Exception("A ready Materials filter discarded an editor opened during disclosure notification.");
            editView.CommitEdit();
            // The common publication now has no live editor; the same exact
            // confirmed filter may finally change membership.
            Call("PublishMaterialsFilter", index, filtered, false);
            if (ReferenceEquals(grid.ItemsSource, source) || grid.Items.Count != 2 || grid.Items.Contains(held) ||
                (bool)deferredField.GetValue(page)!)
                throw new Exception("The deferred Materials filter did not settle after the editor closed.");
        }
        finally
        {
            if (editView.IsEditingItem) editView.CommitEdit();
            deferredField.SetValue(page, oldDeferred);
            grid.ItemsSource = null;
        }
    }
}
