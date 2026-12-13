using System.Threading;
using System.Windows.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record SummaryCellEdit(CostEditPreview<CostSummaryData> Preview,
        Func<string, CellWriteBaseline, Task<CostTabScopedReceipt>> Write,
        TaskCompletionSource<bool> Completion, CellEditRecoveryLedger.Attempt Recovery,
        Func<string, CellWriteBaseline, Task<CostTabScopedReceipt>>? ContinueAfterConflict);
    private readonly Queue<SummaryCellEdit> _summaryCellQueue = new();
    private bool _summaryCellWorkerActive, _summaryProjectionScheduled, _summaryDocumentReadbackPending;
    private string? _summaryAfterSaveMode;
    private CostSummaryData? _summaryConfirmedData;
    private CellWriteBaseline? _summaryCellBaseline;
    private string _summaryCellBaselineRevision = "";
    private List<SummaryRow>? _summaryDeferredRows;

    private Task QueueSummaryCellAsync(string column, List<long> ids, string text, string revision)
    {
        var targets = ids.ToList();
        return QueueSummaryEditAsync(revision,
            data => SqlServerCostSummary.PreviewCell(data, targets, column, text),
            async (expected, baseline) => await WriteSummaryCellSqlAsync(column, targets, text, expected, baseline), targets.Count > 0 ? _cellRecovery.Begin(targets, column, text, "Сводная")
                : _cellRecovery.BeginContract(_contractId, column, text, "Транспорт в сводной"),
            continueAfterConflict: column == "m_ucost" && targets.Count > 0
                ? (expected, baseline) => WriteSummaryCellSqlAsync(column, targets, text, expected, baseline,
                    afterIsolatedConflict: true)
                : null);
    }

    private Task QueueSummaryEditAsync(string revision, Func<CostSummaryData, CostSummaryData> project,
        Func<string, CellWriteBaseline, Task<CostTabScopedReceipt>> write, CellEditRecoveryLedger.Attempt recovery,
        Func<string, CellWriteBaseline, Task<CostTabScopedReceipt>>? continueAfterConflict = null)
    {
        if (!SummaryWriteReady || revision != _summaryRevision || _costSummaryData is null)
        {
            // An editor opened before the queue conflict can commit after
            // admission closes. Preserve its exact input without dispatch.
            if (_summaryCellWorkerActive && _saveError is not null)
            {
                _cellRecovery.RecordFailure(recovery, false, "Правка не отправлена: требуется сверка сводной.");
                AttachSaveCloseGuard();
            }
            SetStatus("Сводная ещё не подтверждена. Повторите ввод после обновления.", true);
            return Task.CompletedTask;
        }
        try
        {
            var prepared = new CostEditPreview<CostSummaryData>(project, _costSummaryData, out var preview);
            if (!_summaryCellWorkerActive) _summaryConfirmedData = _costSummaryData;
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _summaryCellQueue.Enqueue(new SummaryCellEdit(prepared, write, completion, recovery, continueAfterConflict));
            if (!ReferenceEquals(_costSummaryData, preview))
            {
                _costSummaryData = preview;
                ScheduleSummaryProjection();
            }
            if (!_summaryCellWorkerActive)
            {
                _summaryCellWorkerActive = true;
                SummaryUpdateTransferButton();
                _reloadTimer.Stop();
                AttachSaveCloseGuard();
                Interlocked.Increment(ref _pendingWrites);
                InvalidateSparseReadback();
                UpdateUndoButtons();
                _ = DrainSummaryCellsAsync();
            }
            SetStatus($"Сохраняются правки сводной в фоне: {_summaryCellQueue.Count}", false);
            return completion.Task;
        }
        catch (Exception ex)
        {
            SetStatus("Значение не принято: " + ex.Message, true);
            return Task.CompletedTask;
        }
    }

    private void ScheduleSummaryProjection()
    {
        if (_summaryProjectionScheduled) return;
        _summaryProjectionScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            _summaryProjectionScheduled = false;
            if (_detached || _costSummaryData is null) return;
            _summaryDeferredRows = null;
            if (ReferenceEquals(_summaryPreparedProjection?.Input.Data, _costSummaryData))
            {
                SummaryRebuild();
                return;
            }
            _summaryPreparedProjection = null;
            // CaptureSummaryProjection refreshes both indices for the latest
            // queued snapshot, without discarding unchanged search text.
            SummaryRebuild();
        }));
    }

    private void FlushDeferredSummaryRows()
    {
        if (_summaryDeferredRows is not { } rows || HasGridEdit(SummaryGrid)) return;
        _summaryDeferredRows = null;
        SummaryReplaceRows(rows);
    }

    private async Task DrainSummaryCellsAsync()
    {
        var acquired = false;
        var failed = false;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var undo = MainWindow.Undo;
        var revision = _serverRevision;
        var cellBaseline = _summaryCellBaselineRevision == revision ? _summaryCellBaseline : null;
        // The document image SQL confirmed for `currentDocumentRevision`. While the writer lock
        // still returns that revision nothing was committed since it was read, and the writer
        // compares against it instead of reading the whole document under the lock again.
        var currentDocument = cellBaseline;
        var currentDocumentRevision = cellBaseline is null ? null : revision;
        SummaryCellEdit? writing = null;
        var sqlStarted = false;
        var acknowledged = false;
        UndoSnapshot? historyHead = null;
        // The document before the first write of this drain: only cells changed
        // since then are ours, and a later readback must find them intact.
        UndoSnapshot? writtenSince = null;
        string? message = null;
        string? isolatedFailure = null;
        var conflictedRows = new HashSet<long>();

        void RejectIsolated(SummaryCellEdit edit, string error)
        {
            foreach (var id in edit.Recovery.PositionIds) conflictedRows.Add(id);
            _cellRecovery.RecordFailure(edit.Recovery, false, error);
            _summaryCellQueue.Dequeue();
            edit.Completion.TrySetResult(false);
            isolatedFailure ??= error;
            _saveError = "Сводная: " + isolatedFailure; // close admission, not the existing FIFO
            writing = null;
            SummaryUpdateTransferButton();
        }

        try
        {
            await _writeLock.WaitWithoutBaselineAsync();
            acquired = true;
            while (_summaryCellQueue.Count > 0)
            {
                if (_serverConflict || _serverRevision != revision ||
                    !AcceptedCostWriteCurrent(contract, connection, undo))
                    throw new InvalidOperationException("Документ изменился до сохранения сводной.");
                var edit = _summaryCellQueue.Peek();
                writing = edit; sqlStarted = false; acknowledged = false;
                if (cellBaseline is null) throw new CostTabWriteRejected("Нет исходного снимка сводной. Обновите документ.");
                if (isolatedFailure is not null)
                {
                    if (edit.ContinueAfterConflict is null)
                        throw new CostTabWriteRejected("Связанные правки требуют обновления перед сохранением.");
                    if (edit.Recovery.PositionIds.Any(conflictedRows.Contains))
                    {
                        RejectIsolated(edit, "Группа не отправлена: содержит позицию из ранее отклонённой группы.");
                        continue;
                    }
                }
                sqlStarted = true;
                _knownDocument = currentDocument;
                _knownDocumentRevision = currentDocumentRevision;
                var scoped = isolatedFailure is null
                    ? await edit.Write(revision, cellBaseline)
                    : await edit.ContinueAfterConflict!(revision, cellBaseline);
                var result = scoped.Result;
                if (!result.Saved)
                {
                    var error = result.Error ?? "Правка отклонена.";
                    if (edit.ContinueAfterConflict is not null && result.IsolatedCellConflict)
                    {
                        RejectIsolated(edit, error);
                        continue;
                    }
                    throw new CostTabWriteRejected(error);
                }
                if (string.IsNullOrWhiteSpace(result.Revision)) throw new InvalidOperationException("Нет подтверждения записи.");
                acknowledged = true;
                _serverRevision = _summaryRevision = revision = result.Revision;
                message = scoped.Message;
                _summaryConfirmedData = edit.Preview.Apply(_summaryConfirmedData!);
                var before = result.CellBefore ?? throw new InvalidOperationException("Нет исходного снимка записи.");
                var after = result.CellAfter ?? throw new InvalidOperationException("Нет подтверждённого снимка записи.");
                cellBaseline = result.CellBaseline;
                writtenSince ??= before;
                currentDocument = result.CommittedDocumentBaseline;
                currentDocumentRevision = result.CommittedDocumentBaseline is null ? null : result.Revision;
                // The transaction's before snapshot, not meta.rev, determines
                // whether older local Undo steps can be kept.
                undo?.RecordChange(contract, before, after);
                historyHead = after;
                Interlocked.Exchange(ref _undoCheckpointNeeded, 0);
                _summaryCellQueue.Dequeue();
                edit.Completion.TrySetResult(true);
                writing = null;
                if (_summaryCellQueue.Count > 0 || isolatedFailure is not null) continue;

                // Reconcile in the worker without resetting ItemsSource. New input
                // accepted during this read is overlaid on the confirmed result.
                var expected = revision;
                var committedBaseline = result.CommittedDocumentBaseline;
                var options = CaptureSummaryProjectionOptions();
                var summaryPreview = _costSummaryData;
                var observed = await Task.Run(() =>
                {
                    using var conn = SqlServerDatabase.Open(connection);
                    for (var attempt = 0; attempt < 3; attempt++)
                    {
                        var head = SqlServerDatabase.Revision(conn);
                        if (string.IsNullOrWhiteSpace(head) || (head != expected && committedBaseline is null)) break;
                        var data = SqlServerCostSummary.Summary(conn, contract);
                        var baseline = CostTabRevisionPolicy.CanReuseCommittedBaseline(contract, expected, head, committedBaseline)
                            ? committedBaseline
                            : SqlServerDatabase.ReadCellWriteBaseline(conn, null, contract);
                        if (head != SqlServerDatabase.Revision(conn)) continue;
                        // A colleague's independent cells arrive with our confirmed write;
                        // anything else still needs the mandatory full readback.
                        var unchanged = head == expected || committedBaseline?.MatchesDocument(baseline) == true;
                        if (baseline is null || (!unchanged &&
                            committedBaseline?.AcceptsIndependentReadback(writtenSince, baseline) != true)) break;
                        if (summaryPreview is not null &&
                            SqlServerCostSummary.TryReuseEqualReadback(summaryPreview, data) is { } equivalent)
                            return (Data: equivalent, Baseline: baseline, Revision: head,
                                Prepared: (PreparedSummaryProjection?)null, Independent: !unchanged);
                        return (Data: data, Baseline: baseline, Revision: head,
                            Prepared: PrepareSummaryProjection(data, options, CancellationToken.None), Independent: !unchanged);
                    }
                    throw new InvalidOperationException("Запись подтверждена SQL, но не удалось сверить сводную.");
                });
                if (_serverConflict || _serverRevision != revision ||
                    !AcceptedCostWriteCurrent(contract, connection, undo))
                    throw new InvalidOperationException("Документ изменился во время сверки сводной.");
                // The readback already holds the colleague's cells: retain our confirmed
                // deltas with their expected values; a foreign change is never an Undo step.
                if (observed.Independent) undo?.ReconcilePublishedDocument(contract, observed.Baseline);
                currentDocument = observed.Baseline;
                currentDocumentRevision = observed.Revision;
                if (_summaryCellQueue.Count == 0)
                {
                    cellBaseline = observed.Baseline;
                    _summaryCellBaseline = observed.Baseline;
                    _summaryCellBaselineRevision = observed.Revision;
                }
                _serverRevision = _summaryRevision = revision = observed.Revision;
                _summaryConfirmedData = observed.Data;
                var projection = observed.Data;
                foreach (var pending in _summaryCellQueue)
                    projection = pending.Preview.Apply(projection);
                var previousDisplay = _costSummaryData;
                _costSummaryData = projection;
                _summaryPreparedProjection = _summaryCellQueue.Count == 0 ? observed.Prepared : null;
                // Do not skip a queued newer preview, a dirty search, or an
                // unpublished/deferred view. Only the exact already published
                // display may advance its snapshot identity without rebuilding.
                if (_summaryCellQueue.Count == 0 && observed.Prepared is null &&
                    previousDisplay is not null && previousDisplay == projection &&
                    !_summaryProjectionScheduled && !_summarySearchDirty &&
                    _summaryDeferredRows is null && _summaryPendingView is null &&
                    _summaryPublishedAmounts is { } published && ReferenceEquals(published.Data, previousDisplay) &&
                    ReferenceEquals(_summaryIndexedData, previousDisplay))
                {
                    _summaryPublishedAmounts = (projection, published.Amounts);
                    _summaryIndexedData = projection;
                }
                else ScheduleSummaryProjection();
            }
            _materialsRevision = "";
            _totalsRevision = "";
            _summaryDocumentReadbackPending = true;
            if (isolatedFailure is not null)
            {
                failed = true;
                _costSummaryData = _summaryConfirmedData;
                _summaryRevision = "";
                _serverConflict = true;
                _saveAwaitingReadback = true;
                _saveError = "Сводная: часть правок не сохранена — " + isolatedFailure;
                ScheduleSummaryProjection();
                SetStatus(_saveError, true);
            }
            else SetStatus(message ?? "Изменения сводной сохранены и проверены.", false);
        }
        catch (Exception ex)
        {
            failed = true;
            while (_summaryCellQueue.TryDequeue(out var pending))
            {
                var committed = ReferenceEquals(pending, writing) && acknowledged;
                if (!committed) _cellRecovery.RecordFailure(pending.Recovery,
                    ReferenceEquals(pending, writing) && sqlStarted && ex is not CostTabWriteRejected && ex is not System.Data.DBConcurrencyException, ex.Message);
                pending.Completion.TrySetResult(committed);
            }
            _costSummaryData = _summaryConfirmedData;
            _summaryRevision = "";
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = "Сводная: сохранение не подтверждено — " + ex.Message;
            var historyConfirmed = false;
            try
            {
                var current = await Task.Run(() => SqlServerUndo.ReadConsistent(connection, contract, revision));
                historyConfirmed = historyHead is not null && current is not null && current.Equals(historyHead);
            }
            catch { }
            if (!historyConfirmed) undo?.Forget(contract);
            ScheduleSummaryProjection();
            SetStatus(_saveError, true);
        }
        finally
        {
            _knownDocument = null;
            _knownDocumentRevision = null;
            if (acquired) _writeLock.Release();
            _summaryCellWorkerActive = false;
            Interlocked.Decrement(ref _pendingWrites);
            SummaryUpdateTransferButton();
            UpdateUndoButtons();
            if (failed) RequestRefresh();
            if (_summaryAfterSaveMode is { } mode)
            {
                _summaryAfterSaveMode = null;
                ApplyEstimateMode(mode);
            }
            if (failed) RunRequestedRefreshNow();
            else
            {
                DetachConfirmedCostCloseGuard();
                ResumeCostViewAfterSave("summary");
            }
        }
    }
}
