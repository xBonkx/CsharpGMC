using System.Collections;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Row = GmcSmeta.App.EstimateView.SummaryRow;

namespace GmcSmeta.App.Checks;

internal static class SummaryRetailMenuChecks
{
    internal sealed class Observed<T>(T[] items) : IReadOnlyList<T>
    {
        internal Action? Enumerating;
        public int Count => items.Length;
        public T this[int i] => items[i];
        public IEnumerator<T> GetEnumerator()
        {
            Enumerating?.Invoke();
            return ((IEnumerable<T>)items).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal static void Run(CostSummaryData data, EstimateView.SummaryProjection expected)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        bool a1258 = Environment.GetEnvironmentVariable("GMC_A1258_MOUNTED") == "1";
        bool a1262 = Environment.GetEnvironmentVariable("GMC_A1262_MOUNTED") == "1";
        if ((a1258 || a1262) && (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1" ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION"))))
            throw new InvalidOperationException("Staged Summary acceptance requires isolated test desktop and no configured SQL connection.");
        var previous = EstimateUiSettings.CheckProfileDirectory;
        var profile = Path.Combine(Path.GetTempPath(), "summary-retail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        EstimateUiSettings.CheckProfileDirectory = profile;
        var window = new Window { Width = 1350, Height = 650, ShowInTaskbar = false };
        try
        {
            // The constructor refuses master before opening a SQL connection.
            const string connection = "Data Source=invalid.invalid;Initial Catalog=master;Integrated Security=true";
            using var conn = new SqlConnection(connection);
            var page = new EstimateView(conn, new DocRow(7, 1, "kp", "КП", "", "", "", "", false, 0, 0, 0, 0), connection);
            var panel = EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"), page);
            page.RetentionCostMode("summary");
            window.Content = page; window.Show();
            FieldInfo Field(string key) => typeof(EstimateView).GetField(key, flags)!;
            Program.PumpUntil(() => !(bool)Field("_refreshing").GetValue(page)!, "settled offline estimate");
            Field("_costSummaryData").SetValue(page, data);
            Field("_summaryRevision").SetValue(page, "offline");
            Field("_serverRevision").SetValue(page, "offline");
            ((HashSet<long>)Field("_collapsedSummarySystems").GetValue(page)!).Add(1);
            typeof(EstimateView).GetMethod("SummaryRebuild", flags)!.Invoke(page, [false, null]);
            var grid = panel.SummaryGrid;
            void Layout() { page.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
            Layout();
            var header = (Row)grid.Items[0];
            var cell = new DataGridCellInfo(header, grid.Columns[1]);
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            var scroll = GridViewportOffsets.FindScrollViewer(grid)!;
            scroll.ScrollToTop(); Layout();
            var systems = (Observed<(long, string, bool)>)data.Systems;
            var ui = Environment.CurrentManagedThreadId;
            var workerPasses = 0;
            systems.Enumerating = () =>
            {
                if (Environment.CurrentManagedThreadId == ui) throw new Exception("Retail sort formatted systems on Dispatcher.");
                Interlocked.Increment(ref workerPasses);
            };
            var changes = new List<object?>();
            var descriptor = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid))!;
            void Changed(object? _, EventArgs __) => changes.Add(grid.ItemsSource);
            descriptor.AddValueChanged(grid, Changed);
            try
            {
                if (header.MemberIds.SequenceEqual(expected.Rows[0].MemberIds))
                    throw new Exception("Warm fixture has no changed retail ranks.");
                CostTabToolbarChecks.Choose(panel.SummarySortButton, "По рознице");
                if ((string?)Field("_summarySort").GetValue(page) != "sell")
                    throw new Exception("The real menu did not request the retail sort.");
                Program.PumpUntil(() => !((GridSearchRequestSlot)Field("_summarySearchProjection").GetValue(page)!).IsPending,
                    "confirmed retail order");
                Layout();
                if (workerPasses != 1 || changes.Count != 1 || changes[0] is null ||
                    !SummaryRowSequence.Same(grid.Items.Cast<Row>().ToList(), expected.Rows) ||
                    panel.SummaryTileSellValue.Text != Money.Format(expected.Amounts.DocumentSell) ||
                    grid.CurrentCell.Item is not Row current || !current.IsSystemHeader || current.SystemId != header.SystemId ||
                    !grid.SelectedCells.Any(selected => ReferenceEquals(selected.Item, current)) || scroll.VerticalOffset > 1)
                    throw new Exception("Changed retail order, group targets, money, selected header or viewport anchor.");
            }
            finally { systems.Enumerating = null; descriptor.RemoveValueChanged(grid, Changed); }
            if (a1258 || a1262)
            {
                // The old warm-menu regression is done. It must not lend a
                // writable or current data owner to any cold opening below.
                Field("_costSummaryData").SetValue(page, null);
                Field("_summaryRevision").SetValue(page, null);
                Field("_summaryLoading").SetValue(page, true);
                if (a1258)
                    foreach (var scenario in SummaryWideProjectionChecks.A1258Cases())
                        RunStagedMounted(page, panel, window, scenario);
                if (a1262)
                    foreach (var scenario in SummaryWideProjectionChecks.A1262Cases())
                        RunStagedMounted(page, panel, window, scenario);
            }
        }
        finally
        {
            window.Content = null; window.Close();
            EstimateUiSettings.CheckProfileDirectory = previous;
            Directory.Delete(profile, true);
        }
    }

    // Actual staged collection on the existing real mounted Summary panel.
    // The production formatter's offer is held, not a separately fabricated
    // prefix; first viewport and authoritative amount publication are observed
    // before allowing any tail append from that very worker's returned rows.
    private static void RunStagedMounted(EstimateView page, EstimateSummaryPanel panel, Window window,
        SummaryWideProjectionChecks.StagedSummaryCase scenario)
    {
        var grid = panel.SummaryGrid;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        bool NoEditableOwner() => typeof(EstimateView).GetField("_costSummaryData", flags)!.GetValue(page) is null &&
            !(bool)typeof(EstimateView).GetProperty("SummarySnapshotReady", flags)!.GetValue(page)!;
        void Need(bool condition, string problem) { if (!condition) throw new Exception($"{scenario.Id} {scenario.Name}: {problem}"); }
        void Layout() { window.UpdateLayout(); grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
        grid.SelectedCells.Clear();
        grid.ItemsSource = null;
        panel.SummaryOpeningTiles.Visibility = Visibility.Hidden;
        Layout();
        GridViewportOffsets.FindScrollViewer(grid)!.ScrollToTop();
        Layout();
        int budget = OpeningGridRows.MeasuredViewportBudget(grid);
        Need(grid.IsVisible && budget > 4 && NoEditableOwner(), "actual measured cold read-only viewport missing");
        var offered = new TaskCompletionSource<Row[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var formatterRelease = new ManualResetEventSlim();
        var tailRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tilesReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = Task.Run(() => EstimateView.BuildSummaryProjection(scenario.Input, CancellationToken.None, rows =>
        {
            Need(offered.TrySetResult(rows), "duplicate projection offer");
            if (!formatterRelease.Wait(TimeSpan.FromSeconds(60))) throw new TimeoutException(scenario.Id + " held formatter");
        }, budget));
        var undo = new Stack<Action>();
        ObservableCollection<Row>? source = null;
        Task<bool>? binding = null;
        bool retained = false, active = true;
        bool Owns() => active && source is not null && ReferenceEquals(grid.ItemsSource, source);
        bool stale = scenario.Name.EndsWith("stale-source", StringComparison.Ordinal);
        try
        {
            Program.PumpUntil(() => offered.Task.IsCompleted || worker.IsCompleted, scenario.Id + " native formatter first offer");
            Need(offered.Task.IsCompletedSuccessfully && !worker.IsCompleted, "full projection returned before prefix");
            var prefix = offered.Task.GetAwaiter().GetResult();
            Need(prefix.Length == budget && SummaryRowSequence.Same(prefix, scenario.Expected.Rows.Take(budget).ToArray()),
                "offered prefix was provisional, incomplete or in wrong order");
            SummaryWideProjectionChecks.CheckStagedRowMoney(scenario, prefix);
            async Task<IReadOnlyList<Row>> Complete()
            {
                Need(source is not null && OpeningGridRows.TryTrimToViewport(grid, source, Owns), "real viewport trim failed");
                var projected = await worker;
                if (Owns())
                {
                    var fill = typeof(EstimateView).GetMethod("SummaryFillTiles", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    Need((bool)fill.Invoke(page, [projected.MCost, projected.MSell, projected.WCost, projected.WSell,
                        scenario.Input.Data, projected.Amounts, projected.Filtered, scenario.Input.Data.Rows.Count(r => r.NoCost),
                        projected.FoldedVisible ?? projected.Shown, scenario.Input.Data.Rows.Count,
                        projected.FoldedVisible.HasValue ? projected.Shown : null, (Func<bool>)Owns, null])!, "tile owner refused");
                    if (Owns()) panel.SummaryOpeningTiles.Visibility = Visibility.Visible;
                    tilesReady.TrySetResult(Owns());
                }
                else tilesReady.TrySetResult(false);
                await tailRelease.Task;
                return projected.Rows;
            }
            binding = OpeningGridRows.Bind(grid, prefix, () => active, undo, Complete, () => retained,
                static rows => new EstimateGridRowUpdates.BatchRows<Row>(rows), measuredPrefix: budget,
                mounted: mounted => source = mounted);
            Layout();
            Need(Owns() && source is not null && !binding.IsCompleted && !worker.IsCompleted, "prefix not held on actual source");
            var actualSource = source!;
            int visible = GridViewportOffsets.VisibleItems(grid).Count(), first = actualSource.Count;
            Need(visible >= 4 && first >= visible && first <= visible + 4 && first < scenario.Expected.Rows.Count &&
                actualSource.Select((row, i) => ReferenceEquals(row, prefix[i])).All(x => x) &&
                panel.SummaryOpeningTiles.Visibility == Visibility.Hidden, $"unstable/unmeasured prefix {first}/{visible}");
            var visibleRows = GridViewportOffsets.VisibleItems(grid).OfType<Row>().Where(r => r.IsPositionRow).ToArray();
            var leaf = visibleRows.FirstOrDefault(r => r.MemberIds.Length == 1) ?? visibleRows.FirstOrDefault();
            var qty = grid.Columns.Single(c => c.SortMemberPath == "qty");
            Need(leaf is not null && grid.ItemContainerGenerator.ContainerFromItem(leaf) is DataGridRow &&
                qty.Visibility == Visibility.Visible && !qty.IsReadOnly, "actual editable column/realized position missing");
            var cell = new DataGridCellInfo(leaf!, qty);
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            Layout();
            Need(NoEditableOwner() && ReferenceEquals(grid.CurrentCell.Item, leaf) && ReferenceEquals(grid.CurrentCell.Column, qty) &&
                grid.SelectedCells.Contains(cell) && !grid.BeginEdit() && !((IEditableCollectionView)grid.Items).IsEditingItem &&
                Owns() && actualSource.Count == first && !worker.IsCompleted, "mounted incomplete source admitted an editor or changed owner");
            int changes = 0;
            actualSource.CollectionChanged += (_, e) => { if (e.Action == NotifyCollectionChangedAction.Add) changes += e.NewItems!.Count; };
            var fresh = new EstimateGridRowUpdates.BatchRows<Row>([new Row { PositionId = 9999, Name = "Новый источник", MemberIds = [9999] }]);
            if (stale) grid.ItemsSource = fresh;
            formatterRelease.Set();
            Program.PumpUntil(() => tilesReady.Task.IsCompleted || binding.IsCompleted || worker.IsFaulted, scenario.Id + " exact amount publication");
            Need(worker.IsCompletedSuccessfully && tilesReady.Task.IsCompletedSuccessfully, "formatter/amount publication refused");
            var result = worker.GetAwaiter().GetResult();
            SummaryWideProjectionChecks.CheckStagedResult(scenario, result);
            Need(prefix.Select((r, i) => ReferenceEquals(r, result.Rows[i])).All(x => x) && actualSource.Count == first && changes == 0,
                "full projection changed the offer or appended before release");
            if (stale)
                Need(!tilesReady.Task.Result && ReferenceEquals(grid.ItemsSource, fresh) && panel.SummaryOpeningTiles.Visibility == Visibility.Hidden,
                    "obsolete projection repainted another source");
            else
            {
                bool filtered = result.Filtered;
                Need(tilesReady.Task.Result && Owns() && NoEditableOwner() && panel.SummaryOpeningTiles.Visibility == Visibility.Visible &&
                    panel.SummaryTileMatValue.Text == Money.Format(filtered ? result.MSell : result.Amounts.DocumentMaterialSell) &&
                    panel.SummaryTileWorkValue.Text == Money.Format(result.WSell) &&
                    panel.SummaryTileCostValue.Text == Money.Format(filtered ? result.MCost + result.WCost : result.Amounts.TotalCost) &&
                    panel.SummaryTileSellValue.Text == Money.Format(filtered ? result.MSell + result.WSell : result.Amounts.DocumentSell),
                    "actual tiles are not the complete authoritative amounts");
                if (filtered)
                {
                    var matchCount = scenario.NativeMatches.Count;
                    var totalCount = scenario.Input.Data.Rows.Count;
                    var note = result.FoldedVisible is int visibleCount
                        ? $"Под фильтр подходит: {matchCount} поз. из {totalCount}; сейчас в таблице: {visibleCount}."
                        : $"Показано по фильтру: {matchCount} поз. из {totalCount}; транспорт и прочие затраты не входят.";
                    Need(panel.SummaryNote.Text == note && panel.SummaryTileCostDetail.Text == "По фильтру, без общих расходов" &&
                        panel.SummaryTileSellDetail.Text == "По позициям фильтра", "filtered tiles leaked document extras or lost exact match count");
                }
            }
            tailRelease.TrySetResult(true);
            Program.PumpUntil(() => binding.IsCompleted, scenario.Id + " actual staged tail");
            retained = binding.GetAwaiter().GetResult();
            while (undo.TryPop(out var release)) release();
            Layout();
            if (stale)
                Need(!retained && ReferenceEquals(grid.ItemsSource, fresh) && fresh.Count == 1 && actualSource.Count == first && changes == 0,
                    "obsolete tail mutated another source");
            else
                Need(retained && Owns() && actualSource.Count == result.Rows.Count && changes == result.Rows.Count - first &&
                    actualSource.Select((r, i) => ReferenceEquals(r, result.Rows[i])).All(x => x), "confirmed tail replaced/reordered same source");
            Console.WriteLine($"{scenario.Id}_MOUNTED_PASS case={scenario.Name} mode={scenario.Input.Mode} sort={scenario.Input.Sort} " +
                $"visible={visible} prefix={first} rows={result.Rows.Count} adds={changes} refs=exact full_amounts=true edit_refused=true member_count={leaf!.MemberIds.Length} stale_refused={stale} matches={scenario.NativeMatches.Count} filtered={result.Filtered} sql=NONE");
        }
        finally
        {
            active = false;
            formatterRelease.Set(); tailRelease.TrySetResult(true);
            Program.PumpUntil(() => worker.IsCompleted && (binding?.IsCompleted ?? true), scenario.Id + " settle fixture");
            while (undo.TryPop(out var release)) release();
            grid.ItemsSource = null;
            panel.SummaryOpeningTiles.Visibility = Visibility.Visible;
        }
    }
}
