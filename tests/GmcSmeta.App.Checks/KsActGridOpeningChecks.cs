using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class KsActGridOpeningChecks
{
    internal static void Run()
    {
        // No connection or document binding: exercise the native row formatter, actual WPF
        // grid, measured first frame and normal UI handoff on a synthetic 2601-row act.
        var positions = Enumerable.Range(1, 2600).Select(i => new SqlServerActs.ActSheetRow(
            i, 1, i.ToString(), $"Длинная позиция {i} " + new string('я', 45), "шт",
            8m, 12.31m, 0m, false, "", i, 2m, "", 12.31m, 0m, 1m, 0m, false)).ToArray();
        var sheet = new SqlServerActs.ActSheetData([new(1, "Раздел", false, 0)], positions,
            new Dictionary<long, string>(), new Dictionary<long, string>(), false, "");
        CheckExtraPresence(positions);
        CheckOpeningOwner(sheet);
        var all = ActsEditorView.PrepareActGridRows(sheet, null, false, default);
        if (all.Count != 2601 || !all[0].IsSection || all[1].DisplayAmount.Length == 0)
            throw new Exception("КС: incomplete synthetic sheet.");
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 12, 1, 8);
        var previous = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        try
        {
            foreach (var mode in new[] { "accept", "cursor", "cancel", "newSource" })
            {
                var owner = new ActsEditorView();
                var window = new Window { Width = 900, Height = 620, Content = owner, ShowInTaskbar = false };
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    var grid = (DataGrid)owner.FindName("ActGrid");
                    ((Grid)owner.FindName("EditorRoot")).IsEnabled = false;
                    var published = new TaskCompletionSource<IReadOnlyList<KsRowVm>>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var current = true;
                    var paint = owner.OfferActGridAsync(11, sheet, cursor, all.Take(50).ToArray(),
                        () => current, () => current, () => published.Task);
                    if (grid.ItemsSource is not ObservableCollection<KsRowVm> source || !grid.IsEnabled ||
                        !grid.IsReadOnly || grid.CanUserSortColumns || ((Button)owner.FindName("PropsButton")).IsEnabled)
                        throw new Exception("КС: cold table is inaccessible or commands are enabled prematurely.");
                    var shown = GridViewportOffsets.VisibleItems(grid).Count();
                    if (shown <= 0 || source.Count != shown + 4 || !ReferenceEquals(source[4], all[4]) ||
                        source[4].DisplayAmount != all[4].Amount || source[4].DisplayNow != all[4].Now)
                        throw new Exception("КС: first live viewport differs from native rows.");
                    var cell = new DataGridCellInfo(source[4], grid.Columns[2]);
                    grid.CurrentCell = cell;
                    if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
                    grid.Focus();
                    var focus = grid.IsKeyboardFocusWithin ? Keyboard.FocusedElement : null;
                    if (mode == "accept") grid.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 0)
                        { RoutedEvent = Mouse.PreviewMouseWheelEvent });
                    var firstCount = source.Count;
                    var fresh = mode == "newSource" ? new ObservableCollection<KsRowVm>(
                        ActsEditorView.PrepareActGridRows(sheet, null, false, default).Take(2)) : new();
                    if (mode is "cancel" or "newSource") source.CollectionChanged += (_, _) =>
                    {
                        current = false;
                        if (mode == "newSource") grid.ItemsSource = fresh;
                    };
                    published.SetResult(all);
                    var frame = new DispatcherFrame();
                    _ = paint.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                    Dispatcher.PushFrame(frame);
                    var mounted = paint.GetAwaiter().GetResult();
                    var keptLiveView = owner.CompleteOpeningActRows(11, sheet, mode == "cursor" ?
                        new SqlWriteFeedCursor(cursor.ProtocolEpoch, 12, 1, 8) : cursor, mounted);
                    if (keptLiveView != (mode == "accept")) throw new Exception("КС: stale cached view would override actual prefix input.");
                    if (mode == "newSource" ?
                        mounted is not null || !ReferenceEquals(grid.ItemsSource, fresh) || fresh.Count != 2 || source.Count != firstCount + 1 :
                        mode == "accept" ? !ReferenceEquals(grid.ItemsSource, source) || source.Count != 2601 ||
                        !ReferenceEquals(source[^1], all[^1]) || !grid.SelectedCells.Contains(cell) ||
                        !ReferenceEquals(grid.CurrentCell.Item, all[4]) || focus is not null && !ReferenceEquals(focus, Keyboard.FocusedElement) :
                        grid.ItemsSource is not null || mode == "cancel" && (mounted is not null || source.Count != firstCount + 1))
                        throw new Exception("КС: owner, focused cell or collection was not preserved.");
                }
                finally { window.Close(); }
            }
            CheckRememberColdActViewport(sheet, cursor, dispatcher);
            CheckFilteredSortedLegacyOpening(sheet, all, dispatcher);
            CheckReadOnlyOpening(all);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("КС-2: checked 2601 canonical rows, first viewport +4, selection, cursor and cancellation (no SQL).");
    }

    private static void CheckFilteredSortedLegacyOpening(SqlServerActs.ActSheetData sheet, List<KsRowVm> all,
        Dispatcher dispatcher)
    {
        var owner = new ActsEditorView();
        var window = new Window { Width = 900, Height = 620, Content = owner, ShowInTaskbar = false };
        try
        {
            window.Show(); window.UpdateLayout();
            var grid = (DataGrid)owner.FindName("ActGrid");
            ((Grid)owner.FindName("EditorRoot")).IsEnabled = false;
            var method = typeof(ActsEditorView).GetMethod("PrepareOpeningActView", BindingFlags.Static | BindingFlags.NonPublic)!;
            var projection = (ActsEditorView.OpeningActView)method.Invoke(null, new object?[]
            {
                all, sheet, GridSearchQuery.Words("позиция 2"), true, true,
                new[] { new SortDescription(nameof(KsRowVm.Name), ListSortDirection.Descending) },
                CultureInfo.CurrentCulture, 50, null
            })!;
            var expected = projection.Ordinals.Select(i => all[i]).ToArray();
            if (expected.Length <= 100 || !expected.Any(row => row.IsSection) ||
                expected.Any(row => !row.IsSection && !row.MatchesSearch(GridSearchQuery.Words("позиция 2"))))
                throw new Exception("КС: projected filter must include exact matching leaves and their ancestor section.");
            var paint = owner.OfferActGridAsync(11, sheet, null, all, () => true, () => true,
                () => Task.FromResult<IReadOnlyList<KsRowVm>>(all), "revision-legacy", 10, projection, () => true);
            if (grid.ItemsSource is not ObservableCollection<KsRowVm> source || source.Count == 0 ||
                source.Count >= expected.Length || !grid.Items.Cast<KsRowVm>().SequenceEqual(expected.Take(source.Count)) ||
                !grid.IsReadOnly || grid.CanUserSortColumns)
                throw new Exception("КС: first sorted and filtered frame differs from the exact complete view.");
            var selected = grid.Items.Cast<KsRowVm>().First(row => !row.IsSection);
            var cell = new DataGridCellInfo(selected, grid.Columns[2]);
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            var frame = new DispatcherFrame();
            _ = paint.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            var mounted = paint.GetAwaiter().GetResult();
            if (!ReferenceEquals(mounted, source) || !source.SequenceEqual(all) ||
                !grid.Items.Cast<KsRowVm>().SequenceEqual(expected) || !grid.SelectedCells.Contains(cell))
                throw new Exception("КС: projection did not retain the canonical complete source and selected row.");
            owner.CompleteOpeningActRows(11, sheet, null, mounted, "revision-legacy");
            if (!ReferenceEquals(grid.ItemsSource, source)) throw new Exception("КС: fenced legacy handoff replaced its rows.");
        }
        finally { window.Close(); }
    }

    private static void CheckReadOnlyOpening(List<KsRowVm> all)
    {
        foreach (var replace in new[] { false, true })
        {
            var grid = new DataGrid { RowHeight = 27, IsReadOnly = true, CanUserAddRows = false };
            var window = new Window { Width = 800, Height = 500, Content = grid, ShowInTaskbar = false };
            try
            {
                window.Show(); window.UpdateLayout();
                var paint = OpeningGridRows.BindReadOnly(grid, all, () => true, window.ActualHeight);
                if (grid.ItemsSource is not ObservableCollection<KsRowVm> source || source.Count == 0 || source.Count > 40)
                    throw new Exception("Auxiliary read-only grid did not mount a measured actual viewport.");
                var selected = source[3];
                grid.SelectedItem = selected;
                var replacement = new ObservableCollection<KsRowVm>(all.TakeLast(2));
                if (replace) source.CollectionChanged += (_, _) => grid.ItemsSource = replacement;
                Program.PumpUntil(() => paint.IsCompleted, "auxiliary exact row handoff");
                var result = paint.GetAwaiter().GetResult();
                if (replace ? result is not null || !ReferenceEquals(grid.ItemsSource, replacement) :
                    !ReferenceEquals(result, source) || !source.SequenceEqual(all) || !ReferenceEquals(grid.SelectedItem, selected))
                    throw new Exception("Auxiliary read-only opening replaced selection or an obsolete owner's source.");
            }
            finally { window.Close(); }
        }
    }

    private static void CheckRememberColdActViewport(SqlServerActs.ActSheetData sheet, SqlWriteFeedCursor cursor,
        Dispatcher dispatcher)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var owner = new ActsEditorView();
        var window = new Window { Width = 900, Height = 620, Content = owner, ShowInTaskbar = false };
        FieldInfo Field(string name) => typeof(ActsEditorView).GetField(name, flags)!;
        void Call(string name, params object?[] args) => typeof(ActsEditorView).GetMethod(name, flags)!.Invoke(owner, args);
        try
        {
            window.Show(); window.UpdateLayout();
            Field("_connectionString").SetValue(owner, "synthetic");
            Field("_contractId").SetValue(owner, 2);
            Field("_actLoadGeneration").SetValue(owner, 11L);
            Field("_loadingAct").SetValue(owner, true);
            var grid = (DataGrid)owner.FindName("ActGrid");
            var editor = (Grid)owner.FindName("EditorRoot");
            editor.IsEnabled = false;
            var exact = sheet with { NativeOwner = (2, 10) };
            var all = ActsEditorView.PrepareActGridRows(exact, null, false, default);
            var native = new TaskCompletionSource<IReadOnlyList<KsRowVm>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var current = true;
            var paint = owner.OfferActGridAsync(11, exact, cursor, all.Take(50).ToArray(),
                () => current, () => current, () => native.Task);
            var source = (ObservableCollection<KsRowVm>)grid.ItemsSource;
            var held = source[4];
            var cell = new DataGridCellInfo(held, grid.Columns[2]);
            grid.UnselectAllCells();
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            grid.ScrollIntoView(held);
            window.UpdateLayout();
            Call("RememberActViewport");
            var saved = (IDictionary)Field("_actViewports").GetValue(owner)!;
            var key = saved.Keys.Cast<object>().Single();
            if ((long)key.GetType().GetProperty("Act")!.GetValue(key)! != 10L)
                throw new Exception("КС: the cold prefix was not remembered under its exact native act.");
            Field("_contractId").SetValue(owner, 3);
            Call("RememberActViewport");
            if (saved.Count != 1) throw new Exception("КС: a stale cold prefix was remembered for a foreign document.");
            Field("_contractId").SetValue(owner, 2);
            current = false;
            native.SetResult(all);
            var frame = new DispatcherFrame();
            _ = paint.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            if (paint.GetAwaiter().GetResult() is not null || grid.ItemsSource is not null)
                throw new Exception("КС: old prefix survived its cancelled visit.");

            // Returning to the same act uses fresh canonical row objects. The
            // remembered composite identity must not select the section with
            // the same numeric ID or a row from the old collection.
            Field("_actLoadGeneration").SetValue(owner, 12L);
            Field("_loadingAct").SetValue(owner, false);
            Field("_actId").SetValue(owner, 10L);
            Field("_publishedActId").SetValue(owner, 10L);
            Field("_sheet").SetValue(owner, exact);
            var fresh = new ObservableCollection<KsRowVm>(ActsEditorView.PrepareActGridRows(exact, null, false, default));
            Field("_rows").SetValue(owner, fresh);
            editor.Visibility = Visibility.Visible;
            editor.IsEnabled = true;
            grid.ItemsSource = fresh;
            window.UpdateLayout();
            var unrelated = new DataGridCellInfo(fresh[9], cell.Column);
            grid.CurrentCell = unrelated;
            if (!grid.SelectedCells.Contains(unrelated)) grid.SelectedCells.Add(unrelated);
            Call("RestoreActViewport", 12L);
            dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            if (grid.CurrentCell.Item is not KsRowVm restored || ReferenceEquals(restored, held) ||
                restored.IsSection || restored.PositionId != held.PositionId ||
                grid.SelectedCells.Count != 1 ||
                !grid.SelectedCells.Any(selected => ReferenceEquals(selected.Item, restored) && selected.Column == cell.Column) ||
                !GridViewportOffsets.VisibleItems(grid).Any(item => ReferenceEquals(item, restored)))
                throw new Exception("КС: returning lost the cold prefix's selected cell or row anchor.");
        }
        finally { window.Close(); }
    }

    private sealed class CountedRows(IReadOnlyList<SqlServerActs.ActSheetRow> rows) : IReadOnlyList<SqlServerActs.ActSheetRow>
    {
        internal int Visits;
        public int Count => rows.Count;
        public SqlServerActs.ActSheetRow this[int i] { get { Visits++; return rows[i]; } }
        public IEnumerator<SqlServerActs.ActSheetRow> GetEnumerator()
        {
            for (var i = 0; i < Count; ++i) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void CheckOpeningOwner(SqlServerActs.ActSheetData sheet)
    {
        var day=new DateTime(2026,12,24);
        var exact=sheet with {NativeOwner=(2,10)};
        foreach(var signed in new[]{false,true})
        {
            var detail=new SqlServerActs.ActDetails(10,2,"1",day,day,day,signed,false,0,0,0,false,"sum");
            var act=new SqlServerActs.ActInfo(10,"1",day,day,day,signed,2600,100m,2);
            bool Offer(SqlServerActs.ActSheetData rows,SqlServerActs.ActDetails? header,params SqlServerActs.ActInfo[] list)=>
                ActsEditorView.HasCheckedActOpeningOwner(2,10,rows,header,list);
            if(!Offer(exact,detail,act) || Offer(sheet,detail,act) || Offer(exact,null,act) ||
                Offer(exact,detail with {Signed=!signed},act) || Offer(exact,detail with {Id=11},act) ||
                Offer(exact,detail,act with {ContractId=3}) || Offer(exact,detail,act,act))
                throw new Exception("КС: a signed or draft prefix must match the exact current act owner and signature.");
        }
    }

    private static void CheckExtraPresence(SqlServerActs.ActSheetRow[] positions)
    {
        void Check(IEnumerable<SqlServerActs.ActSheetRow> source, bool manual, bool hasExtra, int expectedVisits)
        {
            var numbered = KsActSheetProjection.NumberLoadedRows([(1L, "Раздел", 0L)], source.ToList(), manual, default);
            var counted = new CountedRows(numbered.Rows);
            var sheet = new SqlServerActs.ActSheetData([new(1, "Раздел", false, 0)], counted,
                numbered.RefNumbers, numbered.RefDisplay, manual, "");
            if (ActsEditorView.HasExtraInNumberedSheet(sheet) != hasExtra || counted.Visits != expectedVisits)
                throw new Exception($"КС: неверная проверка дополнительных позиций (пройдено {counted.Visits}).");
        }
        foreach (var manual in new[] { false, true })
        {
            Check(positions, manual, false, 0); // Full native map: no second 2600-row pass.
            Check(positions.Append(positions[0]), manual, false, positions.Length + 1);
            Check(positions.Append(positions[0] with { OutOfKp = true }), manual, true, positions.Length + 1);
        }
    }
}
