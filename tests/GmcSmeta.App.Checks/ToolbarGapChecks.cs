using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;

/// <summary>
/// SPACE-12 acceptance on the compiled Materials and Summary toolbars. Measure
/// all adjacent visible pairs and force wrapping in the current layout. The
/// retired CostSummaryPane had a different tab/vertical-clearance policy;
/// current Summary's 6-DIP group wrap is checked by SummaryToolbarChecks.
/// </summary>
internal static class ToolbarGapChecks
{
    private const double WideWidth = 1000;
    private const double NarrowWidth = 640;
    private const double Height = 760;
    private const double Tolerance = 0.6;

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "space12"));
        if (writeEvidence) Directory.CreateDirectory(output);

        var report = new List<string> { "tab\twidth\tleft\tright\trow\tgap\texpected" };
        var resources = Application.Current.Resources.MergedDictionaries;
        var assembly = typeof(EstimateView).Assembly.GetName().Name;
        var dictionary = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/{assembly};component/EstimateViewResources.xaml")
        };
        resources.Add(dictionary);
        try
        {
            Measure(new EstimateMaterialsPanel(), "materials", WideWidth, output, writeEvidence, report);
            Measure(new EstimateMaterialsPanel(), "materials", NarrowWidth, output, writeEvidence, report);
            Measure(new EstimateSummaryPanel(), "summary", WideWidth, output, writeEvidence, report);
            Measure(new EstimateSummaryPanel(), "summary", NarrowWidth, output, writeEvidence, report);
        }
        finally { resources.Remove(dictionary); }
        if (writeEvidence)
            File.WriteAllLines(Path.Combine(output, "space12-toolbar-gaps.txt"), report);
        Console.WriteLine("PASS SPACE-12: current Materials and Summary toolbar pairs use one touching margin, without row overlap at 1000 and 640 DIP (no SQL).");
        if (writeEvidence) Console.WriteLine("SPACE-12 evidence: " + output);
    }

    private static void Measure(Grid pane, string tab, double width, string output,
        bool writeEvidence, List<string> report)
    {
        var host = new Border { Background = Brushes.White, Child = pane };
        try
        {
            // Supply both states of the actual filter chrome; these actions are
            // normally exposed by the owning view when filters are available.
            foreach (var name in new[] { "MaterialsNoCostToggle", "MaterialsNoPriceToggle",
                         "MaterialsResetViewButton", "SummaryResetViewButton" })
                if (pane.FindName(name) is ButtonBase action) action.Visibility = Visibility.Visible;
            Layout(host, width);
            var panels = tab == "materials"
                ? new[] { pane.Children.OfType<WrapPanel>().Single() }
                : new[] { Named<WrapPanel>(pane, "SummaryActions"), Named<WrapPanel>(pane, "SummaryFilters") };
            int pairs = 0, wraps = 0;
            foreach (var panel in panels)
            {
                var items = panel.Children.OfType<FrameworkElement>()
                    .Where(child => child.Visibility == Visibility.Visible).ToArray();
                Require(items.Length >= 2, $"{tab}: toolbar lost visible controls.");
                for (var i = 0; i + 1 < items.Length; i++)
                {
                    if (Math.Abs(LayoutInformation.GetLayoutSlot(items[i]).Top -
                            LayoutInformation.GetLayoutSlot(items[i + 1]).Top) >= Tolerance) wraps++;
                    CheckPair(panel, items[i], items[i + 1], tab, width, report);
                    pairs++;
                }
            }
            Require(pairs > 0, $"{tab}: no live toolbar pair was measured.");
            // Materials' full visible action inventory must exercise the wrap
            // path at the narrow width, rather than passing only one-row checks.
            if (tab == "materials" && width == NarrowWidth)
                Require(wraps > 0, "Materials narrow toolbar did not wrap.");
            // The former view/sort ComboBoxes were replaced by shared menus;
            // assert the actual adjacent grouping/sorting controls explicitly.
            var group = Named<Button>(pane, tab == "materials" ? "MaterialsGroupingButton" : "SummaryGroupButton");
            var sort = Named<Button>(pane, tab == "materials" ? "MaterialsSortingButton" : "SummarySortButton");
            Require(group.Margin.Left == 0 && sort.Margin.Left == 0,
                $"{tab}: grouping/sorting controls add a second left margin.");
            var groupPanel = (WrapPanel)VisualTreeHelper.GetParent(group);
            Require(ReferenceEquals(VisualTreeHelper.GetParent(sort), groupPanel) &&
                    groupPanel.Children.IndexOf(sort) == groupPanel.Children.IndexOf(group) + 1,
                $"{tab}: grouping and sorting must remain adjacent in their toolbar.");
            // The title's transfer and Excel actions are the real Summary action
            // successors. Their StackPanel is separate from the filter bar.
            if (tab == "summary")
            {
                var transfer = Named<Button>(pane, "SummaryTransferSmrButton");
                var excel = Named<Button>(pane, "SummaryExcelButton");
                var title = (StackPanel)VisualTreeHelper.GetParent(transfer);
                Require(ReferenceEquals(VisualTreeHelper.GetParent(excel), title), "Summary title actions separated.");
                CheckPair(title, transfer, excel, tab, width, report);
            }
            if (writeEvidence) Render(host, Path.Combine(output, $"space12-{tab}-{(int)width}.png"),
                dpiVariants: tab == "materials" && width == WideWidth);
        }
        finally { host.Child = null; }
    }

    private static void CheckPair(Panel panel, FrameworkElement left, FrameworkElement right,
        string tab, double width, List<string> report)
    {
        var leftSlot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(left);
        var rightSlot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(right);
        var sameRow = Math.Abs(leftSlot.Top - rightSlot.Top) < Tolerance;
        var name = $"{tab}/{width:0}: {Describe(left)} -> {Describe(right)}";
        if (sameRow)
        {
            var gap = Bounds(right, panel).Left - Bounds(left, panel).Right;
            var expected = left.Margin.Right + right.Margin.Left;
            Require(!(left.Margin.Right > 0 && right.Margin.Left > 0),
                $"{name}: both touching margins are set ({left.Margin.Right}+{right.Margin.Left}); " +
                "the interval between the items is doubled.");
            Require(Math.Abs(gap - expected) <= Tolerance,
                $"{name}: measured gap {gap:0.#} DIP differs from the single margin sum {expected:0.#} DIP.");
            report.Add($"{tab}\t{width:0}\t{Describe(left)}\t{Describe(right)}\trow\t{gap:0.##}\t{expected:0.##}");
        }
        else
        {
            var gap = Bounds(right, panel).Top - Bounds(left, panel).Bottom;
            var expected = left.Margin.Bottom + right.Margin.Top;
            Require(!(left.Margin.Bottom > 0 && right.Margin.Top > 0),
                $"{name}: both vertical margins are set ({left.Margin.Bottom}+{right.Margin.Top}); " +
                "the wrap interval is doubled.");
            Require(gap >= expected - Tolerance,
                $"{name}: wrapped rows overlap or lose their declared clearance ({gap:0.#} versus {expected:0.#} DIP).");
            report.Add($"{tab}\t{width:0}\t{Describe(left)}\t{Describe(right)}\twrap\t{gap:0.##}\t{expected:0.##}");
        }
    }

    private static void Layout(Border host, double width)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            host.Measure(new Size(width, Height));
            host.Arrange(new Rect(0, 0, width, Height));
            host.UpdateLayout();
        }
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    private static string Describe(FrameworkElement element)
    {
        if (!string.IsNullOrEmpty(element.Name)) return element.Name;
        return element switch
        {
            TextBlock text when !string.IsNullOrEmpty(text.Text) => "Text:" + Short(text.Text),
            Button { Content: string content } => "Button:" + Short(content),
            CheckBox { Content: string content } => "Check:" + Short(content),
            _ => element.GetType().Name,
        };
    }

    private static string Short(string value) =>
        value.Length <= 24 ? value : value[..21] + "…";

    private static T Named<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        root.FindName(name) as T ?? throw new InvalidOperationException(name + " was not found.");

    private static void Render(FrameworkElement root, string path, bool dpiVariants)
    {
        var dpiValues = dpiVariants ? new[] { 96, 120, 144 } : new[] { 96 };
        foreach (var dpi in dpiValues)
        {
            var bitmap = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi / 96d)),
                Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi / 96d)),
                dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var target = dpi == 96 ? path : Path.Combine(
                Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + $"-{dpi}.png");
            using var stream = File.Create(target);
            encoder.Save(stream);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
