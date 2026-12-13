using System.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private async Task MoveSelectedBlockAsync(EditableEstimateRow[] selection, int direction)
    {
        if (!IsDragPilot() || !CommandSelectionCurrent(selection, allowAreaSummary: true) || selection.Any(r => r.IsSystem) ||
            _estimate is not { } snapshot || !CanAppendImport(_publishedEstimateRevision))
        {
            SetStatus("Пакетный перенос доступен для обычных позиций в GmcSmetaPilot_*.", true);
            return;
        }
        var order = _rows.Where(r => !r.IsSystem && !r.IsVirtual)
            .Select(r => new EstimateDragPlan.Position(r.Id, r.Source.SystemId, r.Source.ParentPositionId, r.SortKey))
            .ToArray();
        var step = EstimateDragPlan.PlanStep(order, selection.Select(r => (long)r.Id).ToArray(), direction);
        if (step is null)
        {
            SetStatus("Нельзя переместить блок за границу системы или смешать разные системы.", true);
            return;
        }
        await MovePositionBlockAsync(snapshot, _publishedEstimateRevision, step.Roots.ToArray(),
            step.SystemId, step.AfterId, selection, $"Перемещение {step.Roots.Count} позиций",
            allowFollowupSteps: true);
    }

    private EstimateDocument? _movePreview;
    private EstimateRowViewIndex? _movePreviewIndex;
    private bool _moveReadbackPending;
    private bool _moveMoneyPending;
    // UI-thread-only FIFO. A single held write gate and Undo baseline cover
    // the whole burst; each step uses the previous successful SQL revision.
    private sealed record QueuedMoveStep(EstimateMovePreview.ArrowStep Step,
        bool MoneyPending, HashSet<int> Expanded);
    private readonly Queue<QueuedMoveStep> _queuedMoveSteps = new();
    private bool _moveSequenceAccepting;
    // The successful burst keeps its one reservation through reconciliation.
    // Only its own read can publish while that reservation is outstanding.
    private bool _moveOwnedReadback;
    private const int MaxQueuedMoveSteps = 32;

    private bool MoveSequenceContextCurrent() =>
        _moveReadbackPending && _estimate is { Locked: false } &&
        ActiveEstimateDeleteWriter() && _visibleEstimateMode == "estimate" &&
        !_serverConflict && !_cellSaveQueue.Blocked && _saveError is null &&
        Volatile.Read(ref _pendingWrites) == 1 && _cellSaveQueue.PendingCount == 0 &&
        !_inlineStagesOn && !_doc.IsStage && !HasNestedCacheActivity &&
        (!_refreshing || _moveOwnedReadback) && !HasActiveEstimateEdit() &&
        _temporarySort == EstimateViewProjection.DocumentOrder &&
        _temporaryGroupMode is not (EstimateGroups.Same or EstimateGroups.Type or "list") &&
        !_flatTemporaryView && !_noPriceTemporaryView &&
        string.IsNullOrWhiteSpace(EstimateSearch.Text);

    private bool TryQueueMoveStep(int direction)
    {
        if (_dragMoving || IsMovePickerPinned || !CanQueueMovePlacement ||
            _movePreview is not { } current || _movePreviewIndex is null) return false;
        // Match live preview row references, not the pre-move _rows list.
        // The pure planner checks one sibling group per command; selection
        // changes between commands are explicit, never inferred from old IDs.
        var selected = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (selected.Length == 0 || selected.Length != EstimateGrid.SelectedItems.Count ||
            selected.Any(r => r.IsVirtual || (r.IsAreaSummary && !IsAreaStructuralRoot(r)) ||
                !ReferenceEquals(r.IsSystem ? _movePreviewIndex.FindSection(r.Source.SystemId)
                    : _movePreviewIndex.ByPositionId.GetValueOrDefault(r.Id), r))) return false;
        var step = EstimateMovePreview.TryPlanArrowStep(current,
            selected.Select(r => r.Source).ToArray(), direction);
        if (step is null)
        {
            SetStatus("Перенос за границу группы недоступен · сохранение…", false);
            return true;
        }
        return QueueMovePlacement(current, step);
    }

    // Pin the exact preview while a context menu or destination dialog is
    // open. No new SQL writer and no arbitrary grace-period timer.
    private sealed class MovePickerLease(EstimateDocument preview) : IDisposable
    {
        public EstimateDocument Preview { get; } = preview;
        public TaskCompletionSource<bool> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Dispose() => Completion.TrySetResult(true);
    }

    private MovePickerLease? _movePickerLease;
    private bool IsMovePickerPinned => _movePickerLease is { } lease && !lease.Completion.Task.IsCompleted;
    private bool CanQueueContextMove => !_dragMoving && CanQueueMovePlacement && IsDragPilot();

    private MovePickerLease? PinMovePicker()
    {
        if (!CanQueueContextMove || _movePreview is not { } preview) return null;
        if (_movePickerLease is { } existing && !existing.Completion.Task.IsCompleted)
            return null;
        return _movePickerLease = new MovePickerLease(preview);
    }

    private async Task WaitForMovePickerAsync()
    {
        // A modal picker temporarily disables the owner. Defer dispatch
        // rather than misinterpret that UI state as a lost write permission.
        // Recheck after each lease: a menu click may immediately open a picker.
        while (_moveSequenceAccepting && _movePickerLease is { } picker &&
            !picker.Completion.Task.IsCompleted &&
            ReferenceEquals(picker.Preview, _movePreview))
            await picker.Completion.Task;
    }

    private async Task WaitForMoveReadbackInputAsync(CancellationToken token)
    {
        while (_moveSequenceAccepting && _queuedMoveSteps.Count == 0)
        {
            if (_movePickerLease is { } picker && !picker.Completion.Task.IsCompleted &&
                ReferenceEquals(picker.Preview, _movePreview))
            {
                await picker.Completion.Task.WaitAsync(token);
                continue;
            }
            if (_queuedDragCompletion is { } gesture &&
                ReferenceEquals(_activeDragPayload?.Preview, _movePreview))
            {
                await gesture.Task.WaitAsync(token);
                continue;
            }
            break;
        }
    }

    private bool CanQueueMovePlacement => _moveSequenceAccepting &&
        _movePreview is not null && _movePreviewIndex is not null && MoveSequenceContextCurrent();

    private bool QueueMovePlacement(EstimateDocument current, EstimateMovePreview.ArrowStep step,
        int? revealSection = null)
    {
        if (!CanQueueMovePlacement || !ReferenceEquals(current, _movePreview)) return false;
        if (_queuedMoveSteps.Count >= MaxQueuedMoveSteps)
        {
            SetStatus("Очередь перемещений заполнена. Дождитесь сохранения.", true);
            return true;
        }
        var priorMoneyPending = _moveMoneyPending;
        var priorExpanded = _moveAutoExpandedSections.ToHashSet();
        try
        {
            PublishMovePreview(step.Preview, priorMoneyPending || step.ChangesMoneyOwner,
                step.ExpandDestination ?? 0);
            _queuedMoveSteps.Enqueue(new(step, _moveMoneyPending, _moveAutoExpandedSections.ToHashSet()));
        }
        catch (Exception ex)
        {
            // No SQL step has been queued for this failed projection.
            // Keep the accepted burst, stop accepting more and reconcile.
            _moveSequenceAccepting = false;
            System.Diagnostics.Trace.WriteLine("Move sequence preview: " + ex.Message);
            try
            {
                RestoreMoveExpansions(priorExpanded);
                PublishMovePreview(current, priorMoneyPending, 0);
            }
            catch (Exception restoreError)
            {
                System.Diagnostics.Trace.WriteLine("Move sequence restore: " + restoreError.Message);
            }
            SetStatus("Не удалось показать следующий перенос. Выполняется сверка…", true);
            return true;
        }
        // Acceptance supersedes a read that has not yet been published.
        // Cancellation is an optimization; the queued-step fence is decisive.
        if (_moveOwnedReadback)
        {
            _reloadGate.NextRequest();
            try { _reloadCancellation?.Cancel(); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine("Move readback cancellation: " + ex.Message); }
        }
        SetStatus($"Перемещение · в очереди: {_queuedMoveSteps.Count}", false);
        RevealMovedSection(revealSection);
        return true;
    }
    private readonly HashSet<int> _moveAutoExpandedSections = new();

    // Restore only expansions introduced by commands that were not accepted
    // or not confirmed. Previously accepted destinations remain expanded.
    private void RestoreMoveExpansions(IReadOnlySet<int> retained)
    {
        foreach (var id in _moveAutoExpandedSections.Where(id => !retained.Contains(id)).ToArray())
        {
            _collapsedSectionIds.Add(id);
            _moveAutoExpandedSections.Remove(id);
        }
    }

    private void PublishMovePreview(EstimateDocument preview, bool moneyPending, long targetSystem)
    {
        var index = _movePreviewIndex ?? RowViewIndex;
        var restoreMoney = _moveMoneyPending && !moneyPending;
        _moveMoneyPending = moneyPending;
        if (targetSystem > 0 && moneyPending &&
            index.FindSection(checked((int)targetSystem)) is { } destination)
        {
            // Moving into a folded subsection must not make the selection
            // disappear. Expand only its branch; remember changes for rollback.
            void Expand(int id)
            {
                if (_collapsedSectionIds.Remove(id)) _moveAutoExpandedSections.Add(id);
            }
            Expand(destination.Source.SystemId);
            if (destination.ParentSystemId is int parent) Expand(parent);
        }
        var rows = preview.Rows.Select(row =>
        {
            var old = row.IsSystem ? index.FindSection(row.SystemId) : index.ByPositionId.GetValueOrDefault(row.Id);
            var amountPending = moneyPending && row.IsSystem;
            var collapsed = row.IsSystem ? _collapsedSectionIds.Contains(row.SystemId) : old?.IsCollapsed ?? false;
            return old is not null && old.Source == row && old.IsAmountPending == amountPending &&
                old.IsCollapsed == collapsed
                ? old : new EditableEstimateRow(row)
                {
                    IsCollapsed = collapsed,
                    IsAmountPending = amountPending,
                    // System notes contain calculated SMR amounts, not user
                    // comments. Never present these old subtotals as current.
                    Note = amountPending && !string.IsNullOrEmpty(row.Note) ? "СМР · сверка…" : row.Note
                };
        }).ToList();
        _movePreviewIndex = new EstimateRowViewIndex(rows);
        _movePreview = preview;
        ApplyFilter();
        if (moneyPending)
        {
            MaterialsText.Text = TotalText.Text = VatText.Text = "…";
            SmrEdit.Text = TransportEdit.Text = PnrEdit.Text = "…";
            TotalCaption.Text = "ИТОГО · СВЕРКА";
            DiscountTotalText.Visibility = SourceCheckChip.Visibility = System.Windows.Visibility.Collapsed;
            TotalsSummary.Text = "Порядок предварительный. Итоги уточняются в SQL Server…";
        }
        else if (restoreMoney && _estimate is { } confirmed)
            PublishEstimateMoney(confirmed);
        if (_inlineStagesOn)
        {
            InlineStagesCards.IsEnabled = false;
            InlineStagesSummary.Text = "Порядок предварительный · сверка с SQL Server…";
            RefreshInlineStagesSelectionButtons();
        }
    }

    private void RestoreRejectedMove()
    {
        if (_movePreview is null && !_moveMoneyPending && _moveAutoExpandedSections.Count == 0) return;
        _movePreview = null;
        _movePreviewIndex = null;
        var restoreMoney = _moveMoneyPending;
        _moveMoneyPending = false;
        foreach (var id in _moveAutoExpandedSections)
        {
            _collapsedSectionIds.Add(id);
            if (RowViewIndex.FindSection(id) is { } section) section.IsCollapsed = true;
        }
        _moveAutoExpandedSections.Clear();
        ApplyFilter(moveReadback: true);
        if (restoreMoney && _estimate is { } snapshot) PublishEstimateMoney(snapshot);
        if (_inlineStagesOn && _inlineStagesData is { } data && data.Revision == _serverRevision)
            DrawInlineStageCards();
    }

    private async Task MovePositionBlockAsync(EstimateDocument snapshot, string revision, long[] roots,
        long targetSystem, long? after, EditableEstimateRow[] selected, string caption,
        bool allowFollowupSteps = false)
    {
        if (!CommandWriteCurrent(snapshot, revision) || !CommandSelectionCurrent(selected, allowAreaSummary: true) ||
            !CanAppendImport(revision) || !IsDragPilot() || roots.Length == 0) return;
        // A preview never updates _estimate, the revision, or the Undo/export
        // snapshot. Cross-system money is never inferred; stage modes retain
        // their conservative path and SQL still checks all dependent documents.
        var moneyPending = false;
        var preview = !HasNestedCacheActivity
            ? EstimateMovePreview.TryCreate(snapshot, roots, targetSystem, after,
                allowCrossSystem: !_inlineStagesOn && !_doc.IsStage, out moneyPending) : null;
        await RunMovePreviewAsync(snapshot, revision, preview, moneyPending, targetSystem, caption,
            () => SqlServerDatabase.DragPositions(
                _sqlConnectionString, _contractId, roots, targetSystem, after, revision, MoveWriteBaseline(revision)),
            allowFollowupSteps: allowFollowupSteps);
    }

    private async Task MoveSinglePositionWithPreviewAsync(EditableEstimateRow row, int direction)
    {
        var revision = _publishedEstimateRevision;
        if (_estimate is not { } snapshot || !CanAppendImport(revision) ||
            !CommandSelectionCurrent(new[] { row }, allowAreaSummary: true) || row.IsSystem ||
            direction is not (-1 or 1) || !IsDragPilot()) return;
        // Root fallback (oversized document) retains the original SQL route.
        // Components use their actual ID, not their parent's ID.
        var positionId = row.Id;
        var systemId = row.Source.SystemId;
        var preview = row.IsSub && !HasNestedCacheActivity
            ? EstimateMovePreview.TryCreateComponentStep(snapshot, positionId, direction) : null;
        await RunMovePreviewAsync(snapshot, revision, preview, false, systemId,
            "Перемещение позиции", () => SqlServerDatabase.MovePosition(
                _sqlConnectionString, _contractId, systemId, positionId, direction, revision, MoveWriteBaseline(revision)),
            allowFollowupSteps: row.IsSub);
    }

    private CellWriteBaseline? MoveWriteBaseline(string revision) =>
        _cellWriteBaselineRevision == revision ? _cellWriteBaseline : null;

    // Called on the dispatcher only after a successful SQL receipt, never
    // manufacture history from a later readback that could contain a colleague's edit.
    private void AcceptMoveReceipt(SqlServerDatabase.SaveResult receipt)
    {
        _cellCommittedImage = null;
        _cellWriteBaseline = receipt.CellBaseline;
        _cellWriteBaselineRevision = receipt.Revision;
        if (receipt.CellBefore is not null && receipt.CellAfter is not null)
            _cellUndoReceipts.Enqueue(receipt);
        _serverRevision = receipt.Revision;
    }

    private SqlServerDatabase.SaveResult WriteQueuedArrowStep(
        EstimateMovePreview.ArrowStep pending, string revision) => pending switch
    {
        EstimateMovePreview.PositionsArrowStep p => SqlServerDatabase.DragPositions(
            _sqlConnectionString, _contractId, p.Destination.Roots, p.Destination.SystemId,
            p.Destination.AfterId, revision, MoveWriteBaseline(revision)),
        EstimateMovePreview.ComponentArrowStep p => SqlServerDatabase.MovePosition(
            _sqlConnectionString, _contractId, p.SystemId, p.PositionId, p.Direction, revision, MoveWriteBaseline(revision)),
        EstimateMovePreview.SectionArrowStep { Destination: { ParentId: long parent } } p =>
            SqlServerDatabase.DragSubsection(_sqlConnectionString, _contractId,
                p.Destination.SectionId, parent, p.Destination.AfterId, revision, MoveWriteBaseline(revision)),
        EstimateMovePreview.SectionArrowStep p => SqlServerDatabase.DragSystem(
            _sqlConnectionString, _contractId, p.Destination.SectionId, p.Destination.AfterId, revision, MoveWriteBaseline(revision)),
        _ => throw new InvalidOperationException("Неизвестный вид перемещения.")
    };

    private void RevealMovedSection(int? sectionId)
    {
        if (sectionId is not int id ||
            EstimateGrid.SelectedItem is not EditableEstimateRow { IsSystem: true } selected ||
            selected.Source.SystemId != id || !EstimateGrid.Items.Contains(selected)) return;
        EstimateGrid.ScrollIntoView(selected);
    }

    // All move types share one write/rollback/readback lifecycle. The caller
    // must validate the current selection and document before entering.
    private async Task RunMovePreviewAsync(EstimateDocument snapshot, string revision,
        EstimateDocument? preview, bool moneyPending, long targetSystem, string caption,
        Func<SqlServerDatabase.SaveResult> write, int? revealSection = null,
        bool allowFollowupSteps = false)
    {
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback();
        _moveReadbackPending = true;
        var acquired = false;
        var attempted = false;
        var readbackAccepted = false;
        EstimateDocument? confirmedPreview = null;
        var confirmedMoneyPending = false;
        var confirmedExpanded = new HashSet<int>();
        // Record fold state at acceptance, not when SQL returns: additional
        // queued commands may already have expanded other destinations.
        var firstExpanded = new HashSet<int>();
        string? failure = null;
        try
        {
            if (preview is not null)
            {
                PublishMovePreview(preview, moneyPending, targetSystem);
                RevealMovedSection(revealSection);
                firstExpanded = _moveAutoExpandedSections.ToHashSet();
                _moveSequenceAccepting = allowFollowupSteps && !_inlineStagesOn &&
                    !_doc.IsStage && !HasNestedCacheActivity;
            }
            SetStatus(caption + " · сохранение…", false);
            UpdateUndoButtons();
            await _writeLock.WaitAsync();
            acquired = true;
            await WaitForMovePickerAsync();
            // Do not revalidate the old row references against the preview.
            // Revalidate the authoritative snapshot, permission and revision.
            if (!ReferenceEquals(snapshot, _estimate) || !ActiveEstimateDeleteWriter() ||
                _visibleEstimateMode != "estimate" || (preview is not null && HasNestedCacheActivity) ||
                _serverConflict || _cellSaveQueue.Blocked ||
                _saveError is not null || revision != _serverRevision || revision != _publishedEstimateRevision ||
                Volatile.Read(ref _pendingWrites) != 1 || _cellSaveQueue.PendingCount != 0)
                throw new InvalidOperationException("Смета изменилась. Перенос не отправлен.");
            attempted = true;
            var result = await Task.Run(write);
            if (!result.Saved)
            {
                attempted = false; // a definitive refusal, not an unknown COMMIT
                throw new InvalidOperationException(result.Error ?? "SQL Server отклонил перенос.");
            }
            if (string.IsNullOrWhiteSpace(result.Revision))
                throw new InvalidOperationException("SQL Server не подтвердил ревизию переноса.");
            AcceptMoveReceipt(result);
            if (preview is null && revealSection is int reveal &&
                EstimateGrid.SelectedItem is EditableEstimateRow { IsSystem: true } selected &&
                selected.Source.SystemId == reveal)
                _focusSystemAfterReload = reveal;
            confirmedPreview = preview;
            confirmedMoneyPending = moneyPending;
            confirmedExpanded = firstExpanded;
            // Do not release the gate between accepted steps. A foreign edit
            // in the same document still conflicts against the exact submitted
            // baseline; independent documents do not invalidate our move.
            while (true)
            {
                await WaitForMovePickerAsync();
                // SQL may confirm the preceding command while the next mouse
                // gesture is still over the grid. Keep its exact preview alive
                // until DoDragDrop returns (drop or cancellation), not a timer.
                if (!_queuedMoveSteps.TryPeek(out _))
                {
                    if (_moveSequenceAccepting && _queuedDragCompletion is { } gesture &&
                        _activeDragPayload?.Preview is { } draggedPreview &&
                        ReferenceEquals(draggedPreview, _movePreview))
                    {
                        await gesture.Task;
                        continue;
                    }
                    if (_moveSequenceAccepting && confirmedPreview is not null)
                    {
                        attempted = false; // every dispatched write has a receipt
                        _saveAwaitingReadback = true;
                        _moveOwnedReadback = true;
                        try
                        {
                            SetStatus("Перенос записан · сверка с SQL Server…", false);
                            await ReloadDocumentAsync(ownedMoveReadback: true);
                        }
                        finally { _moveOwnedReadback = false; }

                        // A new accepted step invalidated the read. Keep the
                        // same Undo baseline and continue with the last receipt.
                        if (_queuedMoveSteps.Count > 0) continue;
                        readbackAccepted = !_moveReadbackPending && !_saveAwaitingReadback;
                    }
                    break;
                }
                attempted = false;
                if (!ReferenceEquals(snapshot, _estimate) || !MoveSequenceContextCurrent() ||
                    revision != _publishedEstimateRevision)
                    throw new InvalidOperationException("Смета изменилась. Следующий перенос не отправлен.");
                var pending = _queuedMoveSteps.Dequeue();
                var expectedRevision = _serverRevision;
                attempted = true;
                var receipt = await Task.Run(() => WriteQueuedArrowStep(pending.Step, expectedRevision));
                if (!receipt.Saved)
                {
                    attempted = false;
                    throw new InvalidOperationException(receipt.Error ?? "SQL Server отклонил перенос.");
                }
                if (string.IsNullOrWhiteSpace(receipt.Revision))
                    throw new InvalidOperationException("SQL Server не подтвердил ревизию переноса.");
                AcceptMoveReceipt(receipt);
                confirmedPreview = pending.Step.Preview;
                confirmedMoneyPending = pending.MoneyPending;
                confirmedExpanded = pending.Expanded;
            }
            _moveSequenceAccepting = false;
        }
        catch (Exception ex)
        {
            _moveSequenceAccepting = false;
            _serverConflict = true;
            failure = attempted ? "Перенос не подтверждён: " + ex.Message : ex.Message;
            if (_queuedMoveSteps.Count > 0)
                failure += $"; не отправлено следующих переносов: {_queuedMoveSteps.Count}";
            _saveError = failure;
            if (!attempted)
            {
                try
                {
                    if (confirmedPreview is not null)
                    {
                        RestoreMoveExpansions(confirmedExpanded);
                        PublishMovePreview(confirmedPreview, confirmedMoneyPending, 0);
                    }
                    else
                        RestoreRejectedMove();
                    RevealMovedSection(revealSection);
                }
                catch (Exception restoreError)
                {
                    _saveError = failure += "; восстановление отображения: " + restoreError.Message;
                }
            }
        }
        finally
        {
            _moveSequenceAccepting = false;
            _movePickerLease?.Dispose();
            _movePickerLease = null;
            _queuedMoveSteps.Clear();
            _moveOwnedReadback = false;
            if (acquired) _writeLock.Release();
            Interlocked.Decrement(ref _pendingWrites);
            if (readbackAccepted)
            {
                // Publication happened with our one reservation still held.
                // Re-evaluate the ordinary close/Undo state after releasing it.
                UpdateUndoButtons();
                if (EstimateEditorPolicy.CloseDisposition(Volatile.Read(ref _pendingWrites),
                        _cellSaveQueue.PendingCount, _cellSaveQueue.Blocked, _saveAwaitingReadback,
                        _saveError is not null, _serverConflict) == EstimateEditorPolicy.CloseAction.Allow)
                    DetachSaveCloseGuard();
            }
            else
            {
                _saveAwaitingReadback = true;
                _reloadTimer.Stop();
                SetStatus(failure ?? "Перенос записан · сверка с SQL Server…", failure is not null);
                _reloadTimer.Start();
            }
        }
        // Never repeat an uncertain command. The authoritative reload owns the
        // clearing of the preview and restores the actual order and selection.
        if (!readbackAccepted)
        {
            _reloadTimer.Stop();
            await ReloadDocumentAsync();
        }
    }
}
