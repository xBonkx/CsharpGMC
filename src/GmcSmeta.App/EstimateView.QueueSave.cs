using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _saveAwaitingReadback;
    private CellWriteBaseline? _cellWriteBaseline;
    private string _cellWriteBaselineRevision = "";
    private sealed record CellCommittedImage(CellWriteBaseline Baseline, string Revision);
    private CellCommittedImage? _cellCommittedImage;
    private readonly System.Collections.Concurrent.ConcurrentQueue<SqlServerDatabase.SaveResult> _cellUndoReceipts = new();
    private Window? _saveClosingHost;
    private IDisposable? _saveAncestorCloseGuard;

    private bool HasScopedCloseBarrier => _scopedReadNonce is not null &&
        (HasHistoryInput || _blankBurst is { Entries.Count: > 1 } || _scopedWritePending || ScopedQueuePending > 0 || _scopedUnresolved is not null ||
         _scopedConfirmedReadback is not null || _scopedCellReadbacks.Count != 0 ||
         _scopedStageReadbacks.Count != 0 || _saveAwaitingReadback || _stageReadbackRequired || DeferredFinancialPending || LinkedSummaryWorkPending);

    // Invoked by ContractCellSaveQueue on a background worker; all estimate
    // mutations, not just cell writes, share the same per-contract semaphore.
    private async Task<ContractCellSaveQueue.Receipt> WriteCellOnBackgroundAsync(
        ContractCellSaveQueue.Edit edit, OrderedWriteGate.Ticket? reservation)
    {
        var acquired = false;
        try
        {
            await _writeLock.WaitReservedAsync(reservation ?? _writeLock.Reserve(), queued: reservation is not null).ConfigureAwait(false);
            acquired = true;
            return WriteCellUnderLock(edit);
        }
        catch (Exception ex)
        {
            _serverConflict = true;
            _cellCommittedImage = null;
            InvalidateSparseReadback();
            // Failure while preparing the Undo baseline cannot be a lost
            // COMMIT of this cell: SaveCell has not been called.
            if (!acquired)
                return ContractCellSaveQueue.Receipt.Reject(
                    "Правка не отправлена: не удалось подготовить запись. " + ex.Message);
            // Once inside SaveCell, a lost acknowledgement is ambiguous.
            // Block other writers before releasing the held gate.
            throw;
        }
        finally
        {
            if (acquired) _writeLock.Release();
        }
    }

    // Caller owns the same ordered writer and undo baseline. Pending-insert
    // buffered edits can use this without recursively enqueueing behind themselves.
    private ContractCellSaveQueue.Receipt WriteCellUnderLock(ContractCellSaveQueue.Edit edit)
    {
        // Construction pins the protocol; never let a retained owned editor
        // reach this legacy worker (including direct buffered draft calls).
        if (_scopedReadNonce is not null)
            return ContractCellSaveQueue.Receipt.Reject("Правка не отправлена: требуется запись S-01.");
        // Only the queue may authorize a contiguous, already submitted
        // direct edit after a proven conflict. Never bypass via a legacy writer
        // or fall back to a revision-only write.
        if (edit.AfterIsolatedConflict && (!CellWriteBaseline.SupportsQueueContinuation(edit.Field) ||
            _cellWriteBaseline is null || _cellWriteBaselineRevision != _serverRevision))
            return ContractCellSaveQueue.Receipt.Reject("Нет исходного снимка для продолжения очереди.");
        if (_serverConflict && !edit.AfterIsolatedConflict)
            return ContractCellSaveQueue.Receipt.Reject(
                "Смета устарела. Обнови документ прежде чем повторять правку.");
        SqlServerWorkspace.RequirePilotDatabase(_sqlConnectionString);
        var revision = _serverRevision;
        var baseline = _cellWriteBaselineRevision == revision ? _cellWriteBaseline : null;
        var current = _cellCommittedImage is { } known && known.Revision == revision
            ? known.Baseline : baseline;
        var result = SqlServerDatabase.SaveCell(
            _sqlConnectionString, edit.PositionId, edit.Field, edit.Input, revision, _contractId,
            baseline, afterIsolatedConflict: edit.AfterIsolatedConflict,
            currentDocument: current, currentDocumentRevision: revision);
        if (!result.Saved)
        {
            _cellCommittedImage = null;
            _serverConflict = true; // publish before releasing any next reservation
            InvalidateSparseReadback(); // unknown outcome: mandatory full readback
            return ContractCellSaveQueue.Receipt.Reject(
                result.Error ?? "Сервер отказал в сохранении ячейки.", result.Revision) with
                { IsolatedConflict = result.IsolatedCellConflict };
        }
        _serverRevision = result.Revision;
        _cellWriteBaseline = result.CellBaseline;
        _cellWriteBaselineRevision = result.Revision;
        _cellCommittedImage = result.CommittedDocumentBaseline is { } committed
            ? new(committed, result.Revision) : null;
        if (result.MergedConcurrentChanges || result.CellBefore is not null)
            _cellUndoReceipts.Enqueue(result); // Undo state belongs to the dispatcher, not this SQL worker.
        if (result.MergedConcurrentChanges)
            InvalidateSparseReadback(); // Include every colleague's cell and all totals.
        else
            NoteSparseCellWrite(edit.PositionId, edit.Field);
        return ContractCellSaveQueue.Receipt.Success(result.Revision);
    }

    private bool ApplyCellUndoReceipts()
    {
        var recorded = false;
        while (_cellUndoReceipts.TryDequeue(out var result))
        {
            if (result.CellBefore is not null && result.CellAfter is not null)
            {
                MainWindow.Undo?.RecordChange(_contractId, result.CellBefore, result.CellAfter);
                recorded = true;
            }
        }
        return recorded;
    }

    /// <summary>
    /// UI never displays a SQL success before its receipt; a second authoritative
    /// read completes reconciliation. Only proven isolated direct conflicts
    /// allow already queued independent writes; all require full readback.
    /// </summary>
    private void QueueSave(int rowId, string field, string input) =>
        _ = QueueSaveAsync(rowId, field, input);

    // A mapped draft still has a negative presentation identity until readback.
    private void QueueSave(int rowId, string field, string input, int previewRowId) =>
        _ = QueueSaveAsync(rowId, field, input, previewRowId);

    /// <summary>Returns the SQL receipt so multi-cell paste cannot claim success early.</summary>
    private async Task<bool> QueueSaveAsync(int rowId, string field, string input, int? previewRowId = null)
    {
        // Unconverted bulk/paste callers cannot fall through to the legacy writer.
        if (_scopedReadNonce is not null)
        {
            SetStatus("Операция пока не поддерживается в S-01.", true);
            return false;
        }
        // Temporary UI rows must never reach SQL, even via a bulk/paste shortcut.
        if (rowId <= 0)
        {
            SetStatus("Дождитесь подтверждения новой позиции сервером.", true);
            return false;
        }
        var saved = false;
        var recovery = _cellRecovery.Begin(new long[] { rowId }, field, input,
            RowViewIndex.ByPositionId.GetValueOrDefault(rowId)?.Source.Name ?? "");
        if (!ActiveEstimateDeleteWriter() || _visibleEstimateMode != "estimate")
        {
            RejectUnsentLegacyInput(recovery);
            return false;
        }
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var count = Interlocked.Increment(ref _pendingWrites);
        SetStatus($"Не сохранено: {count} правок в очереди…", false);
        TrackCellMoneyEdit(previewRowId ?? rowId, field, input);
        try
        {
            // Reserve synchronously before the background FIFO starts.
            var receipt = await _cellSaveQueue.Enqueue(
                new ContractCellSaveQueue.Edit(rowId, field, input), _writeLock.Reserve());
            if (!receipt.Saved)
            {
                _cellRecovery.RecordFailure(recovery, receipt.UnknownCommit, receipt.Error);
                InvalidateCellMoneyPreview();
                _serverConflict = true;
                _saveAwaitingReadback = false;
                InvalidateSparseReadback();
                var failure = _cellSaveQueue.FirstFailure ?? receipt;
                if (receipt.UnknownCommit || failure.UnknownCommit)
                    _saveError = "Исход SQL COMMIT неизвестен: " +
                        (receipt.UnknownCommit ? receipt.Error : failure.Error);
                else
                    _saveError ??= failure.Error ?? "Сервер отказал в записи.";
            }
            else
            {
                saved = true;
                _saveAwaitingReadback = true;
            }
        }
        catch (Exception ex)
        {
            _cellRecovery.RecordFailure(recovery, true, ex.Message);
            InvalidateCellMoneyPreview();
            _serverConflict = true;
            _saveAwaitingReadback = false;
            InvalidateSparseReadback();
            _saveError ??= "Исход COMMIT неизвестен: " + ex.Message;
        }
        finally
        {
            var remaining = Interlocked.Decrement(ref _pendingWrites);
            if (remaining == 0)
            {
                SetStatus(_saveError is null
                    ? "Записано в SQL Server, выполняется сверка…"
                    : "Ошибка записи: " + _saveError + ". Автоповтор отключён.",
                    _saveError is not null);
                _reloadTimer.Stop();
                _reloadTimer.Start();
                if (_saveError is null && !_saveAwaitingReadback &&
                    !_cellSaveQueue.Blocked)
                    DetachSaveCloseGuard();
                // Use the existing guarded immediate tick after the final receipt.
                RunRequestedRefreshNow();
            }
        }
        return saved;
    }

    private void RejectUnsentLegacyInput(CellEditRecoveryLedger.Attempt recovery)
    {
        const string message = "Правка не отправлена: изменился документ или режим записи.";
        _cellRecovery.RecordFailure(recovery, false, message);
        AttachSaveCloseGuard();
        SetStatus(message, true);
        ScheduleCellRecoveryReport();
    }

    // The editor can be removed from the navigation tree while a write is in
    // flight. Keep the window guard attached until SQL work/readback is done.
    private void AttachSaveCloseGuard()
    {
        var host = Window.GetWindow(this);
        if (host is null || ReferenceEquals(host, _saveClosingHost)) return;
        DetachSaveCloseGuard(force: true);
        _saveClosingHost = host;
        _saveAncestorCloseGuard = ReferenceWindowOperation.ProtectAncestorClose(host, SaveHost_Closing, includeWindow: true);
        host.Closed += SaveHost_Closed;
    }

    private void DetachSaveCloseGuard(bool force = false)
    {
        if (!force && (HasCellRecovery || HasScopedCloseBarrier)) return;
        if (_saveClosingHost is null) return;
        _saveClosingHost.Closed -= SaveHost_Closed;
        _saveAncestorCloseGuard?.Dispose();
        _saveAncestorCloseGuard = null;
        _saveClosingHost = null;
    }

    private void SaveHost_Closed(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _saveClosingHost)) DetachSaveCloseGuard(force: true);
    }

    private void SaveHost_Closing(object? sender, CancelEventArgs e)
    {
        // Unlike a rejected legacy edit, an owned unresolved operation cannot
        // be discarded by closing: its exact intent is needed for reconciliation.
        if (HasScopedCloseBarrier)
        {
            e.Cancel = true;
            SetStatus("Сначала завершите сохранение и сверку операции S-01 (F5).", true);
            return;
        }
        var disposition = EstimateEditorPolicy.CloseDisposition(Volatile.Read(ref _pendingWrites),
            _cellSaveQueue.PendingCount + ScopedQueuePending,
            _cellSaveQueue.Blocked || ScopedQueueBlocked, _saveAwaitingReadback,
            _saveError is not null, _serverConflict);
        if (disposition == EstimateEditorPolicy.CloseAction.Wait)
        {
            e.Cancel = true;
            SetStatus("Закрытие отложено: SQL Server ещё сохраняет правки.", true);
            return;
        }

        if (disposition == EstimateEditorPolicy.CloseAction.ConfirmWithoutReplay)
        {
            var result = MessageBox.Show(
                "Есть неподтверждённые правки или не завершена сверка с SQL Server. " +
                (HasCellRecovery
                    ? "Закрыть без повторной отправки и без копирования списка введённых значений?"
                    : "Закрыть без повторной отправки этих правок?"),
                "GMC-Смета — проверка сохранения",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (result != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }
        if (disposition == EstimateEditorPolicy.CloseAction.Allow && HasCellRecovery && MessageBox.Show(
            "В смете есть введённые, но неподтверждённые правки. Список хранится только до закрытия программы. " +
            "Закрыть без копирования списка?",
            "GMC-Смета — несохранённые правки", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        // Other owners may still cancel this same Closing event. Retire the
        // subscription only on actual Closed or a settled readback, not here.
    }
}
