using System.Collections;
using System.ComponentModel;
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

internal static class SummaryOpeningInputChecks
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    // Block one *worker* enumeration so new routed input can supersede an in-flight projection
    // without depending on CPU speed, a timeout-driven race or a real SQL reader.
    private sealed class Systems(int ui) : IReadOnlyList<(long Id, string Label, bool IsSub)>
    {
        private readonly (long Id, string Label, bool IsSub)[] _rows = [(1, "Первая", false), (2, "Вторая", false)];
        internal readonly ManualResetEventSlim Started = new(), Release = new();
        internal bool Watch;
        internal int Workers;
        public int Count => _rows.Length;
        public (long Id, string Label, bool IsSub) this[int i] => _rows[i];
        public IEnumerator<(long Id, string Label, bool IsSub)> GetEnumerator()
        {
            if (Watch)
            {
                if (Environment.CurrentManagedThreadId == ui) throw new Exception("Projection enumerated systems on Dispatcher.");
                if (Interlocked.Increment(ref Workers) == 1)
                {
                    Started.Set();
                    if (!Release.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("Superseding input did not arrive.");
                }
            }
            return ((IEnumerable<(long Id, string Label, bool IsSub)>)_rows).GetEnumerator();
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal static void Run()
    {
        var old = EstimateUiSettings.CheckProfileDirectory;
        var profile = Path.Combine(Path.GetTempPath(), "summary-input-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        EstimateUiSettings.CheckProfileDirectory = profile;
        try
        {
            Scenario(leave: false); Scenario(leave: true); Scenario(leave: false, reentrant: true);
            Scenario(leave: false, smallMatches: 1); Scenario(leave: false, smallMatches: 0);
        }
        finally { EstimateUiSettings.CheckProfileDirectory = old; Directory.Delete(profile, true); }
        Console.WriteLine("Summary opening input: real prefix retained; latest filter + fold, exact totals and stale-owner cancellation (no SQL).");
    }

    private static void Scenario(bool leave, bool reentrant = false, int? smallMatches = null)
    {
        // The Estimate constructor's ordinary guarded opener rejects master before OpenAsync.
        const string connection = "Data Source=invalid.invalid;Initial Catalog=master;Integrated Security=true";
        using var conn = new SqlConnection(connection);
        var page = new EstimateView(conn, new DocRow(7, 1, "kp", "КП", "", "", "", "", false, 0, 0, 0, 0), connection);
        var panel = EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"), page);
        page.RetentionCostMode("summary");
        var window = new Window { Width = 1100, Height = 470, ShowInTaskbar = false, Content = page };
        var systems = new Systems(Environment.CurrentManagedThreadId);
        object? Call(string name, params object?[] values) => typeof(EstimateView).GetMethod(name, Flags)!.Invoke(page, values);
        FieldInfo Field(string name) => typeof(EstimateView).GetField(name, Flags)!;
        static object? Property(object value, string name) => value.GetType().GetProperty(name, Flags)!.GetValue(value);
        void Layout() { page.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
        try
        {
            window.Show(); Layout();
            Program.PumpUntil(() => !(bool)Field("_refreshing").GetValue(page)!, "closed offline constructor");
            var grid = panel.SummaryGrid;
            var raw = Enumerable.Range(1, 3300).Select(i => new CostSummaryRow(i, i <= 1800 ? 1 : 2,
                smallMatches.HasValue && i == 3 ? "A1431ONLY" : i % 3 == 0 ? $"Искомый {i}" : $"Прочий {i}",
                "шт", 1, "", 1, 3, 0, 0, false, false, false, false,
                1, 3, 0, 0, false, 1, false, false)).ToArray();
            var data = new CostSummaryData(systems, raw, [], [], 0);
            if (smallMatches is int matches)
            {
                CheckSmallStagedOutput(page, panel, window, data, matches);
                return;
            }
            var options = Call("CaptureSummaryProjectionOptions")!;
            var original = typeof(EstimateView).GetMethod("PrepareSummaryProjection", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, [data, options, CancellationToken.None, null, null, 0, false, null, false, null, null, null])!;
            var all = ((EstimateView.SummaryProjection)Property(original, "Result")!).Rows;
            var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 12, 1, 8);
            var leaseType = Field("_summaryOpening").FieldType;
            var lease = leaseType.GetConstructors(Flags).Single().Invoke([data, cursor]);
            Field("_summaryOpening").SetValue(page, lease);
            Field("_summaryLoading").SetValue(page, true);
            var undo = (Stack<Action>)leaseType.GetField("Undo", Flags)!.GetValue(lease)!;
            var tiles = panel.SummaryOpeningTiles.Visibility;
            panel.SummaryOpeningTiles.Visibility = Visibility.Hidden;
            undo.Push(() => panel.SummaryOpeningTiles.Visibility = tiles);
            bool Owns() => ReferenceEquals(Field("_summaryOpening").GetValue(page), lease);
            bool Live() => Owns() && !(bool)leaseType.GetField("ViewChanged", Flags)!.GetValue(lease)!;
            var tail = new TaskCompletionSource<IReadOnlyList<Row>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sourceField = leaseType.GetField("Source", Flags)!;
            var descriptor = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid))!;
            bool changedAtMount = false;
            void AtMount(object? _, EventArgs __)
            {
                if (!reentrant || changedAtMount || grid.ItemsSource is null) return;
                Check(ReferenceEquals(sourceField.GetValue(lease), grid.ItemsSource),
                    "A synchronous filter change observed an unowned opening collection.");
                changedAtMount = true;
                panel.SummarySearch.Text = "Прочий";
            }
            descriptor.AddValueChanged(grid, AtMount);
            Task<bool> bind;
            try
            {
                bind = page.BindOpeningRows(grid, all.GetRange(0, 50), Live, undo, () => tail.Task,
                    static () => false, static rows => new EstimateGridRowUpdates.BatchRows<Row>(rows),
                    mounted: source => sourceField.SetValue(lease, source));
            }
            finally { descriptor.RemoveValueChanged(grid, AtMount); }
            var source = grid.ItemsSource;
            if (reentrant) Check(changedAtMount && bind.IsCompleted && !bind.GetAwaiter().GetResult() &&
                ReferenceEquals(sourceField.GetValue(lease), source), "A synchronous filter change discarded its real prefix.");
            Layout();
            var header = all[0];
            var held = reentrant ? all.First(r => r.IsPositionRow && r.PositionId % 3 == 0) : header;
            var cell = new DataGridCellInfo(held, grid.Columns[1]);
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            Check(!grid.BeginEdit(), "Read-only prefix admitted an editor.");
            var scroll = GridViewportOffsets.FindScrollViewer(grid)!;
            scroll.ScrollToVerticalOffset(2); Layout();
            // A pixel offset alone does not ensure the selected row is physically mounted.
            if (reentrant) { grid.ScrollIntoView(held, cell.Column); Layout(); }
            var pixel=reentrant ? A1359ViewportWitness.Arm(grid,held,cell.Column,"Summary","confirmed-filter-sort",false) : null;
            var offset = scroll.VerticalOffset;
            var changes = new List<object?>();
            void Changed(object? _, EventArgs __) => changes.Add(grid.ItemsSource);
            descriptor.AddValueChanged(grid, Changed);
            try
            {
                panel.SummarySearch.Text = "Прочий";
                tail.SetResult(all);
                Program.PumpUntil(() => bind.IsCompleted, "interrupted prefix");
                Check(!bind.GetAwaiter().GetResult() && grid.Items.Count == 50 && ReferenceEquals(grid.ItemsSource, source),
                    "The first keystroke cleared or continued the old grid.");
                if (reentrant)
                {
                    string? Key(object item) => item is Row row
                        ? SummarySystemSelection.RowKey(row.Kind, row.SystemId, row.SupplierGroupKey, row.MemberIds) : null;
                    var anchor = GridViewportOffsets.KeyedView.Capture(grid, Key);
                    var heldKey = Key(held);
                    Check(heldKey is not null && GridViewportOffsets.VisibleItems(grid).Any(item => ReferenceEquals(item, held)),
                        "Fixture did not mount the selected row in the physical viewport before the worker.");
                    Check(anchor.CurrentKey == heldKey && anchor.CurrentAnchor?.Key == heldKey &&
                        anchor.Cells.Any(selected => selected.Key == heldKey && selected.Column == cell.Column),
                        $"Fixture failed to capture its visible selection/anchor: held={heldKey}, current={anchor.CurrentKey}, anchor={anchor.CurrentAnchor?.Key}, cells={anchor.Cells.Length}.");
                }
                systems.Watch = true;
                var latest = (Task)Call("PrepareLatestOpeningSummaryAsync", original, (Func<bool>)Owns)!;
                Program.PumpUntil(() => systems.Started.IsSet || latest.IsCompleted, "off-dispatcher view");
                Check(systems.Started.IsSet, "No pending worker for first input.");
                panel.SummarySearch.Text = "Иском";
                panel.SummarySearch.Text = "Искомый";
                if (reentrant)
                {
                    CostTabToolbarChecks.Choose(panel.SummarySortButton, "По названию");
                    Check((string?)Field("_summarySort").GetValue(page) == "name", "Cold mounted grid refused a view-only sort.");
                }
                else
                {
                    var e = new RoutedEventArgs(Button.ClickEvent);
                    page.SummaryToggleSystem_Click(new Button { DataContext = header }, e);
                    Check(e.Handled, "Cold mounted grid refused the fold.");
                }
                Check(changes.Count == 0 && grid.SelectedCells.Contains(cell) &&
                    ReferenceEquals(grid.CurrentCell.Item, held) && Math.Abs(scroll.VerticalOffset - offset) < 0.1 &&
                    panel.SummaryOpeningTiles.Visibility == Visibility.Hidden && !(bool)Property(page, "SummarySnapshotReady")!,
                    "Input replaced the source, admitted an edit or moved its selection/viewport.");
                if (leave) Call("CancelSummaryRead");
                systems.Release.Set();
                Program.PumpUntil(() => latest.IsCompleted, "latest confirmed projection");
                latest.GetAwaiter().GetResult();
                var prepared = Property(latest, "Result");
                if (leave)
                {
                    Check(prepared is null && grid.ItemsSource is null && panel.SummaryOpeningTiles.Visibility == tiles &&
                        systems.Workers == 1, "A cancelled visit republished rows or retained the edit fence.");
                    return;
                }
                var result = (EstimateView.SummaryProjection)Property(prepared!, "Result")!;
                var expected = raw.Where(r => r.Id % 3 == 0);
                if (reentrant) expected = expected.GroupBy(r => r.SystemId)
                    .SelectMany(g => g.OrderBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal));
                else expected = expected.Where(r => r.SystemId == 2);
                Check(systems.Workers == 2 && result.Filtered && result.Shown == 1100 &&
                    result.FoldedVisible == (reentrant ? (int?)null : 500) && result.MSell == 3300m &&
                    result.Rows.Where(r => r.IsPositionRow).Select(r => r.PositionId).SequenceEqual(expected.Select(r => r.Id)) &&
                    (reentrant || result.Rows[0].CollapseMark == "▸"), "Wrong disclosure, membership, totals or duplicate view work.");
                systems.Watch = false;
                Field("_summaryPreparedProjection").SetValue(page, prepared);
                Field("_costSummaryData").SetValue(page, data);
                Call("SummaryRebuild", false, null);
                Call("ClearSummaryOpening");
                Layout();
                Check(changes.Count == 1 && changes[0] is not null && grid.Items.Count == result.Rows.Count &&
                    grid.Items.Cast<Row>().Zip(result.Rows).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                    panel.SummaryTileMatValue.Text == Money.Format(3300m) && panel.SummaryOpeningTiles.Visibility == tiles,
                    "Publication blanked the grid or did not use the single exact latest projection.");
                if (reentrant)
                {
                    var current = grid.CurrentCell.Item as Row;
                    Check(current?.PositionId == held.PositionId,
                        $"The sorted/filter-matching row lost its current cell: expected={held.PositionId}, actual={current?.PositionId}.");
                    Check(grid.SelectedCells.Any(selected => ReferenceEquals(selected.Item, current) && selected.Column == cell.Column),
                        $"The sorted/filter-matching row lost its selection: expected={held.PositionId}, selected={grid.SelectedCells.Count}.");
                    Check(GridViewportOffsets.VisibleItems(grid).Any(item => ReferenceEquals(item, current)),
                        $"The sorted/filter-matching row lost its viewport anchor: expected={held.PositionId}, before={offset}, after={scroll.VerticalOffset}.");
                    pixel?.Verify(current!,"confirmed-filter-sort",sameSource:false,item=>item is Row row ?
                        SummarySystemSelection.RowKey(row.Kind,row.SystemId,row.SupplierGroupKey,row.MemberIds) : null);
                }
            }
            finally { descriptor.RemoveValueChanged(grid, Changed); }
            if (!reentrant) CheckPublicationEditorFences(page, grid);
        }
        finally
        {
            systems.Release.Set();
            window.Content = null; window.Close();
            systems.Started.Dispose(); systems.Release.Dispose();
        }
    }

    // The real producer can offer its complete filtered frame even when fewer
    // rows than a viewport fit. Exercise that same callback and opening binder
    // (not a fabricated prefix), including the zero-match total-only frame.
    private static void CheckSmallStagedOutput(EstimateView page, EstimateSummaryPanel panel, Window window,
        CostSummaryData data, int matches)
    {
        FieldInfo Field(string name) => typeof(EstimateView).GetField(name, Flags)!;
        object? Call(string name, params object?[] values) => typeof(EstimateView).GetMethod(name, Flags)!.Invoke(page, values);
        static object? Property(object value, string name) => value.GetType().GetProperty(name, Flags)!.GetValue(value);
        void Layout() { window.UpdateLayout(); page.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }

        var grid = panel.SummaryGrid;
        var query = matches == 1 ? "A1431ONLY" : "A1431NORESULT";
        var expected = data.Rows.Where(r => r.Name.Contains(query, StringComparison.Ordinal)).ToArray();
        Check(expected.Length == matches, "A1431 independent raw filter fixture differs.");
        Field("_summaryLoading").SetValue(page, true);
        panel.SummarySearch.Text = query;
        // Sorting is deliberately refused before the first owned prefix.
        // The existing reentrant scenario exercises the real sort menu
        // after mounting; here exercise the real first offer under the
        // current view, without bypassing the pre-offer command fence.
        Check(Call("SummaryViewChangeAllowed") is false, "A1431 pre-offer view change must be refused.");
        var options = Call("CaptureSummaryProjectionOptions")!;
        Layout();
        int budget = OpeningGridRows.MeasuredViewportBudget(grid);
        Check(budget > 3 && grid.ItemsSource is null && grid.IsVisible &&
            Property(options, "Search") is string actualQuery && actualQuery == query &&
            Property(options, "Mode") is "kp",
            "A1431 small-frame fixture needs a real empty cold viewport and actual filter.");

        var offer = new TaskCompletionSource<Row[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Offered(Row[] rows)
        {
            Check(offer.TrySetResult(rows), "A1431 repeated first-frame offer.");
            release.Task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        }
        var prepare = typeof(EstimateView).GetMethod("PrepareSummaryProjection", BindingFlags.Static | BindingFlags.NonPublic)!;
        var worker = Task.Run(() => prepare.Invoke(null,
            [data, options, CancellationToken.None, null, (Action<Row[]>)Offered, budget, true, null, false, null, null, null])!);

        var leaseType = Field("_summaryOpening").FieldType;
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 12, 1, 8);
        var lease = leaseType.GetConstructors(Flags).Single().Invoke([data, cursor]);
        Field("_summaryOpening").SetValue(page, lease);
        var undo = (Stack<Action>)leaseType.GetField("Undo", Flags)!.GetValue(lease)!;
        var sourceField = leaseType.GetField("Source", Flags)!;
        bool NoEditableOwner() => Field("_costSummaryData").GetValue(page) is null && Property(page, "SummarySnapshotReady") is false;
        bool Current() => ReferenceEquals(Field("_summaryOpening").GetValue(page), lease) &&
            ReferenceEquals(leaseType.GetField("Data", Flags)!.GetValue(lease), data) &&
            ReferenceEquals(leaseType.GetField("Cursor", Flags)!.GetValue(lease), cursor) &&
            leaseType.GetField("ViewChanged", Flags)!.GetValue(lease) is false &&
            Call("SummaryOptionsStillCurrent", options) is true && NoEditableOwner();
        bool Owns() => Current() && sourceField.GetValue(lease) is { } source && ReferenceEquals(grid.ItemsSource, source);
        bool retained = false;
        try
        {
            Program.PumpUntil(() => offer.Task.IsCompleted || worker.IsCompleted, "A1431 small production offer");
            Check(offer.Task.IsCompletedSuccessfully && !worker.IsCompleted, "A1431 small formatter did not offer before returning.");
            var prefix = offer.Task.GetAwaiter().GetResult();
            Check(prefix.Length == (matches == 1 ? 3 : 1) && prefix.Length < budget &&
                prefix[^1].IsTotalRow && prefix.Count(r => r.IsSystemHeader) == matches &&
                prefix.Where(r => r.IsPositionRow).Select(r => r.PositionId).SequenceEqual(expected.Select(r => r.Id)) &&
                !prefix.Any(r => r.IsExtraRow), "A1431 small exact frame contains wrong members.");
            if (matches == 1)
                Check(prefix[0].MemberIds.SequenceEqual(expected.Select(r => r.Id)), "A1431 narrow group contains another member.");

            decimal mc = expected.Sum(r => r.MCost), ms = expected.Sum(r => r.MSell),
                wc = expected.Sum(r => r.WCost), ws = expected.Sum(r => r.WSell);
            EstimateView.SummaryProjection? full = null;
            async Task<IReadOnlyList<Row>> Complete()
            {
                var prepared = await worker;
                var result = (EstimateView.SummaryProjection)Property(prepared, "Result")!;
                Check(Owns() && ReferenceEquals(Property(Property(prepared, "Input")!, "Data"), data) &&
                    ReferenceEquals(result.AmountSnapshot.Data, data) && result.Filtered &&
                    result.Shown == matches && result.MCost == mc && result.MSell == ms &&
                    result.WCost == wc && result.WSell == ws && result.Rows.SequenceEqual(prefix, ReferenceEqualityComparer.Instance),
                    "A1431 complete exact filtered result differs from the offered frame or raw sums.");
                var missing = (CostMissingPriceIndex)Property(prepared, "Missing")!;
                typeof(EstimateView).GetMethod("HoldSummaryOpeningTiles", BindingFlags.Static | BindingFlags.NonPublic)!
                    .Invoke(null, [panel, lease, (Func<bool>)Owns]);
                Check(Call("SummaryFillTiles", result.MCost, result.MSell, result.WCost, result.WSell,
                    data, result.Amounts, result.Filtered,
                    missing.CountAny(CostMissingPrice.MaterialCost), result.FoldedVisible ?? result.Shown, data.Rows.Count,
                    result.FoldedVisible.HasValue ? result.Shown : (int?)null, (Func<bool>)Owns, null) is true && Owns(),
                    "A1431 exact filtered tiles rejected their own opening source.");
                panel.SummaryOpeningTiles.Visibility = Visibility.Visible;
                full = result;
                return result.Rows;
            }

            var tiles = panel.SummaryOpeningTiles.Visibility;
            panel.SummaryOpeningTiles.Visibility = Visibility.Hidden;
            undo.Push(() => { if (!retained) panel.SummaryOpeningTiles.Visibility = tiles; });
            var binding = page.BindOpeningRows(grid, prefix, Current, undo, Complete, () => retained,
                static rows => new EstimateGridRowUpdates.BatchRows<Row>(rows), measuredPrefix: budget,
                mounted: source => sourceField.SetValue(lease, source));
            Layout();
            // The measured budget includes four spare rows and is not a
            // promise that every offered row intersects the physical viewport.
            // Keep the entire offered collection exact, and independently
            // witness the real visible rows and the actual narrow editor cell.
            var visible = GridViewportOffsets.VisibleItems(grid).ToArray();
            bool leaseExact = ReferenceEquals(Field("_summaryOpening").GetValue(page), lease);
            bool dataExact = ReferenceEquals(leaseType.GetField("Data", Flags)!.GetValue(lease), data);
            bool cursorExact = ReferenceEquals(leaseType.GetField("Cursor", Flags)!.GetValue(lease), cursor);
            bool unchangedView = leaseType.GetField("ViewChanged", Flags)!.GetValue(lease) is false;
            bool optionsCurrent = Call("SummaryOptionsStillCurrent", options) is true;
            bool readOnlyOwner = NoEditableOwner();
            bool exactSource = sourceField.GetValue(lease) is { } mountedOwner && ReferenceEquals(grid.ItemsSource, mountedOwner);
            bool exactItems = grid.Items.Count == prefix.Length &&
                grid.Items.Cast<object>().SequenceEqual(prefix, ReferenceEqualityComparer.Instance);
            bool visibleExact = visible.Length > 0 &&
                visible.All(item => prefix.Any(r => ReferenceEquals(r, item)));
            bool tilesHidden = panel.SummaryOpeningTiles.Visibility == Visibility.Hidden;
            var viewport = GridViewportOffsets.FindViewport(GridViewportOffsets.FindScrollViewer(grid));
            Console.WriteLine(FormattableString.Invariant(
                $"A1431_SMALL_MOUNT matches={matches} budget={budget} viewport={viewport?.ActualHeight:F2} leased={leaseExact} data={dataExact} cursor={cursorExact} view={unchangedView} options={optionsCurrent} readonly={readOnlyOwner} source={exactSource} binder={binding.Status} worker={worker.Status} items={grid.Items.Count}/{prefix.Length} refs={exactItems} visible={visible.Length} visible_refs={visibleExact} tiles_hidden={tilesHidden}"));
            Check(leaseExact && dataExact && cursorExact && unchangedView && optionsCurrent && readOnlyOwner && Owns(),
                "A1431 pending small frame lost its exact read-only lease.");
            Check(exactSource && exactItems, "A1431 pending small frame did not mount every offered row reference.");
            Check(!binding.IsCompleted && !worker.IsCompleted, "A1431 held producer or binder completed before release.");
            Check(visibleExact, "A1431 pending small frame had no real intersecting row or a foreign visible row.");
            Check(tilesHidden, "A1431 pending small frame exposed premature tiles.");
            if (matches == 1)
            {
                var leaf = prefix.Single(r => r.IsPositionRow);
                var qty = grid.Columns.Single(c => c.SortMemberPath == "qty");
                grid.ScrollIntoView(leaf, qty);
                Layout();
                var cell = new DataGridCellInfo(leaf, qty);
                grid.CurrentCell = cell;
                if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
                Layout();
                var realized = grid.ItemContainerGenerator.ContainerFromItem(leaf) as DataGridRow;
                var nativeCell = ScopedEnterHarness.VisibleCell(grid, leaf, qty);
                bool physicallyMounted = realized is { IsLoaded: true, IsVisible: true } &&
                    ReferenceEquals(realized.Item, leaf) && nativeCell is { IsLoaded: true, IsVisible: true } &&
                    ReferenceEquals(nativeCell.DataContext, leaf) &&
                    GridViewportOffsets.VisibleItems(grid).Any(item => ReferenceEquals(item, leaf));
                Console.WriteLine($"A1431_SMALL_EDITOR realized={physicallyMounted} current={ReferenceEquals(grid.CurrentCell.Item, leaf)} column={ReferenceEquals(grid.CurrentCell.Column, qty)} selected={grid.SelectedCells.Contains(cell)} owns={Owns()} pending={!binding.IsCompleted && !worker.IsCompleted}");
                Check(physicallyMounted && ReferenceEquals(grid.CurrentCell.Item, leaf) &&
                    ReferenceEquals(grid.CurrentCell.Column, qty) && grid.SelectedCells.Contains(cell) &&
                    Owns() && !binding.IsCompleted && !worker.IsCompleted &&
                    grid.Items.Cast<object>().SequenceEqual(prefix, ReferenceEqualityComparer.Instance),
                    "A1431 pending narrow frame did not realize its exact selected editor cell.");
                Check(!qty.IsReadOnly && !grid.BeginEdit() && NoEditableOwner(), "A1431 pending narrow frame admitted an editor.");
            }
            var mounted = (System.Collections.ObjectModel.ObservableCollection<Row>)grid.ItemsSource;
            int mutations = 0;
            mounted.CollectionChanged += (_, _) => ++mutations;
            int replacements = 0;
            var descriptor = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid))!;
            void Changed(object? _, EventArgs __) => ++replacements;
            descriptor.AddValueChanged(grid, Changed);
            try
            {
                release.SetResult(true);
                Program.PumpUntil(() => binding.IsCompleted, "A1431 small staged completion");
                retained = binding.GetAwaiter().GetResult();
                Check(retained && Owns() && full is not null && mutations == 0 && replacements == 0 &&
                    mounted.SequenceEqual(prefix, ReferenceEqualityComparer.Instance) &&
                    panel.SummaryOpeningTiles.Visibility == Visibility.Visible &&
                    panel.SummaryTileMatValue.Text == Money.Format(ms) && panel.SummaryTileWorkValue.Text == Money.Format(ws) &&
                    panel.SummaryTileCostValue.Text == Money.Format(mc + wc) && panel.SummaryTileSellValue.Text == Money.Format(ms + ws) &&
                    panel.SummaryNote.Text == $"Показано по фильтру: {matches} поз. из {data.Rows.Count}; транспорт и прочие затраты не входят.",
                    "A1431 small final collection or physical filtered totals differ.");
                leaseType.GetField("Rows", Flags)!.SetValue(lease, full!.Rows);
                // No native editable admission is fabricated: the completed
                // read-only source stays exact while its lease is current and
                // is retired normally when that lease is cleared.
                Check(Owns() && NoEditableOwner(), "A1431 small completed frame gained a native writer.");
                retained = false;
                Call("ClearSummaryOpening");
                Layout();
                Check(grid.ItemsSource is null && mutations == 0 && replacements == 1 &&
                    Field("_summaryOpening").GetValue(page) is null && NoEditableOwner(),
                    "A1431 small lease did not retire its read-only frame.");
            }
            finally { descriptor.RemoveValueChanged(grid, Changed); }
            Console.WriteLine($"A1431_SMALL_STAGED_PASS matches={matches} rows={prefix.Length} budget={budget} same_collection=true read_only=true exact_tiles=true sql=NONE");
        }
        finally
        {
            release.TrySetResult(true);
            if (ReferenceEquals(Field("_summaryOpening").GetValue(page), lease)) Call("ClearSummaryOpening");
        }
    }

    // A structural refresh can raise synchronous property notifications
    // before it changes membership. Starting another row transaction there
    // must not let the already-computed patch reset the new input.
    private static void CheckPublicationEditorFences(EstimateView page, DataGrid grid)
    {
        object? Call(string name, params object?[] values) => typeof(EstimateView).GetMethod(name, Flags)!.Invoke(page, values);
        FieldInfo Field(string name) => typeof(EstimateView).GetField(name, Flags)!;
        static Row Position(long id, string name) =>
            new() { Kind = "pos", PositionId = id, SystemId = 1, MemberIds = [id], Name = name };
        var first = Position(1, "Старая");
        var held = Position(2, "Редактирование");
        var source = new EstimateGridRowUpdates.BatchRows<Row>(new[] { first, held });
        grid.ItemsSource = source;
        var view = (IEditableCollectionView)grid.Items;
        var next = new List<Row> { Position(1, "Новая"), Position(3, "Добавлена") };
        bool began = false;
        first.PropertyChanged += (_, _) =>
        {
            if (began) return;
            began = true;
            view.EditItem(held);
        };
        Call("SummaryReplaceRows", next, false, null, false, null);
        Check(began && view.IsEditingItem && ReferenceEquals(view.CurrentEditItem, held) &&
            ReferenceEquals(grid.ItemsSource, source) && source.Count == 2 && ReferenceEquals(source[1], held) &&
            ReferenceEquals(Field("_summaryDeferredRows").GetValue(page), next),
            "A reentrant row editor lost its transaction during local Summary structure replacement.");
        view.CommitEdit(); // Pure collection transaction, no native write.
        Call("FlushDeferredSummaryRows");
        Check(ReferenceEquals(grid.ItemsSource, source) && source.Count == 2 && source[1].PositionId == 3 &&
            Field("_summaryDeferredRows").GetValue(page) is null,
            "The latest deferred Summary structure did not publish after the editor ended.");

        var old = Position(4, "Старая");
        var obsolete = new EstimateGridRowUpdates.BatchRows<Row>(new[] { old, Position(5, "Хвост") });
        var fresh = new EstimateGridRowUpdates.BatchRows<Row>(new[] { Position(99, "Другой источник") });
        grid.ItemsSource = obsolete;
        old.PropertyChanged += (_, _) => grid.ItemsSource = fresh;
        Call("SummaryReplaceRows", new List<Row> { Position(4, "Новое"), Position(6, "Чужой хвост") }, false, null, false, null);
        Check(ReferenceEquals(grid.ItemsSource, fresh) && fresh.Count == 1 && fresh[0].PositionId == 99 &&
            obsolete.Count == 2 && obsolete[1].PositionId == 5,
            "Local Summary patch continued mutating old structure after source ownership changed.");
    }

    private static void Check(bool value, string error) { if (!value) throw new InvalidOperationException(error); }
}
