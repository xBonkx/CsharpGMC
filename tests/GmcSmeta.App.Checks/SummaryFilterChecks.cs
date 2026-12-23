using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>
/// SUM-VIS-01 A06 acceptance: the compiled summary search keeps the Python
/// QLineEdit affordances - a 200-DIP field with the leading 16-DIP magnifier at
/// #94A3B8, the "Найти позицию…" placeholder that disappears on input, the
/// 30/32-DIP text inset, and a 26×26 clear action that appears only for a
/// non-empty query, clears the text and returns keyboard focus. Measured
/// without SQL; 96/120/144 DPI renders are written as evidence. The actual
/// filtering ("clear restores every row") is covered by CostSummarySearchIndex
/// and the SQL search/clear test, not duplicated here.
/// </summary>
internal static class SummaryFilterChecks
{
    private const double Tolerance = 0.6;
    private const string PlaceholderText = "Найти позицию…";
    private const string SearchTooltip =
        "Только строки с этим в названии (или системе / поставщике) — например «решетк»";
    private static readonly Color Muted = Color.FromRgb(0x94, 0xA3, 0xB8);

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        CheckSharedSearchScheduling();
        CheckSharedChromeIsolation();
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "sum_vis_01_a06"));
        if (writeEvidence) Directory.CreateDirectory(output);

        using var fixture = new Fixture("SUM-VIS-01 A06");
        var panel = fixture.Panel;

        var search = Named<TextBox>(panel, "SummarySearch");
        var host = (Grid)VisualTreeHelper.GetParent(search);
        var filters = (WrapPanel)VisualTreeHelper.GetParent(host);

        // The 200-DIP field with the shared icon-search style and the Python hint.
        Require(Equals(search.Style, panel.FindResource("PythonIconSearch")),
            "SUM-VIS-01 A06: the summary search must keep the shared PythonIconSearch style.");
        Require(Math.Abs(host.Width - 200) <= Tolerance &&
                Math.Abs(host.ActualWidth - 200) <= Tolerance &&
                Math.Abs(host.ActualHeight - 34) <= Tolerance,
            $"SUM-VIS-01 A06: the search host is {host.ActualWidth:0.#}×{host.ActualHeight:0.#}, expected 200×34.");
        Require(Math.Abs(search.MinHeight - 34) <= Tolerance &&
                Math.Abs(search.ActualHeight - 34) <= Tolerance,
            $"SUM-VIS-01 A06: the search box is {search.ActualHeight:0.#} DIP high, expected 34.");
        Require(search.ToolTip as string == SearchTooltip,
            $"SUM-VIS-01 A06: the search tooltip is '{search.ToolTip}'.");
        Require(AutomationProperties.GetName(search) == "Найти позицию",
            "SUM-VIS-01 A06: the search box lost its accessible name.");

        // Leading magnifier: 16 DIP, #94A3B8, inset 9 DIP, not hit-testable.
        var magnifierPath = Descendants(host).OfType<System.Windows.Shapes.Path>()
            .Single(path => path.Data?.ToString() ==
                ((Geometry)panel.FindResource("GlyphSearch")).ToString());
        var magnifierBox = Ancestor<Viewbox>(magnifierPath);
        Require(Equals(magnifierBox.Style, panel.FindResource("LayoutSmallSearchIcon")),
            "SUM-VIS-01 A06: the leading magnifier must keep the shared LayoutSmallSearchIcon style.");
        Require(Math.Abs(magnifierBox.ActualWidth - 16) <= Tolerance &&
                Math.Abs(magnifierBox.ActualHeight - 16) <= Tolerance,
            $"SUM-VIS-01 A06: the leading magnifier is {magnifierBox.ActualWidth:0.#}×{magnifierBox.ActualHeight:0.#}, expected 16×16.");
        Require(ColorOf(magnifierPath.Stroke) == Muted,
            $"SUM-VIS-01 A06: the leading magnifier is {ColorOf(magnifierPath.Stroke)}, expected #94A3B8.");
        Require(Math.Abs(magnifierBox.Margin.Left - 9) <= Tolerance &&
                magnifierBox.HorizontalAlignment == HorizontalAlignment.Left &&
                magnifierBox.VerticalAlignment == VerticalAlignment.Center &&
                !magnifierBox.IsHitTestVisible,
            "SUM-VIS-01 A06: the leading magnifier lost its 9-DIP inset or hit-test guard.");

        // Text inset mirrors the Python QLineEdit leading/trailing actions.
        search.ApplyTemplate();
        var content = (ScrollViewer?)search.Template.FindName("PART_ContentHost", search)
            ?? throw new InvalidOperationException("SUM-VIS-01 A06: PART_ContentHost is missing.");
        Require(content.Margin == new Thickness(30, 0, 32, 0),
            $"SUM-VIS-01 A06: the text inset is {content.Margin}, expected 30,0,32,0.");

        // Placeholder and clear action in the empty state.
        var placeholder = Descendants(host).OfType<TextBlock>().Single(t => t.Text == PlaceholderText);
        var clear = Descendants(host).OfType<Button>()
            .Single(b => AutomationProperties.GetName(b) == "Очистить поиск позиций");
        AssertEmptyState(search, placeholder, clear, panel);

        if (writeEvidence) Render(host, Path.Combine(output, "sum-vis-a06-search-empty.png"));

        // Typing hides the placeholder and reveals the 26×26 clear action.
        search.Text = "решетк";
        fixture.Flush();
        Require(placeholder.Visibility == Visibility.Collapsed,
            "SUM-VIS-01 A06: the placeholder must hide as soon as text is entered.");
        Require(clear.Visibility == Visibility.Visible &&
                Math.Abs(clear.ActualWidth - 26) <= Tolerance &&
                Math.Abs(clear.ActualHeight - 26) <= Tolerance,
            $"SUM-VIS-01 A06: the clear button is {clear.ActualWidth:0.#}×{clear.ActualHeight:0.#}, expected 26×26.");
        Require(Equals(clear.ContentTemplate, panel.FindResource("IconOnlyX")),
            "SUM-VIS-01 A06: the clear button lost the IconOnlyX template.");
        clear.ApplyTemplate();
        var clearGlyph = Descendants(clear).OfType<Viewbox>().Single();
        Require(Math.Abs(clearGlyph.ActualWidth - 14) <= Tolerance &&
                Math.Abs(clearGlyph.ActualHeight - 14) <= Tolerance,
            $"SUM-VIS-01 A06: the clear glyph is {clearGlyph.ActualWidth:0.#}×{clearGlyph.ActualHeight:0.#}, expected 14×14.");

        if (writeEvidence) Render(host, Path.Combine(output, "sum-vis-a06-search-typed.png"));

        // Clear: empty text, placeholder back, action hidden, focus returns.
        clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        fixture.Flush();
        Require(search.Text.Length == 0, $"SUM-VIS-01 A06: clear left '{search.Text}' in the query.");
        Require(placeholder.Visibility == Visibility.Visible && clear.Visibility == Visibility.Collapsed,
            "SUM-VIS-01 A06: clearing the query must restore the placeholder and hide the clear action.");
        Require(search.IsKeyboardFocused,
            "SUM-VIS-01 A06: clearing the query must return keyboard focus to the search box.");
        Require(Named<TextBlock>(panel, "SummarySystemFilterText").Text == "Все системы",
            "SUM-VIS-01 A06: clearing the query must not touch the system filter.");

        Console.WriteLine("PASS SUM-VIS-01 A06: the compiled summary search keeps the 200×34 Python " +
            "field, 16-DIP #94A3B8 magnifier with 9-DIP inset, 30/32-DIP text inset, placeholder that " +
            "hides on input, and the 26×26 clear action that appears only for a query, clears the text " +
            "and returns keyboard focus; the system filter is untouched; 96/120/144 DPI evidence.");
        if (writeEvidence) Console.WriteLine("SUM-VIS-01 A06 evidence: " + output);
    }

    private static void CheckSharedChromeIsolation()
    {
        var a = new TextBox { Text = "Клапан" };
        var b = new TextBox { Text = "Труба" };
        var button = new Button();
        GridSearchChrome.SetEnabled(a, true);
        GridSearchChrome.SetEnabled(b, true);
        GridSearchChrome.SetClearTarget(button, a);
        GridSearchChrome.SetClearTarget(button, b);
        var changes = 0;
        b.TextChanged += (_, _) => changes++;
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Require(a.Text == "Клапан" && b.Text == "Труба" && changes == 0,
            "A detached search must not be cleared by a late command.");
        var panel = new StackPanel();
        panel.Children.Add(a);
        panel.Children.Add(b);
        panel.Children.Add(button);
        var host = new Window { Width = 260, Height = 160, Content = panel, ShowInTaskbar = false };
        try
        {
            host.Show();
            host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            host.UpdateLayout();
            Require(b.IsLoaded && b.IsVisible, "The positive clear case requires a mounted, visible field.");
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(a.Text == "Клапан" && b.Text == "" && changes == 1,
                "Shared clear must affect only its current target and raise TextChanged exactly once.");
            b.Text = "Решетка";
            GridSearchChrome.SetEnabled(b, false);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(b.Text == "Решетка", "Non-opted-in fields must not be cleared by shared chrome.");
            GridSearchChrome.SetClearTarget(button, null);
            GridSearchChrome.SetEnabled(b, true);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(b.Text == "Решетка", "Detached clear target must not retain an event handler.");
        }
        finally { host.Close(); }
    }

    private static void CheckSharedSearchScheduling()
    {
        var active = true;
        var blocked = false;
        var applied = 0;
        var search = GridSearchDebounce.Create(() => applied++, () => active, () => blocked);
        try
        {
            search.Schedule("клапан");
            Require(search.IsEnabled && applied == 0, "Typing must schedule only one pending search.");
            search.Schedule("клапан ду");
            Require(search.IsEnabled && applied == 0, "New input must replace the pending search.");
            search.Schedule(" ");
            Require(!search.IsEnabled && applied == 1, "Clear must cancel pending typing and apply immediately.");
            blocked = true;
            search.Schedule("");
            Require(search.IsEnabled && applied == 1, "Clear must wait for an active edit.");
            blocked = false;
            search.Schedule("");
            Require(!search.IsEnabled && applied == 2, "Unblocked clear must apply exactly once.");
            search.Restart();
            Require(search.IsEnabled && applied == 2, "Deferred refresh must not execute inline.");
            search.Stop();
            active = false;
            search.Restart();
            Require(!search.IsEnabled && applied == 2, "Inactive deferred refresh must not start.");
            search.Schedule("клапан");
            Require(!search.IsEnabled && applied == 2, "Inactive search must not schedule work.");
            search.Schedule("");
            Require(!search.IsEnabled && applied == 2, "Inactive clear must not apply work.");
        }
        finally { search.Stop(); }
    }

    private static void AssertEmptyState(
        TextBox search, TextBlock placeholder, Button clear, EstimateSummaryPanel panel)
    {
        Require(search.Text.Length == 0, $"SUM-VIS-01 A06: search starts with '{search.Text}'.");
        Require(placeholder.Visibility == Visibility.Visible && Math.Abs(placeholder.ActualHeight) > 0,
            "SUM-VIS-01 A06: the placeholder must be visible for an empty query.");
        Require(placeholder.Margin == new Thickness(30, 0, 32, 0) &&
                !placeholder.IsHitTestVisible,
            $"SUM-VIS-01 A06: the placeholder inset is {placeholder.Margin}, expected 30,0,32,0.");
        Require(ColorOf(placeholder.Foreground).Equals(
                ((SolidColorBrush)panel.FindResource("UiMutedTextBrush")).Color),
            $"SUM-VIS-01 A06: the placeholder is {ColorOf(placeholder.Foreground)}, expected the muted UI color.");

        Require(clear.Visibility == Visibility.Collapsed && clear.ActualWidth <= Tolerance,
            "SUM-VIS-01 A06: the clear action must not reserve space for an empty query.");
        Require(clear.Width == 26 && clear.Height == 26 && clear.Padding == new Thickness(0) &&
                clear.MinHeight == 0 && clear.MinWidth == 0,
            $"SUM-VIS-01 A06: the clear action is {clear.Width}×{clear.Height}/{clear.Padding}, expected 26×26 with no padding.");
        Require(ColorOf(clear.Background) == Colors.Transparent &&
                clear.BorderThickness == new Thickness(0),
            "SUM-VIS-01 A06: the clear action must stay a borderless transparent hit target.");
        Require(clear.ToolTip as string == "Очистить поиск",
            $"SUM-VIS-01 A06: the clear tooltip is '{clear.ToolTip}'.");
        Require(AutomationProperties.GetName(clear) == "Очистить поиск позиций",
            "SUM-VIS-01 A06: the clear action lost its accessible name.");
    }

    private static T Named<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        root.FindName(name) as T ?? throw new InvalidOperationException(
            $"SUM-VIS-01 A06: '{name}' is missing or was renamed.");

    private static T Ancestor<T>(DependencyObject child) where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(child); current is not null;
             current = VisualTreeHelper.GetParent(current))
            if (current is T match) return match;
        throw new InvalidOperationException($"SUM-VIS-01 A06: no {typeof(T).Name} ancestor.");
    }

    private static Color ColorOf(Brush? brush) => (brush as SolidColorBrush)?.Color
        ?? throw new InvalidOperationException("SUM-VIS-01 A06: expected a solid brush.");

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
            // The search sits at the right edge of its WrapPanel; RenderTargetBitmap
            // would keep that parent offset and clip the left half. Paint the element
            // through a VisualBrush so the crop starts at its own origin.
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
            Require(content > 50, $"SUM-VIS-01 A06 {dpi} DPI: the rendered search is empty.");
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
                InitialCatalog = "GmcSmetaPilot_E2E_SumVisA06",
                IntegratedSecurity = true,
                TrustServerCertificate = true,
                ConnectTimeout = 1,
            }.ConnectionString;
            var doc = new DocRow(1, 1, "main", "Договор", "Смета A06", "Смета A06",
                "1", "09.12.2026", false, 0m, 0m, 0m, 0);
            _connection = new SqlConnection(connection);
            View = new EstimateView(_connection, doc, connection);
            var host = (Border)(View.FindName("SummaryPanel")
                ?? throw new InvalidOperationException("SUM-VIS-01 A06: SummaryPanel is missing."));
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
