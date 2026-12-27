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
            if(tab=="materials")CheckMaterialsPreviewGeometry(host,pane,width);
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

    // The compiled Materials panel must retain the exact baseline footprint at
    // both supported widths, including a much longer native payment amount.
    // These are layout-only probes; the live cross-tab test separately verifies
    // the actual protected PaintMaterialsContractPreview+financial write route.
    private static void CheckMaterialsPreviewGeometry(Border host,Grid pane,double width)
    {
        var grid=Named<DataGrid>(pane,"MaterialsGrid");
        var preview=Named<TextBlock>(pane,"MatContractPreview");
        var slot=Named<Canvas>(pane,"MatContractPreviewSlot");
        var footer=pane.Children.OfType<UniformGrid>().Single();
        var baselineGrid=Bounds(grid,pane);var baselineFooter=Bounds(footer,pane);
        var font=preview.FontSize;
        var baselineWidths=grid.Columns.Select(c=>c.ActualWidth).ToArray();
        Require(preview.Visibility==Visibility.Collapsed&&slot.ActualHeight>=20&&slot.ActualHeight<=36&&slot.ActualWidth>0,
            "Materials must reserve only two caption lines when there is no provisional amount.");
        static bool Same(Rect a,Rect b)=>Math.Abs(a.X-b.X)<=Tolerance&&Math.Abs(a.Y-b.Y)<=Tolerance&&
            Math.Abs(a.Width-b.Width)<=Tolerance&&Math.Abs(a.Height-b.Height)<=Tolerance;
        foreach(var text in new[]{
            "По договору к оплате: 12 345 678,90 ₽ · предварительно",
            "По договору к оплате: 999 999 999 999 999,99 ₽ · предварительно"})
        {
            preview.Text=text;preview.ToolTip=text;preview.Visibility=Visibility.Visible;Layout(host,width);
            var formed=Bounds(preview,slot);
            Require(Same(Bounds(grid,pane),baselineGrid)&&Same(Bounds(footer,pane),baselineFooter)&&
                grid.Columns.Select(c=>c.ActualWidth).Zip(baselineWidths).All(p=>Math.Abs(p.First-p.Second)<=Tolerance),
                "Provisional Materials tile displaced the grid or changed column widths.");
            Require(preview.Text==text&&Equals(preview.ToolTip,text)&&preview.FontSize==font&&preview.TextTrimming==TextTrimming.CharacterEllipsis&&
                formed.Width>0&&formed.Height>0&&
                formed.Left>=-Tolerance&&formed.Top>=-Tolerance&&formed.Right<=slot.ActualWidth+Tolerance&&formed.Bottom<=slot.ActualHeight+Tolerance,
                "The Materials preview must fit without font scaling, preserving full overflow text in its tooltip.");
        }
        preview.Visibility=Visibility.Collapsed;preview.Text="";preview.ToolTip=null;Layout(host,width);
        Require(Same(Bounds(grid,pane),baselineGrid)&&Same(Bounds(footer,pane),baselineFooter),
            "Clearing provisional Materials text changed the original grid footprint.");
        Console.WriteLine($"PASS MATERIALS_PREVIEW_GEOMETRY width={width:F0} grid_height={baselineGrid.Height:F2} footer_height={baselineFooter.Height:F2} slot_height={slot.ActualHeight:F2} columns_stable=true");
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
