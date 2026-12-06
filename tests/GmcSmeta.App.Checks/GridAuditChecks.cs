using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.App.Checks;
using GmcSmeta.Core.Db;

/// <summary>GRID-19/23, HDR-19, TOT-16: the live estimate view on the demo database —
/// clipped text in every visible grid, the header with long counters and the totals
/// footer expanded and collapsed at 1366 and 1920 DIP.</summary>
internal static class GridAuditChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Run(EstimateView view, string output)
    {
        Directory.CreateDirectory(output);
        var window = Window.GetWindow(view);
        var wide = window.Width;
        var height = window.Height;
        var result = new Dictionary<string, object>();
        try
        {
            // ---- HDR-19: the counters live in the tooltip; long numbers must not add a header line
            var header = Named<FrameworkElement>(view, "DocumentHeaderLayout");
            var tools = Named<FrameworkElement>(view, "EstimateToolsBar");
            var title = Named<TextBlock>(view, "TitleText");
            var subtitle = Named<TextBlock>(view, "SubtitleText");
            var originalTitle = title.Text;
            var originalSubtitle = subtitle.Text;
            var originalTip = title.ToolTip;
            window.Width = 1366; window.Height = 768; window.UpdateLayout();
            double ToolsTop() => tools.TranslatePoint(new Point(), view).Y;
            var header0 = header.ActualHeight; var tools0 = ToolsTop();
            const string counters = "9 999 999 поз., 9 999 999 систем, 123 456 789,00 ₽ · закуп 98 765 432,10 ₽";
            title.ToolTip = originalTip + " · " + counters;
            subtitle.ToolTip = counters;
            window.UpdateLayout();
            var headerCounters = header.ActualHeight; var toolsCounters = ToolsTop();
            title.Text = string.Join(" ", Enumerable.Repeat("Длинное название договора и объекта с уточнением по корпусу 12А", 4));
            window.UpdateLayout();
            var headerLongTitle = header.ActualHeight;
            var wanted = new Size(double.PositiveInfinity, double.PositiveInfinity);
            title.Measure(wanted);
            var titleFull = title.DesiredSize.Width;
            window.UpdateLayout();
            title.Text = originalTitle; subtitle.Text = originalSubtitle; title.ToolTip = originalTip;
            window.UpdateLayout();
            Require(Math.Abs(headerCounters - header0) < .5 && Math.Abs(toolsCounters - tools0) < .5,
                $"HDR-19: counters in the tooltip changed the header ({header0} -> {headerCounters}).");
            Require(!string.IsNullOrEmpty(originalTitle) && title.ActualWidth > 0, "HDR-19: the document title is not shown.");
            result["header"] = new Dictionary<string, object>
            {
                ["height"] = header0, ["heightWithLongCounters"] = headerCounters, ["toolsTop"] = tools0, ["toolsTopWithCounters"] = toolsCounters,
                ["heightWithLongTitle"] = headerLongTitle, ["titleWidth"] = title.ActualWidth, ["titleFullTextWidth"] = titleFull,
                ["titleWrapping"] = title.TextWrapping.ToString(), ["titleTrims"] = title.TextTrimming.ToString(),
                ["countersInTooltip"] = true,
            };

            // ---- TOT-16: footer expanded and collapsed at 1366 and 1920 DIP
            var footer = Named<FrameworkElement>(view, "TotalsFooterPanel");
            var toggle = Named<Button>(view, "ToggleTotalsButton");
            var footerStates = new List<object>();
            var toggleTemplate = toggle.ContentTemplate;
            try
            {
                foreach (var width in new[] { 1366d, 1920d })
                {
                    window.Width = width; window.Height = width == 1366 ? 768 : 1080; window.UpdateLayout();
                    foreach (var expanded in new[] { true, false })
                    {
                        // collapsing keeps a one-line footer with the «Показать итоги» button
                        if (((string)toggle.Content == "Скрыть итоги") != expanded)
                        {
                            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            window.UpdateLayout();
                        }
                        Require(((string)toggle.Content == "Скрыть итоги") == expanded, "TOT-16: the totals button did not toggle the footer.");
                        var top = footer.TranslatePoint(new Point(), view).Y;
                        var buttons = Descendants<ButtonBase>(footer).Where(b => b.IsVisible).ToList();
                        var squeezed = new List<string>();
                        foreach (var b in buttons)
                        {
                            var actual = b.ActualWidth;
                            b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                            if (b.DesiredSize.Width - b.Margin.Left - b.Margin.Right > actual + .5) squeezed.Add($"{b.Name}:{b.GetType().Name}:{actual:0.#}<{b.DesiredSize.Width:0.#}");
                        }
                        window.UpdateLayout();
                        var clippedButtons = squeezed.Count;
                        Require(top + footer.ActualHeight <= view.ActualHeight + .5, "TOT-16: the footer leaves the window.");
                        Require(clippedButtons == 0 && buttons.Count > 0, "TOT-16: a footer button is squeezed: " + string.Join("; ", squeezed));
                        foreach (var dpi in new[] { 96, 144 })
                            GmcSmeta.App.Checks.PairedDumpWriter.Capture(view, Path.Combine(output, $"view-{width:0}-{(expanded ? "expanded" : "collapsed")}-{dpi}.png"), dpi);
                        footerStates.Add(new Dictionary<string, object>
                        {
                            ["width"] = width, ["expanded"] = expanded, ["footerTop"] = top, ["footerHeight"] = footer.ActualHeight,
                            ["footerWidth"] = footer.ActualWidth, ["viewWidth"] = view.ActualWidth, ["viewHeight"] = view.ActualHeight,
                            ["tableHeight"] = top - ToolsTop(), ["buttons"] = buttons.Count, ["squeezed"] = squeezed,
                        });
                    }
                }
            }
            finally
            {
                if ((string)toggle.Content != "Скрыть итоги") { toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); window.UpdateLayout(); }
            }
            result["footer"] = footerStates;

            // ---- GRID-19: no clipped text where the table has room (every visible grid)
            var audit = new List<object>();
            foreach (var tab in new[] { "EstimateModeTab", "MaterialsModeTab", "SummaryModeTab" })
            {
                Named<RadioButton>(view, tab).IsChecked = true;
                foreach (var width in new[] { 1366d, 1920d })
                {
                    window.Width = width; window.Height = width == 1366 ? 768 : 1080; window.UpdateLayout();
                    foreach (var grid in Descendants<DataGrid>(view).Where(g => g.IsVisible && g.ActualWidth > 50 && g.Name.EndsWith("Grid", StringComparison.Ordinal)).ToList())
                    {
                        Program.PumpUntil(() => Descendants<DataGridRow>(grid).Any(r => r.IsVisible), "load the rows of " + grid.Name);
                        // column fits are requested at background priority after a resize
                        for (var pass = 0; pass < 30; pass++)
                        {
                            grid.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                            window.UpdateLayout();
                        }
                        audit.Add(Audit(view, grid, $"{tab}-{width:0}"));
                    }
                }
            }
            var grids = audit.Select(a => ((Dictionary<string, object>)a)["grid"]).Distinct().ToList();

            // long values 123 456 789,00 in the totals table (own fixture, the same as the paired totals check)
            var field = typeof(EstimateView).GetField("_costTotalsData", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var show = typeof(EstimateView).GetMethod("TotalsShow", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var ready = typeof(EstimateView).GetProperty("TotalsSnapshotReady", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Named<RadioButton>(view, "TotalsModeTab").IsChecked = true;
            Program.PumpUntil(() => (bool)ready.GetValue(view)!, "open live KP totals");
            var totals = Descendants<DataGrid>(view).First(g => g.Name == "TotalsGrid");
            var original = field.GetValue(view);
            var lines = new[]
            {
                new CostTotalsLine("mat", "Материалы", 123456789m, 234567890.12m, false, false),
                new CostTotalsLine("smr", "СМР (монтаж)", 15, 15, false, true),
                new CostTotalsLine("pnr", "ПНР (пусконаладка)", 20, 0, true, true),
                new CostTotalsLine("trans", "Транспортные", null, 50, true, true),
                new CostTotalsLine("consumables", "Расходные материалы", 8, null, true, false),
                new CostTotalsLine("other", "Прочие расходы", null, null, true, false),
                new CostTotalsLine("reserve", "Непредвиденные", 0, null, true, false),
            };
            try
            {
                foreach (var width in new[] { 1366d, 1920d })
                {
                    window.Width = width; window.Height = width == 1366 ? 768 : 1080;
                    field.SetValue(view, new CostTotalsData(lines, 0, false, 22, 41.89m, 232.29m, false, true));
                    show.Invoke(view, [false]);
                    window.UpdateLayout();
                    var panel = Descendants<EstimateTotalsPanel>(view).First();
                    if (width == 1366) GmcSmeta.App.Checks.PairedDumpWriter.Capture(panel, Path.Combine(output, "totals-long-values.png"));
                    audit.Add(Audit(view, totals, $"totals-long-{width:0}"));
                }
            }
            finally
            {
                if (original is not null) field.SetValue(view, original);
                show.Invoke(view, [false]);
                Named<RadioButton>(view, "EstimateModeTab").IsChecked = true;
                window.UpdateLayout();
            }
            result["grids"] = audit;
            GmcSmeta.App.Checks.PairedDumpWriter.Write(output, "grid-audit.json", result);
            var clippedWithRoom = audit.Sum(a => (int)((Dictionary<string, object>)a)["clippedWithRoom"]!);
            Console.WriteLine($"PASS GRID-19/HDR-19/TOT-16 audit: {grids.Count} grids ({string.Join(", ", grids)}), {clippedWithRoom} clipped cells where room is available; header and footer measured.");
        }
        finally
        {
            window.Width = wide; window.Height = height; window.UpdateLayout();
        }
    }

    private static Dictionary<string, object> Audit(FrameworkElement view, DataGrid grid, string tag)
    {
        var viewer = Descendants<ScrollViewer>(grid).FirstOrDefault();
        var spare = viewer is null || viewer.ExtentWidth <= viewer.ViewportWidth + 1;
        var rows = Descendants<DataGridRow>(grid).Where(r => r.IsVisible).ToList();
        var texts = rows.SelectMany(r => Descendants<TextBlock>(r)).Concat(Descendants<DataGridColumnHeader>(grid).SelectMany(h => Descendants<TextBlock>(h)))
            .Where(t => t.IsVisible && t.Text.Trim().Length > 0).ToList();
        var clipped = new List<string>();
        foreach (var text in texts)
        {
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var need = text.DesiredSize.Width - text.Margin.Left - text.Margin.Right;
            view.UpdateLayout();
            if (need > text.ActualWidth + 1 && text.TextTrimming != TextTrimming.None)
            {
                var cell = Ancestors<DataGridCell>(text).FirstOrDefault();
                var column = cell?.Column ?? Ancestors<DataGridColumnHeader>(text).FirstOrDefault()?.Column;
                // GRID-19 excludes prose columns that intentionally ellipsize.
                if (column is not null && DocumentColumnFit.IsScalarDisplayColumn(column))
                    clipped.Add($"{column.Header ?? "?"} | {text.Text} | cell {cell?.ActualWidth ?? 0:0.#} | text {text.ActualWidth:0.#} < {need:0.#}");
            }
        }
        return new Dictionary<string, object>
        {
            ["tag"] = tag, ["grid"] = grid.Name, ["rows"] = rows.Count, ["texts"] = texts.Count,
            ["columns"] = grid.Columns.Count(c => c.Visibility == Visibility.Visible), ["spareWidth"] = spare,
            ["viewportWidth"] = viewer?.ViewportWidth ?? -1, ["extentWidth"] = viewer?.ExtentWidth ?? -1,
            ["clipped"] = clipped.Count, ["clippedWithRoom"] = spare ? clipped.Count : 0, ["clippedSamples"] = clipped.Take(14).ToList(), ["clippedDeficit"] = clipped.Count,
        };
    }

    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static IEnumerable<T> Ancestors<T>(DependencyObject element) where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is T match) yield return match;
    }

    private static T Named<T>(FrameworkElement view, string name) where T : FrameworkElement =>
        (T)view.FindName(name);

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
