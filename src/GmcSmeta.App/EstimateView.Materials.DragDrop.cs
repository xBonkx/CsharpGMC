using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private const string MaterialsDragFormat = "GMC-Smeta-MaterialsRows/v1";
    private sealed record MaterialsDragGesture(Point Start, CostMaterialsData Snapshot, object? Source,
        Window Window, string Revision, int Visit, int Load, long Order, MaterialsRow[] Selection);
    private MaterialsDragGesture? _materialsDragStart;
    private sealed record ScopedMaterialsTransfer(SqlPositionTransferOriginal Original, Func<bool> Current);
    private sealed record MaterialsDrag(CostMaterialsData Snapshot, int Contract, string Revision,
        long[] Roots, MaterialsDragGesture Gesture)
    {
        internal ScopedMaterialsTransfer? Scoped { get; init; }
        internal MaterialsOrderBasis? Order { get; init; }
        internal HashSet<long> RootSet { get; } = Roots.ToHashSet();
        internal IReadOnlyDictionary<long, long?> Before { get; } = BuildBefore(Snapshot, Roots);
        internal HashSet<long> SourceSystems { get; } = BuildSourceSystems(Snapshot, Roots);
        private static HashSet<long> BuildSourceSystems(CostMaterialsData snapshot, long[] roots)
        {
            var moving = roots.ToHashSet();
            return snapshot.Positions.Where(p => moving.Contains(p.Id)).Select(p => p.SystemId).ToHashSet();
        }
        private static IReadOnlyDictionary<long, long?> BuildBefore(CostMaterialsData snapshot, long[] roots) =>
            EstimateDragPlan.PreviousSurvivorRoots(
                snapshot.Positions.Where(p => p.ParentId is null).Select(p => (p.Id, p.SystemId)), roots.ToHashSet());
    }
    private MaterialsDrag? _materialsDrag;
    private object? _materialsTransferRelease;
    private EstimateInsertionAdorner? _materialsDragMarker;
    private AdornerLayer? _materialsDragLayer;

    private bool MaterialsMoveViewReady => !MaterialsLocked &&
        _materialsMode == "kp" && _materialsSort == "kp" &&
        string.IsNullOrWhiteSpace(MaterialsSearch.Text) &&
        !MaterialsNoCostToggle.IsChecked.GetValueOrDefault() && !MaterialsNoPriceToggle.IsChecked.GetValueOrDefault() &&
        !HasGridEdit(MaterialsGrid) && _materialsData is not null;

    private bool ScopedMaterialsDragViewCurrent => !_detached && IsLoaded && IsVisible && IsEnabled &&
        MaterialsPanel.IsVisible && _visibleEstimateMode == "materials" && !_inlineStagesOn &&
        !_materialsLoading && !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
        !_materialsProjection.IsPending && !_materialsSearchProjection.IsPending &&
        _materialsSupplierPublication is null && _costTabSavingMode is null &&
        _materialsRevision.Length != 0 && _materialsRevision == _serverRevision &&
        EstimateWriteStateCurrent() && MaterialsMoveViewReady;

    private bool ScopedMaterialsMoveContext => ScopedMaterialsDragViewCurrent && !_materialsBusy &&
        _scopedFeedKinds?.Contains(SqlPositionTransferCommand.FixtureKind) == true &&
        _materialsFeedKinds?.Contains(SqlPositionTransferCommand.FixtureKind) == true;

    private bool ScopedMaterialsDragReady => _scopedReadNonce is not null &&
        _estimate is { MoneyFromStages: false } snapshot && ScopedEstimateReady(snapshot) &&
        _scopedStructureIdentity is { } identity &&
        identity.ContractId == _contractId && identity.ProtocolEpoch == _scopedCursor?.ProtocolEpoch &&
        _scopedCursor is { IsPartial: false } owner &&
        _scopedMaterialsCursor is { IsPartial: false } displayed && displayed.IsCompletedContinuationOf(owner) &&
        ReferenceEquals(displayed, _materialsFeedBasis) &&
        _materialsFeedObserved?.IsCompletedContinuationOf(displayed) == true &&
        (_scopedFeedCursor is null || _scopedFeedCursor.IsCompletedContinuationOf(owner)) &&
        _materialsKpContract == _contractId && ReferenceEquals(_materialsKpPublished, _materialsData) &&
        ScopedMaterialsDragViewCurrent;

    private bool ScopedMaterialsMoveReady => ScopedMaterialsDragReady && ScopedMaterialsMoveContext &&
        _scopedStructureIdentity is { } identity && SqlPositionTransferOriginal.SupportsOwner(identity);

    private bool MaterialsCanMove => _scopedReadNonce is not null
        ? ScopedMaterialsOrderReady || ScopedMaterialsMoveReady : MaterialsSnapshotReady && MaterialsMoveViewReady && IsDragPilot();

    private ScopedMaterialsTransfer? CaptureScopedMaterialsTransfer(MaterialsRow[] selection)
    {
        if (!ScopedMaterialsMoveReady || _estimate is not { } snapshot || _materialsData is not { } data ||
            _scopedStructureIdentity is not { } identity || _scopedCursor is not { } owner ||
            _scopedMaterialsCursor is not { } displayed || _scopedReadNonce is not { } nonce ||
            Window.GetWindow(this) is not { } window ||
            !GridSelectionScope.MatchesRows(MaterialsGrid!, selection))
            return null;
        var observed = _scopedFeedCursor;
        var materialsObserved = _materialsFeedObserved;
        var visit = _materialsFeedVisit;
        var load = _materialsLoadVersion;
        var order = _materialsOrderVersion;
        var contract = _contractId;
        var session = _scopedSession;
        var connection = _sqlConnectionString;
        var revision = _materialsRevision;
        bool Current() => ScopedMaterialsMoveContext && nonce == _scopedReadNonce &&
            ReferenceEquals(window, Window.GetWindow(this)) && session == _scopedSession &&
            contract == _contractId && connection == _sqlConnectionString && revision == _materialsRevision &&
            visit == _materialsFeedVisit && load == _materialsLoadVersion && order == _materialsOrderVersion &&
            identity == _scopedStructureIdentity && ReferenceEquals(snapshot, _estimate) &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(observed, _scopedFeedCursor) &&
            ReferenceEquals(displayed, _scopedMaterialsCursor) && ReferenceEquals(displayed, _materialsFeedBasis) &&
            ReferenceEquals(materialsObserved, _materialsFeedObserved) && ReferenceEquals(data, _materialsData) &&
            _materialsKpContract == contract && ReferenceEquals(data, _materialsKpPublished) &&
            GridSelectionScope.MatchesRows(MaterialsGrid!, selection);
        var original = SqlPositionTransferOriginal.FromDisplayed(identity, snapshot);
        if (!original.MatchesMaterialsProjection(data))
            throw new SqlWriteDependencyException("Порядок Материалов отличается от сметы. Обновите документ.");
        return Current() ? new(original, Current) : null;
    }

    private void MaterialsDragMouseDown(object sender, MouseButtonEventArgs e)
    {
        _materialsDragStart = null;
        if (e.OriginalSource is not DependencyObject hit || VisualAncestor<RowDragHandle>(hit) is null) return;
        e.Handled = true; // even an unavailable grip must never start cell selection
        if (e.ChangedButton != MouseButton.Left || e.ClickCount != 1 || Keyboard.Modifiers != ModifierKeys.None ||
            GridEditInteraction.IsEditorInput(hit) ||
            VisualAncestor<System.Windows.Controls.Primitives.ButtonBase>(hit) is not null) return;
        var cell = VisualAncestor<DataGridCell>(hit);
        if (cell is null || VisualAncestor<DataGrid>(cell) != MaterialsGrid || cell.IsEditing ||
            cell.DataContext is not MaterialsRow { IsGroup: false, IsSub: false, IsSystemHeader: false, PositionId: > 0 } row) return;
        if (!MaterialsCanMove)
        {
            if (cell.Column.Header?.ToString() == "№")
                SetStatus(_scopedReadNonce is null && !IsDragPilot()
                    ? "Перетаскивание пока доступно только на тестовом стенде."
                    : "Для переноса: вид «Как в КП», без поиска и фильтров, дождитесь сохранения. Тяните за точки рядом с №.", false);
            return;
        }
        if (MaterialsGrid is not { } grid || _materialsData is not { } snapshot ||
            Window.GetWindow(this) is not { } window) return;
        var pending = new MaterialsDragGesture(e.GetPosition(grid), snapshot, grid.ItemsSource, window,
            _materialsRevision, _materialsFeedVisit, _materialsLoadVersion, _materialsOrderVersion, []);
        if (!GridSelectionScope.Rows(grid).Contains(row) &&
            !GridSelectionScope.SelectSingleCell(grid, new DataGridCellInfo(row, cell.Column))) return;
        var selection = GridSelectionScope.Rows(grid).OfType<MaterialsRow>().ToArray();
        if (!selection.Contains(row) || !MaterialsGestureCurrent(pending, grid)) return;
        _materialsDragStart = pending with { Selection = selection };
    }

    private void MaterialsDragMouseUp(object sender, MouseButtonEventArgs e) => _materialsDragStart = null;

    // The preexisting range was captured by the handled grip click. Never
    // clear/re-add cells at the threshold: that fires retargeting callbacks.
    private void MaterialsDragMouseMove(object sender, MouseEventArgs e)
    {
        if (_materialsDragStart is not { } gesture || MaterialsGrid is not { } grid ||
            e.LeftButton != MouseButtonState.Pressed || !MaterialsCanMove || _materialsDrag is not null) return;
        var point = e.GetPosition(grid);
        if (Math.Abs(point.X - gesture.Start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - gesture.Start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _materialsDragStart = null;
        if (!MaterialsGestureCurrent(gesture, grid) || !GridSelectionScope.MatchesRows(grid, gesture.Selection)) return;
        var selection = gesture.Selection;
        if (selection.Length == 0 || selection.Any(r => r.IsGroup || r.IsSub || r.IsSystemHeader || r.PositionId <= 0))
            return;
        var selected = selection.Select(r => r.PositionId).ToHashSet();
        var roots = gesture.Snapshot.Positions.Where(p => p.ParentId is null && selected.Contains(p.Id)).Select(p => p.Id).ToArray();
        if (roots.Length != selected.Count || roots.Length == 0 || roots.Length > EstimateDragPlan.MaxPositions) return;
        var drag = new MaterialsDrag(gesture.Snapshot, _contractId, gesture.Revision, roots, gesture);
        if (_scopedReadNonce is not null)
        {
            try
            {
                var order = CaptureMaterialsOrder(selection);
                ScopedMaterialsTransfer? scoped;
                try { scoped = CaptureScopedMaterialsTransfer(selection); }
                catch (SqlWriteDependencyException) when (order is not null) { scoped = null; }
                if (scoped is null && order is null)
                {
                    SetStatus("Проверьте раздел и выделение. Для перестановки выберите отдельные строки одного открытого раздела без комплектующих.", false);
                    return;
                }
                drag = drag with { Scoped = scoped, Order = order };
            }
            catch (Exception ex) { SetStatus(ex.Message, true); return; }
        }
        _materialsDrag = drag;
        try
        {
            SetStatus($"Перенос {roots.Length} строк: синяя линия показывает место вставки. Esc — отмена.", false);
            using var scrolling = new RowDragAutoScroll(MaterialsGrid!, point =>
            {
                if (_materialsDrag is { } current) DrawMaterialsDrop(current, point);
            });
            DragDrop.DoDragDrop(MaterialsGrid!, new DataObject(MaterialsDragFormat, _materialsDrag), DragDropEffects.Move);
        }
        finally { _materialsDrag = null; ClearMaterialsDragMarker(); }
        e.Handled = true;
    }

    private bool MaterialsGestureCurrent(MaterialsDragGesture gesture, DataGrid grid) =>
        !_detached && grid.IsLoaded && grid.IsVisible && ReferenceEquals(grid, MaterialsGrid) &&
        _visibleEstimateMode == "materials" && ReferenceEquals(gesture.Source, grid.ItemsSource) &&
        ReferenceEquals(gesture.Window, Window.GetWindow(this)) && ReferenceEquals(gesture.Snapshot, _materialsData) &&
        gesture.Revision == _materialsRevision && gesture.Visit == _materialsFeedVisit &&
        gesture.Load == _materialsLoadVersion && gesture.Order == _materialsOrderVersion;

    private bool MaterialsDragCurrent(MaterialsDrag source) => ReferenceEquals(source, _materialsDrag) &&
        MaterialsCanMove && MaterialsGrid is { } grid && MaterialsGestureCurrent(source.Gesture, grid) &&
        source.Contract == _contractId &&
        (_scopedReadNonce is not null
            ? source.Scoped?.Current() == true || source.Order?.DragCurrent() == true
            : source.Scoped is null && source.Order is null) &&
        GridSelectionScope.MatchesRows(grid, source.Gesture.Selection);

    private bool TryMaterialsDrop(MaterialsDrag source, Point point, out long system, out long? after,
        out DataGridRow? visual, out bool before)
    {
        system = 0; after = null; before = true; visual = null;
        if (!MaterialsDragCurrent(source) || MaterialsGrid!.InputHitTest(point) is not DependencyObject hit ||
            VisualAncestor<DataGrid>(hit) != MaterialsGrid) return false;
        visual = VisualAncestor<DataGridRow>(hit);
        if (visual?.Item is not MaterialsRow on || on.IsSub || (on.IsGroup && !on.IsSystemHeader) || on.SystemId <= 0)
            return false;
        system = on.SystemId;
        // Same-section order and cross-section transfer use different verified
        // commands. The Materials drag never falls back to a legacy writer.
        var sameSystem = source.SourceSystems.Count == 1 && source.SourceSystems.Contains(system);
        if (_scopedReadNonce is not null &&
            (sameSystem ? source.Order?.DragCurrent() != true : source.Scoped?.Current() != true)) return false;
        if (_doc.IsStage && (source.SourceSystems.Count != 1 || !source.SourceSystems.Contains(system))) return false;
        before = on.IsSystemHeader || point.Y < visual.TranslatePoint(new Point(0, visual.ActualHeight / 2), MaterialsGrid).Y;
        if (on.IsSystemHeader) { before = false; return true; }
        if (source.RootSet.Contains(on.PositionId)) return false;
        if (!before) { after = on.PositionId; return true; }
        return source.Before.TryGetValue(on.PositionId, out after);
    }

    private void MaterialsDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(MaterialsDragFormat)) return;
        e.Effects = e.Data.GetData(MaterialsDragFormat) is MaterialsDrag source &&
            DrawMaterialsDrop(source, e.GetPosition(MaterialsGrid)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private bool DrawMaterialsDrop(MaterialsDrag source, Point point)
    {
        if (TryMaterialsDrop(source, point, out _, out _, out var row, out var before))
        {
            if (_materialsDragMarker is null)
            {
                _materialsDragLayer = AdornerLayer.GetAdornerLayer(MaterialsGrid!);
                if (_materialsDragLayer is not null)
                {
                    _materialsDragMarker = new EstimateInsertionAdorner(MaterialsGrid!);
                    _materialsDragLayer.Add(_materialsDragMarker);
                }
            }
            _materialsDragMarker?.Show(row!, before, row!.Item is MaterialsRow { IsSystemHeader: true }
                ? "В начало раздела" : before ? "Вставить перед строкой" : "Вставить после строки");
            return true;
        }
        ClearMaterialsDragMarker();
        return false;
    }

    private void ClearMaterialsDragMarker()
    {
        if (_materialsDragMarker is not null) _materialsDragLayer?.Remove(_materialsDragMarker);
        _materialsDragMarker = null;
        _materialsDragLayer = null;
    }

    private async void MaterialsDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(MaterialsDragFormat)) return;
        e.Handled = true;
        ClearMaterialsDragMarker();
        if (e.Data.GetData(MaterialsDragFormat) is not MaterialsDrag source ||
            !TryMaterialsDrop(source, e.GetPosition(MaterialsGrid), out var system, out var after, out var hit, out _) ||
            hit?.Item is not MaterialsRow destination) return;
        try { await MoveMaterialsRowsAsync(source, system, after, destination); }
        catch (Exception ex)
        {
            if (MaterialsGrid is { } grid && MaterialsGestureCurrent(source.Gesture, grid))
                SetStatus("Перенос не подтверждён: " + ex.Message + ". Проверьте данные перед повтором.", true);
        }
    }

    private Task MoveMaterialsRowsAsync(MaterialsDrag source, long system, long? after, MaterialsRow destination)
    {
        if (!MaterialsDragCurrent(source)) return Task.CompletedTask;
        if (_scopedReadNonce is { } nonce)
        {
            if (source.Order is { } order && source.SourceSystems.Count == 1 && source.SourceSystems.Contains(system))
                return ReorderMaterialsSectionAsync(source, order, after);
            if (source.Scoped is not { } scoped || !scoped.Current() ||
                (source.SourceSystems.Count == 1 && source.SourceSystems.Contains(system))) return Task.CompletedTask;
            return PrepareReleasedMaterialsTransferAsync(source, scoped, nonce, system, after, destination);
        }
        // Same ordered gate, original baseline, transactional receipt, local Undo
        // and mandatory readback as other material writers. No optimistic reorder.
        return QueueMaterialsChange(data => data,
            (connection, contract, revision) => RequireCostTabSaved(SqlServerDatabase.DragPositions(
                connection, contract, source.Roots, system, after, revision)),
            _cellRecovery.Begin(source.Roots, "order", "", "Перемещение материалов"),
            (connection, contract, revision, baseline) => new CostTabScopedReceipt(SqlServerDatabase.DragPositions(
                connection, contract, source.Roots, system, after, revision, baseline), "Строки перемещены; порядок сметы обновлён."));
    }

    private static (bool, long) MaterialTransferKey(MaterialsRow row) =>
        (row.IsSystemHeader, row.IsSystemHeader ? row.SystemId : row.PositionId);

    // Keep write/display identities separate: this source is never published as Materials data.
    private sealed record MaterialsTransferRows(DataGrid Grid, ObservableCollection<MaterialsRow> Shown, Func<bool> SameDocument) : IMaterialsOrderPreview
    {
        public bool IsDisplayed => ReferenceEquals(Grid.ItemsSource, Shown);
    }

    private HashSet<(bool, long)>? CaptureTransferExpansion(ObservableCollection<MaterialsRow> before, long? system)
    {
        // The entire native tree has already matched the frozen snapshot, including hidden children.
        // Match the currently published filtered presentation, not its count to the physical row count.
        if (_materialsPendingOrder is { IsDisplayed: true } || !MaterialsVisibleRows.SameReferences(before,
                _materialsVisibleRows.FilterCurrent("", false, false, system))) return null;
        return _materialsBuilt.Where(row => row.HasChildren && !row.IsExpanded).Select(MaterialTransferKey).ToHashSet();
    }

    internal static ObservableCollection<MaterialsRow> BuildMaterialTransferRows(CostMaterialsData snapshot,
        IReadOnlyList<SqlWriteChange> changes, IReadOnlySet<(bool, long)> collapsed, long? system)
    {
        var draft = MaterialsProjection.PreviewTransfer(snapshot, changes);
        var positions = draft.Positions;
        var rows = MaterialsBuildKp(draft, positions.Where(p => p.ParentId is null).ToList(),
            MaterialsProjection.SystemLabels(draft.Systems), MaterialsTileTotals.CountBySystem(positions).BySystem, default);
        var index = new MaterialsVisibleRows(rows);
        foreach (var row in rows.Where(row => row.HasChildren)) row.IsExpanded = !collapsed.Contains(MaterialTransferKey(row));
        return new(index.FilterCurrent("", false, false, system));
    }

    private sealed record TransferSelection(DataGridCellInfo[] Cells, DataGridCellInfo? Anchor)
    {
        internal static TransferSelection Capture(DataGrid grid) =>
            new(GridSelectionScope.CaptureVisibleCells<MaterialsRow>(grid),
                GridSelectionScope.IsCurrentVisibleCell(grid, grid.CurrentCell) ? grid.CurrentCell : null);
        internal bool Unchanged(DataGrid grid)
        {
            var now = Capture(grid);
            return Nullable.Equals(Anchor, now.Anchor) && Cells.SequenceEqual(now.Cells);
        }
    }

    private static void SwapMaterialTransferRows(DataGrid grid, ObservableCollection<MaterialsRow> next,
        Func<bool> owner, TransferSelection? restore = null)
    {
        if (!owner() || HasGridEdit(grid)) return;
        var selection = restore ?? TransferSelection.Capture(grid);
        var scroll = GridViewportOffsets.Capture(grid);
        var byKey = next.ToDictionary(MaterialTransferKey);
        DataGridCellInfo? Resolve(DataGridCellInfo cell) => cell.Item is MaterialsRow row &&
            byKey.TryGetValue(MaterialTransferKey(row), out var nextRow) ? new(nextRow, cell.Column) : null;
        var selected = selection.Cells.Select(Resolve).OfType<DataGridCellInfo>().ToArray();
        var current = selection.Anchor is { } anchor ? Resolve(anchor) : null;
        grid.ItemsSource = next;
        bool Current() => owner() && !HasGridEdit(grid) && ReferenceEquals(grid.ItemsSource, next);
        if (GridSelectionScope.RestoreResolvedCells(grid, selected, Current, current)) scroll?.RestoreDeferred(grid, Current);
    }

    private async Task PrepareReleasedMaterialsTransferAsync(MaterialsDrag source, ScopedMaterialsTransfer scoped,
        string nonce, long system, long? after, MaterialsRow destination)
    {
        if (_materialsTransferRelease is not null || _scopedWritePending) return;
        var destinationSource = destination.Source;
        var destinationId = destination.PositionId;
        var destinationIsHeader = destination.IsSystemHeader;
        var roots = source.Roots.ToArray();
        var original = scoped.Original;
        var session = _scopedSession;
        var release = new object();
        var gridAtDrop = MaterialsGrid!;
        var before = gridAtDrop.ItemsSource as ObservableCollection<MaterialsRow>;
        var filterSystem = CaptureMaterialsFilter().SystemId;
        var collapsed = before is not null ? CaptureTransferExpansion(before, filterSystem) : null;
        TransferSelection? originalSelection = null, projectedSelection = null;
        MaterialsTransferRows? display = null;
        bool SameDocument() => !_detached && _visibleEstimateMode == "materials" && _materialsMode == "kp" && _materialsSort == "kp" && _contractId == source.Contract && _scopedReadNonce == nonce &&
            _scopedSession == session && _materialsFeedVisit == source.Gesture.Visit &&
            ReferenceEquals(MaterialsGrid, gridAtDrop) && ReferenceEquals(Window.GetWindow(this), source.Gesture.Window);
        bool SameVisit() => SameDocument() && _materialsLoadVersion == source.Gesture.Load &&
            _materialsOrderVersion == source.Gesture.Order && ReferenceEquals(_materialsData, source.Snapshot);
        void BeginDisplay()
        {
            if (display is null || !ReleasedOwnerCurrent() || CaptureMaterialsFilter().SystemId != filterSystem) return;
            _materialsPendingOrder = display;
            // Only a collapsed destination can hide selected roots in this admitted, non-search view.
            if (collapsed!.Contains((true, system))) originalSelection = TransferSelection.Capture(gridAtDrop);
            SwapMaterialTransferRows(gridAtDrop, display.Shown, SameVisit, originalSelection);
            if (originalSelection is not null && SameVisit() && display.IsDisplayed)
                projectedSelection = TransferSelection.Capture(gridAtDrop);
        }
        void CompleteDisplay(PendingCellOutcome outcome)
        {
            if (outcome == PendingCellOutcome.Confirmed || display is null || !ReferenceEquals(_materialsPendingOrder, display)) return;
            _materialsPendingOrder = null;
            // An unknown commit is not replayed. Show the last confirmed layout until reconciliation.
            if (SameVisit() && display.IsDisplayed && before is not null)
                SwapMaterialTransferRows(gridAtDrop, before, SameVisit,
                    projectedSelection?.Unchanged(gridAtDrop) == true ? originalSelection : null);
        }

        // DoDragDrop clears its live gesture in finally as soon as the drop
        // handler awaits. Keep the one accepted drop without rerunning hit tests.
        bool ReleasedOwnerCurrent() => ReferenceEquals(_materialsTransferRelease, release) &&
            (_materialsDrag is null || ReferenceEquals(_materialsDrag, source)) && scoped.Current() &&
            MaterialsGrid is { } grid && MaterialsGestureCurrent(source.Gesture, grid) &&
            destination.SystemId == system && destination.PositionId == destinationId &&
            destination.IsSystemHeader == destinationIsHeader && ReferenceEquals(destination.Source, destinationSource) &&
            GridSelectionScope.IsCurrentRow(grid, destination);

        _materialsTransferRelease = release;
        try
        {
            var resumeReload = _reloadTimer.IsEnabled;
            _reloadTimer.Stop();
            AttachSaveCloseGuard();
            _scopedWritePending = true;
            Interlocked.Increment(ref _pendingWrites);
            SqlWritePreparedCommand prepared;
            ObservableCollection<MaterialsRow>? projected = null;
            try
            {
                prepared = await Task.Run(() =>
                {
                    var command = SqlPositionTransferCommand.CreateOwnedSchema32(nonce, original,
                        Guid.NewGuid(), session, Guid.NewGuid(), roots, system, after);
                    if (collapsed is not null)
                    {
                        try { projected = BuildMaterialTransferRows(source.Snapshot, command.Intent.Changes, collapsed, filterSystem); }
                        catch (Exception ex) when (ex is ArithmeticException or InvalidOperationException or ArgumentException or KeyNotFoundException or InvalidCastException)
                        { System.Diagnostics.Trace.WriteLine(ex); } // Visual fallback must never veto the actual transfer.
                    }
                    return SqlWriteExecutor.Prepare(command.Intent, command);
                });
            }
            finally
            {
                _scopedWritePending = false;
                Interlocked.Decrement(ref _pendingWrites);
                if (resumeReload && !_detached && IsLoaded) _reloadTimer.Start();
                if (!HasUnsettledCacheWrites) DetachSaveCloseGuard();
            }

            if (!ReleasedOwnerCurrent())
            {
                if (MaterialsGrid is { } grid && MaterialsGestureCurrent(source.Gesture, grid))
                    SetStatus("Выбор или место вставки изменились. Перенос не отправлен.", true);
                return;
            }

            if (projected is not null) display = new(gridAtDrop, projected, SameDocument);
            // Show only after the existing FIFO admits the exact draft; do not wait for SQL.
            await SubmitScopedEstimateAsync(prepared, "Перемещение материалов", "system_id", "",
                recoveryPositions: roots, ownerBeforeAdmission: ReleasedOwnerCurrent,
                cellOutcome: CompleteDisplay, displayAccepted: BeginDisplay);
        }
        finally
        {
            if (ReferenceEquals(_materialsTransferRelease, release)) _materialsTransferRelease = null;
        }
    }
}
