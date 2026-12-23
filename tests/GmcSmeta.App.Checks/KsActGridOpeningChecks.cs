using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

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
        var all = ActsEditorView.PrepareActGridRows(sheet, null, false, default);
        if (all.Count != 2601 || !all[0].IsSection || all[1].DisplayAmount.Length == 0)
            throw new Exception("КС: incomplete synthetic sheet.");
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 12, 1, 8);
        var previous = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        try
        {
            foreach (var mode in new[] { "accept", "cursor", "cancel" })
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
                    var firstCount = source.Count;
                    if (mode == "cancel") source.CollectionChanged += (_, _) => current = false;
                    published.SetResult(all);
                    var frame = new DispatcherFrame();
                    _ = paint.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                    Dispatcher.PushFrame(frame);
                    var mounted = paint.GetAwaiter().GetResult();
                    owner.CompleteOpeningActRows(11, sheet, mode == "cursor" ?
                        new SqlWriteFeedCursor(cursor.ProtocolEpoch, 12, 1, 8) : cursor, mounted);
                    if (mode == "accept" ? !ReferenceEquals(grid.ItemsSource, source) || source.Count != 2601 ||
                        !ReferenceEquals(source[^1], all[^1]) || !grid.SelectedCells.Contains(cell) ||
                        !ReferenceEquals(grid.CurrentCell.Item, all[4]) || focus is not null && !ReferenceEquals(focus, Keyboard.FocusedElement) :
                        grid.ItemsSource is not null || mode == "cancel" && (mounted is not null || source.Count != firstCount + 1))
                        throw new Exception("КС: owner, focused cell or collection was not preserved.");
                }
                finally { window.Close(); }
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
        Console.WriteLine("КС-2: checked 2601 canonical rows, first viewport +4, selection, cursor and cancellation (no SQL).");
    }
}
