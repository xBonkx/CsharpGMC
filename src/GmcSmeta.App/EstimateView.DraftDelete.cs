using System.Threading;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One dependent deletion command may follow accepted insert/cell writes.
    // Keep the draft objects and receipt mapping until authoritative readback.
    private readonly HashSet<int> _draftDeleteHiddenIds = new();
    private readonly HashSet<int> _draftDeleteConfirmedIds = new();
    private bool _draftDeleteRunning;
    private TaskCompletionSource<bool>? _draftDeleteConfirmation;
    private bool DraftDeleteConfirmationOpen => _draftDeleteConfirmation is not null;

    private bool OwnsLiveDeleteDraft(EditableEstimateRow row) =>
        row.IsPendingInsert && row.Id < 0 && !row.IsSystem && !row.IsAreaSummary &&
        (FindPendingInsert(row.Id) is { Failed: false } pending &&
            ReferenceEquals(row, pending.Row) || OwnsBulkDraft(row));

    private bool CanDeletePendingDrafts(IReadOnlyList<EditableEstimateRow> selected)
    {
        if (_draftDeleteRunning || _draftDeleteHiddenIds.Count != 0 ||
            DraftDeleteConfirmationOpen || !ActiveEstimateDeleteWriter() ||
            _visibleEstimateMode != "estimate" || _estimate?.Locked != false ||
            _serverConflict || _cellSaveQueue.Blocked || _saveError is not null ||
            _refreshing || _reloadCancellation is not null || HasNestedCacheActivity ||
            _deletePreview is not null || _moveReadbackPending ||
            _inlineStagesOn || _doc.IsStage || !CanShowPendingInsert || !IsDragPilot() ||
            selected.Count is 0 or > 10_000 ||
            EstimateGrid.SelectedItems.Count != selected.Count ||
            !EstimateGrid.SelectedItems.OfType<EditableEstimateRow>()
                .SequenceEqual(selected, ReferenceEqualityComparer.Instance) ||
            !selected.All(OwnsLiveDeleteDraft)) return false;
        var visible = EstimateGrid.Items.OfType<EditableEstimateRow>()
            .ToHashSet(ReferenceEqualityComparer.Instance);
        return selected.All(visible.Contains);
    }

    // Only owned negative draft IDs participate. Children of a selected
    // root are included even when collapsed; no name or ordinal matching.
    internal static HashSet<int>? DraftDeleteClosure(IReadOnlyList<EstimateRow> drafts,
        IReadOnlyCollection<int> selected)
    {
        if (selected.Count is 0 or > 10_000 || drafts.Any(r => r.IsSystem || r.Id >= 0) ||
            drafts.Select(r => r.Id).Distinct().Count() != drafts.Count) return null;
        var ids = drafts.Select(r => r.Id).ToHashSet();
        var result = selected.ToHashSet();
        if (!result.IsSubsetOf(ids)) return null;
        foreach (var row in drafts)
            if (row.ParentPositionId is int parent && result.Contains(parent))
                result.Add(row.Id);
        return result.Count <= 10_000 ? result : null;
    }

    // A confirmation dialog temporarily disables the owner. Defer the bulk
    // insert's final context check, and prevent readback from replacing the
    // selected drafts while the user is deciding.
    private async Task WaitForDraftDeleteConfirmationAsync()
    {
        while (_draftDeleteConfirmation is { } confirmation)
            await confirmation.Task;
    }

    private int? ConfirmedDraftServerId(int localId)
    {
        if (FindPendingInsert(localId) is { Failed: false, ServerId: int id }) return id;
        return _bulkInsertPreview?.ServerIds?.GetValueOrDefault(localId);
    }

    internal static long[]? ResolveDraftDeleteIds(IEnumerable<int> localIds, Func<int, int?> resolve)
    {
        var ids = new HashSet<long>();
        foreach (var localId in localIds)
        {
            if (localId >= 0 || resolve(localId) is not int id || id <= 0 || !ids.Add(id))
                return null;
        }
        return ids.Count > 0 ? ids.Order().ToArray() : null;
    }

    private async Task DeletePendingDraftsAsync(EditableEstimateRow[] selected)
    {
        if (!CanDeletePendingDrafts(selected) || _estimate is not { } snapshot)
        {
            SetStatus("Выдели только новые позиции в обычном виде сметы; смешанное удаление пока недоступно.", true);
            return;
        }
        var connection = _sqlConnectionString;
        var contract = _contractId;
        // The accepted dependent delete may advance to an earlier own insert receipt,
        // but must never acquire a different connection, document or write protocol.
        bool OwnerCurrent() => ActiveEstimateDeleteWriter() &&
            connection == _sqlConnectionString && contract == _contractId &&
            ReferenceEquals(snapshot, _estimate) && _visibleEstimateMode == "estimate";
        var selectedIds = selected.Select(r => r.Id).ToArray();
        var closure = DraftDeleteClosure(MoneyDraftRows().Select(r => r.Source).ToArray(), selectedIds);
        if (closure is null) return;
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _draftDeleteConfirmation = confirmation;
        bool accepted;
        try
        {
            var dialog = new DeletePositionsDialog(selected.Select(r => r.Name).ToArray(),
                closure.Count - selectedIds.Length) { Owner = Window.GetWindow(this) };
            accepted = dialog.ShowDialog() == true;
        }
        finally
        {
            _draftDeleteConfirmation = null;
            confirmation.TrySetResult(true);
        }
        if (!accepted) return;
        // The modal may have allowed an insert receipt to arrive. Recheck
        // exact ownership/selection, not its obsolete initial revision.
        if (!OwnerCurrent() || !CanDeletePendingDrafts(selected))
        {
            SetStatus("Выделение или данные изменились. Повтори удаление после сверки.", true);
            return;
        }

        using var reservation = _writeLock.Reserve();
        _draftDeleteRunning = true;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback();
        var acquired = false;
        var dispatched = false;
        var receiptReceived = false;
        try
        {
            _draftDeleteHiddenIds.UnionWith(closure);
            ApplyFilter(bulkReadback: true);
            RequestInsertMoneyPreview(visibleDraft: true);
            UpdateUndoButtons();
            SetStatus("Новые позиции скрыты · ожидается подтверждение вставки и удаления…", false);
            await _writeLock.WaitReservedAsync(reservation);
            acquired = true;
            if (!OwnerCurrent() || snapshot.Locked ||
                _serverConflict || _cellSaveQueue.Blocked || _saveError is not null ||
                string.IsNullOrWhiteSpace(_serverRevision))
                throw new InvalidOperationException("Предыдущая запись не подтверждена. Удаление не отправлено.");
            // Every dependency must have a successful insert receipt.
            // No negative ID ever crosses the SQL boundary.
            var realIds = ResolveDraftDeleteIds(closure, ConfirmedDraftServerId)
                ?? throw new InvalidOperationException("Вставка не подтвердила все ID. Удаление не отправлено.");
            var revision = _serverRevision;
            // Single inserts now supply their own baseline. A legacy bulk
            // insert may still have no matching receipt; retain strict global
            // CAS for that path rather than inventing a new baseline.
            var baseline = MoveWriteBaseline(revision);
            dispatched = true;
            var result = await Task.Run(() => SqlServerDatabase.DeletePositions(
                connection, contract, realIds, revision, baseline));
            receiptReceived = true;
            if (!result.Saved)
                throw new InvalidOperationException(result.Error ?? "SQL Server отклонил удаление.");
            if (string.IsNullOrWhiteSpace(result.Revision))
            {
                receiptReceived = false;
                throw new InvalidOperationException("Не получена ревизия удаления.");
            }
            if (result.CellBefore is not null && result.CellAfter is not null) AcceptMoveReceipt(result);
            _serverRevision = result.Revision;
            _draftDeleteConfirmedIds.UnionWith(closure);
            _saveAwaitingReadback = true;
        }
        catch (Exception ex)
        {
            _serverConflict = true;
            _saveAwaitingReadback = true;
            if (dispatched && !receiptReceived) MainWindow.Undo?.Forget(_contractId);
            _saveError ??= (dispatched && !receiptReceived
                ? "Исход удаления неизвестен; требуется сверка: "
                : "Удаление новых позиций не выполнено: ") + ex.Message;
            // A definite refusal restores the local rows. An ambiguous COMMIT
            // keeps them hidden until readback; never replay the deletion.
            if (!dispatched || receiptReceived)
            {
                _draftDeleteHiddenIds.Clear();
                try { ApplyFilter(bulkReadback: true); }
                catch (Exception restoreError)
                {
                    System.Diagnostics.Trace.WriteLine("Draft deletion restore: " + restoreError.Message);
                }
            }
            InvalidateCellMoneyPreview();
        }
        finally
        {
            if (acquired) _writeLock.Release();
            else reservation.Dispose();
            _draftDeleteRunning = false;
            _saveAwaitingReadback = true;
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError ?? "Удаление записано · сверка с SQL Server…", _saveError is not null);
                _reloadTimer.Stop();
                _reloadTimer.Start();
            }
        }
    }

    private bool ConfirmedDraftWasDeleted(int localId, bool exists)
    {
        if (!_draftDeleteConfirmedIds.Contains(localId)) return false;
        if (exists)
            _saveError ??= "Удалённая новая позиция обнаружена при сверке с SQL Server.";
        return true;
    }
}
