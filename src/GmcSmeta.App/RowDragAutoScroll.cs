using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace GmcSmeta.App;

/// <summary>Owned by one native drag gesture; never sends input or moves focus.</summary>
internal sealed class RowDragAutoScroll : IDisposable
{
    private readonly DataGrid _grid;
    private readonly DispatcherTimer _timer;
    private Point? _point;
    private ScrollViewer? _scroll;
    private readonly DragEventHandler _over;
    private readonly DragEventHandler _leave;
    private readonly Action<Point>? _afterScroll;
    private bool _refreshQueued;
    private bool _disposed;
    internal RowDragAutoScroll(DataGrid grid, Action<Point>? afterScroll = null)
    {
        _grid = grid;
        _afterScroll = afterScroll;
        _over = (_, e) => _point = e.GetPosition(grid);
        _leave = (_, e) => { if (!new Rect(grid.RenderSize).Contains(e.GetPosition(grid))) _point = null; };
        grid.AddHandler(DragDrop.DragOverEvent, _over, true);
        grid.AddHandler(DragDrop.DragLeaveEvent, _leave, true);
        _timer = new DispatcherTimer(DispatcherPriority.Background, grid.Dispatcher) { Interval = TimeSpan.FromMilliseconds(80) };
        _timer.Tick += Tick;
        _timer.Start();
    }
    private void Tick(object? sender, EventArgs e)
    {
        if (_point is not Point point || !_grid.IsLoaded || !new Rect(_grid.RenderSize).Contains(point)) return;
        _scroll ??= Find<ScrollViewer>(_grid);
        if (_scroll is null) return;
        // Header area is reserved; scroll only in the rows viewport near its edges.
        var viewport = Find<ScrollContentPresenter>(_scroll);
        if (viewport is null) return;
        var bounds = viewport.TransformToAncestor(_grid).TransformBounds(new Rect(viewport.RenderSize));
        if (point.Y < bounds.Top || point.Y > bounds.Bottom) return;
        if (point.Y <= bounds.Top + 28) _scroll.LineUp();
        else if (point.Y >= bounds.Bottom - 28) _scroll.LineDown();
        else return;
        if (_afterScroll is null || _refreshQueued) return;
        _refreshQueued = true;
        _grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _refreshQueued = false;
            if (!_disposed && _point is Point current) _afterScroll(current);
        }));
    }
    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (Find<T>(child) is { } nested) return nested;
        }
        return null;
    }
    public void Dispose()
    {
        _disposed = true;
        _timer.Stop(); _timer.Tick -= Tick;
        _grid.RemoveHandler(DragDrop.DragOverEvent, _over);
        _grid.RemoveHandler(DragDrop.DragLeaveEvent, _leave);
    }
}
