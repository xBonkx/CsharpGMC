using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GmcSmeta.App.Checks;

/// <summary>
/// Measured geometry of a real WPF tree in the schema of tools/local-qa/paired_qt_reference.py:
/// every element with root coordinates, font, colours and margins; realized items and cells of
/// item controls; one PNG per dump. Coordinates are DIP relative to the dumped root.
/// </summary>
internal static class PairedDumpWriter
{
    private const int MaxElements = 20000, MaxItems = 1200, MaxColumns = 40;
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // MaxWidth/MaxHeight are PositiveInfinity; Python's json reader accepts the named literals.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    internal static int Dump(FrameworkElement root, string directory, string name)
    {
        var elements = new List<Dictionary<string, object?>>();
        var views = new List<Dictionary<string, object?>>();
        Walk(root, root, -1, 0, elements, views);
        for (var index = 0; index < elements.Count; index++)
        {
            var element = elements[index];
            element.TryGetValue("n", out var elementName);
            element.TryGetValue("text", out var content);
            var label = (elementName ?? content) as string;
            var parent = (int)element["parent"]!;
            element["path"] = (parent >= 0 ? (string)elements[parent]["path"]! : "") + "/" + element["t"] +
                (string.IsNullOrEmpty(label) ? "" : "[" + label + "]");
        }
        Write(directory, name + ".json", new Dictionary<string, object?>
        {
            ["root"] = new Dictionary<string, object?>
            {
                ["cls"] = root.GetType().Name, ["name"] = root.Name, ["pos"] = Point(root, root),
                ["size"] = new[] { root.ActualWidth, root.ActualHeight },
            },
            ["widgets"] = elements, ["views"] = views,
            ["dpi"] = VisualTreeHelper.GetDpi(root).PixelsPerInchX,
        });
        Capture(root, Path.Combine(directory, name + ".png"));
        Console.WriteLine($"dump {name}: {elements.Count} elements, {views.Count} item controls.");
        return elements.Count;
    }

    internal static void Write<T>(string directory, string file, T payload) =>
        File.WriteAllText(Path.Combine(directory, file), JsonSerializer.Serialize(payload, Json), new UTF8Encoding(false));

    private static void Walk(FrameworkElement root, DependencyObject current, int parent, int depth,
        List<Dictionary<string, object?>> elements, List<Dictionary<string, object?>> views)
    {
        if (elements.Count >= MaxElements) return;
        var index = elements.Count;
        var record = new Dictionary<string, object?> { ["t"] = current.GetType().Name, ["parent"] = parent, ["depth"] = depth };
        elements.Add(record);
        if (current is FrameworkElement element)
        {
            var bounds = Bounds(element, root);
            record["n"] = element.Name;
            record["text"] = Text(element);
            record["x"] = Round(bounds.X); record["y"] = Round(bounds.Y);
            record["w"] = Round(bounds.Width); record["h"] = Round(bounds.Height);
            record["visible"] = element.IsVisible; record["enabled"] = element.IsEnabled;
            record["hint"] = new[] { Round(element.DesiredSize.Width), Round(element.DesiredSize.Height) };
            record["width_range"] = new[] { element.MinWidth, element.MaxWidth };
            record["font"] = element is Control or TextBlock ? Font(element) : null;
            record["fg"] = element is Control or TextBlock ? Color(element.GetValue(TextElement.ForegroundProperty) as Brush) : null;
            record["bg"] = Background(element);
            record["margin"] = Edges(element, FrameworkElement.MarginProperty);
            record["padding"] = Edges(element, Control.PaddingProperty);
            record["border"] = Edges(element, Border.BorderThicknessProperty);
            record["tooltip"] = element.ToolTip as string;
            record["mouse_over"] = element.IsMouseOver;
            record["focused"] = element.IsKeyboardFocused;
            record["focusable"] = element.Focusable;
            record["tab_stop"] = System.Windows.Input.KeyboardNavigation.GetIsTabStop(element);
            record["pressed"] = current is ButtonBase { IsPressed: true };
            record["checked"] = current is ToggleButton toggle ? toggle.IsChecked : null;
            if (element is TextBlock text)
            {
                record["alignment"] = text.TextAlignment.ToString();
                record["trim"] = text.TextTrimming.ToString();
                record["wrap"] = text.TextWrapping.ToString();
            }
            if (element is Viewbox viewbox) record["stretch"] = viewbox.Stretch.ToString();
            if (current is System.Windows.Shapes.Path path)
            {
                record["geometry"] = path.Data?.Bounds.ToString();
                record["stroke"] = path.StrokeThickness;
            }
        }
        for (var child = 0; child < VisualTreeHelper.GetChildrenCount(current); child++)
            Walk(root, VisualTreeHelper.GetChild(current, child), index, depth + 1, elements, views);
        switch (current)
        {
            case DataGrid grid:
                views.Add(Grid(grid, root, index));
                break;
            case TreeView tree:
                views.Add(Tree(tree, root, index));
                break;
            case ItemsControl items when items is not TreeViewItem and not MenuItem && !items.Items.IsEmpty:
                views.Add(Items(items, root, index));
                break;
        }
    }

    private static Dictionary<string, object?> Grid(DataGrid grid, FrameworkElement root, int index)
    {
        var columns = new List<Dictionary<string, object?>>();
        var offset = grid.HeadersVisibility.HasFlag(DataGridHeadersVisibility.Row) ? Math.Max(0, grid.RowHeaderWidth) : 0;
        foreach (var column in grid.Columns.OrderBy(c => c.DisplayIndex))
        {
            columns.Add(new Dictionary<string, object?>
            {
                ["text"] = column.Header?.ToString(), ["size"] = Round(column.ActualWidth), ["x"] = Round(offset),
                ["hidden"] = column.Visibility != Visibility.Visible, ["alignment"] = Alignment(column),
            });
            offset += column.ActualWidth;
            if (columns.Count >= MaxColumns) break;
        }
        var rows = new List<Dictionary<string, object?>>();
        foreach (var row in Descendants(grid).OfType<DataGridRow>().Take(MaxItems))
            rows.Add(new Dictionary<string, object?>
            {
                ["rect"] = Coords(Bounds(row, root)), ["height"] = Round(row.ActualHeight), ["selected"] = row.IsSelected,
                ["cells"] = Descendants(row).OfType<DataGridCell>().Take(MaxColumns).Select(cell => new Dictionary<string, object?>
                {
                    ["rect"] = Coords(Bounds(cell, root)), ["bg"] = Color(cell.Background),
                    ["selected"] = cell.IsSelected, ["blocks"] = Blocks(cell, root),
                }).ToList(),
            });
        var headers = Descendants(grid).OfType<DataGridColumnHeader>().Take(MaxColumns).Select(header =>
            new Dictionary<string, object?>
            {
                ["text"] = header.Content?.ToString(), ["rect"] = Coords(Bounds(header, root)), ["blocks"] = Blocks(header, root),
            }).ToList();
        return new Dictionary<string, object?>
        {
            ["index"] = index, ["cls"] = grid.GetType().Name, ["name"] = grid.Name, ["pos"] = Point(grid, root),
            ["size"] = new[] { Round(grid.ActualWidth), Round(grid.ActualHeight) }, ["row_height"] = grid.RowHeight,
            ["headers_height"] = grid.ColumnHeaderHeight, ["frozen"] = grid.FrozenColumnCount,
            ["grid_lines"] = grid.GridLinesVisibility.ToString(),
            ["alternating"] = grid.AlternatingRowBackground is not null,
            ["columns"] = columns, ["header_cells"] = headers, ["rows"] = rows,
        };
    }

    private static string? Alignment(DataGridColumn column) =>
        (column as DataGridTextColumn)?.ElementStyle?.Setters.OfType<Setter>()
            .FirstOrDefault(s => s.Property == TextBlock.TextAlignmentProperty)?.Value?.ToString();

    /// <summary>Realized rows of a tree: the row box (HeaderBorder), the selection bar, text and icons.</summary>
    private static Dictionary<string, object?> Tree(TreeView tree, FrameworkElement root, int index)
    {
        var items = Descendants(tree).OfType<TreeViewItem>().Take(MaxItems).Select(node =>
        {
            var header = node.Template?.FindName("PART_Header", node) as FrameworkElement;
            var scope = header ?? node;
            var mark = node.Template?.FindName("SelectionMark", node) as FrameworkElement;
            var badge = Descendants(scope).OfType<Border>().FirstOrDefault(border => border.Name == "PhaseBadge");
            return new Dictionary<string, object?>
            {
                ["depth"] = Depth(node), ["rect"] = Coords(Bounds(node, root)),
                ["row"] = node.Template?.FindName("HeaderBorder", node) is FrameworkElement box ? Coords(Bounds(box, root)) : null,
                ["mark"] = mark is { Visibility: Visibility.Visible } ? Coords(Bounds(mark, root)) : null,
                ["badge"] = badge is { Visibility: Visibility.Visible } ? Coords(Bounds(badge, root)) : null,
                ["header_rect"] = header is null ? null : Coords(Bounds(header, root)),
                ["selected"] = node.IsSelected, ["visible"] = node.IsVisible, ["expanded"] = node.HasItems ? node.IsExpanded : null,
                ["children"] = node.Items.Count, ["blocks"] = Blocks(scope, root),
                ["icons"] = Descendants(scope).OfType<Viewbox>().Select(box => Coords(Bounds(box, root))).ToList(),
                ["padding"] = Edges(node, Control.PaddingProperty),
                ["tag"] = node.Tag?.ToString(),
            };
        }).ToList();
        return new Dictionary<string, object?>
        {
            ["index"] = index, ["cls"] = tree.GetType().Name, ["name"] = tree.Name, ["pos"] = Point(tree, root),
            ["size"] = new[] { Round(tree.ActualWidth), Round(tree.ActualHeight) }, ["items"] = items,
        };
    }

    private static Dictionary<string, object?> Items(ItemsControl control, FrameworkElement root, int index) => new()
    {
        ["index"] = index, ["cls"] = control.GetType().Name, ["name"] = control.Name, ["pos"] = Point(control, root),
        ["size"] = new[] { Round(control.ActualWidth), Round(control.ActualHeight) },
        ["items"] = Descendants(control).OfType<ContentPresenter>().Take(MaxItems).Select(presenter =>
            new Dictionary<string, object?>
            {
                ["text"] = Text(presenter), ["rect"] = Coords(Bounds(presenter, root)), ["blocks"] = Blocks(presenter, root),
            }).ToList(),
    };

    /// <summary>Every TextBlock under a scope with its own rectangle: the actually laid-out text.</summary>
    private static List<Dictionary<string, object?>> Blocks(DependencyObject scope, FrameworkElement root) =>
        Descendants(scope).OfType<TextBlock>().Take(24).Select(block => new Dictionary<string, object?>
        {
            ["text"] = block.Text, ["rect"] = Coords(Bounds(block, root)), ["alignment"] = block.TextAlignment.ToString(),
            ["font"] = Font(block), ["fg"] = Color(block.Foreground),
        }).ToList();

    internal static Rect Bounds(FrameworkElement element, Visual root)
    {
        try { return element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize)); }
        catch (InvalidOperationException) { return Rect.Empty; }   // popup or detached branch
    }

    internal static void Capture(FrameworkElement root, string path, int dpi = 96)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi / 96d),
            (int)Math.Ceiling(root.ActualHeight * dpi / 96d), dpi, dpi, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
            drawing.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static string? Text(FrameworkElement element) => element switch
    {
        TextBlock block => Short(block.Text),
        ContentControl { Content: string content } => Short(content),
        TextBox box => Short(box.Text),
        _ => null,
    };

    private static string Short(string text) => text.Length > 80 ? text[..80] : text;

    /// <summary>Resolved font of a Control or TextBlock (what Qt reports as widget.font()).</summary>
    private static Dictionary<string, object?> Font(FrameworkElement element)
    {
        var family = (FontFamily)element.GetValue(TextElement.FontFamilyProperty);
        return new Dictionary<string, object?>
        {
            ["family"] = family.Source.Split(',').Last().Trim().TrimStart('#'),
            ["size"] = Round((double)element.GetValue(TextElement.FontSizeProperty)),
            ["weight"] = ((FontWeight)element.GetValue(TextElement.FontWeightProperty)).ToOpenTypeWeight(),
            ["italic"] = (FontStyle)element.GetValue(TextElement.FontStyleProperty) == FontStyles.Italic,
        };
    }

    private static string? Background(FrameworkElement element) => element switch
    {
        Control control => Color(control.Background),
        Panel panel => Color(panel.Background),
        Border border => Color(border.Background),
        System.Windows.Shapes.Shape shape => Color(shape.Fill),
        _ => null,
    };

    private static string? Color(Brush? brush) => brush switch
    {
        null => null,
        SolidColorBrush solid => solid.Color.ToString()[^7..],
        _ => brush.GetType().Name.Replace("Brush", "").ToLowerInvariant(),
    };

    private static double[] Edges(FrameworkElement element, DependencyProperty property) =>
        element.GetValue(property) is Thickness thickness
            ? new[] { thickness.Left, thickness.Top, thickness.Right, thickness.Bottom } : new[] { 0d, 0d, 0d, 0d };

    private static double[] Point(FrameworkElement element, Visual root)
    {
        var bounds = Bounds(element, root);
        return new[] { Round(bounds.X), Round(bounds.Y) };
    }

    private static double[] Coords(Rect rect) => new[] { Round(rect.X), Round(rect.Y), Round(rect.Width), Round(rect.Height) };

    private static double Round(double value) => Math.Round(value, 2);

    private static int Depth(TreeViewItem node)
    {
        var depth = 0;
        for (var parent = ItemsControl.ItemsControlFromItemContainer(node); parent is TreeViewItem;
             parent = ItemsControl.ItemsControlFromItemContainer(parent))
            depth++;
        return depth;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
