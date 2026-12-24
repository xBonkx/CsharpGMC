using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using Row = GmcSmeta.App.EstimateView.SummaryRow;

namespace GmcSmeta.App.Checks;

// The production Summary grid and collection type, without a DB or edit originals.
internal static class SummaryCheckedOpeningChecks
{
    internal static void Run(EstimateView owner)
    {
        var before = SynchronizationContext.Current;
        var dispatcher = owner.Dispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        try
        {
            foreach (var mode in new[] { "confirm", "fail", "newSource" })
            {
                bool fail = mode == "fail";
                bool replaced = mode == "newSource";
                var panel = new EstimateSummaryPanel();
                var grid = panel.SummaryGrid;
                var all = Enumerable.Range(1, 2601).Select(i => new Row
                    { PositionId = i, Name = $"P{i}", TotalSellText = $"exact-{i}", MemberIds = [i] }).ToList();
                var read = new TaskCompletionSource<IReadOnlyList<Row>>(TaskCreationOptions.RunContinuationsAsynchronously);
                var undo = new Stack<Action>();
                var retain = false;
                // Resize after the canonical rows were offered: only the measured viewport
                // plus four may enter the grid before the full owner/witness is confirmed.
                var budget = EstimateRowViewIndex.OpeningViewportRowBudget(16 * 27, 0);
                var paint = owner.BindOpeningRows(grid, all, () => true, undo, () => read.Task,
                    () => retain, static rows => new EstimateGridRowUpdates.BatchRows<Row>(rows), measuredPrefix: budget);
                if (grid.ItemsSource is not EstimateGridRowUpdates.BatchRows<Row> source ||
                    source.Count != 20 || source[19].TotalSellText != "exact-20" ||
                    source.Where((row, i) => !ReferenceEquals(row, all[i])).Any())
                    throw new Exception("The first Summary frame did not use the priced canonical rows.");
                var cell = new DataGridCellInfo(source[4], grid.Columns[1]);
                grid.CurrentCell = cell;
                if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
                var fresh = new EstimateGridRowUpdates.BatchRows<Row>(new[] { new Row { PositionId = 9999, Name = "Новая сводная" } });
                if (replaced) grid.ItemsSource = fresh;
                if (fail) read.SetException(new InvalidDataException("Failed native witness")); else read.SetResult(all);
                var frame = new DispatcherFrame();
                _ = paint.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                if (fail != (paint.Exception?.GetBaseException() is InvalidDataException)) throw new Exception("Unexpected read outcome.");
                retain = !fail && paint.GetAwaiter().GetResult();
                while (undo.TryPop(out var release)) release();
                if (replaced ? retain || !ReferenceEquals(grid.ItemsSource, fresh) || source.Count != budget || fresh.Count != 1 :
                    fail ? grid.ItemsSource is not null :
                    !ReferenceEquals(grid.ItemsSource, source) || source.Count != all.Count ||
                    !ReferenceEquals(source[^1], all[^1]) || !grid.SelectedCells.Contains(cell) ||
                    !ReferenceEquals(grid.CurrentCell.Item, all[4]))
                    throw new Exception("Summary rollback, selection or collection identity changed.");
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }
}
