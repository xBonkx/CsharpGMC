using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using Microsoft.Data.SqlClient;

/// <summary>
/// SPACE-12 acceptance: adjacent toolbar items must not add two touching
/// margins. The compiled CostSummaryPane is measured offline at a wide and a
/// narrow width (the narrow width forces wrapping). Every pair of neighbouring
/// visible toolbar items is checked: on one row the real gap must equal the
/// single trailing/leading margin, and a wrapped pair must keep the shared
/// 4-DIP wrap clearance. The Materials view/sort mode controls are checked
/// explicitly because their old 6-DIP left margin doubled the gap.
/// </summary>
internal static class ToolbarGapChecks
{
    private const double WideWidth = 1000;
    private const double NarrowWidth = 640;
    private const double Height = 760;
    private const double MinWrapGap = 4;
    private const double Tolerance = 0.6;

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "space12"));
        if (writeEvidence) Directory.CreateDirectory(output);

        var report = new List<string> { "tab\twidth\tleft\tright\trow\tgap\texpected" };
        var wideHost = CreateHost(out var widePane);
        try
        {
            Measure(wideHost, widePane, WideWidth, output, writeEvidence, "wide", report);
        }
        finally { wideHost.Child = null; }

        var narrowHost = CreateHost(out var narrowPane);
        try
        {
            Measure(narrowHost, narrowPane, NarrowWidth, output, writeEvidence, "narrow", report);
        }
        finally { narrowHost.Child = null; }

        if (writeEvidence)
            File.WriteAllLines(Path.Combine(output, "space12-toolbar-gaps.txt"), report);

        Console.WriteLine("PASS SPACE-12 toolbar gaps: adjacent cost-toolbar items use one trailing margin, " +
            "the Materials view/sort mode controls no longer add a second left margin, and wrapped rows keep 4 DIP clearance " +
            "at 1000 and 640 DIP.");
        if (writeEvidence) Console.WriteLine("SPACE-12 evidence: " + output);
    }

    private static Border CreateHost(out CostSummaryPane pane)
    {
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = ".",
            InitialCatalog = "GmcSmetaPilot_E2E_Space12",
            IntegratedSecurity = true,
            TrustServerCertificate = true,
        }.ConnectionString;
        pane = new CostSummaryPane(connection, 1, "SPACE-12");
        return new Border { Background = Brushes.White, Child = pane };
    }

    private static void Measure(Border host, CostSummaryPane pane, double width, string output,
        bool writeEvidence, string scope, List<string> report)
    {
        var tabs = Named<TabControl>(pane, "CostTabs");
        var tabNames = new[] { "materials", "smr", "summary", "totals" };
        for (var index = 0; index < tabs.Items.Count; index++)
        {
            tabs.SelectedIndex = index;
            Layout(host, width);
            var tab = (TabItem)tabs.Items[index];
            var content = (FrameworkElement)tab.Content;
            var panels = Descendants<WrapPanel>(content)
                .Where(panel => panel.Visibility == Visibility.Visible)
                .Where(panel => panel.Children.OfType<FrameworkElement>()
                    .Count(child => child.Visibility == Visibility.Visible) >= 2)
                .Where(panel => panel.Children.OfType<FrameworkElement>()
                    .Any(child => child is ButtonBase or ComboBox or TextBox))
                .ToArray();
            Require(panels.Length > 0 || index == 3,
                $"{scope}: tab {tab.Header} has no toolbar WrapPanel.");
            foreach (var panel in panels)
            {
                var items = panel.Children.OfType<FrameworkElement>()
                    .Where(child => child.Visibility == Visibility.Visible).ToArray();
                for (var i = 0; i + 1 < items.Length; i++)
                    CheckPair(panel, items[i], items[i + 1], tabNames[index], width, scope, report);
            }

            CheckNamedTab(index, pane, tabNames[index], width, scope, report);
            if (writeEvidence && (index < 2 || width == WideWidth))
            {
                var name = $"space12-{tabNames[index]}-{(int)width}";
                Render(host, Path.Combine(output, name + ".png"),
                    dpiVariants: index == 0);
            }
        }
    }

    private static void CheckNamedTab(int index, CostSummaryPane pane, string tab, double width,
        string scope, List<string> report)
    {
        if (index == 0)
        {
            var view = Named<ComboBox>(pane, "CostViewMode");
            var sort = Named<ComboBox>(pane, "CostSortMode");
            Require(view.Margin.Left == 0 && sort.Margin.Left == 0,
                $"{scope}: Materials view/sort mode still carry a left margin " +
                $"({view.Margin.Left}/{sort.Margin.Left}); the gap before them would double.");
            Require(GapBefore(pane, view) <= 6 + Tolerance,
                $"{scope}: gap before the Materials view mode is {GapBefore(pane, view):0.#} DIP instead of one 6-DIP gap.");
            Require(GapBefore(pane, sort) <= 6 + Tolerance,
                $"{scope}: gap before the Materials sort mode is {GapBefore(pane, sort):0.#} DIP instead of one 6-DIP gap.");
            report.Add($"{tab}\t{width:0}\t-\tCostViewMode\tmargin-left\t0\t0");
            report.Add($"{tab}\t{width:0}\t-\tCostSortMode\tmargin-left\t0\t0");
        }
        else if (index == 1)
        {
            var add = Named<Button>(pane, "ExpenseAddButton");
            var delete = Named<Button>(pane, "ExpenseDeleteButton");
            Require(add.Margin.Left == 0 && delete.Margin.Left == 0,
                $"{scope}: SMR expense buttons still carry a left margin " +
                $"({add.Margin.Left}/{delete.Margin.Left}); adjacent buttons would double the gap.");
            Require(GapBetween(pane, add, delete) <= 6 + Tolerance,
                $"{scope}: gap between the SMR expense buttons is {GapBetween(pane, add, delete):0.#} DIP instead of one 6-DIP gap.");
            report.Add($"{tab}\t{width:0}\tExpenseAddButton\tExpenseDeleteButton\tmargin-left\t0\t0");
        }
        else if (index == 2)
        {
            var excel = Named<Button>(pane, "SummaryExcelButton");
            var markup = Named<Button>(pane, "MarkupButton");
            Require(excel.Margin.Left == 0 && markup.Margin.Left == 0,
                $"{scope}: Summary action buttons still carry a left margin " +
                $"({excel.Margin.Left}/{markup.Margin.Left}); the filter label and buttons would double the gap.");
            Require(GapBetween(pane, excel, markup) <= 6 + Tolerance,
                $"{scope}: gap between the Summary action buttons is {GapBetween(pane, excel, markup):0.#} DIP instead of one 6-DIP gap.");
            report.Add($"{tab}\t{width:0}\tSummaryExcelButton\tMarkupButton\tmargin-left\t0\t0");
        }
    }

    private static void CheckPair(WrapPanel panel, FrameworkElement left, FrameworkElement right,
        string tab, double width, string scope, List<string> report)
    {
        var leftSlot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(left);
        var rightSlot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(right);
        var sameRow = Math.Abs(leftSlot.Top - rightSlot.Top) < Tolerance;
        var name = $"{scope}: {tab} {Describe(left)} -> {Describe(right)}";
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
            Require(gap >= MinWrapGap - Tolerance,
                $"{name}: wrapped rows are {gap:0.#} DIP apart; the shared wrap clearance is {MinWrapGap:0.#} DIP.");
            report.Add($"{tab}\t{width:0}\t{Describe(left)}\t{Describe(right)}\twrap\t{gap:0.##}\t{expected:0.##}");
        }
    }

    private static double GapBefore(FrameworkElement root, FrameworkElement target)
    {
        var panel = Ancestors<WrapPanel>(target).FirstOrDefault();
        if (panel is null) return 0;
        var items = panel.Children.OfType<FrameworkElement>()
            .Where(child => child.Visibility == Visibility.Visible).ToArray();
        var index = Array.IndexOf(items, target);
        if (index <= 0) return 0;
        var previous = items[index - 1];
        return Bounds(target, panel).Left - Bounds(previous, panel).Right;
    }

    private static double GapBetween(FrameworkElement root, FrameworkElement left, FrameworkElement right)
    {
        var panel = Ancestors<WrapPanel>(left).FirstOrDefault();
        if (panel is null) return 0;
        return Bounds(right, panel).Left - Bounds(left, panel).Right;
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

    private static IEnumerable<T> Ancestors<T>(DependencyObject root) where T : DependencyObject
    {
        for (DependencyObject? current = VisualTreeHelper.GetParent(root); current is not null;
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is T match) yield return match;
        }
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
