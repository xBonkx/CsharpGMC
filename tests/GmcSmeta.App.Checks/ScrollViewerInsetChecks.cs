using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using Microsoft.Data.SqlClient;

/// <summary>
/// SPACE-10 acceptance: a ScrollViewer must not add a second inset on top of
/// its inner container. The compiled KS requisites window is measured offline
/// at its default and minimum width: the ScrollViewer keeps Padding=0, the
/// default ScrollContentPresenter adds no extra margin, and the single
/// LayoutFormScrollInset belongs to the fields StackPanel. The footer stays
/// outside the scroll host.
/// </summary>
internal static class ScrollViewerInsetChecks
{
    private const double DefaultWidth = 780;
    private const double NarrowWidth = 650;
    private const double Height = 700;
    private const double Tolerance = 0.6;

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "space10"));
        if (writeEvidence) Directory.CreateDirectory(output);
        var report = new List<string> { "scope\twidth\titem\tleft\ttop\tpadding\tmargin" };

        foreach (var (width, scope) in new[] { (DefaultWidth, "wide"), (NarrowWidth, "narrow") })
        {
            var window = CreateWindow();
            var content = (FrameworkElement)window.Content;
            var fields = Named<StackPanel>(window, "RequisitesFields");
            var footer = Named<Grid>(window, "RequisitesFooter");
            window.Content = null;
            var host = new Border { Background = Brushes.White, Child = content };
            try
            {
                Layout(host, width);
                var scroll = Ancestors<ScrollViewer>(fields).FirstOrDefault()
                    ?? throw new InvalidOperationException("RequisitesFields is not inside a ScrollViewer.");
                scroll.ApplyTemplate();
                var presenter = Descendants<ScrollContentPresenter>(scroll).FirstOrDefault()
                    ?? throw new InvalidOperationException("ScrollContentPresenter was not found.");
                var inset = (Thickness)fields.FindResource("LayoutFormScrollInset");

                Require(scroll.Padding == new Thickness(0),
                    $"{scope}: ScrollViewer Padding is {scroll.Padding}, expected 0.");
                Require(scroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled,
                    $"{scope}: horizontal scrolling is {scroll.HorizontalScrollBarVisibility}, expected Disabled.");
                Require(presenter.Margin == new Thickness(0),
                    $"{scope}: ScrollContentPresenter Margin is {presenter.Margin}, expected 0.");
                Require(fields.Margin == inset,
                    $"{scope}: fields margin is {fields.Margin}, expected LayoutFormScrollInset {inset}.");
                Require(!Ancestors<ScrollViewer>(footer).Any(),
                    $"{scope}: the footer must stay outside the scroll host.");
                var bounds = Bounds(fields, scroll);
                Require(Math.Abs(bounds.Left - inset.Left) <= Tolerance,
                    $"{scope}: content left offset is {bounds.Left:0.#} DIP, expected one {inset.Left:0.#}-DIP inset.");
                Require(Math.Abs(bounds.Top - inset.Top) <= Tolerance,
                    $"{scope}: content top offset is {bounds.Top:0.#} DIP, expected one {inset.Top:0.#}-DIP inset.");
                Require(bounds.Left < inset.Left * 2,
                    $"{scope}: content left offset {bounds.Left:0.#} DIP doubles the {inset.Left:0.#}-DIP inset.");

                report.Add($"{scope}\t{width:0}\tScrollViewer\t0\t0\t{scroll.Padding}\t{scroll.Margin}");
                report.Add($"{scope}\t{width:0}\tScrollContentPresenter\t0\t0\t-\t{presenter.Margin}");
                report.Add($"{scope}\t{width:0}\tRequisitesFields\t{bounds.Left:0.##}\t{bounds.Top:0.##}\t{fields.Margin}\t");

                if (writeEvidence)
                    Render(host, Path.Combine(output, $"space10-requisites-{(int)width}.png"),
                        dpiVariants: width == DefaultWidth);
            }
            finally
            {
                host.Child = null;
            }
        }

        if (writeEvidence)
            File.WriteAllLines(Path.Combine(output, "space10-scrollviewer.txt"), report);

        Console.WriteLine("PASS SPACE-10 scroll inset: ScrollViewer Padding=0, ScrollContentPresenter adds no " +
            "second inset, the fields StackPanel owns the single 12-DIP inset and the footer stays outside " +
            "at 780 and 650 DIP.");
        if (writeEvidence) Console.WriteLine("SPACE-10 evidence: " + output);
    }

    private static KsRequisitesWindow CreateWindow()
    {
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = ".",
            InitialCatalog = "GmcSmetaPilot_E2E_Space10",
            IntegratedSecurity = true,
            TrustServerCertificate = true,
        }.ConnectionString;
        return new KsRequisitesWindow(connection, 1);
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

    private static T Named<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        root.FindName(name) as T ?? throw new InvalidOperationException(name + " was not found.");

    private static IEnumerable<T> Ancestors<T>(DependencyObject element) where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(element);
             parent is not null;
             parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is T match) yield return match;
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
