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
        try { Scenario(leave: false); Scenario(leave: true); Scenario(leave: false, reentrant: true); }
        finally { EstimateUiSettings.CheckProfileDirectory = old; Directory.Delete(profile, true); }
        Console.WriteLine("Summary opening input: real prefix retained; latest filter + fold, exact totals and stale-owner cancellation (no SQL).");
    }

    private static void Scenario(bool leave, bool reentrant = false)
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
                i % 3 == 0 ? $"Искомый {i}" : $"Прочий {i}", "шт", 1, "", 1, 3, 0, 0, false, false, false, false,
                1, 3, 0, 0, false, 1, false, false)).ToArray();
            var data = new CostSummaryData(systems, raw, [], [], 0);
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
