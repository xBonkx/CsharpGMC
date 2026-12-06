using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;

/// <summary>ICON-07/11/15: every shared icon template in its input states, the state colours of
/// the toolbar buttons and the small affordance sizes. No view owner and no SQL startup.</summary>
internal static class IconStatesChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string Hex(Color color) => "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2");

    private static string Ink(Brush? brush) => brush is SolidColorBrush solid ? Hex(solid.Color) : "null";

    internal static void Run(string output)
    {
        Require(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1", "Isolated desktop required.");
        Directory.CreateDirectory(output);
        var assembly = typeof(EstimateView).Assembly.GetName().Name;
        Application.Current.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri($"pack://application:,,,/{assembly};component/EstimateViewResources.xaml") });
        var keys = Resources(Application.Current.Resources).OfType<string>()
            .Where(k => k.StartsWith("IconLabel", StringComparison.Ordinal) || k.StartsWith("IconOnly", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Require(keys.Length >= 37, "Expected the shared production icon templates.");

        // 1. Catalog: every template as enabled / disabled / checked / unchecked / checked+disabled
        //    button on a white and on an accent-soft page (ICON-15).
        var catalog = new List<object>();
        var samples = new List<(string Background, string Key, Control Control)>();
        var sheets = new Dictionary<string, StackPanel>();
        foreach (var (name, brush) in new (string, Brush)[] { ("white", Brushes.White), ("blue", new SolidColorBrush(Color.FromRgb(0xE8, 0xF0, 0xFE))) })
        {
            var sheet = new StackPanel { Background = brush, Margin = new Thickness(12) };
            sheets[name] = sheet;
            foreach (var key in keys)
            {
                var template = (DataTemplate)Application.Current.FindResource(key);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 42 };
                row.Children.Add(new TextBlock { Text = key, Width = 230, VerticalAlignment = VerticalAlignment.Center });
                Control Make<T>(string state, bool enabled, bool? on) where T : ButtonBase, new()
                {
                    var control = new T
                    {
                        Style = (Style)Application.Current.FindResource(typeof(T) == typeof(ToggleButton) ? "PythonToolToggle" : "PythonToolbarButton"),
                        Content = key.StartsWith("IconOnly", StringComparison.Ordinal) ? null : "Действие",
                        ContentTemplate = template, IsEnabled = enabled, Width = 190, Margin = new Thickness(4),
                    };
                    if (control is ToggleButton toggle) toggle.IsChecked = on;
                    row.Children.Add(control);
                    samples.Add((name, key, control));
                    return control;
                }
                Make<Button>("enabled", true, null);
                Make<Button>("disabled", false, null);
                Make<ToggleButton>("checked", true, true);
                Make<ToggleButton>("unchecked", true, false);
                Make<ToggleButton>("checked_disabled", false, true);
                sheet.Children.Add(row);
            }
        }
        var page = new StackPanel();
        foreach (var sheet in sheets.Values) page.Children.Add(sheet);
        var window = new Window
        {
            Content = new ScrollViewer { Content = page }, Width = 1240, Height = 900,
            ShowInTaskbar = false, ShowActivated = false,
        };
        window.Show();
        try
        {
            window.UpdateLayout();
            Program.PumpUntil(() => page.IsLoaded, "load the icon catalog");
            foreach (var (background, key, control) in samples)
            {
                var glyph = Descendants<Viewbox>(control).First();
                var path = Descendants<Path>(glyph).Single();
                var caption = Descendants<TextBlock>(control).FirstOrDefault();
                var chrome = Descendants<Border>(control).First(b => b.Background is not null);
                var glyphBox = glyph.TransformToAncestor(control).TransformBounds(new Rect(glyph.RenderSize));
                var captionBox = caption is null ? Rect.Empty : caption.TransformToAncestor(control).TransformBounds(new Rect(caption.RenderSize));
                // ICON-11: the glyph takes the colour of its own control, never a hard-coded one.
                Require(Ink(path.Stroke) == Ink(control.Foreground),
                    $"{background}/{key}/{State(control)}: glyph {Ink(path.Stroke)} vs foreground {Ink(control.Foreground)}");
                catalog.Add(new Dictionary<string, object>
                {
                    ["background"] = background, ["template"] = key, ["state"] = State(control),
                    ["w"] = control.ActualWidth, ["h"] = control.ActualHeight,
                    ["glyphW"] = glyphBox.Width, ["glyphH"] = glyphBox.Height, ["gap"] = caption is null ? -1 : captionBox.Left - glyphBox.Right,
                    ["iconColor"] = Ink(path.Stroke), ["textColor"] = caption is null ? "null" : Ink(caption.Foreground),
                    ["buttonBg"] = Ink(chrome.Background), ["border"] = Ink(chrome.BorderBrush),
                });
            }
            foreach (var (name, sheet) in sheets)
                foreach (var dpi in new[] { 96, 144, 192 })
                    GmcSmeta.App.Checks.PairedDumpWriter.Capture(sheet, System.IO.Path.Combine(output, $"catalog-{name}-{dpi}.png"), dpi);
        }
        finally { window.Close(); }

        // 2. State colours of the toolbar buttons (ICON-11). Hover and press are read from the
        //    loaded templates: the mouse device cannot be simulated on an isolated desktop.
        var states = new List<object>();
        var host = new Window { Content = new Grid { Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xFA)) }, Width = 520, Height = 240, ShowInTaskbar = false, ShowActivated = false };
        host.Show();
        try
        {
            foreach (var (kind, control, checkedState) in new (string, ButtonBase, bool?)[]
            {
                ("toolbar", new Button { Style = (Style)Application.Current.FindResource("PythonToolbarButton") }, null),
                ("toggle", new ToggleButton { Style = (Style)Application.Current.FindResource("PythonToolToggle") }, false),
                ("toggle", new ToggleButton { Style = (Style)Application.Current.FindResource("PythonToolToggle") }, true),
                ("toggle", new ToggleButton { Style = (Style)Application.Current.FindResource("PythonToolToggle"), IsEnabled = false }, true),
                ("primary", new Button { Style = (Style)Application.Current.FindResource("PythonToolbarPrimary") }, null),
                ("primary", new Button { Style = (Style)Application.Current.FindResource("PythonToolbarPrimary"), IsEnabled = false }, null),
            })
            {
                control.Content = "Сохранить";
                control.ContentTemplate = (DataTemplate)Application.Current.FindResource("IconLabelDownload");
                if (control is ToggleButton toggle) toggle.IsChecked = checkedState;
                ((Grid)host.Content).Children.Clear();
                ((Grid)host.Content).Children.Add(control);
                control.HorizontalAlignment = HorizontalAlignment.Left;
                control.VerticalAlignment = VerticalAlignment.Top;
                host.UpdateLayout();
                Measure(control, kind, State(control), "actual", states);
                if (control.IsEnabled)
                {
                    var triggers = control.Template.Triggers.OfType<System.Windows.Trigger>().ToList();
                    foreach (var (property, name) in new[] { (UIElement.IsMouseOverProperty, "hover"), (ButtonBase.IsPressedProperty, "pressed") })
                    {
                        var trigger = triggers.FirstOrDefault(t => t.Property == property);
                        if (trigger is null) continue;
                        var setters = trigger.Setters.OfType<System.Windows.Setter>().ToList();
                        var foreground = setters.FirstOrDefault(s => s.Property == Control.ForegroundProperty && s.TargetName is null)?.Value;
                        var background = setters.FirstOrDefault(s => s.Property == Border.BackgroundProperty)?.Value as Brush;
                        // apply the trigger setters for one measurement, then restore the control
                        var oldForeground = control.Foreground;
                        var chrome = Descendants<Border>(control).First(b => !string.IsNullOrEmpty(b.Name));
                        var oldBackground = chrome.Background;
                        if (foreground is Brush brush) control.Foreground = brush;
                        if (background is not null) chrome.Background = background;
                        host.UpdateLayout();
                        Measure(control, kind, name, "trigger", states);
                        control.Foreground = oldForeground;
                        chrome.Background = oldBackground;
                        host.UpdateLayout();
                    }
                }
            }
        }
        finally { host.Close(); }

        // 3. Small affordances: the painted size of every documented role (ICON-07).
        var roles = new List<object>();
        foreach (var (role, style, size, glyph) in new (string, string, double, string)[]
        {
            ("clear", "IconOnlyX", 14, "GlyphX"), ("disclosure", "IconOnlyChevronDown", 12, "GlyphChevronDown"),
            ("affordance", "LayoutSmallAffordanceIcon", 12, "GlyphChevronDown"), ("navigation", "LayoutNavigationIcon", 17, "GlyphFolder"),
            ("search", "LayoutSmallSearchIcon", 16, "GlyphSearch"), ("toolbar", "SvgGlyphViewbox", 18, "GlyphDownload"),
            ("menu", "IconLabelMenu", 20, "GlyphMenu"), ("brand", "IconLabelMenu", 28, "GlyphMenu"),
        })
        {
            FrameworkElement content = Application.Current.FindResource(style) is Style viewboxStyle
                ? new Viewbox { Style = viewboxStyle }
                : (FrameworkElement)((DataTemplate)Application.Current.FindResource(style)).LoadContent();
            var viewbox = content as Viewbox ?? ((Panel)content).Children.OfType<Viewbox>().Single();
            if (viewbox.Parent is Panel owner) owner.Children.Remove(viewbox);   // the template panel keeps a reference
            if (viewbox.Child is not Canvas canvas) viewbox.Child = canvas = new Canvas { Width = 24, Height = 24 };
            var path = canvas.Children.OfType<Path>().FirstOrDefault();
            if (path is null) canvas.Children.Add(path = new Path());
            path.Style = (Style)Application.Current.FindResource("SvgGlyphPath");
            path.Data = (Geometry)Application.Current.FindResource(glyph);
            path.Stroke = new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A));
            if (role == "brand") viewbox.Width = viewbox.Height = (double)Application.Current.FindResource("LayoutBrandGlyphSize");
            var cell = new Border
            {
                Background = Brushes.White, Child = viewbox, Padding = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            };
            var surface = new Window { Content = cell, Width = 80, Height = 80, ShowInTaskbar = false, ShowActivated = false };
            surface.Show();
            try
            {
                surface.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(cell.ActualWidth), (int)Math.Ceiling(cell.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(cell);
                var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
                bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
                var box = Bounds(pixels, bitmap.PixelWidth, bitmap.PixelHeight, (r, g, b) => r + g + b < 600);
                Require(Math.Abs(viewbox.ActualWidth - size) < .01 && Math.Abs(viewbox.ActualHeight - size) < .01,
                    $"{role}: documented size {size}, rendered {viewbox.ActualWidth}");
                roles.Add(new Dictionary<string, object>
                {
                    ["role"] = role, ["style"] = style, ["glyph"] = glyph, ["boxW"] = viewbox.ActualWidth, ["boxH"] = viewbox.ActualHeight,
                    ["painted"] = box is null ? null : new[] { box[2], box[3] },
                });
            }
            finally { surface.Close(); }
        }

        // 4. Filter chip with the alert glyph (CostSummaryPane «Сводная», ICON-13). The pane itself
        //    needs a SQL connection, so the chip is built from the same style and template.
        var filters = new List<object>();
        var chipHost = new Window
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    Chip("unchecked", null), Chip("checked", true), Chip("disabled", true, enabled: false),
                },
            },
            Width = 640, Height = 120, ShowInTaskbar = false, ShowActivated = false,
            Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xFA)),
        };
        chipHost.Show();
        try
        {
            chipHost.UpdateLayout();
            foreach (var chip in Descendants<CheckBox>(chipHost))
            {
                var glyph = Descendants<Viewbox>(chip).First();
                var path = Descendants<Path>(glyph).Single();
                var caption = Descendants<TextBlock>(chip).First();
                Require(Ink(path.Stroke) == Ink(chip.Foreground), chip.Name + ": glyph colour must follow the chip.");
                filters.Add(new Dictionary<string, object>
                {
                    ["state"] = chip.Name, ["w"] = chip.ActualWidth, ["h"] = chip.ActualHeight,
                    ["glyphW"] = glyph.ActualWidth, ["glyphH"] = glyph.ActualHeight,
                    ["gap"] = caption.TranslatePoint(new Point(), chip).X - glyph.TranslatePoint(new Point(glyph.ActualWidth, 0), chip).X,
                    ["iconColor"] = Ink(path.Stroke), ["textColor"] = Ink(caption.Foreground), ["fontWeight"] = caption.FontWeight.ToString(),
                });
            }
            GmcSmeta.App.Checks.PairedDumpWriter.Capture((FrameworkElement)chipHost.Content, System.IO.Path.Combine(output, "filter-chips.png"));
        }
        finally { chipHost.Close(); }

        GmcSmeta.App.Checks.PairedDumpWriter.Write(output, "catalog.json", catalog);
        GmcSmeta.App.Checks.PairedDumpWriter.Write(output, "states.json", new { side = "wpf", states });
        GmcSmeta.App.Checks.PairedDumpWriter.Write(output, "affordances.json", new { side = "wpf", roles, costSummaryFilters = filters });
        Console.WriteLine($"PASS ICON-07/11/15: {catalog.Count} catalog samples on two backgrounds, {states.Count} toolbar states, {roles.Count} affordance roles; no SQL.");
    }

    private static CheckBox Chip(string state, bool? on, bool enabled = true) => new()
    {
        Name = state, Style = (Style)Application.Current.FindResource("PythonFilterChip"),
        Content = "Мат: без цены", ContentTemplate = (DataTemplate)Application.Current.FindResource("IconLabelAlert"),
        IsChecked = on, IsEnabled = enabled, Margin = new Thickness(6),
    };

    private static string State(Control control) => !control.IsEnabled ? "disabled" : control is ToggleButton { IsChecked: true } ? "checked" : control is ToggleButton ? "unchecked" : "enabled";

    private static void Measure(Control control, string kind, string state, string source, List<object> states)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(control.ActualWidth), (int)Math.Ceiling(control.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(control);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        var background = Color.FromRgb(pixels[(bitmap.PixelHeight / 2 * bitmap.PixelWidth + 2) * 4 + 2], pixels[(bitmap.PixelHeight / 2 * bitmap.PixelWidth + 2) * 4 + 1], pixels[(bitmap.PixelHeight / 2 * bitmap.PixelWidth + 2) * 4]);
        var glyph = Descendants<Viewbox>(control).First();
        var path = Descendants<Path>(glyph).Single();
        var caption = Descendants<TextBlock>(control).First();
        var glyphBox = glyph.TransformToAncestor(control).TransformBounds(new Rect(glyph.RenderSize));
        var captionBox = caption.TransformToAncestor(control).TransformBounds(new Rect(caption.RenderSize));
        states.Add(new Dictionary<string, object>
        {
            ["kind"] = kind, ["state"] = state, ["source"] = source, ["w"] = control.ActualWidth, ["h"] = control.ActualHeight,
            ["background"] = Hex(background), ["iconColor"] = Ink(path.Stroke), ["textColor"] = Ink(caption.Foreground),
            ["icon"] = new[] { glyphBox.X, glyphBox.Y, glyphBox.Width, glyphBox.Height }, ["text"] = new[] { captionBox.X, captionBox.Y, captionBox.Width, captionBox.Height },
            ["gap"] = captionBox.Left - glyphBox.Right, ["iconSize"] = new[] { glyphBox.Width, glyphBox.Height },
        });
    }

    private static int[]? Bounds(byte[] pixels, int width, int height, Func<byte, byte, byte, bool> match)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                if (!match(pixels[i + 2], pixels[i + 1], pixels[i])) continue;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }
        return maxX < 0 ? null : new[] { minX, minY, maxX - minX + 1, maxY - minY + 1 };
    }

    private static IEnumerable<object> Resources(ResourceDictionary dictionary)
    {
        foreach (var key in dictionary.Keys) yield return key;
        foreach (var child in dictionary.MergedDictionaries)
            foreach (var key in Resources(child)) yield return key;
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
}
