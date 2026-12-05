using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.App.Checks;
using GmcSmeta.Core.Db;
using static CostTabToolbarChecks;

internal static class KpTotalsDesignChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(EstimateView view, string output)
    {
        var window = Window.GetWindow(view);
        var tabs = Named<StackPanel>(view, "KpDocumentTabs");
        Named<RadioButton>(view, "TotalsModeTab").IsChecked = true;
        var ready = typeof(EstimateView).GetProperty("TotalsSnapshotReady", Private)!;
        Program.PumpUntil(() => (bool)ready.GetValue(view)!, "open live KP totals");
        var panel = (EstimateTotalsPanel)Named<Border>(view, "TotalsPanel").Child;
        var grid = Named<DataGrid>(panel, "TotalsGrid");
        var field = typeof(EstimateView).GetField("_costTotalsData", Private)!;
        var show = typeof(EstimateView).GetMethod("TotalsShow", Private)!;
        var original = (CostTotalsData)field.GetValue(view)!;
        var wide = window.Width;
        var height = window.Height;
        var lines = new CostTotalsLine[]
        {
            new("mat", "Материалы", 100, 25.40m, false, false),
            new("smr", "СМР (монтаж)", 15, 15, false, true),
            new("pnr", "ПНР (пусконаладка)", 20, 0, true, true),
            new("trans", "Транспортные", null, 50, true, true),
            new("consumables", "Расходные материалы", 8, null, true, false),
            new("other", "Прочие расходы", null, null, true, false),
            new("reserve", "Непредвиденные", 0, null, true, false),
        };
        var fixture = new CostTotalsData(lines, 0, false, 22, 0, 90.40m, false, true);
        try
        {
            CheckMatrix(grid, "sql-original", original.Lines);
            foreach (var (name, data) in new[]
            {
                ("normal", fixture),
                ("signed", fixture with
                {
                    Lines = lines.Select(line => line with { SellEditable = false }).ToArray(),
                    Locked = true, SmrEditable = false,
                }),
                ("vat", fixture with
                {
                    Lines = lines.Select(line => line.Key == "mat" ? line with { Sell = 125.40m } : line).ToArray(),
                    VatTop = true, Vat = 41.89m, Total = 232.29m,
                }),
            })
            {
                field.SetValue(view, data);
                show.Invoke(view, [false]);
                window.UpdateLayout();
                CheckMatrix(grid, name, data.Lines);
                CheckLayout(view, panel, grid, tabs);
                grid.UnselectAllCells();
                grid.ScrollIntoView(grid.Items[0]);
                window.UpdateLayout();
                var samples = grid.Items.OfType<EstimateView.TotalsRow>().Select(row => new
                {
                    row.Key, row.CostText, row.SellText, row.MarginText, row.PctText,
                    row.CostEditable, row.SellEditable, row.MarginNeg,
                }).ToArray();
                PairedDumpWriter.Write(output, name + ".json", samples);
                foreach (var dpi in new[] { 96, 120, 144 })
                    PairedDumpWriter.Capture(panel, Path.Combine(output, $"{name}-{dpi}.png"), dpi);
                if (name == "normal") CheckRaster(grid, output);
            }
            window.Width = 870;
            window.Height = 630;
            window.UpdateLayout();
            CheckLayout(view, panel, grid, tabs);
            PairedDumpWriter.Capture(panel, Path.Combine(output, "narrow-96.png"));
        }
        finally
        {
            field.SetValue(view, original);
            show.Invoke(view, [false]);
            Named<RadioButton>(view, "EstimateModeTab").IsChecked = true;
            window.Width = wide;
            window.Height = height;
        }
    }

    private static void CheckLayout(EstimateView view, EstimateTotalsPanel panel, DataGrid grid, StackPanel tabs)
    {
        double X(FrameworkElement element) => element.TranslatePoint(new Point(), view).X;
        var frame = Walk<SummaryTableFrame>(panel).Single();
        var tile = (Border)((StackPanel)Named<TextBlock>(panel, "TotalsTileCostValue").Parent).Parent;
        Require(Math.Abs(X(tile) - X(tabs)) <= 1 && Math.Abs(X(frame) - X(tabs)) <= 1 &&
            Math.Abs(X(grid) - X(frame) - 1) <= 1, $"Tabs/cards/table left edge: {X(tabs)}, {X(tile)}, {X(frame)}, {X(grid)}");
    }

    private static void CheckMatrix(DataGrid grid, string name, IReadOnlyList<CostTotalsLine> lines)
    {
        int tested = 0;
        var rows = grid.Items.OfType<EstimateView.TotalsRow>().ToArray();
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            var definition = lines.FirstOrDefault(line => line.Key == row.Key);
            foreach (var column in grid.Columns)
            {
                grid.UnselectAllCells();
                var cell = Cell(grid, row, column);
                var container = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(row);
                string expectedRow = row.IsSubtotal ? "#FFF1F4F9" : index % 2 == 0 ? "#FFFFFFFF" : "#FFF9FAFC";
                Require(container.Background?.ToString() == expectedRow, $"{name} {row.Key}: row background {container.Background}");
                var editable = column.SortMemberPath switch
                {
                    "cost" => definition?.CostEditable == true,
                    "sell" => definition?.SellEditable == true,
                    _ => false,
                };
                Require((cell.Background?.ToString() == "#FFFFF7E6") == editable,
                    $"{name} {row.Key}/{column.SortMemberPath}: editable fill");
                var label = Walk<TextBlock>(cell).Single();
                if (column.SortMemberPath != "name")
                    Require(label.TextAlignment == TextAlignment.Right, "Numeric cells, blanks and dashes align right");
                if (column.SortMemberPath is "margin" or "pct")
                    Require((label.Foreground?.ToString() == "#FFDC2626") == row.MarginNeg,
                        $"{name} {row.Key}/{column.SortMemberPath}: margin color {label.Foreground}");
                grid.CurrentCell = new DataGridCellInfo(row, column);
                var entered = grid.BeginEdit();
                try
                {
                    Require(entered == editable, $"{name} {row.Key}/{column.SortMemberPath}: actual editor={entered}");
                    if (entered && row.Key == "other")
                        Require(Walk<TextBox>(cell).Single().Text == "", "Blank editable expense opens an empty input");
                }
                finally
                {
                    grid.CancelEdit(DataGridEditingUnit.Cell);
                    grid.CancelEdit(DataGridEditingUnit.Row);
                }
                tested++;
            }
        }
        Require(tested == rows.Length * 5 && rows.Length is 8 or 10, "Incomplete totals cell matrix");
        Console.WriteLine($"PASS {name}: {tested} totals cells and matching beginning-edit guards.");
    }

    private static DataGridCell Cell(DataGrid grid, object item, DataGridColumn column)
    {
        grid.ScrollIntoView(item, column);
        grid.UpdateLayout();
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(item);
        return Walk<DataGridCell>(row).Single(cell => cell.Column == column);
    }

    private static void CheckRaster(DataGrid grid, string output)
    {
        var item = grid.Items.OfType<EstimateView.TotalsRow>().Single(row => row.Key == "other");
        var cell = Cell(grid, item, grid.Columns.Single(column => column.SortMemberPath == "cost"));
        var path = Path.Combine(output, "editable-gridlines.png");
        PairedDumpWriter.Capture(cell, path);
        var bitmap = new FormatConvertedBitmap(new BitmapImage(new Uri(Path.GetFullPath(path))), PixelFormats.Bgra32, null, 0);
        uint Pixel(int x, int y)
        {
            var bytes = new byte[4];
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), bytes, 4, 0);
            return BitConverter.ToUInt32(bytes);
        }
        var x = bitmap.PixelWidth - 1;
        var y = bitmap.PixelHeight - 1;
        Require(Pixel(x, 2) == 0xFFE4E8EF && Pixel(2, y) == 0xFFE4E8EF &&
            Pixel(x - 1, 2) == 0xFFFFF7E6 && Pixel(2, y - 1) == 0xFFFFF7E6,
            "Editable grid lines must remain one pixel wide over the yellow cell");
    }
}
