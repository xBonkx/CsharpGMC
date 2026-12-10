using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>
/// SUM-VIS-01 A04 acceptance: every control of the compiled summary toolbar uses
/// one 34-DIP rhythm (title-row actions, grouping/sort/wrap, the split "Без цен"
/// contour, the system filter and the 200-DIP search), the shared 8-DIP radius
/// and 10,4 padding, 18-DIP icons, 6-DIP gaps, and the shared normal/hover/
/// pressed/checked/disabled/focus states. The title-row buttons used to keep
/// MinHeight 30 and rendered lower than the filter row. Measured without SQL;
/// 96/120/144 DPI renders are written as evidence.
/// </summary>
internal static class SummaryToolbarChecks
{
    private const double Tolerance = 0.6;
    private const double ToolbarHeight = 34;
    private const double Gap = 6;
    private static readonly Color DisabledBackground = Color.FromRgb(0xF7, 0xF9, 0xFC);
    private static readonly Color DisabledBorder = Color.FromRgb(0xE4, 0xE8, 0xEF);
    private static readonly Color AccentBackground = Color.FromRgb(0xE8, 0xF0, 0xFE);
    private static readonly Color AccentBorder = Color.FromRgb(0x25, 0x63, 0xEB);
    private static readonly Color AccentText = Color.FromRgb(0x1E, 0x40, 0xAF);
    private static readonly Color MissingBackground = Color.FromRgb(0xFF, 0xF8, 0xEC);
    private static readonly Color MissingBorder = Color.FromRgb(0xEA, 0xCD, 0x9C);

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "sum_vis_a04"));
        if (writeEvidence) Directory.CreateDirectory(output);

        using var fixture = new Fixture("SUM-VIS-01 A04");
        var panel = fixture.Panel;

        var transfer = Named<Button>(panel, "SummaryTransferSmrButton");
        var excel = Named<Button>(panel, "SummaryExcelButton");
        var group = Named<Button>(panel, "SummaryGroupButton");
        var sort = Named<Button>(panel, "SummarySortButton");
        var wrap = Named<ToggleButton>(panel, "SummaryNameWrapToggle");
        var missing = Named<Border>(panel, "SummaryMissingChrome");
        var system = Named<Button>(panel, "SummarySystemFilter");
        var search = Named<TextBox>(panel, "SummarySearch");
        var searchHost = (Grid)VisualTreeHelper.GetParent(search);
        var actions = Named<WrapPanel>(panel, "SummaryActions");
        var filters = Named<WrapPanel>(panel, "SummaryFilters");
        var toolbar = (Panel)VisualTreeHelper.GetParent(filters);

        // One height for the title-row actions and the whole filter row.
        AssertHeight("СМР в смету", transfer);
        AssertHeight("Excel", excel);
        AssertHeight("Группировка", group);
        AssertHeight("Сортировка", sort);
        AssertHeight("Перенос", wrap);
        AssertHeight("Без цен", missing);
        AssertHeight("системный фильтр", system);
        AssertHeight("поиск", searchHost);
        Require(Math.Abs(transfer.MinHeight) <= Tolerance && Math.Abs(excel.MinHeight) <= Tolerance,
            $"PRC/SUM A04: title-row buttons must not lower the shared MinHeight (was 30), " +
            $"now {transfer.MinHeight:0.#}/{excel.MinHeight:0.#}.");
        Require(Math.Abs(searchHost.Width - 200) <= Tolerance &&
            Math.Abs(searchHost.ActualWidth - 200) <= Tolerance,
            $"SUM-VIS-01 A04: search host is {searchHost.ActualWidth:0.#} DIP, expected 200.");

        // Shared chrome: 8-DIP radius, 10,4 padding, no extra frame.
        var padding = (Thickness)panel.FindResource("LayoutToolbarPadding");
        foreach (var button in new[] { transfer, excel, group, sort, system })
        {
            button.ApplyTemplate();
            var chrome = (Border?)button.Template.FindName("ButtonBorder", button)
                ?? throw new InvalidOperationException("SUM-VIS-01 A04: button chrome was renamed.");
            Require(chrome.CornerRadius == new CornerRadius(8),
                $"SUM-VIS-01 A04: '{button.Name}' radius is {chrome.CornerRadius}, expected 8.");
            Require(chrome.BorderThickness == new Thickness(1),
                $"SUM-VIS-01 A04: '{button.Name}' must keep the single 1-DIP frame.");
            Require(button.Padding == padding,
                $"SUM-VIS-01 A04: '{button.Name}' padding is {button.Padding}, expected {padding}.");
            Require(button.VerticalContentAlignment == VerticalAlignment.Center,
                $"SUM-VIS-01 A04: '{button.Name}' must center its content vertically.");
            Require(button.Template.Triggers.Count >= 3 && button.FocusVisualStyle is not null,
                $"SUM-VIS-01 A04: '{button.Name}' lost its hover/pressed/disabled/focus states.");
        }
        Require(missing.CornerRadius == new CornerRadius(7) &&
            missing.BorderThickness == new Thickness(1),
            $"SUM-VIS-01 A04: the split 'Без цен' contour is {missing.CornerRadius}/{missing.BorderThickness}.");

        // 18-DIP vector glyphs and 6-DIP gaps mirror the Python bar.
        foreach (var (name, button) in new (string, FrameworkElement)[]
                 { ("СМР в смету", transfer), ("Группировка", group), ("Сортировка", sort) })
        {
            Require(Descendants(button).OfType<Viewbox>()
                    .Any(box => Math.Abs(box.ActualWidth - 18) <= Tolerance &&
                                Math.Abs(box.ActualHeight - 18) <= Tolerance),
                $"SUM-VIS-01 A04: '{name}' lost its 18-DIP icon.");
        }
        foreach (var (name, element) in new (string, FrameworkElement)[]
                 { ("СМР в смету", transfer), ("Группировка", group), ("Сортировка", sort),
                   ("Перенос", wrap), ("Без цен", missing), ("системный фильтр", system) })
            Require(Math.Abs(element.Margin.Right - Gap) <= Tolerance,
                $"SUM-VIS-01 A04: '{name}' gap is {element.Margin.Right:0.#} DIP, expected {Gap}.");
        Require(Math.Abs(searchHost.Margin.Right) <= Tolerance,
            "SUM-VIS-01 A04: the search must stay the last item without a trailing gap.");

        // Normal/disabled palette (the SQL-dependent actions start disabled).
        AssertChrome(transfer, DisabledBackground, DisabledBorder);
        Require(ColorOf(transfer.Foreground).Equals(((SolidColorBrush)panel.FindResource("UiDisabledTextBrush")).Color),
            $"SUM-VIS-01 A04: disabled text is {ColorOf(transfer.Foreground)}, expected #59697D.");
        AssertChrome(group, Colors.White, Color.FromRgb(0xE4, 0xE8, 0xEF));

        // Checked accent on the shared toggle and the split filter.
        wrap.IsChecked = true;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
            () => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Require(ColorOf(((Border)wrap.Template.FindName("Chrome", wrap)).Background) == AccentBackground &&
            ColorOf(((Border)wrap.Template.FindName("Chrome", wrap)).BorderBrush) == AccentBorder &&
            ColorOf(wrap.Foreground) == AccentText && wrap.FontWeight == FontWeights.SemiBold,
            "SUM-VIS-01 A04: the checked 'Перенос' toggle lost the #E8F0FE/#2563EB/#1E40AF SemiBold accent.");
        wrap.IsChecked = false;
        Named<ToggleButton>(panel, "SummaryMissingToggle").IsChecked = true;
        fixture.Flush();
        Require(ColorOf(missing.Background) == AccentBackground &&
            ColorOf(missing.BorderBrush) == AccentBorder,
            "SUM-VIS-01 A04: the checked 'Без цен' contour lost its accent.");
        Named<ToggleButton>(panel, "SummaryMissingToggle").IsChecked = false;
        fixture.Flush();
        Require(ColorOf(missing.Background) == MissingBackground &&
            ColorOf(missing.BorderBrush) == MissingBorder,
            "SUM-VIS-01 A04: the idle 'Без цен' contour lost #FFF8EC/#EACD9C.");

        // Wide viewport: one row, right group flush with the table edge.
        Require(Math.Abs(fixture.View.ActualWidth - 1500) <= Tolerance,
            $"SUM-VIS-01 A04: wide fixture viewport is {fixture.View.ActualWidth:0.#}, expected 1500.");
        var wideY = filters.TranslatePoint(new Point(0, 0), toolbar).Y;
        var wideRight = filters.TranslatePoint(new Point(filters.ActualWidth, 0), toolbar).X;
        Require(wideY <= Tolerance + (Math.Max(actions.ActualHeight, filters.ActualHeight) - filters.ActualHeight) / 2 + Tolerance,
            $"SUM-VIS-01 A04: at 1500 DIP the filter group starts at {wideY:0.#}, expected one row. " +
            $"Toolbar={toolbar.ActualWidth:0.#}; actions={actions.DesiredSize.Width:0.#}; filters={filters.DesiredSize.Width:0.#}; window={fixture.Window.ActualWidth:0.#}.");
        Require(Math.Abs(wideRight - toolbar.ActualWidth) <= 1.5,
            $"SUM-VIS-01 A04: right edge {wideRight:0.#} vs toolbar {toolbar.ActualWidth:0.#}.");
        if (writeEvidence) Render(panel, Path.Combine(output, "sum-vis-a04-toolbar.png"));

        // Narrow viewport: the whole right group wraps under the actions, intact.
        // The exact breakpoint depends on font metrics, so derive a width that
        // is provably below the measured content instead of trusting a fixed DIP.
        var narrowWidth = Math.Min(1100d,
            Math.Floor(actions.DesiredSize.Width + Gap + filters.DesiredSize.Width - 1));
        fixture.SetViewport(narrowWidth);
        Require(Math.Abs(fixture.View.ActualWidth - narrowWidth) <= Tolerance,
            $"SUM-VIS-01 A04: narrow fixture viewport is {fixture.View.ActualWidth:0.#}, expected {narrowWidth:0.#}.");
        var narrowY = filters.TranslatePoint(new Point(0, 0), toolbar).Y;
        var narrowRight = filters.TranslatePoint(new Point(filters.ActualWidth, 0), toolbar).X;
        Require(narrowY >= actions.ActualHeight + Gap - Tolerance,
            $"SUM-VIS-01 A04: at {narrowWidth:0.#} DIP the filter group stayed on the first row (y={narrowY:0.#}). " +
            $"Toolbar={toolbar.ActualWidth:0.#}; actions={actions.DesiredSize.Width:0.#}; " +
            $"filters={filters.DesiredSize.Width:0.#}; view={fixture.View.ActualWidth:0.#}; " +
            $"window={fixture.Window.ActualWidth:0.#}.");
        Require(filters.ActualWidth <= toolbar.ActualWidth + Tolerance && Math.Abs(narrowRight - toolbar.ActualWidth) <= 1.5,
            $"SUM-VIS-01 A04: the wrapped filter group is clipped or not right-aligned " +
            $"({filters.ActualWidth:0.#} in {toolbar.ActualWidth:0.#}).");
        Require(Math.Abs(system.ActualWidth - 170) <= Tolerance && Math.Abs(searchHost.ActualWidth - 200) <= Tolerance,
            $"SUM-VIS-01 A04: wrapped controls lost their width " +
            $"({system.ActualWidth:0.#}/{searchHost.ActualWidth:0.#}).");
        if (writeEvidence) Render(panel, Path.Combine(output, "sum-vis-a04-toolbar-narrow.png"));

        Console.WriteLine("PASS SUM-VIS-01 A04: the summary toolbar keeps one 34-DIP rhythm from the title " +
            "actions through grouping/sort/wrap, the split 'Без цен' contour, the 170-DIP system filter and " +
            "the 200-DIP search; shared 8-DIP radius, 10,4 padding, 18-DIP icons, 6-DIP gaps, and the " +
            "normal/checked/disabled palettes are intact; 1500 DIP stays on one row, a viewport below the " +
            "measured group width wraps the right group intact; 96/120/144 DPI evidence.");
        if (writeEvidence) Console.WriteLine("SUM-VIS-01 A04 evidence: " + output);
    }

    private static void AssertHeight(string name, FrameworkElement element) =>
        Require(Math.Abs(element.ActualHeight - ToolbarHeight) <= Tolerance,
            $"SUM-VIS-01 A04: '{name}' is {element.ActualHeight:0.#} DIP high, expected {ToolbarHeight}.");

    private static void AssertChrome(Button button, Color background, Color border)
    {
        button.ApplyTemplate();
        var chrome = (Border?)button.Template.FindName("ButtonBorder", button)
            ?? throw new InvalidOperationException("SUM-VIS-01 A04: button chrome was renamed.");
        Require(ColorOf(chrome.Background) == background && ColorOf(chrome.BorderBrush) == border,
            $"SUM-VIS-01 A04: '{button.Name}' chrome is {ColorOf(chrome.Background)}/" +
            $"{ColorOf(chrome.BorderBrush)}, expected {background}/{border}.");
    }

    private static T Named<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        root.FindName(name) as T ?? throw new InvalidOperationException(
            $"SUM-VIS-01 A04: '{name}' is missing or was renamed.");

    private static Color ColorOf(Brush? brush) => (brush as SolidColorBrush)?.Color
        ?? throw new InvalidOperationException("SUM-VIS-01 A04: expected a solid brush.");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.TryPop(out var child))
        {
            yield return child;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(child); i++)
                stack.Push(VisualTreeHelper.GetChild(child, i));
        }
    }

    private static void Render(FrameworkElement root, string path)
    {
        foreach (var dpi in new[] { 96, 120, 144 })
        {
            var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi / 96d));
            var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi / 96d));
            var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            var content = 0;
            for (var i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 3] > 0) content++;
            Require(content > 50, $"SUM-VIS-01 A04 {dpi} DPI: the rendered toolbar is empty.");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var target = dpi == 96 ? path : Path.Combine(Path.GetDirectoryName(path)!,
                Path.GetFileNameWithoutExtension(path) + $"-{dpi}.png");
            using var stream = File.Create(target);
            encoder.Save(stream);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly SqlConnection _connection;

        internal Fixture(string title)
        {
            var connection = new SqlConnectionStringBuilder
            {
                DataSource = ".",
                InitialCatalog = "GmcSmetaPilot_E2E_SumVisA04",
                IntegratedSecurity = true,
                TrustServerCertificate = true,
                ConnectTimeout = 1,
            }.ConnectionString;
            var doc = new DocRow(1, 1, "main", "Договор", "Смета A04", "Смета A04",
                "1", "09.12.2026", false, 0m, 0m, 0m, 0);
            _connection = new SqlConnection(connection);
            // The real monitor cap may be much smaller than the synthetic
            // viewport on a hosted Windows runner. Give the content its own
            // explicit DIP width; only the outer test window may be clipped.
            // Production WindowWorkArea and toolbar behavior are untouched.
            View = new EstimateView(_connection, doc, connection)
            {
                Width = 1500,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var host = (Border)(View.FindName("SummaryPanel")
                ?? throw new InvalidOperationException("SUM-VIS-01 A04: SummaryPanel is missing."));
            Panel = EstimateView.EnsureSummaryView(host, View);
            View.RetentionCostMode("summary");
            Window = new Window
            {
                Title = title,
                Width = 1500, Height = 900, ShowInTaskbar = false, ShowActivated = false,
                WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0, Top = 0, Content = View,
            };
            Window.Show();
            Window.Activate();
            Flush();
        }

        internal EstimateView View { get; }
        internal EstimateSummaryPanel Panel { get; }
        internal Window Window { get; }

        internal void SetViewport(double width)
        {
            View.Width = width;
            Window.Width = width;
            Flush();
        }

        internal void Flush()
        {
            Window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Window.UpdateLayout();
            Window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Window.UpdateLayout();
        }

        public void Dispose()
        {
            Window.Content = null;
            Window.Close();
            _connection.Dispose();
        }
    }
}
