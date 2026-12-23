using System.Collections.ObjectModel;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.App.EstimateView.MaterialsRow;

namespace GmcSmeta.App.Checks;

internal static class MaterialsCheckedOpeningChecks
{
    internal static void Run(EstimateView owner)
    {
        CostMaterialsPosition Position(long id, long? parent = null, bool area = false) =>
            new(id, 1, parent, "P" + id, "шт", 2m, 5m, 3m, null, "", "", "", false) { IsAreaSummary = area };
        var all = new List<CostMaterialsPosition> { Position(1, area: true) };
        all.AddRange(Enumerable.Range(2, 3000).Select(i => Position(i, 1)));
        all.AddRange(Enumerable.Range(4000, 3600).Select(i => Position(i)));
        var data = new CostMaterialsData([(7L, "Пустой", false, null), (1L, "Раздел", false, null)], all, 0m, null, false);
        var labels = MaterialsProjection.SystemLabels(data.Systems);
        var counts = MaterialsTileTotals.CountBySystem(data.Positions);
        var baseline = EstimateView.MaterialsBuildKp(data, labels, () => counts, default);
        var visible = MaterialsVisibleRows.PrepareDetached(baseline, "", false, false, null, default).PreparedVisibleRows;
        Row[]? first = null;
        static object Fields(Row r) => (r.PositionId, r.SystemId, r.HasChildren, r.IsExpanded, r.Name,
            r.QtyText, r.AmountText, r.CostSumText, r.MarginText);
        var built = EstimateView.MaterialsBuildKp(data, labels, () => counts, default,
            openingRows: 20, gridOpening: part =>
            {
                if (first is not null || part.Length != 20 || !part.Select(Fields).SequenceEqual(visible.Take(20).Select(Fields)))
                    throw new Exception("Wrong first grid rows, hierarchy or financial amounts");
                first = part;
            });
        var complete = MaterialsVisibleRows.PrepareDetached(built, "", false, false, null, default, linked: true).PreparedVisibleRows;
        if (first is null || !first.SequenceEqual(complete.Take(20)) ||
            !complete.Select(Fields).SequenceEqual(visible.Select(Fields)))
            throw new Exception("First grid rows must belong to the exact full projection");

        var previous = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        try
        {
            foreach (var resized in new[] { false, true })
            foreach (var replace in new[] { false, true })
            {
                var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, SelectionUnit = DataGridSelectionUnit.Cell };
                var column = new DataGridTextColumn { Header = "Имя" };
                grid.Columns.Add(column);
                var undo = new Stack<Action>();
                var release = new TaskCompletionSource<IReadOnlyList<Row>>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool live = true, retain = false;
                var count = resized ? 8 : first.Length;
                ObservableCollection<Row> Source(IEnumerable<Row> offered)
                {
                    if (!resized && !ReferenceEquals(offered, first))
                        throw new Exception("The complete bounded first page was needlessly wrapped or copied");
                    return new(offered);
                }
                var painting = owner.BindOpeningRows(grid, first, () => live, undo, () => release.Task, () => retain,
                    Source, measuredPrefix: count);
                if (grid.ItemsSource is not ObservableCollection<Row> source || source.Count != count ||
                    source.Where((r,i) => !ReferenceEquals(r,first[i])).Any())
                    throw new Exception("First frame did not use the measured prefix of the actual grid");
                var selected = new DataGridCellInfo(first[1], column);
                grid.CurrentCell = selected;
                if (!grid.SelectedCells.Contains(selected)) grid.SelectedCells.Add(selected);
                var newer = new ObservableCollection<Row>();
                if (replace) source.CollectionChanged += (_, _) =>
                {
                    if (source.Count != count + 3) return;
                    live = false;
                    grid.ItemsSource = newer;
                };
                release.SetResult(complete);
                var frame = new DispatcherFrame();
                _ = painting.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                if (painting.GetAwaiter().GetResult() == replace) throw new Exception("Superseded grid lease");
                retain = !replace;
                while (undo.TryPop(out var close)) close();
                if (replace ? !ReferenceEquals(grid.ItemsSource, newer) || source.Count != count + 3 :
                    !ReferenceEquals(grid.ItemsSource, source) || !source.SequenceEqual(complete) ||
                    !grid.SelectedCells.Contains(selected) || !ReferenceEquals(grid.CurrentCell.Item, first[1]))
                    throw new Exception("Append or cleanup replaced the grid, its selection or a newer owner's rows");
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }
}
