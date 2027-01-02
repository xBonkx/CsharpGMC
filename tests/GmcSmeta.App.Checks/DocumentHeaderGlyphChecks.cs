using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using GmcSmeta.App;
using GmcSmeta.App.Checks;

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
            container.Add(DocumentResources("StackPanel"));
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
                    foreach (var button in buttons)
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
                        CheckTabChrome(button, state);
                        if (!expected.ContainsKey(button.Name))
                        {
                            Capture(scroller, output, $"{button.Name}-{state}-{width}-{font:F2}");
                            continue;
                        }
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
                var first = buttons[0];
                first.IsEnabled = true;
                first.IsChecked = true;
                CheckKeyboardFocus(host, first, output, group + "-keyboard-focus");
            }
            finally { host.Close(); }
        }
        CheckHeaderTools(source, output);
        CheckSharedGlyphHosts(output);
        File.WriteAllText(System.IO.Path.Combine(output, "metrics.json"), JsonSerializer.Serialize(new
            { actualWindowsDpi = actualDpi, rasterDpis = new[] { 96, 120, 144 }, measurements = metrics }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("PASS HDR-10/11/12: seven tab icons, original handlers, 18-DIP canvas/gap/stroke, normal/selected/disabled, accessible selection, 126 glyph cases, 162 tab chrome cases, header tools and six shared glyph hosts; no SQL.");
    }

    private static XElement DocumentResources(string parent)
    {
        var assembly = typeof(EstimateView).Assembly.GetName().Name;
        return new XElement(W + (parent + ".Resources"), new XElement(W + "ResourceDictionary",
            new XElement(W + "ResourceDictionary.MergedDictionaries", new XElement(W + "ResourceDictionary",
                new XAttribute("Source", $"pack://application:,,,/{assembly};component/EstimateViewResources.xaml")))));
    }

    private static void CheckHeaderTools(XDocument source, string output)
    {
        var editSource = source.Descendants(W + "Button").Single(e => (string?)e.Attribute(X + "Name") == "EditTitleButton");
        var titleRow = new XElement(editSource.Parent!);
        titleRow.Elements(W + "Button").Single().Attribute("Click")!.Remove();
        var container = new XElement(W + "StackPanel", new XAttribute(XNamespace.Xmlns + "x", X.NamespaceName),
            DocumentResources("StackPanel"), titleRow);
        foreach (var (name, handler) in new[] { ("TransferRatesButton", "TransferRates_Click"), ("MoreActionsButton", "MoreActions_Click") })
        {
            var tool = new XElement(source.Descendants(W + "Button").Single(e => (string?)e.Attribute(X + "Name") == name));
            Require((string?)tool.Attribute("Click") == handler, "Wrong command: " + name);
            tool.Attribute("Click")!.Remove();
            tool.Attribute("Visibility")?.Remove();
            tool.SetAttributeValue("HorizontalAlignment", "Left");
            container.Add(tool);
        }
        var content = (StackPanel)XamlReader.Parse(container.ToString());
        var host = new Window { Content = content, Width = 420, Height = 180, Background = Brushes.White,
            FontFamily = (FontFamily)Application.Current.FindResource("UiFontFamily"),
            FontSize = (double)Application.Current.FindResource("UiBodySize"),
            UseLayoutRounding = true, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        try
        {
            host.Show();
            var edit = (Button)content.FindName("EditTitleButton");
            var title = (TextBlock)content.FindName("TitleText");
            Require((string?)editSource.Attribute("Click") == "EditTitle_Click" &&
                edit.Focusable && KeyboardNavigation.GetIsTabStop(edit) && edit.FocusVisualStyle is not null &&
                edit.ToolTip is string, "Title button should retain command, focus and tooltip.");
            foreach (var width in new[] { 420d, 920d })
            foreach (var longTitle in new[] { false, true })
            {
                host.Width = width;
                title.Text = longTitle ? string.Concat(Enumerable.Repeat("Название договора ", 12)) : "Смета 1";
                host.UpdateLayout();
                var row = (DockPanel)edit.Parent;
                var titleEnd = title.TranslatePoint(new Point(title.ActualWidth, 0), row).X;
                var editStart = edit.TranslatePoint(new Point(), row).X;
                Require(Math.Abs(editStart - titleEnd - 4) <= 1 && editStart + edit.ActualWidth <= row.ActualWidth + 1,
                    "Title and edit button must fit their row with a 4 DIP gap.");
                Require(title.TextTrimming == TextTrimming.CharacterEllipsis && title.ToolTip is string,
                    "Title must keep its full text in the tooltip.");
                var chrome = Below(edit).OfType<Border>().First();
                Require(chrome.Background is SolidColorBrush fill && fill.Color.A == 0 &&
                    chrome.BorderBrush is SolidColorBrush border && border.Color.A == 0, "Edit button should be transparent.");
                CheckToolGlyph(edit, "Edit");
                ControlVisualStates.Force(edit, "IsMouseOverPropertyKey", true);
                host.UpdateLayout();
                Require(chrome.Background is SolidColorBrush hover && hover.Color.A == 255, "Edit button should respond to hover.");
                ControlVisualStates.Force(edit, "IsMouseOverPropertyKey", false);
                host.UpdateLayout();
                Require(chrome.Background is SolidColorBrush reset && reset.Color.A == 0, "Edit button hover did not reset.");
                Capture(content, output, $"title-{width}-{longTitle}");
            }

            CheckKeyboardFocus(host, edit, output, "title-keyboard-focus");
            foreach (var (name, glyph) in new[] { ("TransferRatesButton", "Copy"), ("MoreActionsButton", "More") })
            {
                var button = (Button)content.FindName(name);
                foreach (var state in new[] { "normal", "hover", "disabled" })
                {
                    button.IsEnabled = state != "disabled";
                    ControlVisualStates.Force(button, "IsMouseOverPropertyKey", state == "hover");
                    host.UpdateLayout();
                    CheckToolGlyph(button, glyph, hovered: state == "hover");
                    var caption = Below(button).OfType<TextBlock>().Single();
                    var viewport = Below(button).OfType<Viewbox>().Single();
                    Require(button.ActualWidth >= caption.DesiredSize.Width + viewport.ActualWidth + 4 + button.Padding.Left + button.Padding.Right,
                        "Toolbar caption must fit: " + name);
                    Capture(content, output, $"{name}-{state}");
                }
            }
        }
        finally { host.Close(); }
    }

    private static void CheckToolGlyph(Button button, string glyph, bool hovered = false)
    {
        var outline = Below(button).OfType<System.Windows.Shapes.Path>().Single();
        var caption = Below(button).OfType<TextBlock>().Single();
        Require(caption.Text == (string)button.Content && ReferenceEquals(outline.Data, Application.Current.FindResource("Glyph" + glyph)),
            "Unexpected caption or glyph: " + button.Name);
        Require(outline.Stroke is SolidColorBrush ink && caption.Foreground is SolidColorBrush text &&
            button.Foreground is SolidColorBrush foreground && ink.Color == text.Color && text.Color == foreground.Color &&
            (!button.IsEnabled || foreground.Color == (hovered ? Color.FromRgb(30, 64, 175) : Color.FromRgb(15, 23, 42))),
            "Glyph must use the same legible foreground as its caption: " + button.Name);
    }

    private static void CheckKeyboardFocus(Window host, Control control, string output, string name)
    {
        host.Activate();
        Require(control.Focus() && control.IsKeyboardFocused, "Cannot focus " + control.Name);
        ControlVisualStates.ShowFocusVisual(control);
        var layer = AdornerLayer.GetAdornerLayer(control) ?? throw new InvalidOperationException("No adorner layer.");
        if ((layer.GetAdorners(control)?.Length ?? 0) == 0)
            ControlVisualStates.MountFocusVisual(layer, control);
        host.UpdateLayout();
        var adorners = layer.GetAdorners(control) ?? [];
        Require(adorners.Length == 1, "Keyboard focus must show one separate frame: " + control.Name);
        var frame = Below(adorners[0]).OfType<System.Windows.Shapes.Rectangle>().Single();
        Require(frame.Stroke is SolidColorBrush { Color.A: 255 } && frame.StrokeThickness == 1 &&
            frame.ActualHeight > 0 && frame.ActualWidth > 0, "Invalid keyboard focus frame: " + control.Name);
        Capture((FrameworkElement)VisualTreeHelper.GetParent(layer), output, name);
        layer.Remove(adorners[0]);
        Keyboard.ClearFocus();
    }

    private static void CheckSharedGlyphHosts(string output)
    {
        var resources = Application.Current;
        var glyph = (Geometry)resources.FindResource("GlyphEdit");
        var caption = (DataTemplate)resources.FindResource("IconLabelEdit");
        var iconOnly = (DataTemplate)resources.FindResource("IconOnlyEdit");
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        foreach (var control in new ButtonBase[] { new Button(), new ToggleButton(), new RadioButton() })
        {
            control.Content = "Изменить";
            control.ContentTemplate = caption;
            row.Children.Add(control);
        }
        row.Children.Add(new Button { Content = "Изменить", ContentTemplate = iconOnly });
        var menu = ContextMenuIcons.Create("Изменить", "Edit");
        var entries = new ContextMenu { PlacementTarget = row };
        entries.Items.Add(menu);
        row.Children.Add(VectorGlyph.Create(glyph, (Style)resources.FindResource("SvgGlyphPath"), Brushes.Black));
        var host = new Window { Content = row, Width = 680, Height = 120, ShowActivated = false,
            ShowInTaskbar = false, Left = -20000, Top = -20000 };
        try
        {
            host.Show();
            host.UpdateLayout();
            entries.IsOpen = true;
            entries.UpdateLayout();
            var viewports = Below(row).Concat(Below(menu)).OfType<Viewbox>()
                .Where(v => v.Style == resources.FindResource("SvgGlyphViewbox")).ToArray();
            Require(viewports.Length == 6, "Expected six rendered shared glyph hosts.");
            foreach (var viewport in viewports)
            {
                var outline = Below(viewport).OfType<System.Windows.Shapes.Path>().Single();
                Require(viewport.ActualWidth == 18 && viewport.ActualHeight == 18 &&
                    viewport.Style == resources.FindResource("SvgGlyphViewbox") && !viewport.IsHitTestVisible &&
                    viewport.Child is Canvas { Width: 24, Height: 24 } && ReferenceEquals(outline.Data, glyph) &&
                    outline.StrokeThickness == 1.9 && outline.Stroke is SolidColorBrush,
                    "The rendered host must use the shared geometry, viewport and stroke.");
            }
            Capture(row, output, "shared-glyph-hosts");
            Capture(menu, output, "shared-glyph-menu");
        }
        finally
        {
            entries.IsOpen = false;
            host.Close();
        }
    }

    private static void CheckTabChrome(RadioButton button, string state)
    {
        var chrome = (Border)button.Template.FindName("TabBorder", button);
        var presenter = Below(chrome).OfType<ContentPresenter>().Single();
        // The last two KP tabs have 100 DIP minima in kp_editor.py; WPF includes the 6 DIP right gap.
        var minimum = button.Name is "SummaryModeTab" or "TotalsModeTab" ? 100 : 90;
        Require(button.MinWidth == minimum + 6 && chrome.ActualWidth >= minimum &&
            chrome.ActualWidth >= presenter.DesiredSize.Width + 34,
            "Tab must reserve 90 DIP plus its trailing gap and grow with its caption: " + button.Name);
        Require(chrome.Margin == new Thickness(0, 0, 6, 6) &&
            chrome.Padding == new Thickness(16, 7, 16, 7) && chrome.CornerRadius == new CornerRadius(9),
            "Tab spacing/radius differs from the Python tab style: " + button.Name);
        Require(button.Focusable && KeyboardNavigation.GetIsTabStop(button) && button.FocusVisualStyle is not null,
            "Tab must retain a keyboard focus visual: " + button.Name);
        if (state != "selected") return;
        Require(Below(button).OfType<Border>().Count() == 1 && chrome.BorderThickness == new Thickness(1) &&
            chrome.BorderBrush is SolidColorBrush outline && outline.Color == Color.FromRgb(29, 78, 216),
            "Selected tab must have a single 1 DIP outline: " + button.Name);
        Require(chrome.Background is LinearGradientBrush gradient &&
            gradient.StartPoint == new Point(0, 0) && gradient.EndPoint == new Point(0, 1) &&
            gradient.GradientStops.Count == 2 &&
            gradient.GradientStops[0].Offset == 0 && gradient.GradientStops[0].Color == Color.FromRgb(59, 116, 240) &&
            gradient.GradientStops[1].Offset == 1 && gradient.GradientStops[1].Color == Color.FromRgb(33, 88, 216),
            "Selected tab gradient differs from Python: " + button.Name);
    }

    private static void Capture(FrameworkElement element, string output, string name)
    {
        var size = new Size(element.ActualWidth, Math.Min(element.ActualHeight, 180));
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
