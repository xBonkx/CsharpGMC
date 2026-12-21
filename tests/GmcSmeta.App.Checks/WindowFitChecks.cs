using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

/// <summary>
/// SPACE-15 acceptance: real dialogs at their narrowest allowed width and under a
/// short work area keep the pinned action row visible, keep the body scrollable and
/// do not clip single-line captions. It also pins the shared work-area cap policy.
/// The system DPI is the actual desktop DPI; the raster/scaling matrix is not a
/// substitute for physical 125/150 % monitor acceptance.
/// </summary>
internal static class WindowFitChecks
{
    private const double Tolerance = 1.0;
    private const double ShortWorkArea = 512; // 1366x768 at 150 % in DIPs, taskbar excluded roughly.

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "space15"));
        if (writeEvidence) Directory.CreateDirectory(output);

        AuditCapPolicy();
        var rows = new List<string> { "window\twidth\theight\tminWidth\tminHeight\tcontentWidth\tcontentHeight\tshortHeight\tshortFooterBottom\tscrollViewport" };
        foreach (var (name, factory) in Cases())
        {
            var window = factory();
            try
            {
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = 0;
                window.Top = 0;
                if (window.MinWidth > 0 && !double.IsNaN(window.Width))
                    window.Width = window.MinWidth;
                window.Show();
                Pump();
                window.UpdateLayout();

                Require(WindowWorkArea.GetFit(window), $"{name}: the window is not opted into the monitor work-area cap.");
                var content = window.Content as FrameworkElement
                    ?? throw new InvalidOperationException($"{name}: the window has no content root.");
                Require(window.ActualWidth + Tolerance >= window.MinWidth,
                    $"{name}: the window rendered narrower than its intentional minimum.");
                var workArea = SystemParameters.WorkArea.Size;
                Require(window.ActualWidth <= workArea.Width + 2,
                    $"{name}: width {window.ActualWidth:0.#} exceeds the work area {workArea.Width:0.#}.");
                Require(window.ActualHeight <= workArea.Height + 2,
                    $"{name}: height {window.ActualHeight:0.#} exceeds the work area {workArea.Height:0.#}.");
                Require(window.MaxWidth <= workArea.Width + 2 && window.MaxHeight <= workArea.Height + 2,
                    $"{name}: the effective maximum ({window.MaxWidth:0.#}x{window.MaxHeight:0.#}) is not capped to the work area.");

                var scroll = All<ScrollViewer>(content).FirstOrDefault();
                Require(scroll is not null, $"{name}: the body has no ScrollViewer, so short screens would clip content.");
                Require(All<Button>(content).Any(button => button.IsVisible),
                    $"{name}: the dialog has no visible actions.");
                AssertInside(name, content, "narrow width");
                AssertTextNotClipped(name, content);

                // A short monitor must shrink the scrollable body, not hide the pinned actions.
                window.MaxHeight = ShortWorkArea;
                window.UpdateLayout();
                Pump();
                window.UpdateLayout();
                var shortHeight = window.ActualHeight;
                var footerBottom = AssertInside(name, content, $"short cap {ShortWorkArea:0.#}", requireActions: true);
                var viewport = scroll!.ViewportHeight;
                Require(viewport >= 24,
                    $"{name}: the scrolling body collapsed to {viewport:0.#} DIP under the short work area.");

                rows.Add(string.Join('\t', new[]
                {
                    name,
                    window.ActualWidth.ToString("0.##", CultureInfo.InvariantCulture),
                    window.ActualHeight.ToString("0.##", CultureInfo.InvariantCulture),
                    window.MinWidth.ToString("0.##", CultureInfo.InvariantCulture),
                    window.MinHeight.ToString("0.##", CultureInfo.InvariantCulture),
                    content.ActualWidth.ToString("0.##", CultureInfo.InvariantCulture),
                    content.ActualHeight.ToString("0.##", CultureInfo.InvariantCulture),
                    shortHeight.ToString("0.##", CultureInfo.InvariantCulture),
                    footerBottom.ToString("0.##", CultureInfo.InvariantCulture),
                    viewport.ToString("0.##", CultureInfo.InvariantCulture),
                }));
                Console.WriteLine($"PASS {name}: {window.ActualWidth:0.#}x{window.ActualHeight:0.#} " +
                    $"→ short cap {shortHeight:0.#}, actions bottom {footerBottom:0.#}, viewport {viewport:0.#} DIP.");
            }
            finally
            {
                window.Close();
                Pump();
            }
        }

        if (writeEvidence)
        {
            File.WriteAllLines(Path.Combine(output, "space15-window-fit.tsv"), rows);
            Console.WriteLine("SPACE-15 evidence: " + output);
        }
        Console.WriteLine($"PASS SPACE-15: {rows.Count - 1} real dialogs keep a pinned action row, a scrollable body " +
            "and unclipped single-line captions at their minimum width and under a 512-DIP work area; " +
            "the shared cap preserves intentional minima and never exceeds the monitor.");
    }

    private static IEnumerable<(string Name, Func<Window> Factory)> Cases()
    {
        yield return ("MaterialsMarkupDialog", () => new MaterialsMarkupDialog(3));
        yield return ("CostTransportDialog", () => new CostTransportDialog(
            (120m, 95m, "Самовывоз"), Array.Empty<SqlServerCostOperations.SupplierCost>(), false));
        yield return ("SectionPickerDialog", () => new SectionPickerDialog(
            new[] { (1L, "Раздел 1"), (2L, "Раздел 2") }));
        yield return ("EstimateDiscountDialog", () => new EstimateDiscountDialog(
            new EstimateDiscountInput.State(1000m, 900m, 500m, 400m, false, 0m, true)));
        yield return ("ActDiscountDialog", () => new ActDiscountDialog(
            1000m, 900m, 0.8m, new DiscountPolicy.ActDiscount(false, -1, 1m)));
        yield return ("ConfirmDeleteDialog", () => new ConfirmDeleteDialog("Объект", new[] { "смета", "КС-2" }));
        yield return ("ArchiveYearDialog", () => new ArchiveYearDialog("Объект", 2025, 2026));
        yield return ("DeletePositionsDialog", () => new DeletePositionsDialog(
            new[] { "Позиция 1", "Позиция 2" }, 2));
        yield return ("ContractDialog", () => new ContractDialog(
            "Объект", Array.Empty<(long, string, string)>(), Array.Empty<CompanyInfo>(),
            new[] { new ObjectTag("", "—") }, "kp"));
        yield return ("ContractPropertiesWithoutForm", () =>
        {
            var info = new ContractInfo(1, 2, "kp", "1", "21.12.2026", "КП", null, null, 0,
                "", "", false, null, "sum", 0, 0, 0, "", 0, null, "", "");
            var dialog = new ContractDialog("Объект", info, [], [], [], false);
            Require(dialog.TagCombo.SelectedItem?.ToString() == "— обычный",
                "Свойства документа: пустая форма открывается как обычная.");
            return dialog;
        });
    }

    private static void AuditCapPolicy()
    {
        Require(WindowWorkArea.Cap(760, 1480, 1920) == 1480,
            "SPACE-15: a work area wider than the requested size must keep the requested cap.");
        Require(WindowWorkArea.Cap(760, 1480, 1280) == 1280,
            "SPACE-15: a smaller work area must cap the requested width.");
        Require(WindowWorkArea.Cap(760, 1480, 500) == 760,
            "SPACE-15: the documented intentional minimum wins over an unrealistically small work area.");
        Require(WindowWorkArea.Cap(560, 880, 720) == 720,
            "SPACE-15: height capping must use the same policy as width.");
    }

    private static double AssertInside(string name, FrameworkElement content, string state, bool requireActions = false)
    {
        var buttons = All<Button>(content).Where(button => button.IsVisible && button.ActualWidth > 0).ToArray();
        if (requireActions)
            Require(buttons.Length > 0, $"{name}: no visible actions inside the content at {state}.");
        var bottom = 0d;
        foreach (var button in buttons)
        {
            var rect = button.TransformToAncestor(content).TransformBounds(new Rect(button.RenderSize));
            Require(rect.Left >= -Tolerance && rect.Right <= content.ActualWidth + Tolerance,
                $"{name}: action '{Label(button)}' is clipped horizontally at {state} " +
                $"({rect.Left:0.#}..{rect.Right:0.#} of {content.ActualWidth:0.#}).");
            Require(rect.Top >= -Tolerance && rect.Bottom <= content.ActualHeight + Tolerance,
                $"{name}: action '{Label(button)}' is clipped vertically at {state} " +
                $"({rect.Top:0.#}..{rect.Bottom:0.#} of {content.ActualHeight:0.#}).");
            bottom = Math.Max(bottom, rect.Bottom);
        }
        return bottom;
    }

    private static void AssertTextNotClipped(string name, FrameworkElement content)
    {
        foreach (var block in All<TextBlock>(content).Where(block => block.IsVisible))
        {
            if (string.IsNullOrWhiteSpace(block.Text) || block.TextWrapping != TextWrapping.NoWrap ||
                block.TextTrimming != TextTrimming.None || block.Inlines.Count > 0)
                continue;
            var text = new FormattedText(block.Text, CultureInfo.CurrentUICulture,
                block.FlowDirection,
                new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch),
                block.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(block).PixelsPerDip);
            var inner = block.ActualWidth - block.Padding.Left - block.Padding.Right;
            Require(text.WidthIncludingTrailingWhitespace <= inner + 2,
                $"{name}: caption '{block.Text}' is clipped " +
                $"({text.WidthIncludingTrailingWhitespace:0.#} > {inner:0.#} DIP).");
        }
    }

    private static string Label(Button button) =>
        button.Content as string ?? button.Name ?? button.Content?.ToString() ?? "(без текста)";

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        foreach (var child in All<T>(VisualTreeHelper.GetChild(root, i)))
            yield return child;
    }

    private static void Pump() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
