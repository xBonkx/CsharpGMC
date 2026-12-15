using System.Threading;
using System.Windows.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record CostTabReceipt(string Revision, string? Message = null);

    private sealed record CostTabScopedReceipt(SqlServerDatabase.SaveResult Result, string? Message = null);
    private delegate CostTabScopedReceipt CostTabCompareAndSave(
        string connection, int contract, string revision, CellWriteBaseline baseline);

    private sealed record CostTabEdit<T>(CostEditPreview<T> Preview, Func<string, int, string, CostTabReceipt> Write,
        CellEditRecoveryLedger.Attempt Recovery, TaskCompletionSource<bool> Completion,
        CostTabCompareAndSave? CompareAndSave, CostTabCompareAndSave? ContinueAfterConflict) where T : class;

    private string? _costTabSavingMode;
    private string? _costTabAfterSaveMode;
    private readonly Queue<CostTabEdit<CostMaterialsData>> _materialEdits = new();
    private readonly Queue<CostTabEdit<CostTotalsData>> _totalEdits = new();

    // Capture on the Dispatcher, before a cost tab starts loading. A
    // transaction receipt can carry a hybrid queue baseline at a newer
    // revision, so require a fully published estimate and no unsettled input.
    private CellWriteBaseline? CapturePublishedCostBaseline(string expected, bool forced)
    {
        var baseline = _cellWriteBaseline;
        var settled = !_detached && !_serverConflict && _serverRevision == expected &&
            !CacheReadOrWriteInProgress && !HasUnsettledCacheWrites &&
            !HasNestedCacheActivity && !HasActiveEstimateEdit();
        return CostTabRevisionPolicy.CanReusePublishedBaseline(_contractId, expected,
            _publishedEstimateRevision, _cellWriteBaselineRevision, baseline, forced, settled)
            ? baseline : null;
    }

    // Read-only request ownership is independent of the SQL writer.
    // The generation also invalidates dependent search/view projections.
    private bool CostReadCurrent(GridSearchRequestSlot.Request request, int version,
        int currentVersion, int contract, string connection) =>
        request.IsCurrent && version == currentVersion && contract == _contractId &&
        connection == _sqlConnectionString;

    // Common admission for detached explicit view preparation. The existing
    // synchronous path during a FIFO save remains a separate adapter decision.
    private bool CanPrepareCostViewInBackground(string mode, bool loading, bool busy, bool editing) =>
        !_detached && _visibleEstimateMode == mode && !loading && !busy &&
        !_refreshing && !_serverConflict && _costTabSavingMode is null &&
        Volatile.Read(ref _pendingWrites) == 0 && !HasUnsettledCacheWrites && !editing;

    private bool CostTabCanQueue(string mode)
    {
        var pending = Volatile.Read(ref _pendingWrites);
        return !_refreshing && (pending == 0 ? !HasUnsettledCacheWrites :
            pending == 1 && _costTabSavingMode == mode && !_cellSaveQueue.Blocked &&
            !_saveAwaitingReadback && _saveError is null);
    }

    private Task QueueCostTabEdit<T>(string mode, string caption, Queue<CostTabEdit<T>> queue, T current,
        Func<T, T> preview, Func<string, int, string, string> write, CellEditRecoveryLedger.Attempt recovery,
        Action<T> publish, Action<string> setRevision, Func<SqlConnection, int, T> read,
        CostTabCompareAndSave? compareAndSave = null, CostTabCompareAndSave? continueAfterConflict = null) where T : class =>
        QueueCostTabEdit(mode, caption, queue, current, preview,
            (connection, contract, revision) => new CostTabReceipt(write(connection, contract, revision)),
            recovery, publish, setRevision, read, compareAndSave, continueAfterConflict);

    private Task QueueCostTabEdit<T>(string mode, string caption, Queue<CostTabEdit<T>> queue, T current,
        Func<T, T> preview, Func<string, int, string, CostTabReceipt> write, CellEditRecoveryLedger.Attempt recovery,
        Action<T> publish, Action<string> setRevision, Func<SqlConnection, int, T> read,
        CostTabCompareAndSave? compareAndSave = null, CostTabCompareAndSave? continueAfterConflict = null) where T : class
    {
        if (!ActiveEstimateWriter() || _visibleEstimateMode != mode || !CostTabCanQueue(mode))
        {
            RejectUnsentLegacyInput(recovery);
            return Task.CompletedTask;
        }
        var prepared = new CostEditPreview<T>(preview, current, out var projected);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Enqueue(new(prepared, write, recovery, completion, compareAndSave, continueAfterConflict));
        publish(projected);
        if (_costTabSavingMode is null)
        {
            _costTabSavingMode = mode;
            _reloadTimer.Stop();
            AttachSaveCloseGuard();
            Interlocked.Increment(ref _pendingWrites);
            InvalidateSparseReadback();
            UpdateUndoButtons();
            _ = DrainCostTabEditsAsync(mode, caption, queue, current, publish, setRevision, read);
        }
        SetStatus($"{caption}: сохраняются правки в фоне.", false);
        return completion.Task;
    }

    private async Task DrainCostTabEditsAsync<T>(string mode, string caption, Queue<CostTabEdit<T>> queue,
        T confirmed, Action<T> publish, Action<string> setRevision, Func<SqlConnection, int, T> read) where T : class
    {
        var acquired = false;
        var failed = false;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var undo = MainWindow.Undo;
        var revision = _serverRevision;
        var readbackNeeded = false;
        string? message = null;
        CostTabEdit<T>? writing = null;
        var sqlStarted = false;
        var acknowledged = false;
        UndoSnapshot? historyHead = null;
        // The document before the first write of this drain: only cells changed
        // since then are ours, and a later readback must find them intact.
        UndoSnapshot? writtenSince = null;
        var cellBaseline = mode switch
        {
            "materials" when _materialsCellBaselineRevision == revision => _materialsCellBaseline,
            "totals" when _totalsCellBaselineRevision == revision => _totalsCellBaseline,
            _ => null
        };
        // The document image SQL confirmed for `currentDocumentRevision`. While the writer lock
        // still returns that revision nothing was committed since it was read, and the writer
        // compares against it instead of reading the whole document under the lock again.
        var currentDocument = cellBaseline;
        var currentDocumentRevision = cellBaseline is null ? null : revision;
        var mergedSinceReadback = false;
        CellWriteBaseline? committedBaseline = null;
        string? isolatedFailure = null;
        var conflictedRows = new HashSet<long>();

        void RejectIsolated(CostTabEdit<T> edit, string error)
        {
            // Keep the entire failed group, not just its conflicting cell.
            foreach (var id in edit.Recovery.PositionIds) conflictedRows.Add(id);
            _cellRecovery.RecordFailure(edit.Recovery, false, error);
            queue.Dequeue();
            edit.Completion.TrySetResult(false);
            isolatedFailure ??= error;
            _saveError = $"{caption}: {isolatedFailure}";
            writing = null;
            // Do not publish a stale optimistic total as verified. Final
            // full readback replaces the projection after the queue drains.
        }

        void CheckContext()
        {
            if (_serverConflict || _contractId != contract || _sqlConnectionString != connection ||
                _serverRevision != revision ||
                !AcceptedCostWriteCurrent(contract, connection, undo))
                throw new InvalidOperationException("Документ изменился во время сохранения.");
        }

        try
        {
            await _writeLock.WaitWithoutBaselineAsync();
            acquired = true;
            while (queue.Count > 0)
            {
                CheckContext();
                writing = queue.Peek();
                sqlStarted = acknowledged = false;
                var edit = writing;
                if (isolatedFailure is not null)
                {
                    if (mode != "materials" || edit.ContinueAfterConflict is null || cellBaseline is null)
                        throw new CostTabWriteRejected("Связанные правки требуют обновления перед сохранением.");
                    if (edit.Recovery.PositionIds.Any(conflictedRows.Contains))
                    {
                        RejectIsolated(edit, "Группа не отправлена: содержит позицию из ранее отклонённой группы.");
                        continue;
                    }
                }
                var projected = edit.Preview.Apply(confirmed);
                UndoSnapshot before;
                UndoSnapshot? after = null;
                var mergedReceipt = false;
                CostTabReceipt receipt;
                var writer = isolatedFailure is null ? edit.CompareAndSave : edit.ContinueAfterConflict;
                if (writer is { } compare && cellBaseline is { } baseline)
                {
                    // The original baseline is compared inside the very same SQL
                    // transaction that writes every selected cell. No fresh-rev retry.
                    sqlStarted = true;
                    _knownDocument = currentDocument;
                    _knownDocumentRevision = currentDocumentRevision;
                    var scoped = await Task.Run(() => compare(connection, contract, revision, baseline));
                    var result = scoped.Result;
                    if (!result.Saved)
                    {
                        var error = result.Error ?? "Правка не записана.";
                        if (mode == "materials" && edit.ContinueAfterConflict is not null && result.IsolatedCellConflict)
                        {
                            RejectIsolated(edit, error);
                            continue;
                        }
                        throw new CostTabWriteRejected(error);
                    }
                    acknowledged = true;
                    receipt = new CostTabReceipt(result.Revision, scoped.Message);
                    before = result.CellBefore ?? throw new InvalidOperationException("Нет исходного снимка документа.");
                    after = result.CellAfter ?? throw new InvalidOperationException("Нет подтверждённого снимка документа.");
                    cellBaseline = result.CellBaseline;
                    committedBaseline = result.CommittedDocumentBaseline;
                    currentDocument = result.CommittedDocumentBaseline;
                    currentDocumentRevision = result.CommittedDocumentBaseline is null ? null : result.Revision;
                    mergedReceipt = result.MergedConcurrentChanges;
                    mergedSinceReadback |= mergedReceipt;
                }
                else
                {
                    // Other commands may depend on cells modified by a colleague.
                    // An earlier CAS receipt is not evidence that these commands
                    // were entered against the newer values.
                    if (mergedSinceReadback)
                        throw new CostTabWriteRejected("Связанные правки требуют обновления перед сохранением.");
                    before = await Task.Run(() => SqlServerUndo.ReadConsistent(connection, contract, revision))
                        ?? throw new InvalidOperationException("Документ изменён другим сотрудником.");
                    historyHead = before;
                    CheckContext();
                    sqlStarted = true;
                    receipt = await Task.Run(() => edit.Write(connection, contract, revision));
                    // A legacy writer does not return a comparison baseline.
                    cellBaseline = null;
                    committedBaseline = null;
                    currentDocument = null;
                    currentDocumentRevision = null;
                }
                if (string.IsNullOrWhiteSpace(receipt.Revision))
                    throw new InvalidOperationException("SQL Server не подтвердил запись.");
                acknowledged = true;
                CheckContext();
                _serverRevision = revision = receipt.Revision;
                setRevision(revision);
                message = receipt.Message;
                confirmed = projected;
                readbackNeeded = true;
                after ??= await Task.Run(() => SqlServerUndo.ReadConsistent(connection, contract, revision))
                    ?? throw new InvalidOperationException("Запись принята, но состояние для отмены не подтверждено.");
                CheckContext();
                writtenSince ??= before;
                // RecordChange compares the actual before snapshot to the
                // previous local head. A foreign global revision alone is safe.
                undo?.RecordChange(contract, before, after);
                historyHead = after;
                Interlocked.Exchange(ref _undoCheckpointNeeded, 0);
                queue.Dequeue();
                edit.Completion.TrySetResult(true);
                writing = null;
                if (queue.Count > 0 || isolatedFailure is not null) continue;

                var revisionBeforeReadback = revision;
                var receiptBaseline = committedBaseline;
                var materialsOptions = mode == "materials" ? CaptureMaterialsProjectionOptions() : null;
                // Immutable optimistic display snapshot, not a transaction
                // baseline. Never capture mutable grid rows in this worker.
                var materialsPreview = mode == "materials" ? _materialsData : null;
                var observed = await Task.Run(() =>
                {
                    using var conn = SqlServerDatabase.Open(connection);
                    var accepted = CostTabRevisionPolicy.ReadConfirmedSnapshot(contract, revisionBeforeReadback,
                        receiptBaseline, writtenSince, () => SqlServerDatabase.Revision(conn),
                        () => read(conn, contract),
                        () => SqlServerDatabase.ReadCellWriteBaseline(conn, null, contract),
                        projectCommitted: (baseline, head) =>
                        {
                            if (mode == "materials" && typeof(T) == typeof(CostMaterialsData) &&
                                SqlServerCostSummary.TryMaterialsFromPublishedBaseline(baseline, contract,
                                    revisionBeforeReadback, head) is { } projectedMaterials)
                                return (true, (T)(object)projectedMaterials);
                            return (false, default!);
                        })
                        ?? throw new InvalidOperationException("Запись подтверждена SQL, но не удалось сверить документ.");
                    var snapshot = accepted.Data;
                    // The SQL read and all revision/baseline fences have already
                    // succeeded. An exact display match needs no second projection.
                    if (materialsPreview is not null && snapshot is CostMaterialsData materialReadback &&
                        MaterialsProjection.TryReuseEqualReadback(materialsPreview, materialReadback) is { } equivalent)
                        return (Data: (T)(object)equivalent, Baseline: accepted.Baseline, Revision: accepted.Revision,
                            Prepared: (MaterialsPreparedProjection?)null, Independent: accepted.Independent);
                    return (Data: snapshot, Baseline: accepted.Baseline, Revision: accepted.Revision,
                        Prepared: materialsOptions is not null && snapshot is CostMaterialsData materials
                            ? PrepareMaterialsProjection(materials, materialsOptions, CancellationToken.None) : null,
                        Independent: accepted.Independent);
                });
                CheckContext();
                // The readback already holds the colleague's cells: retain our confirmed
                // deltas with their expected values; a foreign change is never an Undo step.
                if (observed.Independent) undo?.ReconcilePublishedDocument(contract, observed.Baseline);
                // Do not bless changed values for edits entered while the read was
                // in flight. Only an empty queue can accept a new original baseline.
                if (queue.Count == 0)
                {
                    if (mode == "materials")
                    {
                        _materialsCellBaseline = observed.Baseline;
                        _materialsCellBaselineRevision = observed.Revision;
                    }
                    else if (mode == "totals")
                    {
                        _totalsCellBaseline = observed.Baseline;
                        _totalsCellBaselineRevision = observed.Revision;
                    }
                    cellBaseline = observed.Baseline;
                    mergedSinceReadback = false;
                }
                // A coherent snapshot with an unchanged committed document may
                // have a newer global revision. Keep already queued baselines.
                _serverRevision = revision = observed.Revision;
                setRevision(revision);
                committedBaseline = observed.Baseline;
                currentDocument = observed.Baseline;
                currentDocumentRevision = observed.Revision;
                confirmed = observed.Data;
                if (mode == "materials")
                    _materialsPreparedProjection = queue.Count == 0 ? observed.Prepared : null;
                var projection = CostEditPreview<T>.ApplyPending(confirmed, queue, pending => pending.Preview);
                publish(projection);
            }
            if (isolatedFailure is not null)
            {
                failed = true;
                publish(confirmed);
                setRevision("");
                _serverConflict = true;
                _saveAwaitingReadback = true;
                // Confirmed transaction receipts remain in local Undo.
                // Full refresh will reconcile the observed document.
                _saveError = $"{caption}: часть правок не сохранена — {isolatedFailure}";
            }
            if (readbackNeeded)
            {
                if (mode != "materials") _materialsRevision = "";
                if (mode != "totals") _totalsRevision = "";
                if (mode != "summary") _summaryRevision = "";
                _costTabDocumentReadbackPending = true;
            }
        }
        catch (Exception ex)
        {
            failed = true;
            RecordFailedCostEdits(queue, writing, sqlStarted, acknowledged, ex,
                knownRejected: ex is CostTabWriteRejected,
                recovery: pending => pending.Recovery, completion: pending => pending.Completion);
            setRevision("");
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = $"{caption}: сохранение не подтверждено — {ex.Message}";
            // Keep receipt/recovery on the original view, but a retired owner
            // cannot publish or change the shared Undo after a delayed read.
            if (AcceptedCostWriteCurrent(contract, connection, undo))
            {
                publish(confirmed);
                if (!await ConfirmCostUndoHeadAsync(connection, contract, revision, historyHead) &&
                    AcceptedCostWriteCurrent(contract, connection, undo))
                    undo?.Forget(contract);
            }
        }
        finally
        {
            _knownDocument = null;
            _knownDocumentRevision = null;
            if (acquired) _writeLock.Release();
            _costTabSavingMode = null;
            Interlocked.Decrement(ref _pendingWrites);
            UpdateUndoButtons();
            SetStatus(failed ? _saveError! : message ?? $"{caption}: изменения сохранены и проверены.", failed);
            if (failed) RequestRefresh();
            if (_costTabAfterSaveMode is { } nextMode)
            {
                _costTabAfterSaveMode = null;
                ApplyEstimateMode(nextMode);
            }
            if (failed) RunRequestedRefreshNow();
            else
            {
                DetachConfirmedCostCloseGuard();
                ResumeCostViewAfterSave(mode);
            }
        }
    }

    // Keep an acknowledged edit successful and preserve every other input
    // for recovery. Only the actually dispatched, unacknowledged operation
    // can have an unknown COMMIT. The caller retains its writer-specific
    // evidence for a known pre-commit rejection.
    private void RecordFailedCostEdits<TEdit>(Queue<TEdit> queue, TEdit? writing,
        bool sqlStarted, bool acknowledged, Exception error, bool knownRejected,
        Func<TEdit, CellEditRecoveryLedger.Attempt> recovery,
        Func<TEdit, TaskCompletionSource<bool>> completion) where TEdit : class
    {
        while (queue.TryDequeue(out var pending))
        {
            var inFlight = ReferenceEquals(pending, writing);
            var committed = inFlight && acknowledged;
            if (!committed) _cellRecovery.RecordFailure(recovery(pending),
                inFlight && sqlStarted && !knownRejected, error.Message);
            completion(pending).TrySetResult(committed);
        }
    }

    // After a failure, retain Undo only when SQL still proves the exact
    // last acknowledged local head. Never turn a foreign read into history.
    private static async Task<bool> ConfirmCostUndoHeadAsync(string connection, int contract,
        string revision, UndoSnapshot? historyHead)
    {
        try
        {
            var current = await Task.Run(() => SqlServerUndo.ReadConsistent(connection, contract, revision));
            return historyHead is not null && current is not null && current.Equals(historyHead);
        }
        catch { return false; }
    }

    private sealed class CostTabWriteRejected(string message) : InvalidOperationException(message);

    private static CostTabScopedReceipt ScopedCostBatch(Func<SqlServerCostOperations.BatchResult> write,
        string revision, Func<SqlServerCostOperations.BatchResult, string?>? message = null)
    {
        SqlServerCostOperations.BatchResult batch;
        try { batch = write(); }
        catch (System.Data.DBConcurrencyException ex)
        {
            // These batch writers throw this exception before COMMIT; the
            // transaction has been disposed/rolled back, not an unknown ACK.
            return new(SqlServerDatabase.SaveResult.Fail(ex.Message, revision));
        }
        return new(batch.WriteReceipt ?? throw new InvalidOperationException("Нет квитанции записи."), message?.Invoke(batch));
    }

    private static string RequireCostTabSaved(SqlServerDatabase.SaveResult result) =>
        result.Saved ? result.Revision : throw new CostTabWriteRejected(result.Error ?? "Запись отклонена.");

    private bool _costTabDocumentReadbackPending;

    // Set by the cost-tab drains for the writer they are about to run: the document image SQL
    // confirmed for `_knownDocumentRevision`. The writer uses it only while the locked revision
    // is still that one (see SqlServerCostSummary.SaveSummaryCells); otherwise it reads as before.
    private CellWriteBaseline? _knownDocument;
    private string? _knownDocumentRevision;

    private void FlushCostTabDocumentReadback(string mode)
    {
        // Each cost tab reads its own projection against the new revision.
        // Refresh the estimate itself only when it is needed on screen.
        if (!_costTabDocumentReadbackPending || mode != "estimate") return;
        _costTabDocumentReadbackPending = false;
        RequestRefresh();
    }
}
