using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.App.Checks;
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
        // The shell formats its text in the Display mode; the rows are 33 DIP only there.
        TextOptions.SetTextFormattingMode(host, TextOptions.GetTextFormattingMode(shell));
        TextOptions.SetTextRenderingMode(host, TextOptions.GetTextRenderingMode(shell));
        try
        {
            Seed(shell);
            host.Show();
            root.UpdateLayout();
            CompareGlyphs(shell, output);
            Header(shell, root);
            Actions(shell, root);
            Search(shell, root);
            var tree = (TreeView)shell.FindName("NavigationTree");
            var sidebar = (FrameworkElement)shell.FindName("Sidebar");
            var column = (ColumnDefinition)shell.FindName("SidebarColumn");
            foreach (var mode in new[] { "ContractsMode", "KpMode", "ArchiveMode" })
            {
                ((RadioButton)shell.FindName(mode)).IsChecked = true;
                typeof(MainWindow).GetMethod("RefreshNavigation", Private)!.Invoke(shell, null);
                var nodes = Expand(tree.Items).ToArray();
                var expected = mode == "ContractsMode" ? new[] { 1, 2, 3, 4, 5, 6 } : mode == "KpMode" ? new[] { 7 } : new[] { 8 };
                Require(nodes.Select(n => n.Tag).OfType<DocRow>().Select(d => d.Id).Order().SequenceEqual(expected), "Wrong mode documents: " + mode);
                var label = "matrix-" + mode.Replace("Mode", "").ToLowerInvariant();
                foreach (var width in new[] { 270d, 300d, 420d })
                {
                    column.Width = new GridLength(width);
                    root.UpdateLayout();
                    foreach (var node in nodes) Row(node, root, tree);
                    PairedDumpWriter.Dump(sidebar, output, label + "-" + width);
                    // The same selections as the Qt reference: the year, then the deepest document.
                    nodes[0].IsSelected = true;
                    root.UpdateLayout();
                    PairedDumpWriter.Dump(sidebar, output, label + "-" + width + "-selected");
                    nodes[0].IsSelected = false;
                    var selected = nodes.Last(n => n.Tag is DocRow);
                    selected.IsSelected = true;
                    root.UpdateLayout();
                    Capture(sidebar, output, mode + "-" + width);
                    PairedDumpWriter.Dump(sidebar, output, label + "-" + width + "-selected-deep");
                    selected.IsSelected = false;
                }
                foreach (var node in nodes) node.IsExpanded = false;
                root.UpdateLayout();
                PairedDumpWriter.Dump(sidebar, output, label + "-300-collapsed");
                foreach (var node in nodes) node.IsExpanded = true;
            }
            File.WriteAllText(Path.Combine(output, "measurements.json"), JsonSerializer.Serialize(new
            {
                actualWindowsDpi = VisualTreeHelper.GetDpi(root).PixelsPerInchX,
                rasterDpis = new[] { 96, 120, 144 }, measurements = Measurements
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("PASS navigation surfaces: header centers, action shares, search insets/clear, three modes, three widths, SVG canvas/stroke, colors, 16-DIP depth, 17-DIP icons, 33-DIP rows, 7/3 DIP icon insets, selection bar at the item and full-row background, collapse/expand; no SQL.");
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

    /// <summary>Python acts layout: two equal stretch shares bounded by the content, spacing 6.</summary>
    private static void Actions(MainWindow shell, FrameworkElement root)
    {
        Require(StretchPairPanel.Share(266, new[] { 141d, 100d }).SequenceEqual(new[] { 141d, 125d }), "Share differs from the measured Qt rule.");
        var create = (Button)shell.FindName("NewObjectButton");
        var import = (Button)shell.FindName("SidebarImportButton");
        Require(ReferenceEquals(create.Parent, import.Parent) && create.Parent is StretchPairPanel { Gap: 6 }, "Actions are not one 6-DIP stretch row.");
        Require(Math.Abs(create.ActualHeight - 32) <= .1 && Math.Abs(import.ActualHeight - 32) <= .1, "Action height changed.");
        Require(Math.Abs(import.TransformToAncestor(root).Transform(new Point()).X - create.TransformToAncestor(root)
            .Transform(new Point()).X - create.ActualWidth - 6) <= .1, "Action gap is not 6 DIP.");
        var panel = (StretchPairPanel)create.Parent;
        var widths = new[] { create.ActualWidth, import.ActualWidth };
        Require(widths.Zip(panel.Minimums).All(pair => pair.First >= pair.Second - .1), "An action got narrower than its content.");
        // Equal shares unless a content minimum is larger; then that action takes exactly its minimum.
        Require(widths.SequenceEqual(StretchPairPanel.Share(widths.Sum(), panel.Minimums).Select(value => Math.Round(value, 2))),
            "Action widths do not follow the equal-share/minimum rule.");
        Measurements.Add(new { create = create.ActualWidth, import = import.ActualWidth, minimums = panel.Minimums });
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
        Require(iconBounds.Right < textBounds.Left && !icon.IsHitTestVisible, "Search glyph overlaps input or intercepts clicks.");
        Require(placeholder.Visibility == Visibility.Visible && clear.Visibility == Visibility.Collapsed, "Empty search state wrong.");
        // Measured QLineEdit#Search in Python: 33 high, its 16-DIP glyph 7 DIP inside the field,
        // the text 37 DIP from the field edge (22-DIP icon button and 7 after it).
        Require(Math.Abs(search.ActualHeight - 33) <= .1 && Math.Abs(textBounds.Left - 37) <= .1, "Search box is not the measured 33/37 DIP.");
        Require(iconBounds.Left + icon.ActualWidth <= textBounds.Left && icon.ActualWidth == 16 && icon.ActualHeight == 16
                && Math.Abs(iconBounds.Left - 7) <= .1 && !icon.IsHitTestVisible, "Search glyph is not the 16-DIP box at 7.");
        search.Text = "очень длинный поисковый запрос без совпадений";
        root.UpdateLayout();
        Require(placeholder.Visibility == Visibility.Collapsed && clear.Visibility == Visibility.Visible, "Nonempty search state wrong.");
        Require(InSearch(clear).Left >= InSearch(content).Right - 1, "Clear button overlaps text.");
        clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        root.UpdateLayout();
        Require(search.Text == "" && placeholder.Visibility == Visibility.Visible, "Clear does not restore placeholder.");
        Measurements.Add(new { searchTextLeft = textBounds.Left, placeholderLeft = hintBounds.Left, searchGlyphRight = iconBounds.Right });
    }

    private static void Row(TreeViewItem node, FrameworkElement root, TreeView tree)
    {
        node.ApplyTemplate();
        var chrome = (Border)node.Template.FindName("HeaderBorder", node);
        var header = (ContentPresenter)node.Template.FindName("PART_Header", node);
        var mark = (System.Windows.Shapes.Path)node.Template.FindName("SelectionMark", node);
        var expander = (ToggleButton)node.Template.FindName("Expander", node);
        var icon = Below(header).OfType<Viewbox>().Single();
        Svg(icon);
        Require(icon.ActualWidth == 17 && icon.ActualHeight == 17, "Tree glyph is not 17 DIP.");
        // Qt NavDelegate: 7px item padding over a 19px line = 33; the expander must not add height.
        Require(Math.Abs(chrome.ActualHeight - 33) <= .1, "Tree row is not 33 DIP: " + chrome.ActualHeight);
        Require(expander.ActualWidth == 16 && expander.ActualHeight <= 17, "Expander can add row height.");
        // Python item box: after the 16-DIP branch column of this level; the icon is 7 DIP inside it.
        var itemLeft = chrome.TransformToAncestor(root).Transform(new Point(node.Padding.Left + 16, 0)).X;
        var iconLeft = icon.TransformToAncestor(root).Transform(new Point()).X;
        Require(Math.Abs(iconLeft - itemLeft - 7) <= .1, "Glyph is not 7 DIP right of the item start.");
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
        // Measured Python: the icon/text gap is 3; a document name is drawn 2 DIP further inside
        // its text rectangle, a year's or an object's text 3 DIP (the focus margin).
        var gap = label.TransformToAncestor(root).Transform(new Point()).X - iconLeft - 17;
        Require(Math.Abs(gap - (node.Tag is DocRow ? 5 : 6)) <= .1, "Glyph/text gap differs from Qt: " + gap);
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
            "Selection marker is not row height / 3 DIP.");
        var markRect = mark.TransformToAncestor(root).TransformBounds(new Rect(mark.RenderSize));
        var rowRect = chrome.TransformToAncestor(root).TransformBounds(new Rect(chrome.RenderSize));
        // Python ::item:selected: the 3-DIP left border at the item box, background over the whole row.
        Require(Math.Abs(markRect.Left - itemLeft) <= .1 && Math.Abs(markRect.Top - rowRect.Top) <= .1, "Selection marker displaced.");
        Require(Math.Abs(rowRect.Width - tree.ActualWidth) <= .1, "Selection background is not the full row.");
        Require(before == header.TransformToAncestor(root).TransformBounds(new Rect(header.RenderSize)), "Selecting moves content.");
        node.IsSelected = false;
        root.UpdateLayout();
        Require(mark.Visibility == Visibility.Collapsed, "Selection marker retained after deselection.");
        Measurements.Add(new { key, color, iconLeft, rowHeight = chrome.ActualHeight, itemLeft });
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
    /// <summary>The same rows as the Qt reference: tools/local-qa/navigation_matrix.json.</summary>
    internal static void Seed(MainWindow shell)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "tools", "local-qa", "navigation_matrix.json")))
            root = root.Parent;
        if (root is null) throw new FileNotFoundException("navigation_matrix.json");
        using var matrix = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "tools", "local-qa", "navigation_matrix.json")));
        var objects = (List<ObjectRow>)typeof(MainWindow).GetField("_objects", Private)!.GetValue(shell)!;
        foreach (var row in matrix.RootElement.GetProperty("objects").EnumerateArray())
            objects.Add(new ObjectRow(row.GetProperty("id").GetInt32(), row.GetProperty("name").GetString()!, "", "",
                row.GetProperty("archived").GetBoolean(), row.GetProperty("archived_on").GetString() ?? "")
            { CreatedAt = row.GetProperty("created_at").GetString()! });
        var docs = (List<DocRow>)typeof(MainWindow).GetField("_docs", Private)!.GetValue(shell)!;
        foreach (var row in matrix.RootElement.GetProperty("documents").EnumerateArray())
        {
            var stage = row.GetProperty("stage_of");
            var name = row.GetProperty("name").GetString()!;
            docs.Add(new DocRow(row.GetProperty("id").GetInt32(), row.GetProperty("object").GetInt32(), row.GetProperty("kind").GetString()!,
                "Д", name, name, row.GetProperty("number").GetString()!, row.GetProperty("date").GetString()!, false, 0, 0, 0, 0)
            {
                StageOf = stage.ValueKind == JsonValueKind.Null ? null : row.GetProperty("stage_of").GetInt32(),
                StageNo = row.GetProperty("stage_no").ValueKind == JsonValueKind.Null ? 0 : row.GetProperty("stage_no").GetInt32(),
                StageRest = row.GetProperty("stage_rest").GetBoolean(),
                KpPhase = row.GetProperty("phase").GetString()!
            });
        }
    }
    private static void Require(bool ok, string error) { if (!ok) throw new Exception(error); }
}
