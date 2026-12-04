using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

/// <summary>Actual shell templates on a detached, SQL-free host. Run on an isolated desktop.</summary>
internal static class NavigationSurfaceChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<object> Measurements = new();

    internal static void Run(string output)
    {
        Directory.CreateDirectory(output);
        var shell = new MainWindow();
        var root = (FrameworkElement)shell.Content;
        shell.Content = null; // Loading MainWindow would start SQL. Only its content is hosted.
        root.IsEnabled = true;
        ((FrameworkElement)shell.FindName("RootLayout")).IsEnabled = true;
        var host = new Window { Content = root, Width = 1000, Height = 1000,
            Resources = shell.Resources, FontFamily = shell.FontFamily, FontSize = shell.FontSize,
            UseLayoutRounding = shell.UseLayoutRounding,
            ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        try
        {
            Seed(shell);
            host.Show();
            root.UpdateLayout();
            CompareGlyphs(shell, output);
            Header(shell, root);
            Search(shell, root);
            var tree = (TreeView)shell.FindName("NavigationTree");
            foreach (var mode in new[] { "ContractsMode", "KpMode", "ArchiveMode" })
            {
                ((RadioButton)shell.FindName(mode)).IsChecked = true;
                typeof(MainWindow).GetMethod("RefreshNavigation", Private)!.Invoke(shell, null);
                var nodes = Expand(tree.Items).ToArray();
                var expected = mode == "ContractsMode" ? new[] { 1, 2, 3, 4, 5, 6 } : mode == "KpMode" ? new[] { 7 } : new[] { 8 };
                Require(nodes.Select(n => n.Tag).OfType<DocRow>().Select(d => d.Id).Order().SequenceEqual(expected), "Wrong mode documents: " + mode);
                foreach (var width in new[] { 270d, 300d, 420d })
                {
                    ((ColumnDefinition)shell.FindName("SidebarColumn")).Width = new GridLength(width);
                    root.UpdateLayout();
                    foreach (var node in nodes) Row(node, root, tree, mode, width);
                    var selected = nodes.Last(n => n.Tag is DocRow);
                    selected.IsSelected = true;
                    root.UpdateLayout();
                    Capture((FrameworkElement)shell.FindName("Sidebar"), output, mode + "-" + width);
                    selected.IsSelected = false;
                }
            }
            File.WriteAllText(Path.Combine(output, "measurements.json"), JsonSerializer.Serialize(new
            {
                actualWindowsDpi = VisualTreeHelper.GetDpi(root).PixelsPerInchX,
                rasterDpis = new[] { 96, 120, 144 }, measurements = Measurements
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("PASS navigation surfaces: header centers, search insets/clear, three modes, three widths, SVG canvas/stroke, colors, 16-DIP depth, 17-DIP icons, selection marker, collapse/expand; no SQL.");
        }
        finally { host.Close(); shell.Close(); }
    }

    private static void Header(MainWindow shell, FrameworkElement root)
    {
        var brand = (Button)shell.FindName("SidebarBrandButton");
        var logo = Below(brand).OfType<Viewbox>().Single();
        var title = Below(brand).OfType<TextBlock>().Single();
        var menu = (MenuItem)shell.FindName("MainMenuItem");
        var hide = (Button)shell.FindName("SidebarCollapseButton");
        double Center(FrameworkElement e) => e.TransformToAncestor(root).Transform(new Point(0, e.ActualHeight / 2)).Y;
        var centers = new[] { Center(logo), Center(title), Center(menu), Center(hide) };
        Require(centers.Max() - centers.Min() <= 1, "Brand/menu/collapse vertical centers differ: " + string.Join(',', centers));
        Require(logo.ActualWidth == 28 && logo.ActualHeight == 28, "Brand viewport changed.");
        foreach (var control in new FrameworkElement[] { brand, menu, hide })
            foreach (var viewport in Below(control).OfType<Viewbox>()) Svg(viewport);
        Measurements.Add(new { headerCenters = centers });
    }

    private static void Search(MainWindow shell, FrameworkElement root)
    {
        var search = (TextBox)shell.FindName("ObjectSearch");
        var placeholder = (TextBlock)shell.FindName("NavigationSearchPlaceholder");
        var clear = (Button)shell.FindName("ClearNavigationSearchButton");
        var content = (ScrollViewer)search.Template.FindName("PART_ContentHost", search);
        var icon = Below((DependencyObject)search.Parent).OfType<Viewbox>().Single();
        Rect InSearch(FrameworkElement e) => e.TransformToVisual(search).TransformBounds(new Rect(e.RenderSize));
        var textBounds = InSearch(content);
        var hintBounds = InSearch(placeholder);
        var iconBounds = InSearch(icon);
        Require(Math.Abs(textBounds.Left - hintBounds.Left) <= .1, "Placeholder/input start differs.");
        Require(textBounds.Left >= 30 && iconBounds.Right < textBounds.Left && icon.ActualWidth == 14 && !icon.IsHitTestVisible,
            "Search glyph overlaps input or intercepts clicks.");
        Require(placeholder.Visibility == Visibility.Visible && clear.Visibility == Visibility.Collapsed, "Empty search state wrong.");
        search.Text = "очень длинный поисковый запрос без совпадений";
        root.UpdateLayout();
        Require(placeholder.Visibility == Visibility.Collapsed && clear.Visibility == Visibility.Visible, "Nonempty search state wrong.");
        Require(InSearch(clear).Left >= InSearch(content).Right - 1, "Clear button overlaps text.");
        clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        root.UpdateLayout();
        Require(search.Text == "" && placeholder.Visibility == Visibility.Visible, "Clear does not restore placeholder.");
        Measurements.Add(new { searchTextLeft = textBounds.Left, placeholderLeft = hintBounds.Left, searchGlyphRight = iconBounds.Right });
    }

    private static void Row(TreeViewItem node, FrameworkElement root, TreeView tree, string mode, double width)
    {
        node.ApplyTemplate();
        var chrome = (Border)node.Template.FindName("HeaderBorder", node);
        var header = (ContentPresenter)node.Template.FindName("PART_Header", node);
        var mark = (Border)node.Template.FindName("SelectionMark", node);
        var icon = Below(header).OfType<Viewbox>().Single();
        Svg(icon);
        Require(icon.ActualWidth == 17 && icon.ActualHeight == 17, "Tree glyph is not 17 DIP.");
        Require(chrome.ActualHeight >= 31, "Tree row too short.");
        var glyph = Below(icon).OfType<System.Windows.Shapes.Path>().Single();
        string key; string color;
        if (node.Tag is DocRow doc)
        {
            var nested = (ItemsControl.ItemsControlFromItemContainer(node) as TreeViewItem)?.Tag is DocRow;
            var parent = node.Items.OfType<TreeViewItem>().Any(n => n.Tag is DocRow);
            key = nested ? "GlyphStage" : parent ? "GlyphLayers" : "GlyphFile";
            color = nested ? doc.StageRest ? "#64748B" : "#2563EB" : parent ? "#2563EB" : doc.Kind == "main" ? "#15803D" : doc.Kind == "dop" ? "#B45309" : "#2563EB";
        }
        else { key = node.Tag is ObjectRow ? "GlyphFolder" : "GlyphHistory"; color = "#64748B"; }
        Require(glyph.Data.ToString() == ((Geometry)Application.Current.FindResource(key)).ToString(), "Wrong glyph: " + key);
        Require(((SolidColorBrush)glyph.Stroke).Color == (Color)ColorConverter.ConvertFromString(color), "Wrong glyph color: " + key);
        var label = Below(header).OfType<TextBlock>().First();
        Require(label.TextTrimming == TextTrimming.CharacterEllipsis, "Long name is not trimmed.");
        Require(Math.Abs(CenterY(icon, root) - CenterY(label, root)) <= 1, "Glyph/text vertical center differs.");
        if (ItemsControl.ItemsControlFromItemContainer(node) is TreeViewItem parentNode)
        {
            var parentHeader = (ContentPresenter)parentNode.Template.FindName("PART_Header", parentNode);
            var parentIcon = Below(parentHeader).OfType<Viewbox>().Single();
            var dx = icon.TransformToAncestor(tree).Transform(new Point()).X - parentIcon.TransformToAncestor(tree).Transform(new Point()).X;
            Require(Math.Abs(dx - 16) <= .1, "Depth is not one 16-DIP step: " + dx);
        }
        var before = header.TransformToAncestor(root).TransformBounds(new Rect(header.RenderSize));
        node.IsSelected = true;
        root.UpdateLayout();
        Require(mark.Visibility == Visibility.Visible && mark.ActualWidth == 3 && Math.Abs(mark.ActualHeight - chrome.ActualHeight) <= .1,
            "Selection marker is not full row height / 3 DIP.");
        Require(mark.CornerRadius == new CornerRadius(2, 0, 0, 2), "Selection marker radius changed.");
        var markRect = mark.TransformToAncestor(root).TransformBounds(new Rect(mark.RenderSize));
        var rowRect = chrome.TransformToAncestor(root).TransformBounds(new Rect(chrome.RenderSize));
        Require(Math.Abs(markRect.Left - rowRect.Left) <= .1 && Math.Abs(markRect.Top - rowRect.Top) <= .1, "Selection marker displaced.");
        Require(before == header.TransformToAncestor(root).TransformBounds(new Rect(header.RenderSize)), "Selecting moves content.");
        node.IsSelected = false;
        root.UpdateLayout();
        Require(mark.Visibility == Visibility.Collapsed, "Selection marker retained after deselection.");
        Measurements.Add(new { mode, width, key, color, iconX = icon.TransformToAncestor(tree).Transform(new Point()).X, rowHeight = chrome.ActualHeight });
        if (node.HasItems)
        {
            node.IsExpanded = false;
            root.UpdateLayout();
            Require(((FrameworkElement)node.Template.FindName("ItemsHost", node)).Visibility == Visibility.Collapsed, "Collapsed children visible.");
            node.IsExpanded = true;
            root.UpdateLayout();
        }
    }

    private static double CenterY(FrameworkElement e, Visual root) => e.TransformToAncestor(root).Transform(new Point(0, e.ActualHeight / 2)).Y;
    private static void CompareGlyphs(MainWindow shell, string output)
    {
        using var reference = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "qt-reference.json")));
        foreach (var row in reference.RootElement.GetProperty("rows").EnumerateArray())
        {
            var key = row.GetProperty("key").GetString()!;
            var dpi = row.GetProperty("dpi").GetInt32();
            var pixels = row.GetProperty("pixels").EnumerateArray().Select(v => v.GetInt32()).ToArray();
            var expected = row.GetProperty("bounds").EnumerateArray().Select(v => v.GetInt32()).ToArray();
            var geometry = (Geometry)shell.FindResource(key);
            var scene = new DrawingVisual();
            using (var dc = scene.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(17d / 24, 17d / 24));
                dc.DrawGeometry(null, new Pen(Brushes.Black, 1.9) { StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, geometry);
                dc.Pop();
            }
            var bitmap = new RenderTargetBitmap(pixels[0], pixels[1], dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(scene);
            var bytes = new byte[pixels[0] * pixels[1] * 4];
            bitmap.CopyPixels(bytes, pixels[0] * 4, 0);
            var points = Enumerable.Range(0, pixels[0] * pixels[1]).Where(i => bytes[i * 4 + 3] >= 64).ToArray();
            Require(points.Length > 0, "Empty WPF glyph: " + key);
            var bounds = new[] { points.Min(i => i % pixels[0]), points.Min(i => i / pixels[0]),
                points.Max(i => i % pixels[0]) + 1, points.Max(i => i / pixels[0]) + 1 };
            Require(bounds.Zip(expected).All(p => Math.Abs(p.First - p.Second) <= 1), "Qt/WPF bounds differ: " + key + "/" + dpi);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(output, $"wpf-{key}-{dpi}.png")); encoder.Save(stream);
            Measurements.Add(new { key, dpi, wpf = bounds, qt = expected });
        }
        Measurements.Add(new { referenceSha = reference.RootElement.GetProperty("reference_sha").GetString() });
        Console.WriteLine("PASS 15 Qt/WPF glyph bounds pairs at 96/120/144 raster DPI (tolerance 1px).");
    }
    private static void Svg(Viewbox viewport)
    {
        Require(viewport.Stretch == Stretch.Uniform && viewport.Child is Canvas { Width: 24, Height: 24 }, "SVG viewport/canvas changed.");
        foreach (var path in Below(viewport).OfType<System.Windows.Shapes.Path>())
            Require(path.StrokeThickness == 1.9 && path.Stretch == Stretch.None && path.StrokeStartLineCap == PenLineCap.Round &&
                path.StrokeEndLineCap == PenLineCap.Round && path.StrokeLineJoin == PenLineJoin.Round, "SVG stroke/stretch changed.");
    }
    private static void Capture(FrameworkElement element, string output, string name)
    {
        foreach (var dpi in new[] { 96, 120, 144 })
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * dpi / 96),
                (int)Math.Ceiling(element.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(element);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(output, name + "-" + dpi + ".png")); encoder.Save(stream);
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
    private static IEnumerable<TreeViewItem> Expand(ItemCollection items)
    {
        foreach (var node in items.OfType<TreeViewItem>().ToArray())
        {
            node.IsExpanded = true; node.UpdateLayout(); yield return node;
            foreach (var nested in Expand(node.Items)) yield return nested;
        }
    }
    private static void Seed(MainWindow shell)
    {
        var objects = (List<ObjectRow>)typeof(MainWindow).GetField("_objects", Private)!.GetValue(shell)!;
        objects.Add(new ObjectRow(1, "Длинное имя объекта для проверки обрезки и вложенности", "", "", false, "") { CreatedAt = "2026-01-01" });
        objects.Add(new ObjectRow(2, "Архивный объект", "", "", true, "2025-01-01"));
        var docs = (List<DocRow>)typeof(MainWindow).GetField("_docs", Private)!.GetValue(shell)!;
        foreach (var (id, kind, parent, rest) in new[] { (1, "main", (int?)null, false), (2, "dop", (int?)null, false),
            (3, "main", (int?)1, false), (4, "main", (int?)3, false), (5, "main", (int?)1, true),
            (6, "main", (int?)null, false), (7, "kp", (int?)null, false), (8, "main", (int?)null, false) })
            docs.Add(new DocRow(id, id == 8 ? 2 : 1, kind, "Д", id == 6 ? "Коротко" : "Длинное название документа для проверки многоточия " + id,
                "", id.ToString(), "04.12.2026", false, 0, 0, 0, 0) { StageOf = parent, StageNo = parent is null ? 0 : id, StageRest = rest });
    }
    private static void Require(bool ok, string error) { if (!ok) throw new Exception(error); }
}
