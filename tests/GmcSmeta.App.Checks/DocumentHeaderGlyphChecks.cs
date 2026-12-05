using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using GmcSmeta.App;

/// <summary>Source document tabs with production resources, without their SQL-backed owner.</summary>
internal static class DocumentHeaderGlyphChecks
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Run(string output)
    {
        Require(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1", "Isolated desktop required.");
        Directory.CreateDirectory(output);
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(System.IO.Path.Combine(repository.FullName, "GmcSmeta.slnx"))) repository = repository.Parent;
        Require(repository is not null, "Repository missing.");
        var source = XDocument.Load(System.IO.Path.Combine(repository!.FullName, "src/GmcSmeta.App/EstimateView.xaml"));
        var expected = new Dictionary<string, (string Glyph, string Handler)>
        {
            ["EstimateModeTab"] = ("List", "ViewMode_Checked"),
            ["MaterialsModeTab"] = ("Materials", "ViewMode_Checked"),
            ["ContractEstimateTab"] = ("List", "ContractEstimate_Checked"),
            ["ContractCostsTab"] = ("Calculator", "ContractCosts_Checked"),
            ["ContractProcurementTab"] = ("Download", "ContractProcurement_Checked"),
            ["ContractShipmentsTab"] = ("Upload", "ContractShipments_Checked"),
            ["ContractActsTab"] = ("File", "ContractActs_Checked")
        };
        var metrics = new List<object>();
        double actualDpi = 0;
        foreach (var group in new[] { "KpDocumentTabs", "ContractDocumentTabs" })
        {
            var origin = source.Descendants(W + "StackPanel").Single(e => (string?)e.Attribute(X + "Name") == group);
            var container = new XElement(W + "StackPanel", new XAttribute("Orientation", "Horizontal"),
                new XAttribute(XNamespace.Xmlns + "x", X.NamespaceName));
            var assembly = typeof(EstimateView).Assembly.GetName().Name;
            container.Add(new XElement(W + "StackPanel.Resources", new XElement(W + "ResourceDictionary",
                new XElement(W + "ResourceDictionary.MergedDictionaries", new XElement(W + "ResourceDictionary",
                    new XAttribute("Source", $"pack://application:,,,/{assembly};component/EstimateViewResources.xaml"))))));
            container.Add(new XElement(W + "TextBlock", new XAttribute(X + "Name", "TitleText"),
                new XAttribute("Visibility", "Collapsed"), new XAttribute("ToolTip", "Синтетический договор — полное название")));
            foreach (var element in origin.Elements(W + "RadioButton"))
            {
                var name = (string)element.Attribute(X + "Name")!;
                if (expected.TryGetValue(name, out var specification))
                {
                    Require((string?)element.Attribute("Checked") == specification.Handler, "Original selection command changed: " + name);
                    Require((string?)element.Attribute("ContentTemplate") == "{StaticResource IconLabel" + specification.Glyph + "}", "Wrong icon template: " + name);
                }
                var copy = new XElement(element);
                copy.Attribute("Checked")?.Remove();
                container.Add(copy);
            }
            var tabs = (StackPanel)XamlReader.Parse(container.ToString());
            var scroller = new ScrollViewer { Content = tabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalAlignment = VerticalAlignment.Top };
            var host = new Window { Content = scroller, Width = 1100, Height = 150, Background = Brushes.White,
                FontFamily = (FontFamily)Application.Current.FindResource("UiFontFamily"),
                UseLayoutRounding = true, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
            try
            {
                host.Show(); host.UpdateLayout();
                actualDpi = VisualTreeHelper.GetDpi(tabs).PixelsPerInchX;
                var buttons = tabs.Children.OfType<RadioButton>().ToArray();
                foreach (var width in new[] { 520d, 1100d })
                foreach (var font in new[] { 13.3333333333, 16d, 20d })
                {
                    host.Width = width;
                    foreach (var button in buttons) button.FontSize = font;
                    host.UpdateLayout();
                    foreach (var button in buttons.Where(b => expected.ContainsKey(b.Name)))
                    foreach (var state in new[] { "normal", "selected", "disabled" })
                    {
                        foreach (var other in buttons) { other.IsEnabled = true; other.IsChecked = false; }
                        if (state == "selected")
                        {
                            var count = 0;
                            RoutedEventHandler changed = (_, _) => count++;
                            button.Checked += changed;
                            var peer = new RadioButtonAutomationPeer(button);
                            ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)!).Select();
                            button.Checked -= changed;
                            Require(count == 1 && button.IsChecked == true && buttons.Count(b => b.IsChecked == true) == 1,
                                "Accessible selection must route once and remain exclusive: " + button.Name);
                        }
                        if (state == "disabled") button.IsEnabled = false;
                        button.BringIntoView(); host.UpdateLayout();
                        var viewport = Below(button).OfType<Viewbox>().Single();
                        var path = Below(viewport).OfType<System.Windows.Shapes.Path>().Single();
                        var caption = Below(button).OfType<TextBlock>().Single();
                        var glyph = expected[button.Name].Glyph;
                        Require(button.Focusable && KeyboardNavigation.GetIsTabStop(button), "Keyboard access disabled: " + button.Name);
                        if (source.Descendants(W + "RadioButton").Single(e => (string?)e.Attribute(X + "Name") == button.Name).Attribute("ToolTip") is not null)
                            Require(button.ToolTip is string tip && !string.IsNullOrWhiteSpace(tip), "Original tooltip did not resolve: " + button.Name);
                        Require(path.Data.ToString() == ((Geometry)Application.Current.FindResource("Glyph" + glyph)).ToString(), "Wrong glyph: " + button.Name);
                        Require(viewport.ActualWidth == 18 && viewport.ActualHeight == 18 && viewport.Stretch == Stretch.Uniform &&
                            viewport.Child is Canvas { Width: 24, Height: 24 } && !viewport.IsHitTestVisible, "Invalid icon viewport: " + button.Name);
                        Require(path.StrokeThickness == 1.9 && path.Stretch == Stretch.None && path.StrokeStartLineCap == PenLineCap.Round &&
                            path.StrokeEndLineCap == PenLineCap.Round && path.StrokeLineJoin == PenLineJoin.Round, "Invalid SVG stroke: " + button.Name);
                        Require(path.Stroke is SolidColorBrush ink && button.Foreground is SolidColorBrush foreground && ink.Color == foreground.Color,
                            "Glyph does not follow tab state: " + button.Name);
                        if (state == "selected") Require(((SolidColorBrush)path.Stroke).Color == Colors.White, "Selected icon must be white.");
                        var a = viewport.TransformToAncestor(button).TransformBounds(new Rect(viewport.RenderSize));
                        var b = caption.TransformToAncestor(button).TransformBounds(new Rect(caption.RenderSize));
                        // QPushButton[tab] of the Python application: 16-DIP icon, 4 DIP, caption (measured size hint).
                        Require(Math.Abs(b.Left - a.Right - 4) <= .1, "Icon/caption gap is not 4 DIP.");
                        Require(a.Left >= 0 && a.Right <= button.ActualWidth && a.Top >= 0 && a.Bottom <= button.ActualHeight, "Icon clipped by tab.");
                        Require(Math.Abs(a.Top + a.Height / 2 - b.Top - b.Height / 2) <= 1, "Caption/icon centers differ.");
                        metrics.Add(new { group, tab = button.Name, glyph, state, font, width, glyphSize = 18, gap = b.Left - a.Right,
                            color = ((SolidColorBrush)path.Stroke).Color.ToString(), hitWidth = button.ActualWidth, hitHeight = button.ActualHeight,
                            horizontalOffset = scroller.HorizontalOffset });
                        Capture(scroller, output, $"{button.Name}-{state}-{width}-{font:F2}");
                    }
                }
            }
            finally { host.Close(); }
        }
        File.WriteAllText(System.IO.Path.Combine(output, "metrics.json"), JsonSerializer.Serialize(new
            { actualWindowsDpi = actualDpi, rasterDpis = new[] { 96, 120, 144 }, measurements = metrics }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("PASS HDR-10/11/12: seven tab icons, original handlers, 18-DIP canvas/gap/stroke, normal/selected/disabled, accessible selection, 126 state/layout cases; no SQL.");
    }

    private static void Capture(FrameworkElement element, string output, string name)
    {
        var size = new Size(element.ActualWidth, Math.Min(element.ActualHeight, 100));
        var scene = new DrawingVisual();
        using (var dc = scene.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(size));
            dc.DrawRectangle(new VisualBrush(element) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size), Stretch = Stretch.Fill }, null, new Rect(size));
        }
        foreach (var dpi in new[] { 96, 120, 144 })
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi / 96), (int)Math.Ceiling(size.Height * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(scene);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(System.IO.Path.Combine(output, name + "-" + dpi + ".png")); encoder.Save(stream);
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
