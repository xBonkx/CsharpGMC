using System.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed class PositionDeleteSession(EstimateDocument source, string revision)
    {
        public EstimateDocument Source { get; } = source;
        public string Revision { get; set; } = revision;
        public EstimateDeleteQueue Queue { get; } = new();
    }

    private PositionDeleteSession? _positionDeleteSession;

    // This is the ONLY exception to the general pending-write fence:
    // additional confirmed position deletions in the same live session.
    private bool CanQueuePositionDelete(IReadOnlyList<EditableEstimateRow> selected)
    {
        if (!ActiveEstimateDeleteWriter() || _visibleEstimateMode != "estimate" ||
            _estimate?.Locked != false || _serverConflict || _cellSaveQueue.Blocked ||
            _saveError is not null || !CommandSelectionCurrent(selected) ||
            selected.Any(row => row.IsSystem)) return false;
        // Bound membership checks for large selections; do not perform a full
        // linear WPF Items.Contains scan for each of 10,000 selected rows.
        if (selected.Count <= 32)
        {
            if (selected.Any(row => !EstimateGrid.Items.Contains(row))) return false;
        }
        else
        {
            var visible = EstimateGrid.Items.OfType<EditableEstimateRow>()
                .ToHashSet(ReferenceEqualityComparer.Instance);
            if (!selected.All(visible.Contains)) return false;
        }
        if (_positionDeleteSession is not { } session) return CanAppendImport(_publishedEstimateRevision);
        return !session.Queue.Stopped && ReferenceEquals(session.Source, _estimate) &&
            _deletePreview is not null && session.Revision == _serverRevision &&
            !_refreshing && _reloadCancellation is null && !HasNestedCacheActivity &&
            _cellSaveQueue.PendingCount == 0 && Volatile.Read(ref _pendingWrites) == 1;
    }

    private async Task EnqueuePositionDeleteAsync(EstimateDocument snapshot, long[] ids,
        IReadOnlyList<EditableEstimateRow> selected)
    {
        if (!CanQueuePositionDelete(selected))
        {
            ShowPositionDeleteError("Выделение или данные изменились. Повтори команду.");
            return;
        }
        var session = _positionDeleteSession;
        var first = session is null;
        session ??= new PositionDeleteSession(snapshot, _serverRevision);
        // Verify the exact visible IDs again before accepting a request.
        if (EstimateDeletePreview.TryHideRows(_deletePreview ?? snapshot, ids) is null ||
            !session.Queue.TryEnqueue(ids))
        {
            ShowPositionDeleteError("Выделение изменилось или превышен лимит 10 000 позиций до сверки.");
            return;
        }
        if (first)
        {
            _positionDeleteSession = session;
            _reloadTimer.Stop();
            AttachSaveCloseGuard();
            Interlocked.Increment(ref _pendingWrites);
            InvalidateSparseReadback();
        }
        try
        {
            // Publish synchronously BEFORE the write gate's lazy SQL Undo baseline.
            if (!PublishDeletePreview(snapshot, session.Queue.PreviewIds))
                throw new InvalidOperationException("Не удалось построить предварительное удаление.");
            SetStatus("Удаление позиций · ожидается подтверждение SQL Server…", false);
            UpdateUndoButtons();
        }
        catch (Exception ex)
        {
            // A failed UI projection must not send a new request to SQL.
            _saveError = ex.Message;
            _serverConflict = true;
            _saveAwaitingReadback = true;
            if (!first) return; // the existing worker stops after its active receipt
            session.Queue.Stop(false);
            _positionDeleteSession = null;
            Interlocked.Decrement(ref _pendingWrites);
            _reloadTimer.Start();
            ShowPositionDeleteError("Удаление не отправлено: " + ex.Message);
            return;
        }
        if (!first) return;
        await DrainPositionDeletesAsync(session, selected);
    }

    private async Task DrainPositionDeletesAsync(PositionDeleteSession session,
        IReadOnlyList<EditableEstimateRow> initialSelection)
    {
        var acquired = false;
        var attempted = false;
        var sent = false;
        long[]? active = null;
        long[]? uncertain = null;
        string? failure = null;
        try
        {
            await _writeLock.WaitWithoutBaselineAsync();
            acquired = true;
            while (session.Queue.TakeNext() is { } batch)
            {
                active = batch;
                attempted = false;
                sent = false;
                if (!ReferenceEquals(_positionDeleteSession, session) ||
                    !ReferenceEquals(_estimate, session.Source) || !ActiveEstimateDeleteWriter() ||
                    _visibleEstimateMode != "estimate" || HasNestedCacheActivity ||
                    _serverConflict || _saveError is not null || _cellSaveQueue.Blocked ||
                    _cellSaveQueue.PendingCount != 0 || Volatile.Read(ref _pendingWrites) != 1 ||
                    session.Revision != _serverRevision || string.IsNullOrWhiteSpace(session.Revision))
                    throw new InvalidOperationException("Документ изменился. Оставшиеся удаления не отправлены.");
                var revision = session.Revision;
                var baseline = MoveWriteBaseline(revision);
                if (baseline is null || baseline.ContractId != _contractId)
                    throw new InvalidOperationException("Не подтверждён исходный снимок удаления. Обновите смету.");
                attempted = true;
                sent = true;
                var result = await Task.Run(() => SqlServerDatabase.DeletePositions(
                    _sqlConnectionString, _contractId, batch, revision, baseline));
                attempted = false; // a receipt was received; a negative one is definitive
                if (!result.Saved)
                    throw new InvalidOperationException(result.Error ?? "SQL Server отклонил удаление.");
                if (string.IsNullOrWhiteSpace(result.Revision))
                {
                    attempted = true; // do not send a dependent request without a valid revision
                    throw new InvalidOperationException("SQL Server не подтвердил новую ревизию.");
                }
                session.Queue.ConfirmActive();
                active = null;
                AcceptMoveReceipt(result);
                session.Revision = _serverRevision = result.Revision;
                _saveAwaitingReadback = true;
            }
        }
        catch (Exception ex)
        {
            if (attempted)
            {
                uncertain = active;
                // Keep confirmed earlier receipts, but the unknown write
                // itself cannot be admitted into local Undo.
            }
            var unsent = session.Queue.WaitingCount + (active is not null && !sent ? 1 : 0);
            var keep = session.Queue.Stop(attempted);
            _serverConflict = true;
            _saveAwaitingReadback = true;
            failure = ex.Message + (unsent > 0 ? $" · Не отправлено команд: {unsent}." : "");
            _saveError = failure;
            try
            {
                if (keep.Count == 0) RestoreRejectedDelete(session.Source, initialSelection);
                else PublishDeletePreview(session.Source, keep);
            }
            catch (Exception restoreError)
            {
                failure += "; восстановление отображения: " + restoreError.Message;
                _saveError = failure;
            }
        }
        finally
        {
            if (acquired) _writeLock.Release();
            _positionDeleteSession = null; // readback phase does not accept a new request
            _saveAwaitingReadback = true;
            Interlocked.Decrement(ref _pendingWrites);
            _reloadTimer.Stop();
            SetStatus(failure ?? "Удаления записаны · сверка с SQL Server…", failure is not null);
            _reloadTimer.Start();
        }
        _reloadTimer.Stop();
        await ReloadDocumentAsync();
        if (failure is null) return;
        if (uncertain is not null && ConfirmDeleteReadback(session.Source, uncertain) is { } observed)
            failure += $" · Сверка с исходной сметой: осталось {observed.Remaining} из {observed.Expected} связанных строк.";
        else if (uncertain is not null)
            failure += " · Результат последней записи неизвестен; требуется сверка, не повторяй удаление.";
        // Even when all attempted IDs are gone, report that later requests were discarded.
        if (!_detached) ShowPositionDeleteError(failure);
    }
}
