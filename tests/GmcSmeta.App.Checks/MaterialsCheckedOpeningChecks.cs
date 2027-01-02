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
        CheckedOrderedOpening();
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
                var newerRow = new Row { PositionId = 99999, SystemId = 1, Name = "replacement witness" };
                var newer = new ObservableCollection<Row> { newerRow };
                int rowsAtRetire = -1, addsAfterRetire = 0;
                bool sourceAtRetire = false, noEditorAtRetire = false, pendingAtRetire = false;
                if (replace) source.CollectionChanged += (_, e) =>
                {
                    if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add) return;
                    if (rowsAtRetire >= 0) { addsAfterRetire += e.NewItems!.Count; return; }
                    if (source.Count != count + 3) return;
                    rowsAtRetire = source.Count;
                    sourceAtRetire = ReferenceEquals(grid.ItemsSource, source);
                    noEditorAtRetire = GridEditInteraction.EditingCellContent(grid) is null;
                    pendingAtRetire = !painting.IsCompleted;
                    live = false;
                    grid.ItemsSource = newer;
                };
                release.SetResult(complete);
                var frame = new DispatcherFrame();
                _ = painting.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                bool completed = painting.GetAwaiter().GetResult();
                if (completed == replace) throw new Exception("Superseded grid lease");
                retain = !replace;
                while (undo.TryPop(out var close)) close();
                if (replace ? !ReferenceEquals(grid.ItemsSource, newer) || source.Count != count + 3 :
                    !ReferenceEquals(grid.ItemsSource, source) || !source.SequenceEqual(complete) ||
                    !grid.SelectedCells.Contains(selected) || !ReferenceEquals(grid.CurrentCell.Item, first[1]))
                    throw new Exception("Append or cleanup replaced the grid, its selection or a newer owner's rows");
                if (replace)
                {
                    // This is the detached BindOpeningRows control, not the
                    // independently mounted Materials opening or a native SQL read.
                    RuntimeCostOpeningReadOnlyChecks.RecordControlledOwner(new(
                        resized ? "replace-resized" : "replace-bounded", "detached-bind",
                        count, rowsAtRetire, source.Count, addsAfterRetire, false,
                        sourceAtRetire, noEditorAtRetire, pendingAtRetire,
                        !completed && release.Task.IsCompletedSuccessfully,
                        ReferenceEquals(grid.ItemsSource, newer) && newer.Count == 1 &&
                            ReferenceEquals(newer[0], newerRow), !owner.HasUnsettledCacheWrites));
                }
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }
    private static void CheckedOrderedOpening()
    {
        var top = Enumerable.Range(1, 3300).Select(i =>
            new CostMaterialsPosition(i, i % 2 + 1, null, "Деталь " + (i % 201), "шт",
                2m, i % 7 == 0 ? 0m : 5m, i % 5 == 0 ? null : 3m, null,
                i % 3 == 0 ? "" : i % 3 == 1 ? "А" : "Б", "", "", false)).ToList();
        var labels = new Dictionary<long, string> { [1] = "Первый", [2] = "Второй" };
        const int budget = 24;
        static string Signature(Row r) => $"{r.PositionId}|{r.SystemId}|{r.Parent?.Name}|{r.IsSystemHeader}|{r.IsGroup}|" +
            $"{r.HasChildren}|{r.IsExpanded}|{r.Name}|{r.Num}|{r.QtyText}|{r.AmountText}|{r.CostSumText}|{r.MarginText}|" +
            string.Join(",", r.MemberIds);
        foreach (var mode in new[] { "kp", "sup", "same", "sup_same" })
        foreach (var sort in new[] { "kp", "name", "cost_down", "costsum", "markup", "color" })
        {
            var ordered = new MaterialsOrder().Order(1, mode, sort, top, RowColorPalette.Colors);
            var baseline = EstimateView.MaterialsBuildOrderedRows(ordered, labels, mode, default);
            var plain = MaterialsVisibleRows.PrepareDetached(baseline, "", false, false, null, default).PreparedVisibleRows;
            // Each actual header already has its complete member list and exact
            // sums. Hidden merged members do not consume the visible budget.
            Row[]? first = null;
            var built = EstimateView.MaterialsBuildOrderedRows(ordered, labels, mode, default, openingRows: budget,
                gridOpening: part =>
                {
                    if (first is not null || part.Length != budget || !part.Select(Signature).SequenceEqual(plain.Take(budget).Select(Signature)))
                        throw new Exception($"Wrong ordered first frame: {mode}/{sort}.");
                    first = part;
                });
            var complete = MaterialsVisibleRows.PrepareDetached(built, "", false, false, null, default, linked: true).PreparedVisibleRows;
            if (first is null || !first.SequenceEqual(complete.Take(budget), ReferenceEqualityComparer.Instance) ||
                !complete.Select(Signature).SequenceEqual(plain.Select(Signature)))
                throw new Exception("Ordered opening changed disclosure, identity or amounts.");
            using var cancel = new CancellationTokenSource();
            try
            {
                EstimateView.MaterialsBuildOrderedRows(ordered, labels, mode, cancel.Token, openingRows: budget,
                    gridOpening: _ => cancel.Cancel());
                throw new Exception("Ordered first frame did not precede the remaining formatting.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        foreach (var (query, missing, noPrice, system) in new (string, bool, bool, long?)[] {
            ("Деталь 2", false, false, 1), ("", true, false, null), ("", false, true, null), ("Второй", false, false, 2) })
        {
            var ordered = new MaterialsOrder().Order(1, "kp", "name", top, RowColorPalette.Colors);
            var baseline = EstimateView.MaterialsBuildOrderedRows(ordered, labels, "kp", default);
            var visible = MaterialsVisibleRows.PrepareDetached(baseline, query, missing, noPrice, system, default).PreparedVisibleRows;
            Row[]? first = null;
            var built = EstimateView.MaterialsBuildOrderedRows(ordered, labels, "kp", default, openingRows: budget,
                gridOpening: part => first = part, openingLeafFilter: MaterialsVisibleRows.OpeningLeafFilter(query, missing, noPrice, system));
            var complete = MaterialsVisibleRows.PrepareDetached(built, query, missing, noPrice, system, default, linked: true).PreparedVisibleRows;
            if (first is not { Length: budget } || !first.SequenceEqual(complete.Take(budget), ReferenceEqualityComparer.Instance) ||
                !visible.Select(Signature).SequenceEqual(complete.Select(Signature)))
                throw new Exception("Flat filtered opening published incorrect matching rows.");
        }
        // Grouped routes prove whole native groups before formatting, skipping
        // nonmatches, collapsed children and even whole leading suppliers.
        // Headers still carry their complete unfiltered members and exact sums.
        top.Add(new CostMaterialsPosition(3301, 2, null, "Уникальная", "шт", 1m, 3m, null, null, "Б", "", "", false));
        top.Add(new CostMaterialsPosition(3302, 1, null, "Уникальная 2", "шт", 1m, 0m, 0m, null, "А", "", "", false));
        foreach (var mode in new[] { "sup", "same", "sup_same" })
        foreach (var (query, missing, noPrice, system) in new (string, bool, bool, long?)[] {
            ("Б", false, false, 2), ("Деталь 2", true, false, null), ("Второй", false, true, 2),
            ("Деталь 200", false, true, 1), ("Уникальная", false, false, null),
            ("Деталь", false, false, null), ("нет такой детали", false, false, null) })
        {
            var ordered = new MaterialsOrder().Order(1, mode, "name", top, RowColorPalette.Colors);
            var baseline = EstimateView.MaterialsBuildOrderedRows(ordered, labels, mode, default);
            var expected = MaterialsVisibleRows.PrepareDetached(baseline, query, missing, noPrice, system, default).PreparedVisibleRows;
            var filter = MaterialsVisibleRows.OpeningNativeFilter(labels, query, missing, noPrice, system);
            Row[]? first = null;
            var built = EstimateView.MaterialsBuildOrderedRows(ordered, labels, mode, default, openingRows: budget,
                gridOpening: part =>
                {
                    if (first is not null || !part.Select(Signature).SequenceEqual(expected.Take(budget).Select(Signature)))
                        throw new Exception("Grouped filtered prefix included an unmatched header or member.");
                    first = part;
                }, openingNativeFilter: filter);
            // No private reservation escapes; hidden and visible rows remain in
            // exactly the canonical order with real parent identities.
            var complete = MaterialsVisibleRows.PrepareDetached(built, query, missing, noPrice, system, default, linked: true).PreparedVisibleRows;
            if (built.Any(row => row is null) || !built.Select(Signature).SequenceEqual(baseline.Select(Signature)) ||
                !complete.Select(Signature).SequenceEqual(expected.Select(Signature)) ||
                (expected.Count == 0 ? first is not null :
                    first is null || !first.SequenceEqual(complete.Take(budget), ReferenceEqualityComparer.Instance)))
                throw new Exception("Grouped hidden reservations or first-row identities changed.");
            if (expected.Count < budget) continue;
            using var cancel = new CancellationTokenSource();
            try
            {
                EstimateView.MaterialsBuildOrderedRows(ordered, labels, mode, cancel.Token, openingRows: budget,
                    gridOpening: _ => cancel.Cancel(), openingNativeFilter: filter);
                throw new Exception("Filtered grouped frame must precede formatting of the hidden and remaining members.");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }

    }

}
