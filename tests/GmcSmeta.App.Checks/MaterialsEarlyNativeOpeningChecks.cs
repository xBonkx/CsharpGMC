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
        var pending = type.GetField("_prewarmedMaterialsOpening", flags)!;
        var generation = (int)type.GetField("_materialsLoadVersion", flags)!.GetValue(page)!;
        var previousChild = panel.Child;
        var previousMode = mode.GetValue(page);
        var previousLoading = loading.GetValue(page);
        var previousGroup = group.GetValue(page);
        var previousSort = sort.GetValue(page);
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
            foreach (var (grouping, sorting, query, fail) in new[] {
                ("kp", "kp", "", false), ("kp", "kp", "", true),
                ("sup", "name", "P2", false), ("kp", "name", "P2", false), ("kp", "kp", "P2", false) })
            {
                group.SetValue(page, grouping);
                sort.SetValue(page, sorting);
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
                        Call("CaptureMaterialsProjectionOptions"), Call("CaptureMaterialsFilter"), generation,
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
                    if (fail) native.SetException(new InvalidOperationException("Synthetic read failure"));
                    else native.SetResult(true);
                    Until(() => projection.IsCompleted);
                    if (fail)
                    {
                        if (projection.Exception?.GetBaseException().Message != "Synthetic read failure" || grid.ItemsSource is not null)
                            throw new Exception("Failed evidence retained the early collection");
                    }
                    else
                    {
                        projection.GetAwaiter().GetResult();
                        if (!ReferenceEquals(grid.ItemsSource, source) || source.Count != expected.Count || !ReferenceEquals(first, source[1]) ||
                            !source.Select(r => r.PositionId).SequenceEqual(expected.Select(r => r.PositionId)))
                            throw new Exception("The completed read replaced the first rows or their collection");
                    }
                }
                finally
                {
                    stop.Cancel(); native.TrySetCanceled();
                    descriptor.RemoveValueChanged(grid, Observe);
                    if(source is not null) source.CollectionChanged -= ObserveRows;
                    Call("HideMaterialsOpeningViewport", generation);
                }
            }
        }
        finally
        {
            mode.SetValue(page, previousMode);
            loading.SetValue(page, previousLoading);
            group.SetValue(page, previousGroup);
            sort.SetValue(page, previousSort);
            panel.Visibility = previousVisibility;
            panel.Child = previousChild;
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }
}
