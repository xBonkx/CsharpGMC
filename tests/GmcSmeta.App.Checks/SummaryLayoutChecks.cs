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
/// SUM-VIS-01 A03 acceptance: the compiled summary bar is one stretched row —
/// actions on the left (grouping, sorting, wrap, "Без цен", conditional reset,
/// markup), the system filter and the 200-DIP search on the right, with the
/// remaining space as a real stretch gap (Python bar.addStretch(1), gap 6)
/// instead of a fixed spacer. The title-row actions are right-aligned, so the
/// Excel edge, the filter/search edge and the table frame edge coincide. On a
/// narrow viewport the whole right group wraps under the actions without
/// clipping or trimming captions. Measured without SQL; 96/120/144 DPI renders
/// are written as evidence.
/// </summary>
internal static class SummaryLayoutChecks
{
    private const double Tolerance = 0.6;
    private const double Gap = 6;

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "sum_vis_01_a03"));
        if (writeEvidence) Directory.CreateDirectory(output);

        using var fixture = new Fixture("SUM-VIS-01 A03");
        var panel = fixture.Panel;
        var toolbar = Descendants(panel).OfType<SummaryToolbarPanel>().Single();
        var actions = Named<WrapPanel>(panel, "SummaryActions");
        var filters = Named<WrapPanel>(panel, "SummaryFilters");
        var group = Named<Button>(panel, "SummaryGroupButton");
        var sort = Named<Button>(panel, "SummarySortButton");
        var wrap = Named<ToggleButton>(panel, "SummaryNameWrapToggle");
        var missing = Named<Border>(panel, "SummaryMissingChrome");
        var reset = Named<Button>(panel, "SummaryResetViewButton");
        var markup = Named<Button>(panel, "SummaryMarkupAllButton");
        var system = Named<Button>(panel, "SummarySystemFilter");
        var search = Named<TextBox>(panel, "SummarySearch");
        var searchHost = (Grid)VisualTreeHelper.GetParent(search);
        var transfer = Named<Button>(panel, "SummaryTransferSmrButton");
        var excel = Named<Button>(panel, "SummaryExcelButton");
        var frame = Descendants(panel).OfType<SummaryTableFrame>().Single();

        // 1. Two groups only — the old fixed Border Width=10 spacer is gone.
        Require(Math.Abs(SummaryToolbarLayout.Gap - Gap) <= Tolerance,
            $"SUM-VIS-01 A03: the shared group gap is {SummaryToolbarLayout.Gap:0.#}, expected {Gap}.");
        Require(toolbar.Children.Count == 2 &&
                ReferenceEquals(toolbar.Children[0], actions) &&
                ReferenceEquals(toolbar.Children[1], filters),
            "SUM-VIS-01 A03: the summary bar must hold exactly the actions and filters groups.");
        Require(double.IsNaN(actions.Width) && double.IsNaN(filters.Width) && double.IsNaN(toolbar.Width),
            "SUM-VIS-01 A03: a group or the bar still has a fixed Width instead of stretching.");

        // 2. Left group order mirrors the Python bar; the reset stays conditional.
        Require(actions.Children.Cast<UIElement>().SequenceEqual(
                new UIElement[] { group, sort, wrap, missing, reset, markup }),
            "SUM-VIS-01 A03: the left group order must be grouping, sorting, wrap, 'Без цен', reset, markup.");
        Require(reset.Visibility == Visibility.Collapsed,
            "SUM-VIS-01 A03: 'Как в КП' must stay hidden while the normal view is active.");

        // 3. Right group: system filter then the 200-DIP search, one 6-DIP gap.
        Require(filters.Children.Cast<UIElement>().SequenceEqual(new UIElement[] { system, searchHost }),
            "SUM-VIS-01 A03: the right group must be the system filter followed by the search.");
        Require(Math.Abs(system.ActualWidth - 170) <= Tolerance && Math.Abs(searchHost.ActualWidth - 200) <= Tolerance,
            $"SUM-VIS-01 A03: right-group widths are {system.ActualWidth:0.#}/{searchHost.ActualWidth:0.#}, expected 170/200.");
        Require(Math.Abs(system.Margin.Right - Gap) <= Tolerance && Math.Abs(searchHost.Margin.Right) <= Tolerance,
            $"SUM-VIS-01 A03: right-group gaps are {system.Margin.Right:0.#}/{searchHost.Margin.Right:0.#}, expected {Gap}/0.");

        // 4. Wide viewport: one row, actions start at the left, filters end at the
        //    right, and every spare DIP belongs to the stretch gap.
        Require(Math.Abs(fixture.View.ActualWidth - 1500) <= Tolerance,
            $"SUM-VIS-01 A03: wide fixture viewport is {fixture.View.ActualWidth:0.#}, expected 1500.");
        var actionsLeft = Left(actions, toolbar);
        var actionsRight = Right(actions, toolbar);
        var filtersLeft = Left(filters, toolbar);
        var filtersRight = Right(filters, toolbar);
        Require(Math.Abs(Top(actions, toolbar) - Top(filters, toolbar)) <= Tolerance,
            $"SUM-VIS-01 A03: at 1500 DIP the groups are not on one row " +
            $"({Top(actions, toolbar):0.#}/{Top(filters, toolbar):0.#}).");
        Require(actionsLeft <= Tolerance,
            $"SUM-VIS-01 A03: the actions group starts at {actionsLeft:0.#} instead of the left edge.");
        Require(Math.Abs(filtersRight - toolbar.ActualWidth) <= 1.0,
            $"SUM-VIS-01 A03: at 1500 DIP the filters end at {filtersRight:0.#} of {toolbar.ActualWidth:0.#}.");
        var wideGap = filtersLeft - actionsRight;
        var wideFree = toolbar.ActualWidth - actions.ActualWidth - filters.ActualWidth;
        Require(wideGap >= Gap - Tolerance,
            $"SUM-VIS-01 A03: the groups overlap ({wideGap:0.#} DIP between them).");
        Require(Math.Abs(wideGap - wideFree) <= 1.0,
            $"SUM-VIS-01 A03: the gap {wideGap:0.#} is not the stretched free space {wideFree:0.#} DIP.");
        Require(wideFree > 150,
            $"SUM-VIS-01 A03: only {wideFree:0.#} DIP of free space at 1500 DIP — a fixed spacer is back.");
        Require(Math.Abs(toolbar.ActualHeight - 34) <= 1.0,
            $"SUM-VIS-01 A03: the one-row bar is {toolbar.ActualHeight:0.#} DIP high, expected 34.");

        // 5. Right edge coincides with the title-row Excel button and the table.
        var toolbarRight = Right(toolbar, panel);
        Require(Math.Abs(Right(excel, panel) - toolbarRight) <= 1.0,
            $"SUM-VIS-01 A03: Excel ends at {Right(excel, panel):0.#}, the bar at {toolbarRight:0.#}.");
        Require(Math.Abs(Right(frame, panel) - toolbarRight) <= 1.0,
            $"SUM-VIS-01 A03: the table ends at {Right(frame, panel):0.#}, the bar at {toolbarRight:0.#}.");
        Require(Math.Abs(Right(searchHost, panel) - toolbarRight) <= 1.0,
            $"SUM-VIS-01 A03: the search ends at {Right(searchHost, panel):0.#}, the bar at {toolbarRight:0.#}.");
        Require(excel.Margin.Left <= Tolerance && Math.Abs(transfer.Margin.Right - Gap) <= Tolerance,
            $"SUM-VIS-01 A03: title-row action gaps are {transfer.Margin.Right:0.#}/{excel.Margin.Left:0.#}, expected {Gap}/0.");
        if (writeEvidence) Render(panel, Path.Combine(output, "sum-vis-a03-wide.png"));

        // 6. A wider window feeds the gap only: group widths stay put.
        var actionsWidth = actions.ActualWidth;
        var filtersWidth = filters.ActualWidth;
        var toolbarWidth = toolbar.ActualWidth;
        fixture.SetViewport(1620);
        Require(toolbar.ActualWidth > toolbarWidth + 60,
            $"SUM-VIS-01 A03: widening the window did not widen the bar " +
            $"({toolbarWidth:0.#} → {toolbar.ActualWidth:0.#}).");
        Require(Math.Abs(actions.ActualWidth - actionsWidth) <= Tolerance &&
                Math.Abs(filters.ActualWidth - filtersWidth) <= Tolerance,
            "SUM-VIS-01 A03: the group widths changed with the window instead of the gap.");
        var grownGap = Left(filters, toolbar) - Right(actions, toolbar);
        Require(Math.Abs((grownGap - wideGap) - (toolbar.ActualWidth - toolbarWidth)) <= 1.0,
            $"SUM-VIS-01 A03: extra {toolbar.ActualWidth - toolbarWidth:0.#} DIP did not all go to the gap " +
            $"({wideGap:0.#} → {grownGap:0.#}).");

        // 7. Narrow viewport: the right group wraps under the actions, intact.
        // As in A04, font metrics determine the wrap breakpoint. Use a viewport
        // provably below the measured group width, at most 1100 DIP.
        var narrowWidth = Math.Min(1100d,
            Math.Floor(actions.DesiredSize.Width + Gap + filters.DesiredSize.Width - 1));
        fixture.SetViewport(narrowWidth);
        Require(Math.Abs(fixture.View.ActualWidth - narrowWidth) <= Tolerance,
            $"SUM-VIS-01 A03: narrow fixture viewport is {fixture.View.ActualWidth:0.#}, expected {narrowWidth:0.#}.");
        var narrowFiltersTop = Top(filters, toolbar);
        Require(narrowFiltersTop >= actions.ActualHeight + Gap - Tolerance,
            $"SUM-VIS-01 A03: at {narrowWidth:0.#} DIP the filters stayed on the first row (y={narrowFiltersTop:0.#}).");
        Require(Math.Abs(Top(actions, toolbar)) <= Tolerance && actions.ActualHeight <= 34 + 1.0,
            "SUM-VIS-01 A03: the actions group broke into several rows before the filters wrapped.");
        Require(Math.Abs(Right(filters, toolbar) - toolbar.ActualWidth) <= 1.5,
            $"SUM-VIS-01 A03: the wrapped filters end at {Right(filters, toolbar):0.#} of {toolbar.ActualWidth:0.#}.");
        Require(filters.ActualWidth <= toolbar.ActualWidth + Tolerance,
            $"SUM-VIS-01 A03: the wrapped filters are clipped " +
            $"({filters.ActualWidth:0.#} in {toolbar.ActualWidth:0.#}).");
        Require(Math.Abs(system.ActualWidth - 170) <= Tolerance && Math.Abs(searchHost.ActualWidth - 200) <= Tolerance,
            $"SUM-VIS-01 A03: wrapped controls lost their width " +
            $"({system.ActualWidth:0.#}/{searchHost.ActualWidth:0.#}).");
        Require(toolbar.ActualHeight >= actions.ActualHeight + Gap + filters.ActualHeight - Tolerance,
            $"SUM-VIS-01 A03: the wrapped bar is {toolbar.ActualHeight:0.#} DIP high, " +
            $"expected {actions.ActualHeight + Gap + filters.ActualHeight:0.#}.");
        foreach (var text in Descendants(actions).OfType<TextBlock>()
                     .Concat(Descendants(filters).OfType<TextBlock>())
                     .Where(t => t.Visibility == Visibility.Visible && !string.IsNullOrEmpty(t.Text)))
        {
            var ideal = IdealWidth(text);
            Require(ideal <= text.ActualWidth + 2.0,
                $"SUM-VIS-01 A03: caption '{text.Text}' needs {ideal:0.#} DIP but has {text.ActualWidth:0.#} at 1100 DIP.");
        }
        if (writeEvidence) Render(panel, Path.Combine(output, "sum-vis-a03-narrow.png"));

        Console.WriteLine("PASS SUM-VIS-01 A03: the summary bar keeps two groups on one stretched row — " +
            "grouping/sorting/wrap/'Без цен'/conditional reset/markup on the left, the 170-DIP system filter " +
            "and 200-DIP search on the right; the 6-DIP gap is the free space (" +
            $"{wideFree:0.#} DIP at 1500, {grownGap:0.#} DIP after +120) and grows with the window " +
            $"instead of a fixed spacer; the Excel, search and table right edges coincide; at {narrowWidth:0.#} DIP the " +
            "whole right group wraps intact without clipped or trimmed captions; 96/120/144 DPI evidence.");
        if (writeEvidence) Console.WriteLine("SUM-VIS-01 A03 evidence: " + output);
    }

    private static double Left(FrameworkElement element, FrameworkElement relativeTo) =>
        element.TranslatePoint(new Point(0, 0), relativeTo).X;

    private static double Right(FrameworkElement element, FrameworkElement relativeTo) =>
        element.TranslatePoint(new Point(element.ActualWidth, 0), relativeTo).X;

    private static double Top(FrameworkElement element, FrameworkElement relativeTo) =>
        element.TranslatePoint(new Point(0, 0), relativeTo).Y;

    private static double IdealWidth(TextBlock text)
    {
        var width = text.Width;
        var maxWidth = text.MaxWidth;
        try
        {
            text.Width = double.NaN;
            text.MaxWidth = double.PositiveInfinity;
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return Math.Max(0, text.DesiredSize.Width - text.Margin.Left - text.Margin.Right);
        }
        finally
        {
            text.Width = width;
            text.MaxWidth = maxWidth;
            text.InvalidateMeasure();
        }
    }

    private static T Named<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        root.FindName(name) as T ?? throw new InvalidOperationException(
            $"SUM-VIS-01 A03: '{name}' is missing or was renamed.");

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
            Require(content > 50, $"SUM-VIS-01 A03 {dpi} DPI: the rendered panel is empty.");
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
                InitialCatalog = "GmcSmetaPilot_E2E_SumVisA03",
                IntegratedSecurity = true,
                TrustServerCertificate = true,
                ConnectTimeout = 1,
            }.ConnectionString;
            var doc = new DocRow(1, 1, "main", "Договор", "Смета A03", "Смета A03",
                "1", "11.12.2026", false, 0m, 0m, 0m, 0);
            _connection = new SqlConnection(connection);
            // Match the A04 fixture: a hosted monitor may cap the outer window
            // below 1500 DIP. The synthetic content viewport must stay explicit.
            View = new EstimateView(_connection, doc, connection)
            {
                Width = 1500,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var host = (Border)(View.FindName("SummaryPanel")
                ?? throw new InvalidOperationException("SUM-VIS-01 A03: SummaryPanel is missing."));
            Panel = EstimateView.EnsureSummaryView(host, View);
            View.RetentionCostMode("summary");
            Window = new Window
            {
                Title = title,
                Width = 1500, Height = 820, ShowInTaskbar = false, ShowActivated = false,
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
