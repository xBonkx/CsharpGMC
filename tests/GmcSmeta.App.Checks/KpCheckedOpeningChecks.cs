using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class KpCheckedOpeningChecks
{
    internal static void Run(EstimateView owner)
    {
        var grid = (DataGrid)owner.FindName("EstimateGrid");
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(owner.Dispatcher));
        try
        {
            var raw = Enumerable.Range(1, 2601).Select(i =>
                new EstimateRow(RowKind.Position, 1, i, i, false, i.ToString(), $"P{i}", "шт", 2m, 12.31m, 24.62m, null, false, "")
                { SystemId = 1 }).ToArray();
            var doc = new EstimateDocument(1, "КП", "", "", "", "", 22m, false, false, "", 1, raw.Length, raw, raw,
                new ContractTotals(1, "kp", "", 22m, 0m, 0m, 0m, 0m, 0m, 0));
            var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 12, 1, 8);
            var originalReadOnly = grid.IsReadOnly;
            foreach (var mode in new[] { "complete", "obsolete", "newCursor" })
            {
                var entries = EstimateRowViewIndex.PrepareInitialViewport(raw, new HashSet<int>(), new HashSet<int>(), true, 24, default);
                var offered = new EstimateRowViewIndex.OpeningPrefix(raw, entries, true);
                var read = new TaskCompletionSource<IReadOnlyList<EditableEstimateRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool current = true;
                var paint = owner.ShowInitialEstimateViewportAsync(7, doc, cursor, offered.Rows, () => current, () => current, () => read.Task);
                if (grid.ItemsSource is not EstimateGridRowUpdates.BatchRows<EditableEstimateRow> source || source.Count != 24 ||
                    !ReferenceEquals(source[4], offered.Rows[4]) || !grid.IsReadOnly || grid.CanUserSortColumns)
                    throw new Exception("The first КП frame is not the guarded real table.");
                grid.SelectedItem = source[4];
                grid.CurrentCell = new DataGridCellInfo(source[4], grid.Columns[1]);
                var all = EstimateRowViewIndex.PrepareUnpublished(raw, true, default, offered);
                var plan = EstimateRowViewIndex.PrepareInitialProjection(all, raw, [], [], true, default, offered);
                if (mode == "obsolete") current = false;
                read.SetResult(plan.Visible);
                var frame = new DispatcherFrame();
                _ = paint.ContinueWith(_ => owner.Dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                paint.GetAwaiter().GetResult();
                owner.CompleteInitialEstimateViewport(7, doc, mode == "newCursor" ?
                    new SqlWriteFeedCursor(cursor.ProtocolEpoch, 12, 1, 8) : cursor);
                if (grid.IsReadOnly != originalReadOnly || (mode != "complete" ? grid.ItemsSource is not null :
                    !ReferenceEquals(source, grid.ItemsSource) || source.Count != 2601 || !ReferenceEquals(source[^1], plan.Visible[^1]) ||
                    !ReferenceEquals(grid.SelectedItem, source[4]) || !ReferenceEquals(grid.CurrentCell.Item, source[4])))
                    throw new Exception("КП opening lost its exact source, selection or native cursor guard.");
                grid.ItemsSource = null;
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }
}
