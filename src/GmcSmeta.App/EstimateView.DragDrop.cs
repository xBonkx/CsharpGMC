using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

/// <summary>
/// Python PosTree drag & drop for normal "Как в КП" view only.
/// Drag the № cell: rows (including multiselection) move as roots with
/// components; systems retain subsections; subsections may switch parents.
/// Cursor displays a blue insertion edge. SQL revalidates and commits once.
/// </summary>
public partial class EstimateView
{
    private enum DragKind { Rows, RootSystem, Subsection }
    private sealed record DragPayload(int ContractId, string Revision,
        DragKind Kind, long[] Ids);
    private sealed record DragDestination(long SystemId, long? AfterId, string Description);
    private const string DragFormat = "GMC-Smeta-EstimateDrag/v1";

    private Point? _dragStart;
    private EditableEstimateRow? _dragStartRow;
    private EditableEstimateRow[]? _dragStartSelection;
    private EstimateInsertionAdorner? _dragMarker;
    private AdornerLayer? _dragMarkerLayer;
    private DragPayload? _activeDragPayload;
    private Point? _dragPointer;
    private bool _dragScrollQueued;
    private bool _dragMoving;

    // Modal position placement also works for main/dop documents. The mouse
    // drag gesture itself stays KP-only to preserve existing navigation.
    private bool CanReorderEstimateRows =>
        _estimate is { Locked: false } && !_serverConflict && !_detached &&
        ActiveEstimateWriter() && _visibleEstimateMode == "estimate" &&
        _publishedEstimateRevision == _serverRevision && !HasUnsettledCacheWrites &&
        Volatile.Read(ref _pendingWrites) == 0 &&
        _temporarySort == EstimateViewProjection.DocumentOrder &&
        _temporaryGroupMode is not (EstimateGroups.Same or EstimateGroups.Type or "list") &&
        !_flatTemporaryView && !_noPriceTemporaryView &&
        (!_inlineStagesOn || (_inlineStagesFilter == StageAllocationPresentation.All &&
            !_inlineStagesLoading && !_inlineStageCommandBusy && _inlineStagesData is { } data &&
            data.Revision == _serverRevision)) &&
        string.IsNullOrWhiteSpace(EstimateSearch.Text) &&
        !_refreshing && !HasActiveEstimateEdit();

    private bool CanPlaceEstimateRows => CanReorderEstimateRows && !_inlineStagesOn && IsDragPilot();

    private bool CanDragEstimate => _isKp && CanReorderEstimateRows && IsDragPilot();

    private bool IsDragPilot()
    {
        try
        {
            return new SqlConnectionStringBuilder(_sqlConnectionString).InitialCatalog
                .StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
    }

    private static T? VisualAncestor<T>(DependencyObject? source)
        where T : DependencyObject
    {
        for (var node = source; node is not null;)
        {
            if (node is T match) return match;
            node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private void EstimateGrid_DragMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _dragStartRow = null;
        _dragStartSelection = null;
        if (!CanDragEstimate || e.ChangedButton != MouseButton.Left ||
            EstimateGrid.IsReadOnly || e.OriginalSource is not DependencyObject hit ||
            VisualAncestor<Button>(hit) is not null)
            return;
        var cell = VisualAncestor<DataGridCell>(hit);
        var row = VisualAncestor<DataGridRow>(hit);
        if (row?.Item is not EditableEstimateRow item || item.IsVirtual ||
            cell?.Column?.Header?.ToString() != "№") return;
        _dragStart = e.GetPosition(EstimateGrid);
        _dragStartRow = item;
        // WPF can collapse Extended selection on a plain mouse-down on the
        // selected number cell. Capture it before default selection handling,
        // but only restore it once the pointer crosses the drag threshold.
        if (Keyboard.Modifiers == ModifierKeys.None && EstimateGrid.SelectedItems.Contains(item))
        {
            var picked = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
            if (picked.Length > 1 && CommandSelectionCurrent(picked) && picked.All(r => !r.IsSystem))
                _dragStartSelection = picked;
        }
    }

    private void EstimateGrid_DragMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _dragStartRow = null;
        _dragStartSelection = null;
    }

    private void EstimateGrid_DragMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragMoving || _dragStart is not Point start ||
            _dragStartRow is not EditableEstimateRow selected ||
            e.LeftButton != MouseButtonState.Pressed || !CanDragEstimate)
            return;
        var where = e.GetPosition(EstimateGrid);
        if (Math.Abs(where.X - start.X) < SystemParameters.MinimumHorizontalDragDistance + 3 &&
            Math.Abs(where.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance + 3)
            return;
        _dragStart = null;
        _dragStartRow = null;

        var captured = _dragStartSelection;
        _dragStartSelection = null;
        if (captured is not null && captured.Contains(selected) &&
            IsRealCommandSelection(captured) && captured.All(r => EstimateGrid.Items.Contains(r)))
        {
            EstimateGrid.SelectedItems.Clear();
            foreach (var member in captured) EstimateGrid.SelectedItems.Add(member);
        }
        var selection = EstimateGrid.SelectedItems
            .OfType<EditableEstimateRow>().ToList();
        if (!selection.Contains(selected)) selection = new List<EditableEstimateRow> { selected };
        if (!CommandSelectionCurrent(selection)) return;
        DragPayload? payload = null;
        if (selected.IsSystem)
        {
            if (selection.Count == 1)
            {
                payload = new DragPayload(_contractId, _serverRevision,
                    selected.ParentSystemId is null ? DragKind.RootSystem : DragKind.Subsection,
                    new long[] { selected.Source.SystemId });
            }
        }
        else if (selection.All(x => !x.IsSystem && !x.IsVirtual))
        {
            // Normalize selected components to their roots before sorting;
            // this preserves the original block order even for mixed roots/subs.
            var rootIds = selection.Select(x => x.Source.ParentPositionId ?? x.Id).ToHashSet();
            var ids = _rows.Where(x => !x.IsSystem && !x.IsSub && rootIds.Contains(x.Id))
                .Select(x => (long)x.Id).ToArray();
            if (ids.Length != rootIds.Count || ids.Length > EstimateDragPlan.MaxPositions) return;
            if (ids.Length > 0) payload = new DragPayload(
                _contractId, _serverRevision, DragKind.Rows, ids);
        }
        if (payload is null)
        {
            SetStatus("Перетаскивай либо позиции, либо одну систему или подраздел.", true);
            return;
        }

        try
        {
            _dragMoving = true;
            _activeDragPayload = payload;
            var dragData = new DataObject(DragFormat, payload);
            DragDrop.DoDragDrop(EstimateGrid, dragData, DragDropEffects.Move);
        }
        finally
        {
            _dragMoving = false;
            _activeDragPayload = null;
            _dragPointer = null;
            ClearDragMarker();
        }
    }

    private bool TryDragTarget(DragEventArgs e, out DragPayload payload,
        out DragDestination destination, out DataGridRow? rowVisual, out bool before)
    {
        payload = null!;
        destination = null!;
        rowVisual = null;
        before = false;
        if (!e.Data.GetDataPresent(DragFormat) ||
            e.Data.GetData(DragFormat) is not DragPayload data) return false;
        payload = data;
        return TryDragTargetAt(data, e.GetPosition(EstimateGrid), out destination, out rowVisual, out before);
    }

    private bool TryDragTargetAt(DragPayload data, Point point, out DragDestination destination,
        out DataGridRow? rowVisual, out bool before)
    {
        destination = null!;
        rowVisual = null;
        before = false;
        if (!CanDragEstimate || !ReferenceEquals(data, _activeDragPayload) ||
            data.ContractId != _contractId || data.Revision != _serverRevision ||
            data.Ids.Length == 0 || EstimateGrid.InputHitTest(point) is not DependencyObject hit)
            return false;
        rowVisual = VisualAncestor<DataGridRow>(hit);
        if (rowVisual?.Item is not EditableEstimateRow on ||
            on.IsVirtual || on.Id < 0) return false;
        before = EstimateGrid.TranslatePoint(point, rowVisual).Y < rowVisual.ActualHeight / 2;

        var sectionById = _rows.Where(x => x.IsSystem)
            .ToDictionary(x => (long)x.Source.SystemId);
        if (!sectionById.TryGetValue(on.Source.SystemId, out var section))
            return false;
        var rootSystemId = section.ParentSystemId ?? section.Source.SystemId;
        var draggingId = data.Ids[0];

        if (data.Kind == DragKind.RootSystem)
        {
            var all = _rows.Where(x => x.IsSystem && x.ParentSystemId is null)
                .Select(x => (long)x.Source.SystemId).ToArray();
            var at = Array.IndexOf(all, (long)rootSystemId);
            if (at < 0) return false;
            long? after = before
                ? at == 0 ? null : all[at - 1]
                : rootSystemId;
            if (after == draggingId) return false;
            destination = new DragDestination(rootSystemId, after,
                $"Система → {(after is long a ? "после " + sectionById[a].Name : "в начало")}");
            return true;
        }

        if (data.Kind == DragKind.Subsection)
        {
            if (_inlineStagesOn && sectionById[draggingId].ParentSystemId != rootSystemId)
                return false;
            long? after = null;
            if (section.ParentSystemId is not null)
            {
                var siblings = _rows.Where(x => x.IsSystem &&
                    x.ParentSystemId == rootSystemId)
                    .Select(x => (long)x.Source.SystemId).ToArray();
                var at = Array.IndexOf(siblings, (long)section.Source.SystemId);
                if (at < 0) return false;
                after = before
                    ? at == 0 ? null : siblings[at - 1]
                    : section.Source.SystemId;
            }
            if (after == draggingId) return false;
            destination = new DragDestination(rootSystemId, after,
                $"Подраздел → {sectionById[rootSystemId].Name}");
            return true;
        }

        // Python: drop on section header inserts immediately after header
        // (first row). On a component, normalise to its root.
        var targetSystem = (long)on.Source.SystemId;
        if (_inlineStagesOn && data.Ids.Any(id =>
            !_rows.Any(r => !r.IsSystem && r.Id == id && r.Source.SystemId == targetSystem)))
            return false;
        long? anchor = null;
        if (!on.IsSystem)
        {
            var root = on.Source.ParentPositionId ?? on.Id;
            if (data.Ids.Contains(root)) return false;
            if (before)
            {
                var roots = _rows.Where(x => !x.IsSystem && !x.IsSub &&
                    x.Source.SystemId == on.Source.SystemId)
                    .Select(x => (long)x.Id).ToArray();
                var at = Array.IndexOf(roots, (long)root);
                if (at < 0) return false;
                // A selected root cannot be an anchor. Walk back over the
                // moving block when dropping immediately before a survivor.
                var moving = data.Ids.ToHashSet();
                var prior = at - 1;
                while (prior >= 0 && moving.Contains(roots[prior])) prior--;
                anchor = prior < 0 ? null : roots[prior];
            }
            else anchor = root;
        }
        if (anchor is long onId && data.Ids.Contains(onId))
            return false;
        destination = new DragDestination(targetSystem, anchor,
            $"Позиции → {section.Name}" +
            (anchor is long id ? $" после строки {id}" : " в начало"));
        return true;
    }

    private void EstimateGrid_DragOver(object sender, DragEventArgs e)
    {
        _dragPointer = e.GetPosition(EstimateGrid);
        if (TryDragTarget(e, out _, out var destination,
            out var row, out var before))
        {
            e.Effects = DragDropEffects.Move;
            if (row is not null) MarkDragRow(row, before, destination.Description);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            ClearDragMarker();
        }
        e.Handled = true;
    }

    private void MarkDragRow(DataGridRow row, bool before, string description)
    {
        if (_dragMarker is null)
        {
            _dragMarkerLayer = AdornerLayer.GetAdornerLayer(EstimateGrid);
            if (_dragMarkerLayer is null) return;
            _dragMarker = new EstimateInsertionAdorner(EstimateGrid);
            _dragMarkerLayer.Add(_dragMarker);
        }
        _dragMarker.Show(row, before);
    }

    private void ClearDragMarker()
    {
        if (_dragMarker is not null) _dragMarkerLayer?.Remove(_dragMarker);
        _dragMarker = null;
        _dragMarkerLayer = null;
    }

    private void EstimateGrid_DragLeave(object sender, DragEventArgs e)
    {
        // WPF raises DragLeave when moving between cell descendants too.
        // Do not remove the indicator for a transition inside the grid.
        var point = e.GetPosition(EstimateGrid);
        if (new Rect(EstimateGrid.RenderSize).Contains(point)) return;
        _dragPointer = null;
        ClearDragMarker();
    }

    private void RefreshDragMarkerAfterScroll()
    {
        if (!_dragMoving || _activeDragPayload is null || _dragPointer is null || _dragScrollQueued) return;
        _dragScrollQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _dragScrollQueued = false;
            if (!_dragMoving || _activeDragPayload is not { } payload || _dragPointer is not Point point) return;
            if (TryDragTargetAt(payload, point, out var destination, out var row, out var before) && row is not null)
                MarkDragRow(row, before, destination.Description);
            else ClearDragMarker();
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private async void EstimateGrid_Drop(object sender, DragEventArgs e)
    {
        var valid = TryDragTarget(e, out var source, out var destination,
            out _, out _);
        _dragPointer = null;
        ClearDragMarker();
        e.Handled = true;
        if (!valid || _estimate is not { } snapshot ||
            !CommandWriteCurrent(snapshot, source.Revision)) return;
        if (source.Kind == DragKind.Rows)
        {
            var picked = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
            if (!CommandSelectionCurrent(picked) || picked.Any(row => row.IsSystem) ||
                !picked.Select(row => (long)(row.Source.ParentPositionId ?? row.Id)).ToHashSet().SetEquals(source.Ids))
                return;
            await MovePositionBlockAsync(snapshot, source.Revision, source.Ids,
                destination.SystemId, destination.AfterId, picked, destination.Description);
            return;
        }
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus(destination.Description + " — сохранение…", false);
        await _writeLock.WaitAsync();
        try
        {
            if (!CommandWriteCurrent(snapshot, source.Revision))
            {
                SetStatus("Смета изменилась во время перетаскивания. Обнови её.", true);
                return;
            }
            var response = await Task.Run(() => source.Kind switch
            {
                DragKind.RootSystem => SqlServerDatabase.DragSystem(
                    _sqlConnectionString, _contractId, source.Ids[0],
                    destination.AfterId, source.Revision),
                DragKind.Subsection => SqlServerDatabase.DragSubsection(
                    _sqlConnectionString, _contractId, source.Ids[0],
                    destination.SystemId, destination.AfterId, source.Revision),
                _ => SqlServerDatabase.DragPositions(
                    _sqlConnectionString, _contractId, source.Ids,
                    destination.SystemId, destination.AfterId, source.Revision),
            });
            if (!response.Saved)
            {
                _saveError = "Перенос не выполнен: " + response.Error;
                SetStatus(_saveError, true);
                if (response.Revision != _serverRevision) _serverConflict = true;
                return;
            }
            _serverRevision = response.Revision;
            _saveAwaitingReadback = true;
            if (source.Kind == DragKind.Rows)
                _focusAfterReload = checked((int)source.Ids[0]);
            else
                _focusSystemAfterReload = checked((int)source.Ids[0]);
            SetStatus(destination.Description + " ✓", false);
        }
        catch (Exception ex)
        {
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = "Перенос не подтверждён: " + ex.Message;
            SetStatus(_saveError, true);
            return;
        }
        finally
        {
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
                _reloadTimer.Start();
        }
        await ReloadDocumentAsync();
    }
}
