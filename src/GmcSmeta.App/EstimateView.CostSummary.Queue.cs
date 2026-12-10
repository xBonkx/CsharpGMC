using System.Threading;
using System.Windows.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record SummaryCellEdit(Func<CostSummaryData, CostSummaryData> Preview,
        Func<string, CellWriteBaseline, Task<CostTabScopedReceipt>> Write,
        TaskCompletionSource<bool> Completion, CellEditRecoveryLedger.Attempt Recovery);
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
                : _cellRecovery.BeginContract(_contractId, column, text, "Транспорт в сводной"));
    }

    private Task QueueSummaryEditAsync(string revision, Func<CostSummaryData, CostSummaryData> project,
        Func<string, CellWriteBaseline, Task<CostTabScopedReceipt>> write, CellEditRecoveryLedger.Attempt recovery)
    {
        if (!SummaryWriteReady || revision != _summaryRevision || _costSummaryData is null)
        {
            SetStatus("Сводная ещё не подтверждена. Повторите ввод после обновления.", true);
            return Task.CompletedTask;
        }
        try
        {
            var preview = project(_costSummaryData);
            if (!_summaryCellWorkerActive) _summaryConfirmedData = _costSummaryData;
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _summaryCellQueue.Enqueue(new SummaryCellEdit(project, write, completion, recovery));
            _costSummaryData = preview;
            ScheduleSummaryProjection();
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
            _summarySearchIndex = null;
            _summaryMissingIndex = new CostMissingPriceIndex(_costSummaryData.Rows);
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
        SummaryCellEdit? writing = null;
        var sqlStarted = false;
        var acknowledged = false;
        UndoSnapshot? historyHead = null;
        string? message = null;
        try
        {
            await _writeLock.WaitWithoutBaselineAsync();
            acquired = true;
            while (_summaryCellQueue.Count > 0)
            {
                if (_serverConflict || _detached || _contractId != contract || _serverRevision != revision ||
                    !ActiveEstimateWriter() || !ReferenceEquals(undo, MainWindow.Undo))
                    throw new InvalidOperationException("Документ изменился до сохранения сводной.");
                var edit = _summaryCellQueue.Peek();
                writing = edit; sqlStarted = false; acknowledged = false;
                if (cellBaseline is null) throw new CostTabWriteRejected("Нет исходного снимка сводной. Обновите документ.");
                sqlStarted = true;
                var scoped = await edit.Write(revision, cellBaseline);
                var result = scoped.Result;
                if (!result.Saved) throw new CostTabWriteRejected(result.Error ?? "Правка отклонена.");
                if (string.IsNullOrWhiteSpace(result.Revision)) throw new InvalidOperationException("Нет подтверждения записи.");
                acknowledged = true;
                _serverRevision = _summaryRevision = revision = result.Revision;
                message = scoped.Message;
                _summaryConfirmedData = edit.Preview(_summaryConfirmedData!);
                var before = result.CellBefore ?? throw new InvalidOperationException("Нет исходного снимка записи.");
                var after = result.CellAfter ?? throw new InvalidOperationException("Нет подтверждённого снимка записи.");
                cellBaseline = result.CellBaseline;
                if (result.MergedConcurrentChanges || (historyHead is not null && !before.Equals(historyHead)))
                    undo?.Forget(contract);
                undo?.RecordChange(contract, before, after);
                historyHead = after;
                Interlocked.Exchange(ref _undoCheckpointNeeded, 0);
                _summaryCellQueue.Dequeue();
                edit.Completion.TrySetResult(true);
                writing = null;
                if (_summaryCellQueue.Count > 0) continue;

                // Reconcile in the worker without resetting ItemsSource. New input
                // accepted during this read is overlaid on the confirmed result.
                var expected = revision;
                var committedBaseline = result.CommittedDocumentBaseline;
                var observed = await Task.Run(() =>
                {
                    using var conn = SqlServerDatabase.Open(connection);
                    for (var attempt = 0; attempt < 3; attempt++)
                    {
                        var head = SqlServerDatabase.Revision(conn);
                        if (string.IsNullOrWhiteSpace(head) || (head != expected && committedBaseline is null)) break;
                        var data = SqlServerCostSummary.Summary(conn, contract);
                        var baseline = SqlServerDatabase.ReadCellWriteBaseline(conn, null, contract);
                        if (head != SqlServerDatabase.Revision(conn)) continue;
                        if (baseline is null || (head != expected && committedBaseline?.MatchesDocument(baseline) != true)) break;
                        return (Data: data, Baseline: baseline, Revision: head);
                    }
                    throw new InvalidOperationException("Запись подтверждена SQL, но не удалось сверить сводную.");
                });
                if (_serverConflict || _detached || _contractId != contract || _sqlConnectionString != connection ||
                    _serverRevision != revision || !ActiveEstimateWriter())
                    throw new InvalidOperationException("Документ изменился во время сверки сводной.");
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
                    projection = pending.Preview(projection);
                _costSummaryData = projection;
                ScheduleSummaryProjection();
            }
            _materialsRevision = "";
            _totalsRevision = "";
            _summaryDocumentReadbackPending = true;
            SetStatus(message ?? "Изменения сводной сохранены и проверены.", false);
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
        }
    }
}
