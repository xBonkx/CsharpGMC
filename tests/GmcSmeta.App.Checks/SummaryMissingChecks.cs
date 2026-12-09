using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>
/// SUM-VIS-01 A05 acceptance: the compiled "Без цен" split control is one
/// 7-DIP-radius contour with a single 1-DIP frame, two independent hit zones
/// (main toggle and a 24-DIP menu arrow with its 9-DIP chevron) that never
/// toggle each other, and the Python warm palette #FFF8EC/#EACD9C/#99631E with
/// the checked accent. The zero/multi-digit caption, the four missing-price
/// kinds and the synchronous hide/show of both halves are measured on
/// synthetic counts without SQL; 96/120/144 DPI renders are written as
/// evidence. Counting rules are untouched (CostMissingPriceIndex).
/// </summary>
internal static class SummaryMissingChecks
{
    private const double Tolerance = 0.6;
    private static readonly Color WarmBackground = Color.FromRgb(0xFF, 0xF8, 0xEC);
    private static readonly Color WarmBorder = Color.FromRgb(0xEA, 0xCD, 0x9C);
    private static readonly Color WarmText = Color.FromRgb(0x99, 0x63, 0x1E);
    private static readonly Color CheckedText = Color.FromRgb(0x1E, 0x40, 0xAF);
    private static readonly Color AccentBackground = Color.FromRgb(0xE8, 0xF0, 0xFE);
    private static readonly Color AccentBorder = Color.FromRgb(0x25, 0x63, 0xEB);

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "sum_vis_01_a05"));
        if (writeEvidence) Directory.CreateDirectory(output);

        using var fixture = new Fixture("SUM-VIS-01 A05");
        var view = fixture.View;
        var panel = fixture.Panel;

        var chrome = Named<Border>(panel, "SummaryMissingChrome");
        var toggle = Named<ToggleButton>(panel, "SummaryMissingToggle");
        var arrow = Named<Button>(panel, "SummaryMissingArrow");
        var text = Named<TextBlock>(panel, "SummaryMissingText");
        var search = Named<TextBox>(panel, "SummarySearch");

        // One outer contour: radius 7, one 1-DIP frame, warm idle palette.
        Require(chrome.CornerRadius == new CornerRadius(7) &&
                chrome.BorderThickness == new Thickness(1) &&
                Math.Abs(chrome.ActualHeight - 34) <= Tolerance,
            $"SUM-VIS-01 A05: contour is {chrome.CornerRadius}/{chrome.BorderThickness}/{chrome.ActualHeight:0.#}, expected 7/1/34.");
        Require(ColorOf(chrome.Background) == WarmBackground &&
                ColorOf(chrome.BorderBrush) == WarmBorder,
            $"SUM-VIS-01 A05: idle contour is {ColorOf(chrome.Background)}/{ColorOf(chrome.BorderBrush)}, " +
            "expected #FFF8EC/#EACD9C.");
        var halves = chrome.Child as StackPanel
            ?? throw new InvalidOperationException("SUM-VIS-01 A05: the contour must hold the split stack.");
        Require(halves.Children.Count == 2 &&
                ReferenceEquals(halves.Children[0], toggle) && ReferenceEquals(halves.Children[1], arrow),
            "SUM-VIS-01 A05: the contour must hold exactly the toggle and the arrow menu zone.");
        Require(!ReferenceEquals(toggle, arrow) && halves.Children.Count == 2,
            "SUM-VIS-01 A05: the main and menu zones must stay separate hit targets.");

        // Main zone: Python padding 10/5 (left/vertical) and 3 DIP before the arrow.
        Require(toggle.Padding == new Thickness(10, 5, 3, 5),
            $"SUM-VIS-01 A05: main padding is {toggle.Padding}, expected 10,5,3,5.");
        Require(Math.Abs(toggle.MinHeight) <= Tolerance && toggle.BorderThickness == new Thickness(0),
            "SUM-VIS-01 A05: the main zone must not add its own minimum or frame.");
        Require(ColorOf(toggle.Foreground) == WarmText,
            $"SUM-VIS-01 A05: idle main foreground is {ColorOf(toggle.Foreground)}, expected #99631E.");
        Require(toggle.Cursor == Cursors.Hand &&
                AutomationProperties.GetName(toggle) == "Фильтр позиций без цен" &&
                toggle.ToolTip as string == "Показать только позиции с выбранными пропусками цен",
            "SUM-VIS-01 A05: the main zone lost its cursor, accessible name or tooltip.");
        Require(Descendants(toggle).OfType<System.Windows.Shapes.Path>()
                .Any(path => path.Data?.ToString() ==
                    ((Geometry)panel.FindResource("GlyphAlert")).ToString() && ColorOf(path.Stroke) == Color.FromRgb(0xB5, 0x76, 0x1E)),
            "SUM-VIS-01 A05: the main zone lost its warm alert glyph #B5761E.");
        Require(Descendants(toggle).OfType<TextBlock>().Any(t => ReferenceEquals(t, text)),
            "SUM-VIS-01 A05: the caption text block is not inside the main zone.");

        // Menu zone: 24-DIP hit target, 9-DIP chevron, same warm foreground.
        Require(arrow.Width == 24 && arrow.MinWidth == 24 &&
                Math.Abs(arrow.ActualHeight - 32) <= Tolerance &&
                arrow.BorderThickness == new Thickness(0),
            $"SUM-VIS-01 A05: the menu zone is {arrow.Width}/{arrow.ActualWidth:0.#}×{arrow.ActualHeight:0.#}, expected 24×32.");
        Require(ColorOf(arrow.Foreground) == WarmText &&
                AutomationProperties.GetName(arrow) == "Выбрать пропуски цен" &&
                arrow.ToolTip as string == "Какие пропуски цен искать",
            "SUM-VIS-01 A05: the menu zone lost its warm foreground, accessible name or tooltip.");
        var chevronPath = Descendants(arrow).OfType<System.Windows.Shapes.Path>()
            .Single(path => path.Data?.ToString() ==
                ((Geometry)panel.FindResource("GlyphChevronDown")).ToString());
        var chevronBox = Ancestor<Viewbox>(chevronPath);
        Require(Math.Abs(chevronBox.ActualWidth - 9) <= Tolerance &&
                Math.Abs(chevronBox.ActualHeight - 9) <= Tolerance,
            $"SUM-VIS-01 A05: the menu chevron is {chevronBox.ActualWidth:0.#}×{chevronBox.ActualHeight:0.#}, expected 9×9.");
        Require(Math.Abs(toggle.Padding.Right + arrow.ActualWidth - 27) <= Tolerance,
            $"SUM-VIS-01 A05: right reservation is {toggle.Padding.Right + arrow.ActualWidth:0.#} DIP, expected 27.");

        // No inner frame or rounding seam: the zones stay transparent in the idle state.
        toggle.ApplyTemplate();
        arrow.ApplyTemplate();
        var toggleHit = (Border?)toggle.Template.FindName("Hit", toggle)
            ?? throw new InvalidOperationException("SUM-VIS-01 A05: main hit border was renamed.");
        var arrowHit = (Border?)arrow.Template.FindName("Hit", arrow)
            ?? throw new InvalidOperationException("SUM-VIS-01 A05: menu hit border was renamed.");
        Require(ColorOf(toggleHit.Background) == Colors.Transparent &&
                toggleHit.BorderThickness == new Thickness(0) &&
                ColorOf(arrowHit.Background) == Colors.Transparent &&
                arrowHit.BorderThickness == new Thickness(0),
            "SUM-VIS-01 A05: the zones must not draw their own frames over the single contour.");
        Require(toggle.Template.Triggers.Count >= 5 && arrow.Template.Triggers.Count >= 4,
            "SUM-VIS-01 A05: hover/pressed/focus/checked/disabled states were lost.");

        // Both halves are keyboard targets.
        toggle.Focus();
        fixture.Flush();
        Require(toggle.IsKeyboardFocused, "SUM-VIS-01 A05: the main zone must take keyboard focus.");
        arrow.Focus();
        fixture.Flush();
        Require(arrow.IsKeyboardFocused, "SUM-VIS-01 A05: the menu zone must take keyboard focus.");

        // The arrow opens the four choices without toggling the filter.
        var index = new CostMissingPriceIndex(new[]
        {
            Row(1, noPrice: true, noCost: true),
            Row(2, noCost: true),
            Row(3, nowSell: true),
            Row(4, nowCost: true),
        });
        SetField(view, "_summaryMissingIndex", index);
        var wasChecked = toggle.IsChecked;
        arrow.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var menu = PresentationSource.CurrentSources.OfType<PresentationSource>()
            .SelectMany(source => source.RootVisual is { } root ? Walk<ContextMenu>(root) : [])
            .Single(candidate => candidate.IsOpen && ReferenceEquals(candidate.PlacementTarget, chrome));
        try
        {
            var items = menu.Items.OfType<MenuItem>().ToArray();
            Require(items.Length == 4 && items.All(item => item.StaysOpenOnClick && item.IsChecked),
                "SUM-VIS-01 A05: the menu must offer the four checked missing-price kinds.");
            var headers = items.Select(item => item.Header?.ToString()).ToArray();
            var expected = new[]
            {
                "Материалы: нет цены клиенту: 1",
                "Материалы: нет закупа: 2",
                "Работы: нет розницы: 1",
                "Работы: нет закупа: 1",
            };
            Require(headers.SequenceEqual(expected),
                $"SUM-VIS-01 A05: menu counts are [{string.Join(" | ", headers)}], expected [{string.Join(" | ", expected)}].");
            Require(toggle.IsChecked == wasChecked && !GetField<bool>(view, "_summaryMissingOn"),
                "SUM-VIS-01 A05: opening the menu must not toggle the filter.");
        }
        finally { menu.IsOpen = false; }
        fixture.Flush();
        Require(toggle.IsChecked == wasChecked,
            "SUM-VIS-01 A05: closing the menu must not toggle the filter.");

        // Checked accent on both halves, warm palette when unchecked.
        toggle.IsChecked = true;
        fixture.Flush();
        Require(ColorOf(chrome.Background) == AccentBackground &&
                ColorOf(chrome.BorderBrush) == AccentBorder &&
                ColorOf(toggle.Foreground) == CheckedText &&
                ColorOf(arrow.Foreground) == CheckedText,
            "SUM-VIS-01 A05: the checked contour lost #E8F0FE/#2563EB/#1E40AF on both halves.");
        search.Focus();
        fixture.Flush();
        if (writeEvidence) Render(chrome, Path.Combine(output, "sum-vis-a05-missing-checked.png"));
        toggle.IsChecked = false;
        fixture.Flush();
        Require(ColorOf(chrome.Background) == WarmBackground &&
                ColorOf(chrome.BorderBrush) == WarmBorder &&
                ColorOf(toggle.Foreground) == WarmText &&
                ColorOf(arrow.Foreground) == WarmText,
            "SUM-VIS-01 A05: the unchecked contour must return to #FFF8EC/#EACD9C/#99631E.");
        search.Focus();
        fixture.Flush();
        if (writeEvidence) Render(chrome, Path.Combine(output, "sum-vis-a05-missing-idle.png"));

        // Zero still leaves the control available, as in Python.
        var checkedKinds = GetField<HashSet<string>>(view, "_summaryMissingChecked");
        var all = CostMissingPrice.MaterialPrice | CostMissingPrice.MaterialCost |
                  CostMissingPrice.WorkSell | CostMissingPrice.WorkCost;
        SetField(view, "_summaryMissingIndex", new CostMissingPriceIndex(Array.Empty<CostSummaryRow>()));
        SummaryCounts(view, CostMissingPrice.MaterialCost);
        Require(text.Text == "Без цен: 0",
            $"SUM-VIS-01 A05: zero caption is '{text.Text}', expected 'Без цен: 0'.");
        fixture.Flush();
        Require(chrome.IsVisible && chrome.IsEnabled && toggle.IsVisible && arrow.IsVisible,
            "SUM-VIS-01 A05: the empty filter must stay available (Python keeps the split control at zero).");
        var zeroWidth = chrome.ActualWidth;

        // One kind keeps the Python "Без закупочных цен" caption.
        checkedKinds.Clear();
        checkedKinds.Add("nocost");
        SetField(view, "_summaryMissingIndex", index);
        SummaryCounts(view, CostMissingPrice.MaterialCost);
        Require(text.Text == "Без закупочных цен: 2",
            $"SUM-VIS-01 A05: nocost caption is '{text.Text}', expected 'Без закупочных цен: 2'.");

        // All four kinds sum rows once, not flags.
        checkedKinds.Clear();
        foreach (var key in new[] { "noprice", "nocost", "nowsell", "nowcost" }) checkedKinds.Add(key);
        SummaryCounts(view, all);
        Require(text.Text == "Без цен: 4",
            $"SUM-VIS-01 A05: four-kind caption is '{text.Text}', expected 'Без цен: 4'.");

        // Multi-digit counts widen the contour instead of clipping the caption.
        var many = Enumerable.Range(1, 1234).Select(i => Row(i, noCost: true)).ToArray();
        SetField(view, "_summaryMissingIndex", new CostMissingPriceIndex(many));
        SummaryCounts(view, all);
        fixture.Flush();
        Require(text.Text == "Без цен: 1234",
            $"SUM-VIS-01 A05: multi-digit caption is '{text.Text}', expected 'Без цен: 1234'.");
        Require(text.TextTrimming == TextTrimming.None && text.ActualWidth > 0,
            "SUM-VIS-01 A05: the multi-digit caption must not be trimmed.");
        Require(chrome.ActualWidth > zeroWidth + 10,
            $"SUM-VIS-01 A05: 1234 did not widen the contour ({zeroWidth:0.#} → {chrome.ActualWidth:0.#}).");
        search.Focus();
        fixture.Flush();
        if (writeEvidence) Render(chrome, Path.Combine(output, "sum-vis-a05-missing-wide.png"));

        // Both halves hide and return together.
        chrome.Visibility = Visibility.Collapsed;
        fixture.Flush();
        Require(!toggle.IsVisible && !arrow.IsVisible,
            "SUM-VIS-01 A05: hiding the contour must hide both halves synchronously.");
        chrome.Visibility = Visibility.Visible;
        fixture.Flush();
        Require(toggle.IsVisible && arrow.IsVisible,
            "SUM-VIS-01 A05: showing the contour must restore both halves together.");

        Console.WriteLine("PASS SUM-VIS-01 A05: the 'Без цен' split keeps one radius-7/1-DIP contour, " +
            "24-DIP arrow hit zone with a 9-DIP chevron, 10/5 main padding and 27-DIP right reservation, " +
            "separate keyboard/automation zones, the menu opens with four counted kinds without toggling " +
            "the filter, idle #FFF8EC/#EACD9C/#99631E and checked #E8F0FE/#2563EB/#1E40AF, zero and " +
            "1234 captions without trimming, and both halves hide together; 96/120/144 DPI evidence.");
        if (writeEvidence) Console.WriteLine("SUM-VIS-01 A05 evidence: " + output);
    }

    private static void SummaryCounts(EstimateView view, CostMissingPrice mask)
    {
        var method = typeof(EstimateView).GetMethod("SummaryUpdateMissingCounts",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("SUM-VIS-01 A05: SummaryUpdateMissingCounts was renamed.");
        method.Invoke(view, new object[] { mask });
    }

    private static CostSummaryRow Row(
        long id, bool noPrice = false, bool noCost = false, bool nowSell = false, bool nowCost = false) =>
        new(id, 1, $"Позиция {id}", "шт", 1m, "Поставщик", 0m, 0m, 0m, 0m,
            noCost, noPrice, nowCost, nowSell, null, 0m, null, null, false, null, false, false);

    private static T Named<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        root.FindName(name) as T ?? throw new InvalidOperationException(
            $"SUM-VIS-01 A05: '{name}' is missing or was renamed.");

    private static T Ancestor<T>(DependencyObject child) where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(child); current is not null;
             current = VisualTreeHelper.GetParent(current))
            if (current is T match) return match;
        throw new InvalidOperationException($"SUM-VIS-01 A05: no {typeof(T).Name} ancestor.");
    }

    private static void SetField(object target, string name, object value)
    {
        var field = target.GetType().GetField(name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"SUM-VIS-01 A05: field {name} was renamed.");
        field.SetValue(target, value);
    }

    private static T GetField<T>(object target, string name)
    {
        var field = target.GetType().GetField(name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"SUM-VIS-01 A05: field {name} was renamed.");
        return (T)(field.GetValue(target)
            ?? throw new InvalidOperationException($"SUM-VIS-01 A05: field {name} is null."));
    }

    private static Color ColorOf(Brush? brush) => (brush as SolidColorBrush)?.Color
        ?? throw new InvalidOperationException("SUM-VIS-01 A05: expected a solid brush.");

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

    private static IEnumerable<T> Walk<T>(DependencyObject root) where T : FrameworkElement
    {
        if (root is T value) yield return value;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Walk<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static void Render(FrameworkElement root, string path)
    {
        foreach (var dpi in new[] { 96, 120, 144 })
        {
            var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi / 96d));
            var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi / 96d));
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var brush = new VisualBrush(root)
                {
                    Stretch = Stretch.None,
                    AlignmentX = AlignmentX.Left,
                    AlignmentY = AlignmentY.Top,
                };
                dc.DrawRectangle(brush, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            }
            var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            var content = 0;
            for (var i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 3] > 0) content++;
            Require(content > 50, $"SUM-VIS-01 A05 {dpi} DPI: the rendered contour is empty.");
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
                InitialCatalog = "GmcSmetaPilot_E2E_SumVisA05",
                IntegratedSecurity = true,
                TrustServerCertificate = true,
                ConnectTimeout = 1,
            }.ConnectionString;
            var doc = new DocRow(1, 1, "main", "Договор", "Смета A05", "Смета A05",
                "1", "09.12.2026", false, 0m, 0m, 0m, 0);
            _connection = new SqlConnection(connection);
            View = new EstimateView(_connection, doc, connection);
            var host = (Border)(View.FindName("SummaryPanel")
                ?? throw new InvalidOperationException("SUM-VIS-01 A05: SummaryPanel is missing."));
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
