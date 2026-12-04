using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>Mouse-transparent moving copy of the act header, with edge scrolling.</summary>
internal sealed class KsTreeDragFeedback : Adorner, IDisposable
{
    private readonly TreeView _tree;
    private readonly AdornerLayer _layer;
    private readonly VisualBrush _preview;
    private readonly Size _size;
    private readonly ScrollViewer? _scroll;
    private Point _pointer;
    private bool _visible;
    private long _lastScroll;

    private KsTreeDragFeedback(TreeView tree, FrameworkElement header, AdornerLayer layer) : base(tree)
    {
        _tree = tree;
        _layer = layer;
        _preview = new VisualBrush(header) { Stretch = Stretch.Fill };
        _size = new Size(header.ActualWidth, header.ActualHeight);
        _scroll = Descendant<ScrollViewer>(tree);
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    internal static KsTreeDragFeedback? Start(TreeView tree, TreeViewItem? source)
    {
        if (source?.Template?.FindName("HeaderBorder", source) is not FrameworkElement header ||
            header.ActualWidth <= 0 || header.ActualHeight <= 0 ||
            AdornerLayer.GetAdornerLayer(tree) is not { } layer) return null;
        var feedback = new KsTreeDragFeedback(tree, header, layer);
        layer.Add(feedback);
        return feedback;
    }

    internal void Move(Point pointer)
    {
        _pointer = pointer;
        _visible = true;
        // OLE repeats DragOver even while stationary at the viewport edge.
        // Throttle scrolling independently of the volume of mouse events.
        if (_scroll is not null && Environment.TickCount64 - _lastScroll >= 90)
        {
            var top = _scroll.TranslatePoint(new Point(), _tree).Y;
            var bottom = top + _scroll.ActualHeight;
            if (pointer.Y < top + 24) _scroll.LineUp();
            else if (pointer.Y > bottom - 24) _scroll.LineDown();
            _lastScroll = Environment.TickCount64;
        }
        InvalidateVisual();
    }

    internal void Hide()
    {
        _visible = false;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!_visible || _tree.ActualWidth < 2 || _tree.ActualHeight < 2) return;
        var width = Math.Min(_size.Width, Math.Max(1, _tree.ActualWidth - 12));
        var rect = new Rect(Math.Clamp(_pointer.X + 12, 0, Math.Max(0, _tree.ActualWidth - width)),
            Math.Clamp(_pointer.Y + 12, 0, Math.Max(0, _tree.ActualHeight - _size.Height)), width, _size.Height);
        dc.PushClip(new RectangleGeometry(new Rect(_tree.RenderSize)));
        dc.PushOpacity(0.7);
        dc.DrawRoundedRectangle(Brushes.White, new Pen(Brushes.DodgerBlue, 1), rect, 4, 4);
        dc.DrawRectangle(_preview, null, rect);
        dc.Pop();
        dc.Pop();
    }

    public void Dispose()
    {
        _layer.Remove(this);
        _preview.Visual = null;
    }

    private static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (Descendant<T>(child) is { } nested) return nested;
        }
        return null;
    }
}
