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
        var search = (TextBox)owner.FindName("EstimateSearch");
        void Pump(Task task)
        {
            if (!task.IsCompleted)
            {
                var frame = new DispatcherFrame();
                _ = task.ContinueWith(_ => owner.Dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }
            task.GetAwaiter().GetResult();
        }
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(owner.Dispatcher));
        try
        {
            var raw = Enumerable.Range(1, 2601).Select(i =>
                new EstimateRow(RowKind.Position, 1, i - 1, i, false, i.ToString(), $"P{i}", "шт", 2m, 12.31m, 24.62m, null, false, "")
                { SystemId = 1 }).ToArray();
            var doc = new EstimateDocument(1, "КП", "", "", "", "", 22m, false, false, "", 1, raw.Length, raw, raw,
                new ContractTotals(1, "kp", "", 22m, 0m, 0m, 0m, 0m, 0m, 0));
            var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 12, 1, 8);
            var originalReadOnly = grid.IsReadOnly;
            foreach (var mode in new[] { "complete", "legacy", "initialQuery", "obsolete", "newCursor", "search", "obsoleteSearch", "searchWrongCursor", "newSource" })
            {
                var query = mode == "initialQuery" ? "P2" : "";
                search.Text = query;
                var leaseCursor = mode == "legacy" ? null : cursor;
                var initialIndex = query.Length == 0 ? null : new EstimateSearchIndex(raw);
                var matched = initialIndex?.Match(query);
                var entries = matched is null
                    ? EstimateRowViewIndex.PrepareInitialViewport(raw, new HashSet<int>(), new HashSet<int>(), true, 24, default)
                    : EstimateRowViewIndex.PrepareSearchOpeningViewport(raw, matched, new HashSet<int>(), new HashSet<int>(), true, 24, default);
                var offered = new EstimateRowViewIndex.OpeningPrefix(raw, entries, true);
                var read = new TaskCompletionSource<IReadOnlyList<EditableEstimateRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool current = true;
                bool filtering = mode is "search" or "obsoleteSearch" or "searchWrongCursor";
                var paint = owner.ShowInitialEstimateViewportAsync(7, doc, leaseCursor, offered.Rows,
                    () => current && search.Text == query, () => current && search.Text == query, () => read.Task, () => current);
                if (grid.ItemsSource is not EstimateGridRowUpdates.BatchRows<EditableEstimateRow> source || source.Count != 24 ||
                    !ReferenceEquals(source[4], offered.Rows[4]) || !grid.IsReadOnly || grid.CanUserSortColumns)
                    throw new Exception("The first КП frame is not the guarded real table.");
                grid.SelectedItem = source[4];
                grid.CurrentCell = new DataGridCellInfo(source[4], grid.Columns[1]);
                var all = EstimateRowViewIndex.PrepareUnpublished(raw, true, default, offered);
                var plan = EstimateRowViewIndex.PrepareInitialProjection(all, raw, [], [], true, default, offered, matched, query, initialIndex);
                var selected = source[4];
                if (filtering)
                {
                    search.Text = "P1";
                    search.Text = "P5";
                    if (!ReferenceEquals(grid.ItemsSource, source) || source.Count != 24 ||
                        !grid.IsReadOnly || !ReferenceEquals(grid.CurrentCell.Item, selected))
                        throw new Exception("Changing КП search discarded the exact still read-only viewport.");
                }
                if (mode is "obsolete" or "obsoleteSearch" or "newSource") current = false;
                var replacement = EstimateGridRowUpdates.CreateSource(new[] { new EditableEstimateRow(raw[^1]) });
                if (mode == "newSource") grid.ItemsSource = replacement;
                read.SetResult(plan.Visible);
                Pump(paint);
                if (filtering && current)
                {
                    if (!ReferenceEquals(grid.ItemsSource, source) || source.Count != 24)
                        throw new Exception("An obsolete unfiltered tail continued after changing КП search.");
                    var rejectedCursor = new SqlWriteFeedCursor(cursor.ProtocolEpoch, 12, 1, 8);
                    var mismatch = owner.PrepareLatestOpeningEstimateSearchAsync(7, doc, rejectedCursor, default);
                    Pump(mismatch);
                    if (mismatch.Result) throw new Exception("A foreign cursor supplied the КП search cache.");
                    if (mode == "search")
                    {
                        var match = owner.PrepareLatestOpeningEstimateSearchAsync(7, doc, cursor, default);
                        Pump(match);
                        var index = (EstimateSearchIndex?)typeof(EstimateView)
                            .GetField("_estimateSearchIndex", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                            .GetValue(owner);
                        if (!match.Result || index is null || !ReferenceEquals(index.Rows, raw) ||
                            !index.HasCachedMatch("P5") || index.HasCachedMatch("P1") || !grid.IsReadOnly)
                            throw new Exception("КП native read did not prepare the latest search with the common raw cache.");
                        var projected = EstimateViewProjection.Apply(raw, search.Text, searchIndex: index);
                        var filtered = plan.Index.BuildVisibleDocumentRows(projected, raw, _ => false,
                            new HashSet<int>(), true, honorFolds: true, flat: false, showPositionNumbers: false);
                        if (!EstimateGridRowUpdates.PublishFull(grid, filtered, reuseSource: true, preserveViewport: true,
                            preserveReferenceAnchor: true) || !ReferenceEquals(grid.ItemsSource, source) ||
                            !ReferenceEquals(grid.CurrentCell.Item, selected) || !ReferenceEquals(grid.SelectedItem, selected) ||
                            !source.SequenceEqual(filtered, ReferenceEqualityComparer.Instance) || source.Count >= raw.Length)
                            throw new Exception("КП search did not preserve the current selected native row in the same grid.");
                    }
                }
                owner.CompleteInitialEstimateViewport(7, doc, mode is "newCursor" or "searchWrongCursor" ?
                    new SqlWriteFeedCursor(cursor.ProtocolEpoch, 12, 1, 8) : leaseCursor);
                if (grid.IsReadOnly != originalReadOnly || (mode == "newSource" ?
                    !ReferenceEquals(grid.ItemsSource, replacement) || source.Count != 24 || replacement.Count != 1 :
                    mode is not ("complete" or "legacy" or "initialQuery" or "search") ? grid.ItemsSource is not null :
                    !ReferenceEquals(source, grid.ItemsSource) ||
                    mode is ("complete" or "legacy" or "initialQuery") && (source.Count != plan.Visible.Count || !ReferenceEquals(source[^1], plan.Visible[^1])) ||
                    !ReferenceEquals(grid.SelectedItem, selected) || !ReferenceEquals(grid.CurrentCell.Item, selected)))
                    throw new Exception("КП opening lost its exact source, selection or native cursor guard.");
                grid.ItemsSource = null;
                search.Clear();
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }
}
