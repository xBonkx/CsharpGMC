using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>Paints the insertion edge without altering the measured row or intercepting the mouse.</summary>
internal sealed class EstimateInsertionAdorner : Adorner
{
    private readonly FrameworkElement _grid;
    private AdornerLayer? _layer;
    private FrameworkElement? _row;
    private object? _item;
    private bool _before;
    private string _description = "";
    private static readonly Pen Line = CreatePen();

    private static Pen CreatePen()
    {
        var pen = new Pen(Brushes.DodgerBlue, 2);
        pen.Freeze();
        return pen;
    }

    public EstimateInsertionAdorner(FrameworkElement grid) : base(grid)
    {
        _grid = grid;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    internal static EstimateInsertionAdorner? Attach(FrameworkElement grid)
    {
        if (AdornerLayer.GetAdornerLayer(grid) is not { } layer) return null;
        var marker = new EstimateInsertionAdorner(grid) { _layer = layer };
        layer.Add(marker);
        return marker;
    }

    internal static void Clear(ref EstimateInsertionAdorner? marker)
    {
        if (marker is not null) marker._layer?.Remove(marker);
        marker = null;
    }

    public void Show(DataGridRow row, bool before, string description = "") =>
        SetTarget(row, row.Item, before, description);

    // A tree's item includes its children; the header alone defines the insertion edge.
    public void ShowHeader(FrameworkElement header) => ShowHeader(header, false);

    public void ShowHeader(FrameworkElement header, bool before) =>
        SetTarget(header, header.DataContext, before, "");

    private void SetTarget(FrameworkElement target, object? item, bool before, string description)
    {
        _row = target;
        _item = item;
        _before = before;
        _description = description;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_row is not { } visual || !visual.IsVisible || !visual.IsDescendantOf(_grid)) return;
        if (visual is DataGridRow row ? !ReferenceEquals(_item, row.Item) :
            !ReferenceEquals(_item, visual.DataContext)) return;
        var edge = visual.TranslatePoint(new Point(0, _before ? 0 : visual.ActualHeight), _grid).Y;
        var bounds = new Rect(_grid.RenderSize);
        // Keep the edge inside the rows viewport, never over the header or scrollbars.
        for (DependencyObject? node = VisualTreeHelper.GetParent(visual);
            node is not null && !ReferenceEquals(node, _grid);
            node = VisualTreeHelper.GetParent(node))
        {
            if (node is not ScrollContentPresenter viewport) continue;
            bounds.Intersect(viewport.TransformToAncestor(_grid)
                .TransformBounds(new Rect(viewport.RenderSize)));
            break;
        }
        if (bounds.IsEmpty || edge < bounds.Top - 0.5 || edge > bounds.Bottom + 0.5 ||
            bounds.Height < 2 || bounds.Width < 2) return;
        var y = Math.Clamp(edge, bounds.Top + 1, bounds.Bottom - 1);
        dc.PushClip(new RectangleGeometry(bounds));
        dc.DrawLine(Line, new Point(bounds.Left, y), new Point(bounds.Right, y));
        if (_description.Length > 0 && bounds.Height >= 26 && bounds.Width >= 80)
        {
            var text = new FormattedText(_description, System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            text.MaxTextWidth = Math.Max(1, bounds.Width - 24);
            text.MaxLineCount = 1;
            text.Trimming = TextTrimming.CharacterEllipsis;
            var top = y + 3 + text.Height + 6 <= bounds.Bottom ? y + 3 : y - text.Height - 9;
            var label = new Rect(bounds.Left + 8, Math.Clamp(top, bounds.Top, bounds.Bottom - text.Height - 6), text.Width + 12, text.Height + 6);
            dc.DrawRoundedRectangle(Brushes.DodgerBlue, null, label, 3, 3);
            dc.DrawText(text, new Point(label.Left + 6, label.Top + 3));
        }
        dc.Pop();
    }
}
