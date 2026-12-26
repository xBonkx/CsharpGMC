using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Xml.Linq;
using GmcSmeta.App;

/// <summary>Compiled toolbar visuals with no EstimateView owner and no SQL startup.</summary>
internal static class ToolbarIconChecks
{
    private static readonly List<object> Metrics = new();
    private static double ActualWindowsDpi;
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Run(string output)
    {
        Require(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1", "Isolated desktop required.");
        Directory.CreateDirectory(output);
        TableColumnMenu.TestProfileDirectory = System.IO.Path.Combine(System.IO.Path.GetFullPath(output), "profiles");
        var assembly = typeof(EstimateView).Assembly.GetName().Name;
        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri($"pack://application:,,,/{assembly};component/EstimateViewResources.xaml") });
        CheckPanel(new EstimateMaterialsPanel(), "materials", output);
        CheckPanel(new EstimateSummaryPanel(), "summary", output);
        Reports(output);
        Header(output);
        File.WriteAllText(System.IO.Path.Combine(output, "metrics.json"), JsonSerializer.Serialize(new
        {
            windowsDpi = ActualWindowsDpi, rasterDpis = new[] { 96, 120, 144 }, measurements = Metrics
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("PASS ICON-06/08/14: compiled materials/summary toolbar glyphs, auxiliary exceptions, report export buttons, original header viewports; no SQL.");
    }

    private static void CheckPanel(Grid panel, string name, string output)
    {
        var host = Host(panel, 1366, 480);
        try
        {
            // These controls are exposed by the owning view when filters are available.
            // Exercise that toolbar state without attaching an EstimateView/SQL owner.
            foreach (var controlName in new[] { "MaterialsNoCostToggle", "MaterialsNoPriceToggle", "MaterialsResetViewButton", "SummaryResetViewButton" })
                if (panel.FindName(controlName) is ButtonBase action) action.Visibility = Visibility.Visible;
            host.Show();
            ActualWindowsDpi = VisualTreeHelper.GetDpi(panel).PixelsPerInchX;
            foreach (var font in new[] { 13.3333333333, 16d, 20d })
            foreach (var width in new[] { 760d, 1000d, 1366d })
            {
                host.Width = width;
                host.FontSize = font;
                host.UpdateLayout();
                var count = 0;
                foreach (var button in Below(panel).OfType<ButtonBase>().Where(b => b.IsVisible))
                foreach (var viewport in Below(button).OfType<Viewbox>().Where(v => v.IsVisible))
                {
                    // Button descendants are counted only once, by their nearest button.
                    if (AncestorButton(viewport) != button) continue;
                    var clear = button.Name.StartsWith("Clear", StringComparison.Ordinal);
                    var disclosure = Below(viewport).OfType<System.Windows.Shapes.Path>().Any(p =>
                        p.Data == Application.Current.FindResource("GlyphChevronDown"));
                    var expected = clear ? 14 : disclosure ? 12 : 18;
                    Require(viewport.ActualWidth == expected && viewport.ActualHeight == expected,
                        $"{name}/{button.Name}: glyph {viewport.ActualWidth}×{viewport.ActualHeight}, expected {expected}");
                    Require(viewport.Stretch == Stretch.Uniform && viewport.Child is Canvas { Width: 24, Height: 24 }, "Invalid SVG viewport.");
                    if (expected == 18)
                    {
                        Require(!viewport.IsHitTestVisible && viewport.Style == Application.Current.FindResource("SvgGlyphViewbox"),
                            "Primary glyph must use the shared noninteractive component: " + button.Name);
                        CheckHitTarget(button, viewport);
                    }
                    Require(button.ActualHeight >= 28 && button.ActualWidth > viewport.ActualWidth, "Glyph shrank hit target: " + button.Name);
                    foreach (var path in Below(viewport).OfType<System.Windows.Shapes.Path>())
                        Require(path.StrokeThickness == 1.9 && path.Stretch == Stretch.None, "SVG stroke/stretch changed.");
                    if (expected == 18) count++;
                    Metrics.Add(new { panel = name, button = button.Name, font, width, glyph = expected,
                        hitWidth = button.ActualWidth, hitHeight = button.ActualHeight });
                }
                Require(count >= (name == "materials" ? 8 : 6), "Missing primary toolbar glyphs: " + name + "/" + count);
                Capture(panel, output, $"{name}-{width}-{font:F2}", maxHeight: 240);
            }
        }
        finally { host.Close(); }
    }

    private static void CheckHitTarget(FrameworkElement control, Viewbox viewport, bool centered = false)
    {
        Require(control.ActualHeight >= 30 && control.ActualWidth >= 30,
            "Expected an approximately 32 DIP hit target: " + control.Name);
        var glyph = viewport.TransformToAncestor(control).TransformBounds(new Rect(viewport.RenderSize));
        var center = new Point(glyph.X + glyph.Width / 2, glyph.Y + glyph.Height / 2);
        var padding = new Point(center.X, glyph.Top / 2);
        Require(glyph.Top > 0 && !glyph.Contains(padding), "Missing padding above glyph: " + control.Name);
        foreach (var point in control.IsEnabled ? new[] { center, padding } : Array.Empty<Point>())
        {
            var hit = control.InputHitTest(point);
            Require(hit is DependencyObject && hit is not System.Windows.Shapes.Path,
                "Expected control chrome or content to receive input: " + control.Name);
        }
        if (centered)
            Require(Math.Abs(center.X - control.ActualWidth / 2) <= 1 &&
                Math.Abs(center.Y - control.ActualHeight / 2) <= 1,
                "Icon-only action is off center: " + control.Name);
    }

    private static void Reports(string output)
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(System.IO.Path.Combine(repository.FullName, "GmcSmeta.slnx"))) repository = repository.Parent;
        Require(repository is not null, "Repository missing.");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        // KS-3 now uses the shared group report surface; the removed standalone
        // KS-3 Window has no export button to audit.
        foreach (var file in new[] { "KsGroupReportWindow.xaml" })
        {
            var source = XDocument.Load(System.IO.Path.Combine(repository!.FullName, "src/GmcSmeta.App", file));
            var copies = source.Descendants(W + "Button").Where(b => ((string?)b.Attribute("ContentTemplate"))?.Contains("IconLabel") == true).ToArray();
            Require(copies.Length == 1, "Report action inventory changed: " + file);
            foreach (var sourceButton in copies)
            {
                var copy = new XElement(sourceButton);
                copy.Attribute("Click")?.Remove();
                // Popup commands/SQL handlers do not participate in the button's glyph layout.
                copy.Elements(W + "Button.ContextMenu").Remove();
                copy.SetAttributeValue(XNamespace.Xmlns + "x", X.NamespaceName);
                var caption = (string)copy.Attribute("Content")!;
                Require(!caption.Any(c => "↓↑↻↗↙✕✖✓✔📥📤".Contains(c)), "Duplicate caption glyph: " + file);
                var button = (Button)XamlReader.Parse(copy.ToString());
                button.IsEnabled = true;
                buttons.Children.Add(button);
            }
        }
        var host = Host(buttons, 740, 100);
        try
        {
            host.Show(); host.UpdateLayout();
            foreach (var button in buttons.Children.OfType<Button>())
            {
                Require(Below(button).OfType<Viewbox>().Count() == 1 && Below(button).OfType<System.Windows.Shapes.Path>().Count() == 1,
                    "Report export must have exactly one glyph.");
                var caption = Below(button).OfType<TextBlock>().Single();
                Require(caption.Text == (string)button.Content, "Report caption changed.");
                Metrics.Add(new { reportCaption = caption.Text, glyphCount = 1, height = button.ActualHeight });
            }
            Capture(buttons, output, "report-exports");
            foreach (var button in buttons.Children.OfType<Button>()) button.IsEnabled = false;
            host.UpdateLayout(); Capture(buttons, output, "report-exports-disabled");
        }
        finally { host.Close(); }
    }

    private static void Header(string output)
    {
        var shell = new MainWindow();
        var content = (FrameworkElement)shell.Content;
        shell.Content = null; // Never load MainWindow and its SQL startup.
        content.IsEnabled = true;
        ((FrameworkElement)shell.FindName("RootLayout")).IsEnabled = true;
        var host = Host(content, 1000, 620);
        host.Resources = shell.Resources;
        try
        {
            host.Show(); host.UpdateLayout();
            foreach (var (name, expected) in new[] { ("SidebarBrandButton", 28d), ("MainMenuItem", 20d), ("SidebarCollapseButton", 18d) })
            {
                var control = (FrameworkElement)shell.FindName(name);
                var viewport = Below(control).OfType<Viewbox>().Single();
                Require(viewport.ActualWidth == expected && viewport.ActualHeight == expected && viewport.Child is Canvas { Width: 24, Height: 24 },
                    "Original header viewport changed: " + name);
                if (name != "SidebarBrandButton") CheckHitTarget(control, viewport, centered: true);
                Metrics.Add(new { header = name, glyph = expected, controlWidth = control.ActualWidth, controlHeight = control.ActualHeight });
            }
            Capture((FrameworkElement)shell.FindName("Sidebar"), output, "header", maxHeight: 100);
        }
        finally { host.Close(); shell.Close(); }
    }

    private static Window Host(FrameworkElement content, double width, double height) => new()
    {
        Content = content, Width = width, Height = height, Background = Brushes.White,
        FontFamily = (FontFamily)Application.Current.FindResource("UiFontFamily"),
        FontSize = (double)Application.Current.FindResource("UiBodySize"), UseLayoutRounding = true,
        ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000
    };
    private static ButtonBase? AncestorButton(DependencyObject child)
    {
        for (var parent = VisualTreeHelper.GetParent(child); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ButtonBase button) return button;
        return null;
    }
    private static void Capture(FrameworkElement element, string output, string name, double maxHeight = double.PositiveInfinity)
    {
        var size = new Size(element.ActualWidth, Math.Min(element.ActualHeight, maxHeight));
        // Render local coordinates: a mounted element's layout offset must not crop its lower edge.
        var scene = new DrawingVisual();
        using (var dc = scene.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(size));
            dc.DrawRectangle(new VisualBrush(element) { ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(size), Stretch = Stretch.Fill }, null, new Rect(size));
        }
        foreach (var dpi in new[] { 96, 120, 144 })
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi / 96),
                (int)Math.Ceiling(size.Height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(scene);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(System.IO.Path.Combine(output, $"{name}-{dpi}.png")); encoder.Save(stream);
        }
    }
    private static IEnumerable<DependencyObject> Below(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var nested in Below(child)) yield return nested;
        }
    }
    private static void Require(bool ok, string error) { if (!ok) throw new Exception(error); }
}
