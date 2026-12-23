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
/// Drag the explicit grip: rows (including multiselection) move as roots with
/// components; systems retain subsections; subsections may switch parents.
/// Cursor displays a blue insertion edge. SQL revalidates and commits once.
/// </summary>
public partial class EstimateView
{
    private enum DragKind { Rows, RootSystem, Subsection }
    private sealed record ScopedDragBasis(EstimateDocument Snapshot, SqlWriteFeedCursor Cursor,
        SqlSectionIdentity Identity, string Nonce, Guid Owner, string Connection, EditableEstimateRow[] Selection,
        DragGesture? Gesture = null, ScopedTransferSelectionWatch? SelectionWatch = null,
        bool TransferAdmittedAtStart = false);
    private sealed record DragPayload(int ContractId, string Revision,
        DragKind Kind, long[] Ids, EstimateDocument? Preview, ScopedDragBasis? Scoped = null)
    {
        internal EstimateRowViewIndex.DragPositionSelection? Positions { get; init; }
        internal EstimateDocument? ScopedSnapshot => Scoped?.Snapshot;
    }
    private sealed record DragDestination(long SystemId, long? AfterId, string Description);
    private const string DragFormat = "GMC-Smeta-EstimateDrag/v1";

    private sealed record DragGesture(Point Start, EditableEstimateRow Row, EditableEstimateRow[] Selection,
        object? Source, EstimateDocument? Snapshot, EstimateDocument? Preview, long Visit, Window Window,
        int StageVersion, bool InlineStages);
    private DragGesture? _dragStart;
    private EstimateInsertionAdorner? _dragMarker;
    private AdornerLayer? _dragMarkerLayer;
    private DragPayload? _activeDragPayload;
    private Point? _dragPointer;
    private bool _dragScrollQueued;
    private bool _dragMoving;
    private TaskCompletionSource<bool>? _queuedDragCompletion;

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

    // Outside a KP, expose only the existing S-01 command for moving positions
    // between systems. Other drag gestures and legacy owners stay unchanged.
    private bool CanDragEstimate => !IsMovePickerPinned &&
        (_scopedReadNonce is not null
            ? _estimate is { } snapshot && _scopedCursor is { IsPartial: false } &&
                (_isKp
                    ? ScopedStructureContextReady(snapshot, allowInlineOrder: true) && ScopedOrderViewReady
                    : ScopedPositionTransferContextReady(snapshot))
            : _isKp && IsDragPilot() && (CanReorderEstimateRows || CanQueueMovePlacement));

    private IReadOnlyList<EditableEstimateRow> DragRows => _movePreviewIndex?.Rows ?? _rows;

    private bool IsLiveDragRow(EditableEstimateRow row)
    {
        if (row.IsVirtual || (row.IsAreaSummary && !IsAreaStructuralRoot(row)) ||
            row.Source.SystemId <= 0 || (!row.IsSystem && row.Id <= 0)) return false;
        var index = _movePreviewIndex ?? RowViewIndex;
        return ReferenceEquals(row.IsSystem ? index.FindSection(row.Source.SystemId)
            : index.ByPositionId.GetValueOrDefault(row.Id), row);
    }

    private bool DragSelectionReal(IReadOnlyList<EditableEstimateRow> rows) =>
        rows.Count > 0 && rows.All(IsLiveDragRow);

    private bool DragSelectionMatches(IReadOnlyList<EditableEstimateRow> rows) =>
        EstimateGrid.SelectedItems.Count == rows.Count &&
        EstimateGrid.SelectedItems.OfType<EditableEstimateRow>()
            .SequenceEqual(rows, ReferenceEqualityComparer.Instance);

    private bool DragSelectionCurrent(IReadOnlyList<EditableEstimateRow> rows) =>
        DragSelectionMatches(rows) && DragSelectionReal(rows);

    // Per-pointer checks use the captured selection's invalidation event,
    // not a re-enumeration of all selected rows or the full table.
    private bool ScopedDragContextCurrent(ScopedDragBasis basis) =>
        basis.SelectionWatch is { Changed: false } && EstimateGrid.SelectedItems.Count == basis.Selection.Length &&
        basis.Gesture is { } gesture && gesture.Visit == _scopedEstimateVisit &&
        gesture.StageVersion == _inlineStagesVersion && gesture.InlineStages == _inlineStagesOn &&
        !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
        _visibleEstimateMode == "estimate" &&
        ReferenceEquals(gesture.Window, Window.GetWindow(this)) &&
        ReferenceEquals(gesture.Source, EstimateGrid.ItemsSource) &&
        ReferenceEquals(basis.Snapshot, _estimate) &&
        basis.Nonce == _scopedReadNonce && basis.Owner == _scopedSession &&
        basis.Connection == _sqlConnectionString && basis.Identity == _scopedStructureIdentity &&
        _scopedCursor?.IsCompletedContinuationOf(basis.Cursor) == true;

    // Immediately before FIFO reservation use the exact selection again.
    // The command already marked itself pending; don't use the idle gate.
    private bool ScopedDragOwnerCurrent(ScopedDragBasis basis) =>
        ScopedDragContextCurrent(basis) && DragSelectionMatches(basis.Selection);

    private bool DragPayloadCurrent(DragPayload data) =>
        data.ContractId == _contractId && data.Ids.Length > 0 &&
        (_scopedReadNonce is not null
            ? data.Scoped is { } basis && data.Preview is null &&
                ScopedDragContextCurrent(basis) &&
                ScopedStructureContextReady(basis.Snapshot, allowInlineOrder: data.Kind == DragKind.Rows) && ScopedOrderViewReady
            : data.ScopedSnapshot is null && (data.Preview is null
                ? CanReorderEstimateRows && data.Revision == _serverRevision
                : CanQueueMovePlacement && ReferenceEquals(data.Preview, _movePreview) &&
                    data.Revision == _publishedEstimateRevision));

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

    // Reuse the guarded F2/context-menu rename route rather than enabling
    // the position cell editor for a system header (it has no section save path).
    private bool TryRenameSectionOnDoubleClick(MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ClickCount != 2 ||
            Keyboard.Modifiers != ModifierKeys.None || (EstimateGrid.IsReadOnly && _scopedReadNonce is null) ||
            !EstimateGrid.IsEnabled || _visibleEstimateMode != "estimate" ||
            e.OriginalSource is not DependencyObject hit ||
            VisualAncestor<Button>(hit) is not null || GridEditInteraction.IsEditorInput(hit) ||
            GridEditInteraction.HasActiveCellEditor(EstimateGrid))
            return false;
        var cell = VisualAncestor<DataGridCell>(hit);
        var row = VisualAncestor<DataGridRow>(hit);
        if (cell?.Column != NameColumn || VisualAncestor<DataGrid>(cell) != EstimateGrid ||
            row?.Item is not EditableEstimateRow { IsSystem: true, IsVirtual: false } section ||
            !ReferenceEquals(cell.DataContext, section) ||
            !ReferenceEquals(EstimateGrid.CurrentCell.Item, section) ||
            !ReferenceEquals(EstimateGrid.CurrentItem, section) ||
            !ReferenceEquals(EstimateGrid.SelectedItem, section) ||
            EstimateGrid.SelectedItems.Count != 1 || !IsRealCommandRow(section) ||
            !(_scopedReadNonce is not null && _estimate is { } scopedDocument
                ? ScopedStructureReady(scopedDocument, new[] { section }, reorder: false)
                : CanAppendImport(_serverRevision)))
            return false;

        e.Handled = true;
        RenameSection_Click(EstimateGrid, e);
        return true;
    }

    private void EstimateGrid_DragMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        if (TryRenameSectionOnDoubleClick(e)) return;
        if (e.OriginalSource is not DependencyObject hit || VisualAncestor<RowDragHandle>(hit) is null) return;
        e.Handled = true; // unavailable grips must not fall through to range selection
        if (!CanDragEstimate || e.ChangedButton != MouseButton.Left ||
            (EstimateGrid.IsReadOnly && _scopedReadNonce is null) ||
            VisualAncestor<Button>(hit) is not null)
            return;
        var cell = VisualAncestor<DataGridCell>(hit);
        var row = VisualAncestor<DataGridRow>(hit);
        if (row?.Item is not EditableEstimateRow item || (!_isKp && item.IsSystem) || !IsLiveDragRow(item) || cell is null ||
            e.ClickCount != 1 || cell.IsEditing || GridEditInteraction.IsEditorInput(hit) ||
            Keyboard.Modifiers != ModifierKeys.None || Window.GetWindow(this) is not { } window) return;
        var source = EstimateGrid.ItemsSource;
        var snapshot = _estimate;
        var preview = _movePreview;
        var visit = _scopedEstimateVisit;
        var stageVersion = _inlineStagesVersion;
        var inlineStages = _inlineStagesOn;
        // The handled preview event already prevents native range selection.
        // Leave an existing multi-selection intact: clearing/re-adding it
        // synchronously raises callbacks and can retarget the gesture.
        if (!GridSelectionScope.IsSelectedRow(EstimateGrid, item) &&
            !GridSelectionScope.SelectSingleRow(EstimateGrid, item)) return;
        var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (!ReferenceEquals(source, EstimateGrid.ItemsSource) || !ReferenceEquals(snapshot, _estimate) ||
            !ReferenceEquals(preview, _movePreview) || visit != _scopedEstimateVisit ||
            !ReferenceEquals(window, Window.GetWindow(this)) || stageVersion != _inlineStagesVersion ||
            inlineStages != _inlineStagesOn || !selection.Contains(item) || !DragSelectionCurrent(selection)) return;
        _dragStart = new(e.GetPosition(EstimateGrid), item, selection, source, snapshot, preview, visit,
            window, stageVersion, inlineStages);
    }

    private void EstimateGrid_DragMouseUp(object sender, MouseButtonEventArgs e) => _dragStart = null;

    private void EstimateGrid_DragMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragMoving || _dragStart is not { } gesture ||
            e.LeftButton != MouseButtonState.Pressed || !CanDragEstimate)
            return;
        var where = e.GetPosition(EstimateGrid);
        if (Math.Abs(where.X - gesture.Start.X) < SystemParameters.MinimumHorizontalDragDistance + 3 &&
            Math.Abs(where.Y - gesture.Start.Y) < SystemParameters.MinimumVerticalDragDistance + 3)
            return;
        _dragStart = null;

        var selected = gesture.Row;
        var selection = gesture.Selection;
        if (gesture.Visit != _scopedEstimateVisit || !ReferenceEquals(gesture.Source, EstimateGrid.ItemsSource) ||
            !ReferenceEquals(gesture.Snapshot, _estimate) || !ReferenceEquals(gesture.Preview, _movePreview) ||
            !ReferenceEquals(gesture.Window, Window.GetWindow(this)) || gesture.StageVersion != _inlineStagesVersion ||
            gesture.InlineStages != _inlineStagesOn || !DragSelectionCurrent(selection)) return;
        if (selected.IsSystem && _scopedReadNonce is null && !IsDragPilot())
            return;
        if (selection.Length > 1 && selection.Any(row => row.IsSystem))
        {
            SetStatus("Перетаскивай либо позиции, либо одну систему или подраздел.", true);
            return;
        }
        var scopedSnapshot = _scopedReadNonce is not null ? _estimate : null;
        var transferAdmitted = scopedSnapshot is not null && !selected.IsSystem &&
            ScopedPositionTransferContextReady(scopedSnapshot);
        if (scopedSnapshot is not null &&
            !(ScopedStructureReady(scopedSnapshot, selection, reorder: true) &&
                (selected.IsSystem || ScopedPositionOrderAdmitted)) &&
            !transferAdmitted)
        {
            SetStatus("Перенос выбранных строк недоступен в текущем режиме S-01.", true);
            return;
        }
        var preview = scopedSnapshot is null && CanQueueMovePlacement ? _movePreview : null;
        var dragRevision = preview is null ? _serverRevision : _publishedEstimateRevision;
        DragPayload? payload = null;
        if (selected.IsSystem)
        {
            if (selection.Length == 1)
            {
                payload = new DragPayload(_contractId, dragRevision,
                    selected.ParentSystemId is null ? DragKind.RootSystem : DragKind.Subsection,
                    new long[] { selected.Source.SystemId }, preview);
            }
        }
        else if (selection.All(x => !x.IsSystem && !x.IsVirtual))
        {
            // The index retains the displayed order and stationary anchors.
            // Normalize components to roots without scanning the full view.
            var index = _movePreviewIndex ?? RowViewIndex;
            var roots = index.FreezeDragPositions(selection.Select(x => x.Source.ParentPositionId ?? x.Id));
            if (roots is not null)
                payload = new DragPayload(_contractId, dragRevision, DragKind.Rows, roots.Ids, preview) { Positions = roots };
        }
        if (payload is null)
        {
            SetStatus("Перетаскивай либо позиции, либо одну систему или подраздел.", true);
            return;
        }

        // Keep the gesture watch through the routed drag loop. An accepted
        // cross-section drop starts its own watch before yielding to its worker.
        using var selectionWatch = scopedSnapshot is null ? null : new ScopedTransferSelectionWatch(EstimateGrid, watchItems: true);
        if (scopedSnapshot is not null)
        {
            if (_scopedCursor is not { IsPartial: false } cursor ||
                _scopedReadNonce is not { } nonce || _scopedStructureIdentity is not { } identity)
                return;
            // DoDragDrop runs routed callbacks before returning. Preserve the
            // displayed tree, native owner and selection across that loop.
            payload = payload with { Scoped = new(scopedSnapshot, cursor, identity, nonce,
                _scopedSession, _sqlConnectionString, selection, gesture, selectionWatch, transferAdmitted) };
        }

        try
        {
            _dragMoving = true;
            _activeDragPayload = payload;
            if (payload.Preview is not null)
                _queuedDragCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var dragData = new DataObject(DragFormat, payload);
            SetStatus("Тяните к синей линии: перед строкой или после неё. Esc — отмена.", false);
            using var scrolling = new RowDragAutoScroll(EstimateGrid);
            DragDrop.DoDragDrop(EstimateGrid, dragData, DragDropEffects.Move);
        }
        finally
        {
            _dragMoving = false;
            _activeDragPayload = null;
            var completion = _queuedDragCompletion;
            _queuedDragCompletion = null;
            completion?.TrySetResult(true);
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
        if (!CanDragEstimate || (!_isKp && data.Kind != DragKind.Rows) ||
            !ReferenceEquals(data, _activeDragPayload) || !DragPayloadCurrent(data) || EstimateGrid.InputHitTest(point) is not DependencyObject hit)
            return false;
        rowVisual = VisualAncestor<DataGridRow>(hit);
        if (rowVisual?.Item is not EditableEstimateRow on ||
            !IsLiveDragRow(on)) return false;
        before = EstimateGrid.TranslatePoint(point, rowVisual).Y < rowVisual.ActualHeight / 2;

        var rows = DragRows;
        var index = _movePreviewIndex ?? RowViewIndex;
        if (index.FindSection(on.Source.SystemId) is not { } section)
            return false;
        var rootSystemId = section.ParentSystemId ?? section.Source.SystemId;
        var draggingId = data.Ids[0];

        if (data.Kind == DragKind.RootSystem)
        {
            var all = rows.Where(x => x.IsSystem && x.ParentSystemId is null)
                .Select(x => (long)x.Source.SystemId).ToArray();
            var at = Array.IndexOf(all, (long)rootSystemId);
            if (at < 0) return false;
            long? after = before
                ? at == 0 ? null : all[at - 1]
                : rootSystemId;
            if (after == draggingId) return false;
            destination = new DragDestination(rootSystemId, after,
                $"Система → {(after is long a ? "после " + index.SectionName((int)a, "") : "в начало")}");
            return true;
        }

        if (data.Kind == DragKind.Subsection)
        {
            if (index.FindSection((int)draggingId) is not { } movingSection ||
                movingSection.ParentSystemId != rootSystemId &&
                (data.ScopedSnapshot is not null && !ScopedSubsectionReparentReady ||
                    _inlineStagesOn || _doc.IsStage || data.Preview?.MoneyFromStages == true))
                return false;
            long? after = null;
            if (section.ParentSystemId is not null)
            {
                var siblings = rows.Where(x => x.IsSystem &&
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
                $"Подраздел → {index.SectionName(rootSystemId, "")}");
            return true;
        }

        // Python: drop on section header inserts immediately after header
        // (first row). On a component, normalise to its root.
        var targetSystem = (long)on.Source.SystemId;
        if (data.Positions is not { } positions) return false;
        var sameSystem = positions.SingleSourceSystem == targetSystem;
        if (!_isKp && sameSystem) return false;
        if (data.Scoped is { } scoped && (sameSystem ? !ScopedPositionOrderAdmitted :
                !scoped.TransferAdmittedAtStart || !ScopedPositionTransferContextReady(scoped.Snapshot)) ||
            !sameSystem && (_inlineStagesOn || _doc.IsStage || data.Preview?.MoneyFromStages == true)) return false;
        long? anchor = null;
        if (on.IsSystem) before = false;
        else if (!positions.TryGetAnchor(on.Source.ParentPositionId ?? on.Id, targetSystem, before, out anchor))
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
        _dragMarker.Show(row, before, before ? "Вставить перед строкой" : "Вставить после строки / в раздел");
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
        if (!valid || _estimate is not { } snapshot)
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        if (source.ScopedSnapshot is not null)
        {
            await DropScopedOrderAsync(snapshot, source, destination);
            return;
        }
        if (source.Preview is { } preview)
        {
            QueueDragPlacement(preview, source, destination);
            return;
        }
        if (!CommandWriteCurrent(snapshot, source.Revision)) return;
        if (source.Kind == DragKind.Rows)
        {
            var picked = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
            if (!CommandSelectionCurrent(picked, allowAreaSummary: true) || picked.Any(row => row.IsSystem) ||
                !picked.Select(row => (long)(row.Source.ParentPositionId ?? row.Id)).ToHashSet().SetEquals(source.Ids))
                return;
            await MovePositionBlockAsync(snapshot, source.Revision, source.Ids,
                destination.SystemId, destination.AfterId, picked, destination.Description,
                allowFollowupSteps: true);
            return;
        }
        var selected = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (selected.Length != 1 || !selected[0].IsSystem || source.Ids.Length != 1 ||
            selected[0].Source.SystemId != source.Ids[0] || !CommandSelectionCurrent(selected)) return;
        if (source.Kind is not (DragKind.RootSystem or DragKind.Subsection)) return;
        await MoveSectionWithPreviewAsync(snapshot, source.Revision, selected[0],
            source.Kind == DragKind.Subsection ? destination.SystemId : null,
            destination.AfterId, destination.Description, allowFollowupSteps: true);
    }

    private async Task DropScopedOrderAsync(EstimateDocument snapshot, DragPayload source, DragDestination destination)
    {
        if (source.Scoped is not { } basis || !DragPayloadCurrent(source) ||
            !ReferenceEquals(snapshot, basis.Snapshot) || !DragSelectionCurrent(basis.Selection)) return;
        var selected = basis.Selection;
        bool OwnerCurrent() => ScopedDragOwnerCurrent(basis) && ScopedOrderViewReady &&
            (!_inlineStagesOn || ScopedInlinePositionOrderReady) &&
            !_serverConflict && _publishedEstimateRevision == _serverRevision && !HasActiveEstimateEdit();
        if (source.Kind == DragKind.Rows && selected.Any(row => row.Source.SystemId != destination.SystemId))
        {
            if (CaptureScopedPositionTransferOwner(selected, allowAreaSummary: true) is not { } transferOwner) return;
            await MoveScopedPositionBlockAsync(source.Ids, destination.SystemId, destination.AfterId, selected,
                ownerCurrent: () => OwnerCurrent() && transferOwner(), allowAreaSummary: true);
            return;
        }
        if (!ScopedStructureReady(snapshot, selected, reorder: true)) return;
        EstimateMovePreview.ArrowStep? step;
        var allowReparent = false;
        if (source.Kind == DragKind.Rows)
        {
            if (!ScopedPositionOrderBasisCurrent(basis) ||
                selected.Any(r => r.IsSystem || r.Source.SystemId != destination.SystemId) ||
                !selected.Select(r => (long)(r.Source.ParentPositionId ?? r.Id)).ToHashSet().SetEquals(source.Ids)) return;
            // The routed drag watch ends when DoDragDrop returns. Keep a second watch
            // across off-dispatcher planning, including reset/reselect of the same rows.
            using var watch = new ScopedTransferSelectionWatch(EstimateGrid, watchItems: true);
            var cursor = _scopedCursor;
            var observed = _scopedFeedCursor;
            var ids = source.Ids;
            var system = destination.SystemId;
            var after = destination.AfterId;
            await ApplyScopedOrderAsync(snapshot, selected, null, target: system,
                ownerBeforeAdmission: () => OwnerCurrent() && !watch.Changed && ScopedPositionOrderAdmitted &&
                    ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(observed, _scopedFeedCursor),
                planPosition: () => EstimateMovePreview.TryPlanPositionPlacement(snapshot, ids, system, after,
                    allowCrossSystem: false)?.Preview);
            return;
        }
        else
        {
            if (selected.Length != 1 || !selected[0].IsSystem || source.Ids.Length != 1 ||
                selected[0].Source.SystemId != source.Ids[0] ||
                source.Kind is not (DragKind.RootSystem or DragKind.Subsection)) return;
            long? parent = source.Kind == DragKind.Subsection ? destination.SystemId : null;
            allowReparent = selected[0].ParentSystemId != parent &&
                source.Kind == DragKind.Subsection && ScopedSubsectionReparentReady;
            step = EstimateMovePreview.TryPlanSectionPlacement(snapshot, source.Ids[0], parent,
                destination.AfterId, allowReparent: allowReparent);
        }
        // The preview is used only to describe the complete requested tree.
        // Financial projections are published by the authoritative readback.
        if (step is not null && (!step.ChangesMoneyOwner || allowReparent))
            await ApplyScopedOrderAsync(snapshot, selected, step.Preview,
                ownerBeforeAdmission: () => OwnerCurrent() && (source.Kind == DragKind.Rows
                    ? ScopedPositionOrderAdmitted : _scopedFeedKinds?.Contains(SqlSectionOrderCommand.FixtureKind) == true),
                moneyPending: step.ChangesMoneyOwner, target: destination.SystemId);
    }

    private void QueueDragPlacement(EstimateDocument preview, DragPayload source, DragDestination destination)
    {
        if (!DragPayloadCurrent(source) || !ReferenceEquals(preview, _movePreview)) return;
        var selected = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (!DragSelectionCurrent(selected)) return;
        EstimateMovePreview.ArrowStep? step;
        if (source.Kind == DragKind.Rows)
        {
            if (selected.Any(r => r.IsSystem) ||
                !selected.Select(r => (long)(r.Source.ParentPositionId ?? r.Id)).ToHashSet().SetEquals(source.Ids)) return;
            step = EstimateMovePreview.TryPlanPositionPlacement(preview, source.Ids,
                destination.SystemId, destination.AfterId, allowCrossSystem: !_inlineStagesOn && !_doc.IsStage);
        }
        else
        {
            if (selected.Length != 1 || !selected[0].IsSystem || source.Ids.Length != 1 ||
                selected[0].Source.SystemId != source.Ids[0] ||
                source.Kind is not (DragKind.RootSystem or DragKind.Subsection)) return;
            step = EstimateMovePreview.TryPlanSectionPlacement(preview, source.Ids[0],
                source.Kind == DragKind.Subsection ? destination.SystemId : null, destination.AfterId,
                allowReparent: !_inlineStagesOn && !_doc.IsStage);
        }
        if (step is not null) QueueMovePlacement(preview, step);
        else SetStatus("Положение не изменилось или перенос недоступен · сохранение…", false);
    }
}
