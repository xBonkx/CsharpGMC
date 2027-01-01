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
            foreach (var (grouping, sorting, query, fail, changeFilter) in new[] {
                ("kp", "kp", "", false, false), ("kp", "kp", "", true, false),
                ("sup", "name", "P2", false, false), ("kp", "name", "P2", false, false), ("kp", "kp", "P2", false, false),
                ("kp", "kp", "", false, true), ("kp", "kp", "P2", false, true), ("same", "name", "P2", false, false) })
            {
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
                void ObserveRows(object? sender, NotifyCollectionChangedEventArgs e)
                {
                    if(e.Action==NotifyCollectionChangedAction.Add && firstTailCount<0)
                    {
                        firstTailCount=source!.Count-1;
                        firstTailShown=GridViewportOffsets.VisibleItems(grid).Count();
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
                        (Func<bool>)(() => !native.Task.IsFaulted), stop.Token, true, native.Task)!;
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
                    var stableFocus = !fail && !changeFilter && grouping=="kp" && query=="" &&
                        A1358FocusWitness.Enabled ? A1358FocusWitness.Capture(grid, first,FocusNameColumn(), "Materials") : null;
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
                    if (fail) native.SetException(new InvalidOperationException("Synthetic read failure"));
                    else native.SetResult(true);
                    Until(() => projection.IsCompleted);
                    if (fail)
                    {
                        if (projection.Exception?.GetBaseException().Message != "Synthetic read failure" || grid.ItemsSource is not null)
                            throw new Exception("Failed evidence retained the early collection");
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
                    {
                        visibleIndex.SetValue(page, previousIndex);
                        grid.ItemsSource = null;
                    }
                }
            }
            CheckPublicationEditorFence(page, view);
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
