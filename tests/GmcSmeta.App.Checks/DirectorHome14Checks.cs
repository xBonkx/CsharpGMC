using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using Microsoft.Data.SqlClient;

/// <summary>
/// HOME-14 acceptance: at an emulated 1920x1080 shell all ten director
/// headers are readable in full. Offline mode measures the production page
/// without loading it, so the DirectorView SQL reader never runs. Live mode
/// is used by the disposable GmcSmetaPilot_E2E_* WPF acceptance run.
/// </summary>
internal static class DirectorHome14Checks
{
    private static readonly string[] ExpectedHeaders =
    {
        "Карточка",
        "Итого,\n₽",
        "Сдано\nпо КС",
        "Маржа:\nматериалы",
        "Закуп\nизвестен",
        "Маржа:\nмонтаж",
        "Докуплено\nвне сметы",
        "Заработано",
        "Выдано\nна объект",
        "Просрочено\nпоставок",
    };

    // MainWindow at 1920 DIP: 300 sidebar + 5 splitter, then the page margin
    // of 24 DIP on both sides is applied inside DirectorView.
    private const double WideShellWidth = 1615;
    private const double NarrowShellWidth = 1061;
    private const double ShellHeight = 1040;

    internal static void Run(string? outputDirectory = null)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "home14"));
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
        var grid = (DataGrid?)view.FindName("DirectorGrid")
            ?? throw new InvalidOperationException("DirectorGrid was not found.");
        grid.ItemsSource = LongRows();

        var root = new Border { Background = Brushes.White, Child = view };
        LayOut(root, WideShellWidth, ShellHeight);
        var wide = ReadHeaders(grid);
        WriteMeasurements(Path.Combine(output, "home14-measurements.txt"), grid, wide);
        Render(root, Path.Combine(output, "home14-director-1615x1040.png"));
        AssertHeaders(wide, "offline 1615 DIP");

        var narrowView = new DirectorView("");
        var narrowGrid = (DataGrid?)narrowView.FindName("DirectorGrid")
            ?? throw new InvalidOperationException("DirectorGrid was not found.");
        narrowGrid.ItemsSource = LongRows();
        var narrowRoot = new Border { Background = Brushes.White, Child = narrowView };
        LayOut(narrowRoot, NarrowShellWidth, 900);
        var narrow = ReadHeaders(narrowGrid);
        WriteMeasurements(Path.Combine(output, "home14-measurements-narrow.txt"), narrowGrid, narrow);
        Render(narrowRoot, Path.Combine(output, "home14-director-narrow-1013x900.png"));
        AssertHeaders(narrow, "offline 1013 DIP");

        Console.WriteLine("PASS HOME-14 director headers: 10/10 readable at 1615 DIP (1920 shell) and narrow 1013 DIP.");
        Console.WriteLine("HOME-14 evidence: " + output);
    }

    private static void RunLive(string connectionString, string output)
    {
        var catalog = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        Require(catalog.StartsWith("GmcSmetaPilot_E2E_", StringComparison.OrdinalIgnoreCase),
            "Live HOME-14 acceptance requires a disposable GmcSmetaPilot_E2E_* database.");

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
            var grid = (DataGrid?)view.FindName("DirectorGrid")
                ?? throw new InvalidOperationException("DirectorGrid was not found.");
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
            var headers = ReadHeaders(grid);
            Require(headers.Count == ExpectedHeaders.Length,
                $"Live director grid rendered {headers.Count} of {ExpectedHeaders.Length} headers.");
            WriteMeasurements(Path.Combine(output, "home14-live-measurements.txt"), grid, headers);
            Render(host, Path.Combine(output, "home14-director-live-1920-shell.png"));
            AssertHeaders(headers, "live 1920 shell");
            Console.WriteLine("PASS HOME-14 live director headers: 10/10 readable in the disposable SQL Pilot window.");
            Console.WriteLine("HOME-14 live evidence: " + output);
        }
        finally
        {
            window.Close();
        }
    }

    private static void AssertHeaders(IReadOnlyList<HeaderMetric> headers, string scope)
    {
        Require(headers.Count == ExpectedHeaders.Length,
            $"{scope}: expected {ExpectedHeaders.Length} headers, measured {headers.Count}.");
        for (var i = 0; i < ExpectedHeaders.Length; i++)
        {
            var header = headers[i];
            Require(Normalize(header.Text) == Normalize(ExpectedHeaders[i]),
                $"{scope}: header {i + 1} changed: '{header.Text}'.");
            Require(header.Wrapping == TextWrapping.Wrap && header.Trimming == TextTrimming.None,
                $"{scope}: header '{header.Text}' must wrap without ellipsis.");
            Require(header.ContentWidth + 0.5 >= header.LongestWordWidth,
                $"{scope}: header '{header.Text}' clips its longest word: {header.ContentWidth:0.#} < {header.LongestWordWidth:0.#} DIP.");
            Require(header.ContentHeight + 0.5 >= header.DesiredHeight,
                $"{scope}: header '{header.Text}' clips vertically: {header.ContentHeight:0.#} < {header.DesiredHeight:0.#} DIP.");
            Require(header.HeaderWidth + 0.5 >= header.ContentWidth,
                $"{scope}: header content host is narrower than the header: {header.HeaderWidth:0.#} < {header.ContentWidth:0.#} DIP.");
            Require(header.HeaderWidth + 0.5 >= header.MinWidth,
                $"{scope}: header '{header.Text}' fell below its minimum width: {header.HeaderWidth:0.#} < {header.MinWidth:0.#} DIP.");
        }
    }

    private static void LayOut(FrameworkElement root, double width, double height)
    {
        // Two layout passes let DataGrid star sizing settle before headers are read.
        for (var pass = 0; pass < 2; pass++)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
        }
    }

    private static List<HeaderMetric> ReadHeaders(DataGrid grid)
    {
        grid.UpdateLayout();
        return Descendants<DataGridColumnHeader>(grid)
            .Where(h => h.Visibility == Visibility.Visible && h.Column is not null)
            .OrderBy(h => ColumnIndex(grid, h.Column))
            .Select(ReadHeader)
            .ToList();
    }

    private static int ColumnIndex(DataGrid grid, DataGridColumn? column)
    {
        if (column is null) return int.MaxValue;
        for (var i = 0; i < grid.Columns.Count; i++)
            if (ReferenceEquals(grid.Columns[i], column)) return i;
        return int.MaxValue;
    }

    private static HeaderMetric ReadHeader(DataGridColumnHeader header)
    {
        var textBlock = Descendants<TextBlock>(header).FirstOrDefault()
            ?? throw new InvalidOperationException("Director header has no text block.");
        var dpi = VisualTreeHelper.GetDpi(textBlock);
        var typeface = new Typeface(textBlock.FontFamily, textBlock.FontStyle,
            textBlock.FontWeight, textBlock.FontStretch);
        var longestWord = (textBlock.Text ?? "").Split('\n')
            .SelectMany(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(word => new FormattedText(word, CultureInfo.CurrentUICulture,
                textBlock.FlowDirection, typeface, textBlock.FontSize,
                Brushes.Black, dpi.PixelsPerDip).WidthIncludingTrailingWhitespace)
            .DefaultIfEmpty(0)
            .Max();
        return new HeaderMetric(
            header.Column,
            textBlock.Text ?? "",
            textBlock.ActualWidth,
            header.ActualWidth,
            textBlock.ActualHeight,
            textBlock.DesiredSize.Height,
            header.Column?.MinWidth ?? 0,
            longestWord,
            textBlock.TextWrapping,
            textBlock.TextTrimming);
    }

    private static void WriteMeasurements(string path, DataGrid grid, IReadOnlyList<HeaderMetric> headers)
    {
        using var writer = new StreamWriter(path);
        writer.WriteLine("column\theader\tcontentWidth\theaderWidth\tminWidth\tlongestWord\theight\tdesiredHeight");
        foreach (var h in headers)
            writer.WriteLine($"{ColumnIndex(grid, h.Column)}\t{Normalize(h.Text)}\t{h.ContentWidth:0.##}\t{h.HeaderWidth:0.##}\t{h.MinWidth:0.##}\t{h.LongestWordWidth:0.##}\t{h.ContentHeight:0.##}\t{h.DesiredHeight:0.##}");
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

    private static List<DirectorPreviewRow> LongRows() => new()
    {
        new DirectorPreviewRow
        {
            ObjectId = 1,
            DisplayObject = "Жилой комплекс «Северная гавань», корпус 4, секция 2 — длинное имя объекта",
            Total = "123 456 789 012 345,67 ₽",
            Closed = "98 765 432 109 876,54 ₽  ·  80%",
            Margin = "12 345 678 901,23 ₽  ·  17%",
            Coverage = "100%",
            SmrMargin = "8 765 432 109,87 ₽",
            OutCost = "1 234 567 890,12 ₽",
            Earned = "23 456 789 012,34 ₽",
            Progress = "100%",
            Late = "12",
            TotalValue = 123456789012345.67m,
            ClosedValue = 98765432109876.54m,
            MarginValue = 12345678901.23m,
            CoverageValue = 100m,
            SmrMarginValue = 8765432109.87m,
            OutCostValue = 1234567890.12m,
            EarnedValue = 23456789012.34m,
            ProgressValue = 100m,
            LateValue = 12,
            ClosedPercent = 80m,
        },
    };

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static string Normalize(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed record HeaderMetric(
        DataGridColumn? Column, string Text, double ContentWidth, double HeaderWidth,
        double ContentHeight, double DesiredHeight, double MinWidth,
        double LongestWordWidth, TextWrapping Wrapping, TextTrimming Trimming);
}
