using System.Collections.Specialized;
using System.Windows.Controls;
using System.Windows.Threading;

namespace GmcSmeta.App;

/// <summary>Shared lifecycle for synchronous scalar-column measurement.
/// The adapter owns the width rules, input signature and measurement cache.
/// No timers, row containers, SQL or editor commits.</summary>
internal sealed class GridColumnFitSchedule
{
    private readonly DataGrid _grid;
    private readonly Func<bool> _active, _current;
    private readonly Action _apply, _invalidate;
    private bool _queued;
    internal bool Suspended { get; set; }

    internal GridColumnFitSchedule(DataGrid grid, Func<bool>? active, Func<bool> current,
        Action apply, Action invalidate, bool invalidateOnLoad = false, Func<bool>? retainViewportFrame = null)
    {
        _grid = grid;
        _active = active ?? (() => true);
        _current = current;
        _apply = apply;
        _invalidate = invalidate;
        grid.Loaded += (_, _) => { if (invalidateOnLoad) Invalidate(); else Request(); };
        grid.Unloaded += (_, _) => Suspended = false;
        grid.IsVisibleChanged += (_, _) => Request();
        // Materials, like KP/Summary, retains its first fitted visible frame.
        // Recycling/scrolling changes containers, not the column profile.
        // Other document grids retain their established per-viewport policy.
        GridViewportOffsets.ObserveVisibleRows(grid, () =>
        {
            if (retainViewportFrame?.Invoke()!=true) Invalidate();
        });
        CollectionChangedEventManager.AddHandler(grid.Items, (_, e) =>
        {
            if (retainViewportFrame?.Invoke()==true && e.Action == NotifyCollectionChangedAction.Add &&
                e.NewStartingIndex > 0 && e.NewItems is { } added &&
                e.NewStartingIndex + added.Count == grid.Items.Count) return;
            Invalidate();
        });
        grid.CellEditEnding += (_, e) =>
        {
            if (e.EditAction == DataGridEditAction.Commit) Invalidate();
        };
        grid.LayoutUpdated += (_, _) => Request();
    }

    private bool Ready() => _active() && !Suspended && !_queued && _grid.IsLoaded && _grid.IsVisible &&
        _grid.ActualWidth > 0 && !GridEditInteraction.HasPendingEdit(_grid);

    // Do not inspect a realized cell on every LayoutUpdated when the cached fit is current.
    private bool NeedsFit() => Ready() && !_current() && !GridEditInteraction.HasLayoutBlockingEdit(_grid);

    internal void Invalidate()
    {
        _invalidate();
        Request();
    }

    internal void Request()
    {
        if (!NeedsFit()) return;
        _queued = true;
        _grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _queued = false;
            if (NeedsFit()) _apply();
        }));
    }
}
