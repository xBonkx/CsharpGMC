using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using GmcSmeta.App;
using Row = GmcSmeta.App.EstimateView.SummaryRow;

internal static class SummaryOpeningStabilityChecks
{
    internal static void Run()
    {
        using var host = new GmcSmeta.App.Checks.ViewportColumnFitChecks.Host();
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, MinRowHeight = 24,
            EnableRowVirtualization = true, SelectionUnit = DataGridSelectionUnit.Cell };
        VirtualizingPanel.SetScrollUnit(grid, ScrollUnit.Pixel);
        var wrap = new Style(typeof(TextBlock));
        wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        var name = new DataGridTextColumn { Header = "Имя", SortMemberPath = "name", Binding = new Binding("Name"), ElementStyle = wrap };
        var money = new DataGridTextColumn { Header = "Розница", SortMemberPath = "t_cost", Binding = new Binding("TotalCostText") };
        grid.Columns.Add(name); grid.Columns.Add(money);
        SummaryColumnFit? fit = null;
        int applies = 0;
        fit = new SummaryColumnFit(grid, column =>
        {
            if (column == name && ++applies > 120) fit!.Suspended = true; // bound a broken implementation in this check
            return SummaryColumnFit.DefaultPreferred(column.SortMemberPath);
        });
        var version = typeof(SummaryColumnFit).GetField("_measurementVersion", BindingFlags.Instance | BindingFlags.NonPublic)!;
        long Epoch() => (long)version.GetValue(fit)!;
        var rows = Enumerable.Range(1, 3300).Select(i => new Row
            { Name = $"Раздел / строка {i} " + new string('я', 45), TotalCostText = "1" }).ToList();
        var old = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(grid.Dispatcher));
        try
        {
            host.Layout(grid);
            var completion = new TaskCompletionSource<IReadOnlyList<Row>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var undo = new Stack<Action>();
            bool retain = false;
            Task<IReadOnlyList<Row>> Complete()
            {
                var prefix=(ObservableCollection<Row>)grid.ItemsSource;
                if (!double.IsNaN(grid.RowHeight) || !OpeningGridRows.TryTrimToViewport(grid,prefix,()=>true))
                    throw new Exception("Wrapped Summary did not measure its real viewport.");
                int shown=GridViewportOffsets.VisibleItems(grid).Count();
                if(shown<=0 || prefix.Count<shown || prefix.Count>shown+4 || prefix.Count>=48)
                    throw new Exception($"Wrapped Summary prefix was not trimmed to visible rows + 4: {prefix.Count}/{shown}.");
                return completion.Task;
            }
            var cascade = OpeningGridRows.Bind(grid, rows.Take(48).ToArray(), () => true, undo, Complete, () => retain);
            host.Layout(grid);
            var source = (ObservableCollection<Row>)grid.ItemsSource;
            var cell = new DataGridCellInfo(source[1], money);
            grid.CurrentCell = cell;
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
            var before = Epoch(); var initialApplies = applies;
            completion.SetResult(rows);
            Program.PumpUntil(() => cascade.IsCompleted, "Summary cascade without SQL");
            retain = cascade.GetAwaiter().GetResult();
            while (undo.TryPop(out var release)) release();
            host.Layout(grid);
            var invalidations = Epoch() - before;
            if (!retain || invalidations > 8 || applies - initialApplies > 8 || source.Count != rows.Count ||
                !ReferenceEquals(source, grid.ItemsSource) || !grid.SelectedCells.Contains(cell))
                throw new Exception($"Stationary cascade churned: rows={source.Count}, invalidations={invalidations}, fits={applies-initialApplies}.");

            // Make the last visible value much wider. Growing an earlier row then
            // reproduces lower-edge loss under wrapping without scrolling or touching
            // the source. It must not narrow the money column and bring its own input back.
            var visible = GridViewportOffsets.VisibleItems(grid).Cast<Row>().ToArray();
            if (visible.Length < 4) throw new Exception("Test viewport missing.");
            var edge = visible.MaxBy(item => rows.IndexOf(item))!;
            edge.TotalCostText = "-123 456 789 012 345 678 901,99";
            fit.InvalidateMeasurements();
            host.Layout(grid);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(grid);
            double Minimum() => fit.GetMinimums(dpi.DpiScaleX, dpi.PixelsPerDip)[money];
            var wide = Minimum();
            var first = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(rows[0]);
            first.Height = first.ActualHeight + 125;
            host.Layout(grid);
            if (GridViewportOffsets.VisibleItems(grid).Any(item => ReferenceEquals(item, edge)) ||
                Minimum() < wide || !ReferenceEquals(GridViewportOffsets.VisibleItems(grid).First(), rows[0]))
                throw new Exception("A lower-edge value oscillated out of a stationary wrapped viewport.");
            first.ClearValue(FrameworkElement.HeightProperty);
            host.Layout(grid);
            var scroll = GridViewportOffsets.FindScrollViewer(grid)!;
            scroll.ScrollToEnd();
            host.Layout(grid);
            if (Minimum() != wide) throw new Exception("Scrolling resized a column already fitted for this source.");
            grid.ItemsSource = rows.Take(3).ToArray();
            host.Layout(grid);
            if (Minimum() >= wide || fit.Suspended)
                throw new Exception("The previous Summary geometry leaked into a different source.");
            Console.WriteLine($"Summary opening: {source.Count} rows, {invalidations} tail invalidations, bounded fitting and stable selection (no SQL).");

            // The cold accepted projection already owns its complete row list,
            // so it uses Bind without a completion callback. It must still
            // trim the same actual adaptive viewport before background append.
            var cold=new DataGrid {AutoGenerateColumns=false,CanUserAddRows=false,EnableRowVirtualization=true};
            VirtualizingPanel.SetScrollUnit(cold,ScrollUnit.Pixel);
            cold.Columns.Add(new DataGridTextColumn{Header="Имя",Width=140,Binding=new Binding("Name"),ElementStyle=wrap});
            AdaptiveGridRowHeight.SetEnabled(cold,true);
            AdaptiveGridRowHeight.SetAutoForWrappedValues(cold,true);
            host.Layout(cold);
            var coldUndo=new Stack<Action>();bool coldRetain=false;
            var accepted=OpeningGridRows.Bind(cold,rows,()=>true,coldUndo,retained:()=>coldRetain);
            var coldSource=(ObservableCollection<Row>)cold.ItemsSource;
            int coldShown=GridViewportOffsets.VisibleItems(cold).Count();
            if(!double.IsNaN(cold.RowHeight) || coldShown<=0 || coldSource.Count<coldShown || coldSource.Count>coldShown+4 ||
                !ReferenceEquals(coldSource[0],rows[0])) throw new Exception("Already prepared adaptive first viewport lost its measured rows.");
            Program.PumpUntil(()=>accepted.IsCompleted,"Prepared adaptive viewport without SQL");
            coldRetain=accepted.GetAwaiter().GetResult();
            while(coldUndo.TryPop(out var releaseCold)) releaseCold();
            if(!coldRetain || coldSource.Count!=rows.Count || !ReferenceEquals(cold.ItemsSource,coldSource))
                throw new Exception("Already prepared adaptive tail replaced its original source.");
            CheckReplacedLease(rows, staged: true, changedSource: true, duringAdd: false, lightweightVisit: false);
            CheckReplacedLease(rows, staged: true, changedSource: false, duringAdd: false, lightweightVisit: true);
            CheckReplacedLease(rows, staged: true, changedSource: true, duringAdd: true, lightweightVisit: true);
            CheckReplacedLease(rows, staged: false, changedSource: true, duringAdd: true, lightweightVisit: false);
            CheckCompetingMount(rows);
            CheckColdAcceptedTargets(rows);
            CheckKeyedViewport(host);
        }
        finally { SynchronizationContext.SetSynchronizationContext(old); }
    }

    private static void CheckKeyedViewport(GmcSmeta.App.Checks.ViewportColumnFitChecks.Host host)
    {
        var grid = new ProbeGrid { SelectionUnit = DataGridSelectionUnit.Cell, RowHeight = 28, EnableRowVirtualization = true };
        VirtualizingPanel.SetScrollUnit(grid, ScrollUnit.Pixel);
        var originals = Enumerable.Range(1, 120).Select(i => new Row { Name = i.ToString() }).ToArray();
        grid.ItemsSource = originals;
        host.Layout(grid);
        var scroll = GridViewportOffsets.FindScrollViewer(grid)!;
        scroll.ScrollToVerticalOffset(1800); host.Layout(grid);
        var selected = GridViewportOffsets.VisibleItems(grid).Cast<Row>().Skip(1).First();
        var column = grid.Columns[0];
        grid.CurrentCell = new DataGridCellInfo(selected, column);
        if (!grid.SelectedCells.Contains(grid.CurrentCell)) grid.SelectedCells.Add(grid.CurrentCell);
        host.Layout(grid);
        string? Key(object item) => item is Row row ? row.Name : null;
        var view = GridViewportOffsets.KeyedView.Capture(grid, Key);
        var next = originals.Select(r => new Row { Name = r.Name }).ToArray();
        grid.ItemsSource = next;
        host.Layout(grid);
        var unrelated = new DataGridCellInfo(next[0], column);
        if (!grid.SelectedCells.Contains(unrelated)) grid.SelectedCells.Add(unrelated);
        if (!view.Restore(grid, Key, () => ReferenceEquals(grid.ItemsSource, next)))
            throw new Exception("A same-owner refresh lost its view state.");
        host.Layout(grid);
        grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        host.Layout(grid);
        if (grid.CurrentCell.Item is not Row current || ReferenceEquals(current, selected) || current.Name != selected.Name ||
            grid.SelectedCells.Count != 1 || !grid.SelectedCells.Contains(grid.CurrentCell) ||
            !GridViewportOffsets.VisibleItems(grid).Contains(current))
            throw new Exception("Resolved viewport failed to preserve the same logical row / cell / scroll after refresh.");
        // An ambiguous old identity is not promoted into a unique new target.
        grid.ItemsSource = new[] { new Row { Name = "same" }, new Row { Name = "same" } };
        host.Layout(grid);
        grid.CurrentCell = new DataGridCellInfo(grid.Items[0], column);
        if (!grid.SelectedCells.Contains(grid.CurrentCell)) grid.SelectedCells.Add(grid.CurrentCell);
        var ambiguous = GridViewportOffsets.KeyedView.Capture(grid, Key);
        if (ambiguous.CurrentKey is not null || ambiguous.Cells.Length != 0)
            throw new Exception("An ambiguous old row acquired a reusable viewport key.");
    }

    private sealed class ProbeGrid : DataGrid
    {
        internal ProbeGrid()
        {
            AutoGenerateColumns = false;
            CanUserAddRows = false;
            Columns.Add(new DataGridTextColumn { Header = "Имя", Binding = new Binding("Name") });
        }

        // Test the actual BeginningEdit event without letting synthetic rows
        // touch an application's native editor or SQL.
        internal bool Blocks(object item)
        {
            var args = new DataGridBeginningEditEventArgs(Columns[0], new DataGridRow { Item = item }, null);
            OnBeginningEdit(args);
            return args.Cancel;
        }
    }

    private static void CheckReplacedLease(IReadOnlyList<Row> rows, bool staged, bool changedSource,
        bool duringAdd, bool lightweightVisit)
    {
        var grid = new ProbeGrid();
        var completion = new TaskCompletionSource<IReadOnlyList<Row>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var undo = new Stack<Action>();
        var fresh = new ObservableCollection<Row> { new() { Name = "Новый документ/версия" } };
        int generation = 1;
        bool Current() => generation == 1;
        var bind = OpeningGridRows.Bind(grid, staged ? rows.Take(24).ToArray() : rows,
            Current, undo, staged ? () => completion.Task : null,
            stillOwned: lightweightVisit ? Current : null);
        var old = (ObservableCollection<Row>)grid.ItemsSource;
        var before = old.Count;
        if (!grid.Blocks(old[0])) throw new Exception("An incomplete grid admitted an edit.");
        void Replace()
        {
            generation++;
            if (changedSource)
            {
                grid.ItemsSource = fresh;
                // The old asynchronous formatter has not completed/cleaned
                // up. Its event must not cancel the new owner's real editor.
                if (grid.Blocks(fresh[0])) throw new Exception("Obsolete opening blocked the newer grid's editor.");
            }
            else if (!grid.Blocks(old[0]))
                throw new Exception("An obsolete but still mounted incomplete source admitted an edit.");
        }
        if (duringAdd) old.CollectionChanged += (_, _) => { if (old.Count == before + 1) Replace(); };
        else Replace();
        completion.TrySetResult(rows);
        Program.PumpUntil(() => bind.IsCompleted, "obsolete opening source/generation");
        if (bind.GetAwaiter().GetResult() || old.Count != before + (duringAdd ? 1 : 0))
            throw new Exception("An obsolete tail appended into its abandoned visit.");
        while (undo.TryPop(out var release)) release();
        if (changedSource ? !ReferenceEquals(grid.ItemsSource, fresh) || grid.Blocks(fresh[0]) || fresh.Count != 1 :
            grid.ItemsSource is not null)
            throw new Exception("Obsolete cleanup changed the replacement view or left an incomplete one mounted.");
    }

    private static void CheckColdAcceptedTargets(IReadOnlyList<Row> rows)
    {
        // Origin remains owned in every case. Only the destination changes,
        // either before its worker finishes, synchronously during a tail Add,
        // or after the collection has been replaced by a newer read.
        foreach(var mode in new[]{"materials","summary","totals"})
        foreach(var change in new[]{"load","visit","checkpoint","source","filter"})
        {
            var grid=new ProbeGrid();
            var undo=new Stack<Action>();
            var fresh=new ObservableCollection<Row>{new(){Name="Новая версия"}};
            int load=1,visit=1,checkpoint=1,filter=1;
            var target=new EstimateView.AcceptedColdTarget(mode,grid,()=>load==1 && visit==1 && checkpoint==1,()=>filter==1);
            if(!target.Empty) throw new Exception("A truly cold destination could not receive its accepted projection.");
            var bind=OpeningGridRows.Bind(grid,rows,()=>target.Current,undo,mounted:target.Mount);
            var old=(ObservableCollection<Row>)grid.ItemsSource;
            var count=old.Count;
            if(!target.Painted || !grid.Blocks(old[0])) throw new Exception("An accepted cold prefix lost its source or admitted a write.");
            old.CollectionChanged+=(_,_)=>
            {
                if(old.Count!=count+1) return;
                switch(change)
                {
                    case "load": load++; break;
                    case "visit": visit++; break;
                    case "checkpoint": checkpoint++; break;
                    case "filter": filter++; break;
                    case "source": grid.ItemsSource=fresh; break;
                }
                if(change!="filter") grid.ItemsSource=fresh;
                if(change!="filter" && grid.Blocks(fresh[0])) throw new Exception("An obsolete accepted prefix blocked the replacement editor.");
            };
            Program.PumpUntil(()=>bind.IsCompleted,"accepted cold target revoked during append");
            if(bind.GetAwaiter().GetResult() || target.Current || old.Count!=count+1)
                throw new Exception($"{mode}: obsolete {change} appended after reentrant target change.");
            if (target.CanReproject != (change=="filter"))
                throw new Exception("Only a changed display option may reproject the same accepted native basis.");
            filter=1; // a restored filter must not revive the abandoned lease
            if(target.Current) throw new Exception("A retired cold view revived after restoring its old options.");
            while(undo.TryPop(out var release)) release();
            if(change=="filter" ? grid.ItemsSource is not null || !target.CanRestoreTiles :
                !ReferenceEquals(grid.ItemsSource,fresh) || grid.Blocks(fresh[0]) || target.CanRestoreTiles)
                throw new Exception($"{mode}: stale accepted cleanup replaced the newer grid or restored its tiles.");
        }
    }

    private static void CheckCompetingMount(IReadOnlyList<Row> rows)
    {
        var grid = new ProbeGrid();
        var undo = new Stack<Action>();
        var fresh = new ObservableCollection<Row> { new() { Name = "Новый источник" } };
        var offered = OpeningGridRows.Bind(grid, rows, () => true, undo, mounted: _ => grid.ItemsSource = fresh);
        if (!offered.IsCompleted || offered.GetAwaiter().GetResult() || !ReferenceEquals(grid.ItemsSource, fresh) || grid.Blocks(fresh[0]))
            throw new Exception("Reentrant mount changed the source before assignment, but the stale offer overwrote it.");
        while (undo.TryPop(out var release)) release();
        if (!ReferenceEquals(grid.ItemsSource, fresh)) throw new Exception("Old mount cleanup reset the newer collection.");
    }
}
