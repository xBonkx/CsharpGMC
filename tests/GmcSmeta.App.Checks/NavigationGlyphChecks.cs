using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

internal static class NavigationGlyphChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(string output)
    {
        Directory.CreateDirectory(output);
        using var reference = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "qt-reference.json")));
        var shell = new MainWindow();
        var root = (FrameworkElement)shell.Content;
        shell.Content = null; // Never load MainWindow: its SQL startup must not run.
        root.IsEnabled = true;
        ((FrameworkElement)shell.FindName("RootLayout")).IsEnabled = true;
        var host = new Window { Content = root, Width = 1000, Height = 720,
            ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        try
        {
            AddSyntheticTree(shell);
            host.Show();
            root.UpdateLayout();
            var menu = (MenuItem)shell.FindName("MainMenuItem");
            var hide = (Button)shell.FindName("SidebarCollapseButton");
            Require(menu.ActualWidth == 34 && menu.ActualHeight == 32 &&
                hide.ActualWidth == 32 && hide.ActualHeight == 32, "Navigation hit targets changed.");
            var results = new List<object>();
            foreach (var (name, control, size) in new (string, FrameworkElement, double)[]
                { ("menu", menu, 20), ("chev-left", hide, 18) })
            {
                var viewport = Descendants(control).OfType<Viewbox>().Single();
                Require(viewport.ActualWidth == size && viewport.ActualHeight == size, "Original viewport changed: " + name);
                var path = Descendants(viewport).OfType<System.Windows.Shapes.Path>().Single();
                var geometry = (PathGeometry)path.Data;
                if (name == "chev-left")
                {
                    Require(geometry.Figures.Count == 2 && geometry.Figures[0].StartPoint == new Point(11, 6) &&
                        geometry.Figures[1].StartPoint == new Point(19, 6), "Chevron independent starts changed.");
                    var first = new PathGeometry(new[] { geometry.Figures[0].Clone() }).Bounds;
                    var second = new PathGeometry(new[] { geometry.Figures[1].Clone() }).Bounds;
                    Require(first.Size == second.Size && second.X - first.X == 8 && first.Y == second.Y,
                        "Double-chevron contours are not identical translated copies.");
                }
                foreach (var dpi in new[] { 96, 120, 144 })
                {
                    var bitmap = Glyph(viewport, size, dpi);
                    Save(bitmap, Path.Combine(output, $"wpf-{name}-{dpi}.png"));
                    var bounds = InkBounds(bitmap);
                    var expected = reference.RootElement.GetProperty("rows").EnumerateArray()
                        .Single(r => r.GetProperty("name").GetString() == name && r.GetProperty("dpi").GetInt32() == dpi)
                        .GetProperty("bounds").EnumerateArray().Select(v => v.GetInt32()).ToArray();
                    Require(bounds.Zip(expected).All(p => Math.Abs(p.First - p.Second) <= 1),
                        $"Painted glyph bounds differ from real Qt by more than 1px: {name}/{dpi}: {string.Join(',', bounds)} vs {string.Join(',', expected)}");
                    results.Add(new { name, dpi, viewport = size, paintedSize = 16, wpf = bounds, qt = expected });
                }
            }
            Save(Render(root), Path.Combine(output, "wpf-sidebar-expanded.png"));
            var toggle = typeof(MainWindow).GetMethod("ToggleSidebar", Private)!;
            toggle.Invoke(shell, null);
            root.UpdateLayout();
            Require(((Button)shell.FindName("ShowSidebarButton")).IsVisible, "Collapsed panel cannot be restored.");
            Save(Render(root), Path.Combine(output, "wpf-sidebar-collapsed.png"));
            toggle.Invoke(shell, null);
            root.UpdateLayout();
            Require(hide.IsVisible && hide.ActualWidth == 32 && hide.ActualHeight == 32, "Restored hide button changed.");
            var restored = Glyph(Descendants(hide).OfType<Viewbox>().Single(), 18, 96);
            Require(InkBounds(restored).SequenceEqual(InkBounds(new BitmapImage(new Uri(Path.GetFullPath(Path.Combine(output, "wpf-chev-left-96.png")))))),
                "Chevron bounds changed after collapse/restore.");
            File.WriteAllText(Path.Combine(output, "wpf-results.json"), JsonSerializer.Serialize(new
            {
                referenceSha = reference.RootElement.GetProperty("reference_sha").GetString(),
                actualWindowsDpi = VisualTreeHelper.GetDpi(root).PixelsPerInchX,
                rasterDpis = new[] { 96, 120, 144 }, results
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("PASS NAV-02/NAV-03: six real-Qt/WPF bounds pairs, original SVG/viewport/hit targets, nested synthetic tree, collapse/restore; no SQL. Windows DPI=" + VisualTreeHelper.GetDpi(root).PixelsPerInchX);
        }
        finally { host.Close(); shell.Close(); }
    }

    private static void AddSyntheticTree(MainWindow shell)
    {
        ((List<ObjectRow>)typeof(MainWindow).GetField("_objects", Private)!.GetValue(shell)!)
            .Add(new ObjectRow(1, "Синтетический объект", "", "", false, "") { CreatedAt = "2026-01-01" });
        var docs = (List<DocRow>)typeof(MainWindow).GetField("_docs", Private)!.GetValue(shell)!;
        foreach (var (id, parent, stage, rest) in new[] { (1, (int?)null, 0, false), (2, (int?)1, 1, false),
            (3, (int?)1, 2, false), (4, (int?)1, 3, false), (5, (int?)2, 1, false), (6, (int?)1, 4, true) })
            docs.Add(new DocRow(id, 1, "main", "Д", "Договор/этап " + id, "", id.ToString(), "04.12.2026", false, 0, 0, 0, 0)
                { StageOf = parent, StageNo = stage, StageRest = rest });
        ((RadioButton)shell.FindName("ContractsMode")).IsChecked = true;
        typeof(MainWindow).GetMethod("RefreshNavigation", Private)!.Invoke(shell, null);
        void Expand(ItemCollection items)
        {
            foreach (var item in items.OfType<TreeViewItem>().ToArray())
            {
                item.IsExpanded = true;
                item.UpdateLayout();
                Expand(item.Items);
            }
        }
        Expand(((TreeView)shell.FindName("NavigationTree")).Items);
    }

    private static RenderTargetBitmap Glyph(Viewbox viewport, double size, int dpi)
    {
        var scene = new DrawingVisual();
        using (var dc = scene.RenderOpen()) dc.DrawRectangle(new VisualBrush(viewport)
            { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, size, size), Stretch = Stretch.Fill }, null,
            new Rect((16 - size) / 2, (16 - size) / 2, size, size));
        var bitmap = new RenderTargetBitmap(16 * dpi / 96, 16 * dpi / 96, dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(scene);
        return bitmap;
    }
    private static RenderTargetBitmap Render(FrameworkElement element)
    {
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        return bitmap;
    }
    private static int[] InkBounds(BitmapSource bitmap)
    {
        var bytes = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(bytes, bitmap.PixelWidth * 4, 0);
        var points = Enumerable.Range(0, bitmap.PixelWidth * bitmap.PixelHeight).Where(i => bytes[i * 4 + 3] >= 64).ToArray();
        Require(points.Length > 0, "Empty glyph raster.");
        return new[] { points.Min(i => i % bitmap.PixelWidth), points.Min(i => i / bitmap.PixelWidth),
            points.Max(i => i % bitmap.PixelWidth) + 1, points.Max(i => i / bitmap.PixelWidth) + 1 };
    }
    private static void Save(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path); encoder.Save(stream);
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
    private static void Require(bool ok, string error) { if (!ok) throw new Exception(error); }
}
