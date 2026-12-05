using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using Microsoft.Data.SqlClient;

/// <summary>
/// HOME-16 acceptance: money values are right aligned, including negative
/// amounts and the "—" placeholder. Offline mode measures the production
/// DirectorView without loading it, so its SQL reader never runs. Live mode
/// uses the disposable GmcSmetaPilot_E2E_* WPF run.
/// </summary>
internal static class DirectorHome16Checks
{
    // Same shell geometry as HOME-14/18.
    private const double WideShellWidth = 1615;
    private const double NarrowShellWidth = 1061;
    private const double ShellHeight = 1040;

    // Money columns: Итого, Сдано, Маржа материалов, Маржа монтажа,
    // Докуплено, Заработано.
    private static readonly int[] MoneyColumns = { 1, 2, 3, 5, 6, 7 };

    internal static void Run(string? outputDirectory = null)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "home16"));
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
        grid.ItemsSource = MoneyRows();

        var wideRoot = new Border { Background = Brushes.White, Child = view };
        var wide = Measure(wideRoot, grid, WideShellWidth, ShellHeight);
        AssertRightAligned(wide, "offline 1615 DIP");
        WriteMeasurements(Path.Combine(output, "home16-measurements.txt"), wide);
        Render(wideRoot, Path.Combine(output, "home16-director-money-alignment-1615x1040.png"));

        var narrowView = new DirectorView("");
        var narrowGrid = Grid(narrowView);
        narrowGrid.ItemsSource = MoneyRows();
        var narrowRoot = new Border { Background = Brushes.White, Child = narrowView };
        var narrow = Measure(narrowRoot, narrowGrid, NarrowShellWidth, 900);
        AssertRightAligned(narrow, "offline 1061 DIP");
        WriteMeasurements(Path.Combine(output, "home16-measurements-narrow.txt"), narrow);
        Render(narrowRoot, Path.Combine(output, "home16-director-money-alignment-narrow-1013x900.png"));

        Console.WriteLine("PASS HOME-16 director sums: positive, negative and dash values right aligned at 1615 and 1061 DIP.");
        Console.WriteLine("HOME-16 evidence: " + output);
    }

    private static void RunLive(string connectionString, string output)
    {
        var catalog = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        Require(catalog.StartsWith("GmcSmetaPilot_E2E_", StringComparison.OrdinalIgnoreCase),
            "Live HOME-16 acceptance requires a disposable GmcSmetaPilot_E2E_* database.");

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
            AssertRightAligned(wide, "live 1615 DIP");
            WriteMeasurements(Path.Combine(output, "home16-live-measurements.txt"), wide);
            Render(host, Path.Combine(output, "home16-director-money-alignment-live-1920-shell.png"));

            // A real window resize, not only a manual arrange, is required for
            // the DataGrid to recompute its viewport.
            window.Width = NarrowShellWidth + 15;
            window.Height = 900;
            window.UpdateLayout();
            LayOut(host, NarrowShellWidth, 870);
            grid.ScrollIntoView(grid.Items[0], grid.Columns[^1]);
            LayOut(host, NarrowShellWidth, 870);
            var narrow = Measure(host, grid, NarrowShellWidth, 870);
            AssertRightAligned(narrow, "live 1061 DIP");
            WriteMeasurements(Path.Combine(output, "home16-live-measurements-narrow.txt"), narrow);
            FindScroll(grid).ScrollToHorizontalOffset(0);
            LayOut(host, NarrowShellWidth, 870);
            Render(host, Path.Combine(output, "home16-director-money-alignment-live-narrow.png"));

            Console.WriteLine("PASS HOME-16 live director sums: SQL amounts right aligned in wide and narrow disposable Pilot window.");
            Console.WriteLine("HOME-16 live evidence: " + output);
        }
        finally
        {
            window.Close();
        }
    }

    private static void AssertRightAligned(Measurement measurement, string scope)
    {
        Require(measurement.Money.Count >= MoneyColumns.Length,
            $"{scope}: expected money cells, measured {measurement.Money.Count}.");
        foreach (var money in measurement.Money)
        {
            Require(money.Alignment == TextAlignment.Right,
                $"{scope}: money '{money.Text}' must be right aligned, got {money.Alignment}.");
            Require(money.HorizontalAlignment == HorizontalAlignment.Stretch,
                $"{scope}: money '{money.Text}' must stretch across the cell so right alignment reaches its edge.");
            Require(money.Trimming == TextTrimming.None,
                $"{scope}: money '{money.Text}' must not be trimmed.");
            Require(money.LongestTokenWidth <= money.ActualWidth + 0.5,
                $"{scope}: money '{money.Text}' clips its longest token: " +
                $"{money.LongestTokenWidth:0.#} > {money.ActualWidth:0.#} DIP.");
            Require(Math.Abs(money.ActualWidth - money.ContentWidth) <= 1.5,
                $"{scope}: money '{money.Text}' does not fill the cell content width " +
                $"({money.ActualWidth:0.#} vs {money.ContentWidth:0.#} DIP), so it cannot hug the right edge.");
        }
        Require(measurement.Money.Any(m => m.Text.StartsWith('-')),
            $"{scope}: no negative money value was measured.");
        Require(measurement.Money.Any(m => m.Text == "—"),
            $"{scope}: no dash money placeholder was measured.");
        Require(measurement.Money.Any(m => !m.Text.StartsWith('-') && m.Text != "—"),
            $"{scope}: no positive money value was measured.");
    }

    private static Measurement Measure(FrameworkElement root, DataGrid grid, double width, double height)
    {
        LayOut(root, width, height);
        var cells = Descendants<DataGridCell>(grid)
            .Where(c => c.Visibility == Visibility.Visible && c.Column is not null)
            .Where(c => MoneyColumns.Contains(ColumnIndex(grid, c.Column)))
            .ToList();
        return new Measurement(cells.Select(ReadMoney).ToList());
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
        var textWidth = Formatted(text).WidthIncludingTrailingWhitespace;
        var longest = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => Formatted(t).WidthIncludingTrailingWhitespace)
            .DefaultIfEmpty(0).Max();
        var contentWidth = Math.Max(0, cell.ActualWidth - cell.Padding.Left - cell.Padding.Right);
        return new MoneyMetric(
            text,
            textBlock.TextAlignment,
            textBlock.HorizontalAlignment,
            textBlock.TextTrimming,
            textBlock.ActualWidth,
            textWidth,
            longest,
            contentWidth,
            cell.ActualWidth,
            cell.Padding.Left,
            cell.Padding.Right);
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
        writer.WriteLine("column\ttext\talignment\thorizontal\tactualWidth\ttextWidth\tlongestToken\tcontentWidth\tcellWidth\tpadLeft\tpadRight");
        foreach (var m in measurement.Money)
            writer.WriteLine($"{m.Text}\t{m.Alignment}\t{m.HorizontalAlignment}\t" +
                $"{m.ActualWidth:0.##}\t{m.TextWidth:0.##}\t{m.LongestTokenWidth:0.##}\t{m.ContentWidth:0.##}\t" +
                $"{m.CellWidth:0.##}\t{m.PadLeft:0.##}\t{m.PadRight:0.##}");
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

    private static List<DirectorPreviewRow> MoneyRows()
    {
        static DirectorPreviewRow Row(long id, string name, string total, string closed,
            string margin, string coverage, string smr, string extra, string earned,
            string progress, decimal totalValue, decimal closedValue, decimal marginValue,
            decimal smrValue, decimal extraValue, decimal earnedValue) => new()
        {
            ObjectId = id,
            DisplayObject = name,
            Total = total,
            Closed = closed,
            Margin = margin,
            Coverage = coverage,
            SmrMargin = smr,
            OutCost = extra,
            Earned = earned,
            Progress = progress,
            TotalValue = totalValue,
            ClosedValue = closedValue,
            MarginValue = marginValue,
            CoverageValue = 100m,
            SmrMarginValue = smrValue,
            OutCostValue = extraValue,
            EarnedValue = earnedValue,
            ProgressValue = 100m,
            LateValue = 0,
            ClosedPercent = 80m,
        };

        return new()
        {
            Row(1, "Объект с положительными суммами", "123 456 789,01 ₽", "98 765 432,10 ₽  ·  80%",
                "12 345 678,90 ₽  ·  17%", "100%", "8 765 432,10 ₽", "1 234 567,89 ₽",
                "23 456 789,01 ₽", "100%", 123456789.01m, 98765432.10m, 12345678.90m,
                8765432.10m, 1234567.89m, 23456789.01m),
            Row(2, "Объект без докуплено и с прочерками", "45 678 901,23 ₽", "12 345 678,90 ₽  ·  25%",
                "—", "100%", "—", "—", "8 765 432,10 ₽", "100%", 45678901.23m,
                12345678.90m, 0m, 0m, 0m, 8765432.10m),
            Row(3, "Объект с отрицательной маржой и заработком", "98 765 432,10 ₽", "76 543 210,98 ₽  ·  50%",
                "-9 876 543,21 ₽  ·  17%", "100%", "6 543 210,98 ₽", "-3 456 789,01 ₽",
                "-12 345 678,90 ₽", "100%", 98765432.10m, 76543210.98m, -9876543.21m,
                6543210.98m, -3456789.01m, -12345678.90m),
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

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed record Measurement(List<MoneyMetric> Money);

    private sealed record MoneyMetric(
        string Text, TextAlignment Alignment, HorizontalAlignment HorizontalAlignment,
        TextTrimming Trimming, double ActualWidth, double TextWidth, double LongestTokenWidth,
        double ContentWidth, double CellWidth, double PadLeft, double PadRight);
}
