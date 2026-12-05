using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using Microsoft.Data.SqlClient;

/// <summary>
/// HOME-18 acceptance: long monetary values stay fully readable. Offline mode
/// measures the production DirectorView without loading it, so its SQL reader
/// never runs. Live mode uses the disposable GmcSmetaPilot_E2E_* WPF run.
/// </summary>
internal static class DirectorHome18Checks
{
    // Same shell geometry as HOME-14: 1920 - 300 sidebar - 5 splitter.
    private const double WideShellWidth = 1615;
    private const double NarrowShellWidth = 1061;
    private const double ShellHeight = 1040;

    // Money columns: Итого, Сдано, Маржа материалов, Маржа монтажа,
    // Докуплено, Заработано, Выдано.
    private static readonly int[] MoneyColumns = { 1, 2, 3, 5, 6, 7, 8 };

    internal static void Run(string? outputDirectory = null)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "home18"));
        Directory.CreateDirectory(output);
        var connection = Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_CONNECTION");
        if (!string.IsNullOrWhiteSpace(connection))
        {
            RunLive(connection, output);
            return;
        }
        RunOffline(output);
    }

    private static void RunOffline(string output)
    {
        var view = new DirectorView("");
        Require(!view.IsLoaded, "The offline fixture must not load the director page.");
        var grid = Grid(view);
        grid.ItemsSource = LongRows();

        var wideRoot = new Border { Background = Brushes.White, Child = view };
        var wide = Measure(wideRoot, grid, WideShellWidth, ShellHeight);
        AssertMoney(wide, "offline 1615 DIP");
        Require(wide.WrappedTexts > 0, "Long money values did not wrap to additional lines.");
        WriteMeasurements(Path.Combine(output, "home18-measurements.txt"), wide);
        Render(wideRoot, Path.Combine(output, "home18-director-money-1615x1040.png"));

        var narrowView = new DirectorView("");
        var narrowGrid = Grid(narrowView);
        narrowGrid.ItemsSource = LongRows();
        var narrowRoot = new Border { Background = Brushes.White, Child = narrowView };
        var narrow = Measure(narrowRoot, narrowGrid, NarrowShellWidth, 900);
        AssertMoney(narrow, "offline 1061 DIP");
        Require(narrow.ColumnWidths.Sum() > narrow.ViewportWidth + 0.5,
            "Narrow director grid must keep column minimums wider than the viewport instead of squeezing them " +
            $"(grid={narrow.GridWidth:0.#}, viewport={narrow.ViewportWidth:0.#}, " +
            $"columns={narrow.ColumnWidths.Sum():0.#}).");
        Require(narrow.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto,
            "Narrow director grid must keep automatic horizontal scrolling enabled.");
        WriteMeasurements(Path.Combine(output, "home18-measurements-narrow.txt"), narrow);
        Render(narrowRoot, Path.Combine(output, "home18-director-money-narrow-1013x900.png"));

        Console.WriteLine("PASS HOME-18 director money: long sums readable at 1615 DIP and narrow 1061 DIP with horizontal scrolling.");
        Console.WriteLine("HOME-18 evidence: " + output);
    }

    private static void RunLive(string connectionString, string output)
    {
        var catalog = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        Require(catalog.StartsWith("GmcSmetaPilot_E2E_", StringComparison.OrdinalIgnoreCase),
            "Live HOME-18 acceptance requires a disposable GmcSmetaPilot_E2E_* database.");

        var view = new DirectorView(connectionString);
        var host = new Border { Background = Brushes.White, Child = view };
        var window = new Window
        {
            Content = host,
            Width = WideShellWidth + 15,
            Height = ShellHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0,
            Top = 0,
            ShowInTaskbar = false,
            ShowActivated = false,
            Background = Brushes.White,
        };
        window.Show();
        try
        {
            var grid = Grid(view);
            var status = (TextBlock?)view.FindName("LoadStatus");
            var statusPanel = (FrameworkElement?)view.FindName("LoadStatusPanel");
            try
            {
                Program.PumpUntil(() => view.IsLoaded && (grid.Items.Count > 0 ||
                    statusPanel?.Visibility == Visibility.Visible && status?.Text.StartsWith("Не удалось", StringComparison.Ordinal) == true),
                    "live director rows");
            }
            catch (TimeoutException ex)
            {
                throw new InvalidOperationException(
                    $"Director did not publish rows (loaded={view.IsLoaded}, items={grid.Items.Count}, " +
                    $"status='{status?.Text}', panel={statusPanel?.Visibility}).", ex);
            }
            if (grid.Items.Count == 0)
                throw new InvalidOperationException("Director load failed: " + status?.Text);

            LayOut(host, WideShellWidth, ShellHeight - 30);
            var wide = Measure(host, grid, WideShellWidth, ShellHeight - 30);
            AssertMoney(wide, "live 1615 DIP");
            Require(wide.WrappedTexts > 0, "Live long money value did not wrap to additional lines.");
            WriteMeasurements(Path.Combine(output, "home18-live-measurements.txt"), wide);
            Render(host, Path.Combine(output, "home18-director-money-live-1920-shell.png"));

            // A real window resize, not only a manual arrange, is required for
            // the DataGrid to recompute its viewport and scroll extent.
            window.Width = NarrowShellWidth + 15;
            window.Height = 900;
            window.UpdateLayout();
            LayOut(host, NarrowShellWidth, 870);
            var scroll = FindScroll(grid);
            // Column virtualization updates the scroll extent only when the
            // last column is brought into view; this also proves scrolling.
            grid.ScrollIntoView(grid.Items[0], grid.Columns[^1]);
            LayOut(host, NarrowShellWidth, 870);
            var narrow = Measure(host, grid, NarrowShellWidth, 870);
            AssertMoney(narrow, "live 1061 DIP");
            Require(narrow.ColumnWidths.Sum() > narrow.ViewportWidth + 0.5,
                "Live narrow director grid must keep column minimums wider than the viewport " +
                $"(grid={narrow.GridWidth:0.#}, viewport={narrow.ViewportWidth:0.#}, " +
                $"columns={narrow.ColumnWidths.Sum():0.#}).");
            Require(narrow.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto,
                "Live narrow director grid must keep automatic horizontal scrolling enabled.");
            Require(scroll.HorizontalOffset > 0.5 || narrow.HorizontalOverflow,
                "Live narrow director grid must actually scroll horizontally " +
                $"(offset={scroll.HorizontalOffset:0.#}, extent={narrow.ExtentWidth:0.#}, " +
                $"viewport={narrow.ViewportWidth:0.#}).");
            WriteMeasurements(Path.Combine(output, "home18-live-measurements-narrow.txt"), narrow);
            scroll.ScrollToHorizontalOffset(0);
            LayOut(host, NarrowShellWidth, 870);
            Render(host, Path.Combine(output, "home18-director-money-live-narrow.png"));

            Console.WriteLine("PASS HOME-18 live director money: long SQL sums readable in wide and narrow disposable Pilot window.");
            Console.WriteLine("HOME-18 live evidence: " + output);
        }
        finally
        {
            window.Close();
        }
    }

    private static void AssertMoney(Measurement measurement, string scope)
    {
        Require(measurement.Money.Count >= MoneyColumns.Length,
            $"{scope}: expected money cells, measured {measurement.Money.Count}.");
        foreach (var money in measurement.Money)
        {
            Require(money.Wrapping == TextWrapping.Wrap && money.Trimming == TextTrimming.None,
                $"{scope}: money '{money.Text}' must wrap without ellipsis.");
            Require(money.ActualWidth + 0.5 >= money.LongestTokenWidth,
                $"{scope}: money '{money.Text}' clips its longest token: " +
                $"{money.ActualWidth:0.#} < {money.LongestTokenWidth:0.#} DIP.");
            Require(money.ActualHeight + 0.5 >= money.DesiredHeight,
                $"{scope}: money '{money.Text}' clips vertically: " +
                $"{money.ActualHeight:0.#} < {money.DesiredHeight:0.#} DIP.");
            Require(money.CellWidth + 0.5 >= money.MinWidth,
                $"{scope}: money column fell below its minimum width: " +
                $"{money.CellWidth:0.#} < {money.MinWidth:0.#} DIP.");
            Require(money.CellHeight + 0.5 >= money.ActualHeight,
                $"{scope}: money cell is shorter than its text: " +
                $"{money.CellHeight:0.#} < {money.ActualHeight:0.#} DIP.");
            Require(money.RowHeight + 0.5 >= money.ActualHeight,
                $"{scope}: money row is shorter than its text: " +
                $"{money.RowHeight:0.#} < {money.ActualHeight:0.#} DIP.");
        }
    }

    private static Measurement Measure(FrameworkElement root, DataGrid grid, double width, double height)
    {
        LayOut(root, width, height);
        var cells = Descendants<DataGridCell>(grid)
            .Where(c => c.Visibility == Visibility.Visible && c.Column is not null)
            .Where(c => MoneyColumns.Contains(ColumnIndex(grid, c.Column)))
            .ToList();
        var money = cells.Select(ReadMoney).ToList();
        var scroll = FindScroll(grid);
        var wrapped = money.Count(m => m.ActualHeight > m.SingleLineHeight + 0.5);
        var widths = grid.Columns.Select(c => c.ActualWidth).ToArray();
        return new Measurement(money, wrapped,
            scroll.ExtentWidth > scroll.ViewportWidth + 0.5,
            scroll.ComputedHorizontalScrollBarVisibility,
            ScrollViewer.GetHorizontalScrollBarVisibility(grid),
            scroll.ExtentWidth, scroll.ViewportWidth, grid.ActualWidth, widths);
    }

    private static void LayOut(FrameworkElement root, double width, double height)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
        }
    }

    private static MoneyMetric ReadMoney(DataGridCell cell)
    {
        var textBlock = Descendants<TextBlock>(cell).FirstOrDefault()
            ?? throw new InvalidOperationException("Money cell has no text block.");
        var dpi = VisualTreeHelper.GetDpi(textBlock);
        var typeface = new Typeface(textBlock.FontFamily, textBlock.FontStyle,
            textBlock.FontWeight, textBlock.FontStretch);
        FormattedText Formatted(string value) => new(value, CultureInfo.CurrentUICulture,
            textBlock.FlowDirection, typeface, textBlock.FontSize, Brushes.Black, dpi.PixelsPerDip);
        var text = textBlock.Text ?? "";
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var longest = tokens.Select(t => Formatted(t).WidthIncludingTrailingWhitespace)
            .DefaultIfEmpty(0).Max();
        var textWidth = Formatted(text).WidthIncludingTrailingWhitespace;
        var singleLine = Formatted("0").Height;
        var row = FindAncestor<DataGridRow>(cell);
        return new MoneyMetric(
            text,
            textBlock.ActualWidth,
            textBlock.ActualHeight,
            textBlock.DesiredSize.Height,
            cell.ActualWidth,
            cell.ActualHeight,
            row?.ActualHeight ?? cell.ActualHeight,
            cell.Column?.MinWidth ?? 0,
            longest,
            textWidth,
            singleLine,
            textBlock.TextWrapping,
            textBlock.TextTrimming);
    }

    private static DataGrid Grid(DirectorView view) =>
        (DataGrid?)view.FindName("DirectorGrid")
        ?? throw new InvalidOperationException("DirectorGrid was not found.");

    private static ScrollViewer FindScroll(DataGrid grid) =>
        grid.Template.FindName("DG_ScrollViewer", grid) as ScrollViewer
        ?? Descendants<ScrollViewer>(grid).FirstOrDefault()
        ?? throw new InvalidOperationException("Director grid has no scroll viewer.");

    private static int ColumnIndex(DataGrid grid, DataGridColumn? column)
    {
        if (column is null) return -1;
        for (var i = 0; i < grid.Columns.Count; i++)
            if (ReferenceEquals(grid.Columns[i], column)) return i;
        return -1;
    }

    private static void WriteMeasurements(string path, Measurement measurement)
    {
        using var writer = new StreamWriter(path);
        writer.WriteLine("column\ttext\ttextWidth\tactualWidth\theight\tdesiredHeight\tcellWidth\tcellHeight\trowHeight\tminWidth\tlongestToken\tsingleLine\twrapped");
        foreach (var m in measurement.Money)
            writer.WriteLine($"{m.Text}\t{m.TextWidth:0.##}\t{m.ActualWidth:0.##}\t{m.ActualHeight:0.##}\t" +
                $"{m.DesiredHeight:0.##}\t{m.CellWidth:0.##}\t{m.CellHeight:0.##}\t{m.RowHeight:0.##}\t" +
                $"{m.MinWidth:0.##}\t{m.LongestTokenWidth:0.##}\t{m.SingleLineHeight:0.##}\t" +
                $"{(m.ActualHeight > m.SingleLineHeight + 0.5 ? "yes" : "no")}");
    }

    private static void Render(FrameworkElement root, string path)
    {
        var bitmap = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Ceiling(root.ActualWidth)),
            Math.Max(1, (int)Math.Ceiling(root.ActualHeight)),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static List<DirectorPreviewRow> LongRows()
    {
        static DirectorPreviewRow Row(long id, string name, decimal total, decimal closed,
            decimal margin, decimal smr, decimal extra, decimal earned, decimal progress,
            decimal closedPercent) => new()
        {
            ObjectId = id,
            DisplayObject = name,
            Total = "123 456 789 012 345,67 ₽",
            Closed = "98 765 432 109 876,54 ₽  ·  80%",
            Margin = "-12 345 678 901,23 ₽  ·  17%",
            Coverage = "100%",
            SmrMargin = "8 765 432 109,87 ₽",
            OutCost = "1 234 567 890,12 ₽",
            Earned = "-23 456 789 012,34 ₽",
            Progress = "100%",
            Late = "12",
            TotalValue = total,
            ClosedValue = closed,
            MarginValue = margin,
            CoverageValue = 100m,
            SmrMarginValue = smr,
            OutCostValue = extra,
            EarnedValue = earned,
            ProgressValue = progress,
            LateValue = 12,
            ClosedPercent = closedPercent,
        };

        return new()
        {
            Row(1, "Жилой комплекс «Северная гавань», корпус 4 — длинное имя объекта", 123456789012345.67m,
                98765432109876.54m, -12345678901.23m, 8765432109.87m, 1234567890.12m,
                -23456789012.34m, 100m, 80m),
            Row(2, "Производственно-складской комплекс «Восточный», очередь 2", 98765432109876.54m,
                76543210987654.32m, 8765432109.87m, 7654321098.76m, 9876543210.98m,
                12345678901.23m, 0m, 50m),
            Row(3, "Объект с отрицательной маржой и очень длинным названием карточки", 45678901234567.89m,
                12345678901234.56m, -98765432109.87m, 6543210987.65m, 3456789012.34m,
                -8765432109.87m, 100m, 25m),
        };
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

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node is not null)
        {
            if (node is T match) return match;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed record Measurement(
        List<MoneyMetric> Money, int WrappedTexts, bool HorizontalOverflow,
        Visibility HorizontalScrollBar, ScrollBarVisibility HorizontalScrollBarVisibility,
        double ExtentWidth, double ViewportWidth, double GridWidth, double[] ColumnWidths);

    private sealed record MoneyMetric(
        string Text, double ActualWidth, double ActualHeight, double DesiredHeight,
        double CellWidth, double CellHeight, double RowHeight, double MinWidth,
        double LongestTokenWidth, double TextWidth, double SingleLineHeight,
        TextWrapping Wrapping, TextTrimming Trimming);
}
