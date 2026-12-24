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
        }
        finally { SynchronizationContext.SetSynchronizationContext(old); }
    }
}
