using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class ViewportColumnFitChecks
{
    internal sealed class Host : IDisposable
    {
        private readonly Window _window = new()
        {
            Width = 900, Height = 400, ShowActivated = false, ShowInTaskbar = false,
            Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual
        };

        internal void Layout(DataGrid grid)
        {
            if (!ReferenceEquals(_window.Content, grid)) _window.Content = grid;
            if (!_window.IsVisible) _window.Show();
            _window.UpdateLayout();
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            _window.UpdateLayout();
        }

        public void Dispose() => _window.Close();
    }

    public sealed class Row(int index)
    {
        internal static int Reads;
        public string Amount
        {
            get { Reads++; return index == 2499 ? "-123 456 789 012 345,67" : "1"; }
            set { }
        }
    }

    internal static void Run()
    {
        using var host = new Host();
        var grid = new DataGrid { AutoGenerateColumns = false, RowHeight = 24, CanUserAddRows = false };
        var column = new DataGridTextColumn { Header = "Amount", Width = 80, Binding = new Binding("Amount") };
        grid.Columns.Add(column);
        var rows = Enumerable.Range(0, 2500).Select(i => new Row(i)).ToArray();
        grid.ItemsSource = rows;
        var fit = new DocumentColumnFit(grid, _ => 80);
        host.Layout(grid);
        DocumentColumnFit.Input[] inputs = [new(column, "Amount", "Amount", 80, null, CultureInfo.InvariantCulture, 0)];
        Row.Reads = 0;
        var first = DocumentColumnFit.ReadWidths(grid, inputs)[0];
        var visible = GridViewportOffsets.VisibleItems(grid).Count();
        Require(visible is > 0 and < 40, "2500-row grid must realize a bounded viewport");
        Require(Row.Reads == visible, "Width scan must read each visible value once and no offscreen values");
        Require(GridViewportOffsets.RealizedRows(grid).Count() < 80, "Virtualization must bound actual row containers");

        grid.ScrollIntoView(rows[^1]);
        host.Layout(grid);
        Row.Reads = 0;
        var last = DocumentColumnFit.ReadWidths(grid, inputs)[0];
        Require(last > first && Row.Reads < 40, "Scrolling must measure the newly visible long value");
        Require(column.Width.Value >= last, "The shared lifecycle must refresh widths after scrolling");

        var savedWidth = column.Width;
        grid.CurrentCell = new DataGridCellInfo(rows[^1], column);
        grid.SelectedItem = rows[^1];
        Require(grid.BeginEdit(), "Editor must open");
        fit.Invalidate();
        host.Layout(grid);
        Require(column.Width == savedWidth && GridEditInteraction.HasLayoutBlockingEdit(grid),
            "Viewport fitting must not resize or terminate the active editor");
        grid.CancelEdit();
        grid.CancelEdit(DataGridEditingUnit.Row);

        grid.Visibility = Visibility.Collapsed;
        Row.Reads = 0;
        _ = DocumentColumnFit.ReadWidths(grid, inputs);
        Require(Row.Reads == 0, "A hidden tab must not measure any data rows");
        grid.Visibility = Visibility.Visible;

        // Existing format, converter, DataRowView, DPI and manual-width checks
        // now host real viewports too, rather than measuring detached models.
        SummaryColumnFitChecks.Run();
        CheckEstimateManualScroll();
        Console.WriteLine($"PASS viewport-only widths: 2500 rows, {visible} visible, scroll/edit/hidden; no SQL");
    }

    // Production EstimateGrid with a real ScrollViewer and isolated settings.
    // Count work, not wall-clock milliseconds: CI load must not decide pass/fail.
    private static void CheckEstimateManualScroll()
    {
        var raw = Enumerable.Range(1, 2500).Select(i => new EstimateRow(RowKind.Position, 1, i - 1,
            i, false, i.ToString(), $"P{i}", "pc", 2m, 10m, 20m, null, false, "") { SystemId = 1 }).ToArray();
        var doc = new EstimateDocument(12, "KP", "", "", "", "kp", 0m, false, false, "", 1,
            raw.Length, raw, raw, new(12, "kp", "", 0m, 50000m, 0m, 50000m, 50000m, 0m, raw.Length));
        using var h = new ScopedEnterHarness(doc);
        var grid = (DataGrid)h.Page.FindName("EstimateGrid");
        var price = grid.Columns.Single(c => c.SortMemberPath == "price");
        var prefs = (EstimateUiSettings)h.Get("_uiSettings")!;
        prefs.ColumnWidths[price.Header.ToString()!] = 147;
        // A rebind with saved widths starts without automatic measured minima.
        var items = grid.Items.Cast<EditableEstimateRow>().ToArray();
        grid.ItemsSource = items;
        void Flush()
        {
            h.Window.UpdateLayout();
            grid.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            h.Window.UpdateLayout();
        }
        Flush();
        Require(price.Width.IsAbsolute && Math.Abs(price.Width.Value - 147) < .1, "Manual profile not applied");
        int fitted = 0, loaded = 0;
        using var phases = GridEditInteraction.ObserveInputPhases(grid, (name, _) =>
        {
            if (name == "kp_viewport_fit_columns") fitted++;
        });
        grid.LoadingRow += (_, _) => loaded++;
        foreach (var target in new[] { items[450], items[1300], items[2200] })
        {
            grid.ScrollIntoView(target);
            Flush();
            Require(GridViewportOffsets.VisibleItems(grid).Contains(target), "Scroll did not reach target row");
        }
        Require(loaded > 0 && fitted == 0 && Math.Abs(price.Width.Value - 147) < .1,
            $"Manual-width scroll must recycle rows without a fit (row loads={loaded}, fits={fitted})");
        h.Window.Width -= 100;
        Flush();
        Require(fitted > 0 && Math.Abs(price.Width.Value - 147) < .1,
            "A real viewport resize must still refit using the saved manual width");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
