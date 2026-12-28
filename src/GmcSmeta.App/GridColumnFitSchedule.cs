using System.Collections.Specialized;
using System.ComponentModel;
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
    private bool _queued, _backgroundRequested;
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
        grid.LayoutUpdated += (_, _) => Request();
    }

    private bool Ready() => _active() && !Suspended && !_queued && _grid.IsLoaded && _grid.IsVisible &&
        _grid.ActualWidth > 0 && !GridEditInteraction.HasPendingEdit(_grid);

    // Do not inspect a realized cell on every LayoutUpdated when the cached fit is current.
    private bool NeedsFit() => Ready() && !_current() && !GridEditInteraction.HasLayoutBlockingEdit(_grid);

    internal void Invalidate()
    {
        _backgroundRequested = false; // a structural/profile change is not an edit fit
        _invalidate();
        Request();
    }

    internal void Request(DispatcherPriority priority = DispatcherPriority.Loaded)
    {
        // If a committed value needs more width while another editor is open,
        // keep its low-priority request until that editor really releases.
        if (priority == DispatcherPriority.Background) _backgroundRequested = true;
        if (!NeedsFit()) return;
        _queued = true;
        _grid.Dispatcher.BeginInvoke(_backgroundRequested ? DispatcherPriority.Background : priority, new Action(() =>
        {
            _queued = false;
            if (NeedsFit())
            {
                _backgroundRequested = false;
                _apply();
            }
        }));
    }
}

/// <summary>One low-priority stream of changed display rows for all column
/// fitters. Collection/source changes retire old work; an edit ending before
/// another handler vetoes it is not itself evidence of a committed row.</summary>
internal sealed class GridColumnEditWidths
{
    private const int RowsPerTurn = 64;
    private readonly DataGrid _grid;
    private readonly Func<bool> _active;
    private readonly Func<IReadOnlyList<object>, Task> _measure;
    private readonly Func<object?>? _modelOwner;
    private readonly Action? _fullFit;
    private readonly HashSet<object> _rows = new(ReferenceEqualityComparer.Instance);
    private readonly List<(object Row, DataGridCellEditEndingEventArgs Event, bool FullFit)> _commits = new();
    private object? _source, _models;
    private bool _queued;

    internal GridColumnEditWidths(DataGrid grid, Func<bool> active, Action<IReadOnlyList<object>> measure,
        Func<object?>? modelOwner=null, Func<object,DataGridColumn,bool>? fullEdit=null, Action? fullFit=null)
        : this(grid, active, rows => { measure(rows); return Task.CompletedTask; },modelOwner,fullEdit,fullFit) { }

    internal GridColumnEditWidths(DataGrid grid, Func<bool> active, Func<IReadOnlyList<object>, Task> measure,
        Func<object?>? modelOwner=null, Func<object,DataGridColumn,bool>? fullEdit=null, Action? fullFit=null)
    {
        _grid=grid; _active=active; _measure=measure; _modelOwner=modelOwner; _fullFit=fullFit;
        grid.CellEditEnding += (_, e) =>
        {
            if (!_active() || e.EditAction!=DataGridEditAction.Commit || e.Row.Item is not {} row ||
                !ReferenceEquals(grid.ItemContainerGenerator.ItemFromContainer(e.Row),row)) return;
            ObserveSource();
            // Some fitters are attached earlier than the native writer; sample
            // the FINAL Cancel flag below Input, after all handlers have run.
            _commits.Add((row,e,_fullFit is not null && fullEdit?.Invoke(row,e.Column)==true));
            Request();
        };
        CollectionChangedEventManager.AddHandler(grid.Items, (_, e) =>
        {
            // Appending the exact opening tail keeps the existing model refs.
            if (e.Action==NotifyCollectionChangedAction.Add && e.NewStartingIndex>0 &&
                e.NewItems is {} added && e.NewStartingIndex+added.Count==grid.Items.Count) return;
            Invalidate();
        });
        grid.Loaded += (_, _) => Request();
        grid.Unloaded += (_, _) => Invalidate();
        grid.IsVisibleChanged += (_, _) => Request();
        grid.LayoutUpdated += (_, _) => Request();
    }

    internal void Invalidate()
    {
        _rows.Clear(); _commits.Clear(); _source=_grid.ItemsSource; _models=_modelOwner?.Invoke();
    }

    private void ObserveSource()
    {
        if(!ReferenceEquals(_source,_grid.ItemsSource) || !ReferenceEquals(_models,_modelOwner?.Invoke())) Invalidate();
    }

    // Callers already own these exact rows in the current publication (e.g.
    // the changed values of a sparse ACK). No scanning Items/visible viewport.
    internal void QueueRows(IEnumerable<object> rows)
    {
        if(!_active())return;
        ObserveSource();
        foreach(var row in rows) _rows.Add(row);
        Request();
    }

    private bool CanMeasure() => _active() && _grid.IsLoaded && _grid.IsVisible;

    private bool TryBlockedRow(out object? blocked)
    {
        blocked=null;
        if(!GridEditInteraction.HasLayoutBlockingEdit(_grid))return true;
        // Do not sample an uncommitted replacement in the same row. Other
        // confirmed rows can be measured read-only; the fitter applies only idle.
        blocked=_grid.CurrentCell.Item;
        // During the native row-ending transition, focus may already be on
        // another row while the previous collection edit is still live.
        return blocked is not null &&
            !(_grid.Items is IEditableCollectionView {IsEditingItem:true,CurrentEditItem:{} editing} &&
                !ReferenceEquals(editing,blocked));
    }

    internal void Request()
    {
        if(_queued || (_rows.Count==0 && _commits.Count==0))return;
        ObserveSource();
        if(!_active()) { Invalidate(); return; }
        if(_commits.Count==0 && (!CanMeasure() || !TryBlockedRow(out var blocked) ||
            !_rows.Any(row=>!ReferenceEquals(row,blocked))))return;
        _queued=true;
        _grid.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(Run));
    }

    private async void Run()
    {
        try
        {
            ObserveSource();
            if(!_active()) { Invalidate(); return; }
            bool full=false;
            foreach(var (row,e,fullFit) in _commits)
                if(!e.Cancel)
                {
                    if(fullFit)full=true;
                    else _rows.Add(row);
                }
            _commits.Clear();
            if(full) { _rows.Clear(); _fullFit!(); return; }
            if(!CanMeasure() || !TryBlockedRow(out var blocked))return;
            var batch=_rows.Where(row=>!ReferenceEquals(row,blocked)).Take(RowsPerTurn).ToArray();
            foreach(var row in batch)_rows.Remove(row);
            if(batch.Length!=0)await _measure(batch);
        }
        catch(Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        finally { _queued=false; Request(); }
    }
}
