using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.App.Checks;

/// <summary>GRID-19: the real materials tab without SQL. Long money/quantity
/// values at 1366/1920 DIP; a cell may only clip when the table has no free
/// width and can scroll horizontally instead.</summary>
internal static class MaterialsGridAuditChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run(string output)
    {
        Directory.CreateDirectory(output);
        var profile = Path.Combine(output, "profile");
        if (Directory.Exists(profile)) Directory.Delete(profile, true);
        TableColumnMenu.TestProfileDirectory = profile;
        var panel = new EstimateMaterialsPanel();
        var window = new Window
        {
            Width = 1366,
            Height = 768,
            ShowInTaskbar = false,
            WindowState = WindowState.Normal,
            Content = panel,
        };
        var grid = (DataGrid)panel.FindName("MaterialsGrid");
        grid.ItemsSource = Rows();
        var result = new Dictionary<string, object>();
        try
        {
            window.Show();
            var states = new List<object>();
            foreach (var width in new[] { 1366d, 1920d })
            {
                window.Width = width;
                window.Height = width == 1366 ? 768 : 1080;
                Pump(window);
                var state = Audit(window, grid, width);
                states.Add(state);
                PairedDumpWriter.Capture(panel, Path.Combine(output, $"materials-{width:0}.png"));
                PairedDumpWriter.Capture(panel, Path.Combine(output, $"materials-{width:0}-144.png"), 144);
            }
            result["states"] = states;
            PairedDumpWriter.Write(output, "materials-grid-audit.json", result);
            foreach (var raw in states)
            {
                var state = (Dictionary<string, object>)raw;
                Require((int)state["clippedWithRoom"]! == 0,
                    $"GRID-19: {state["clippedWithRoom"]} clipped cells with free width at {(double)state["width"]:0} DIP.");
                Require((double)state["bottomGap"]! >= -0.5,
                    $"STATUS-05: table bottom is below the panel at {(double)state["width"]:0} DIP: " +
                    $"grid={(double)state["gridBottom"]:0.##}, panel={(double)state["panelBottom"]:0.##}.");
            }
            Console.WriteLine("PASS GRID-19/STATUS-05 materials: long values measured at 1366/1920 DIP, no clipping while width is available, table bottom stays inside the panel.");
        }
        finally
        {
            window.Close();
            TableColumnMenu.TestProfileDirectory = null;
        }
    }

    private static void Pump(Window window)
    {
        for (var pass = 0; pass < 30; pass++)
        {
            grid_Dispatcher(window);
            window.UpdateLayout();
        }
        static void grid_Dispatcher(Window window) =>
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static Dictionary<string, object> Audit(Window window, DataGrid grid, double width)
    {
        var viewer = Descendants<ScrollViewer>(grid).FirstOrDefault();
        var spare = viewer is null || viewer.ExtentWidth <= viewer.ViewportWidth + 1;
        var rows = Descendants<DataGridRow>(grid).Where(r => r.IsVisible).ToList();
        var texts = rows.SelectMany(r => Descendants<TextBlock>(r))
            .Concat(Descendants<DataGridColumnHeader>(grid).SelectMany(h => Descendants<TextBlock>(h)))
            .Where(t => t.IsVisible && t.Text.Trim().Length > 0).ToList();
        var clipped = new List<string>();
        foreach (var text in texts)
        {
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var need = text.DesiredSize.Width - text.Margin.Left - text.Margin.Right;
            window.UpdateLayout();
            if (need > text.ActualWidth + 1 && text.TextTrimming != TextTrimming.None)
            {
                var cell = Ancestors<DataGridCell>(text).FirstOrDefault();
                // Prose columns (name, supplier, notes) intentionally ellipsize;
                // only scalar display-fit columns are in GRID-19 scope.
                if (cell?.Column is { } column && DocumentColumnFit.IsScalarDisplayColumn(column))
                    clipped.Add($"{column.Header ?? "?"} | {text.Text} | cell {cell.ActualWidth:0.#} | text {text.ActualWidth:0.#} < {need:0.#}");
            }
        }
        var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible).Select(c =>
            new Dictionary<string, object>
            {
                ["header"] = c.Header?.ToString() ?? "",
                ["width"] = c.Width.IsAbsolute ? c.Width.Value : -1,
                ["actual"] = c.ActualWidth,
            }).ToList();
        var panel = (FrameworkElement)window.Content;
        var gridBottom = grid.TranslatePoint(new Point(0, grid.ActualHeight), panel).Y;
        var panelBottom = panel.ActualHeight;
        return new Dictionary<string, object>
        {
            ["width"] = width,
            ["spareWidth"] = spare,
            ["viewportWidth"] = viewer?.ViewportWidth ?? -1,
            ["extentWidth"] = viewer?.ExtentWidth ?? -1,
            ["clipped"] = clipped.Count,
            ["clippedWithRoom"] = spare ? clipped.Count : 0,
            ["clippedSamples"] = clipped.Take(20).ToList(),
            ["columns"] = columns,
            ["gridWidth"] = grid.ActualWidth,
            ["gridBottom"] = gridBottom,
            ["panelBottom"] = panelBottom,
            ["bottomGap"] = panelBottom - gridBottom,
            ["rows"] = rows.Count,
        };
    }

    private static IReadOnlyList<EstimateView.MaterialsRow> Rows() => new[]
    {
        new EstimateView.MaterialsRow
        {
            Num = "1", Name = "Труба стальная Ду100 с изоляцией и покрытием усиленного типа", Unit = "м",
            QtyText = "1 250,125", PriceText = "12 345 678,90", AmountText = "1 480 353,12",
            CostText = "9 876 543,21", CostSumText = "1 234 567,89", MarkupText = "44,5",
            MarginText = "617 365,75", FactText = "9 800 000,00", Supplier = "ООО Поставщик с длинным названием",
            NoteText = "Длинная пометка для проверки обрезания в таблице материалов",
        },
        new EstimateView.MaterialsRow
        {
            Num = "2", Name = "Кабель силовой медный", Unit = "м",
            QtyText = "9 999,99", PriceText = "123 456 789,00", AmountText = "1 234 567 890,12",
            CostText = "98 765 432,10", CostSumText = "987 654 321,09", MarkupText = "125",
            MarginText = "246 913 569,03", FactText = "98 000 000,00", Supplier = "Завод",
            NoteText = "Пометка",
        },
    };

    private static IEnumerable<T> Ancestors<T>(DependencyObject element) where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is T match) yield return match;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
