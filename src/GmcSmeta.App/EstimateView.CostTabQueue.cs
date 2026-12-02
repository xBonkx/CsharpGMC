using System.Threading;
using System.Windows.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record CostTabReceipt(string Revision, string? Message = null);

    private sealed record CostTabEdit<T>(Func<T, T> Preview, Func<string, int, string, CostTabReceipt> Write,
        CellEditRecoveryLedger.Attempt Recovery, TaskCompletionSource<bool> Completion);

    private string? _costTabSavingMode;
    private string? _costTabAfterSaveMode;
    private readonly Queue<CostTabEdit<CostMaterialsData>> _materialEdits = new();
    private readonly Queue<CostTabEdit<CostTotalsData>> _totalEdits = new();

    private bool CostTabCanQueue(string mode)
    {
        var pending = Volatile.Read(ref _pendingWrites);
        return !_refreshing && (pending == 0 ? !HasUnsettledCacheWrites :
            pending == 1 && _costTabSavingMode == mode && !_cellSaveQueue.Blocked &&
            !_saveAwaitingReadback && _saveError is null);
    }

    private Task QueueCostTabEdit<T>(string mode, string caption, Queue<CostTabEdit<T>> queue, T current,
        Func<T, T> preview, Func<string, int, string, string> write, CellEditRecoveryLedger.Attempt recovery,
        Action<T> publish, Action<string> setRevision, Func<SqlConnection, int, T> read) =>
        QueueCostTabEdit(mode, caption, queue, current, preview,
            (connection, contract, revision) => new CostTabReceipt(write(connection, contract, revision)),
            recovery, publish, setRevision, read);

    private Task QueueCostTabEdit<T>(string mode, string caption, Queue<CostTabEdit<T>> queue, T current,
        Func<T, T> preview, Func<string, int, string, CostTabReceipt> write, CellEditRecoveryLedger.Attempt recovery,
        Action<T> publish, Action<string> setRevision, Func<SqlConnection, int, T> read)
    {
        var projected = preview(current);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Enqueue(new(preview, write, recovery, completion));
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
        T confirmed, Action<T> publish, Action<string> setRevision, Func<SqlConnection, int, T> read)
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

        void CheckContext()
        {
            if (_serverConflict || _contractId != contract || _sqlConnectionString != connection ||
                _serverRevision != revision || _visibleEstimateMode != mode || !ActiveEstimateWriter() ||
                !ReferenceEquals(undo, MainWindow.Undo))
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
                var before = await Task.Run(() => SqlServerUndo.ReadConsistent(connection, contract, revision))
                    ?? throw new InvalidOperationException("Документ изменён другим сотрудником.");
                historyHead = before;
                CheckContext();
                var projected = writing.Preview(confirmed);
                var edit = writing;
                sqlStarted = true;
                var receipt = await Task.Run(() => edit.Write(connection, contract, revision));
                if (string.IsNullOrWhiteSpace(receipt.Revision))
                    throw new InvalidOperationException("SQL Server не подтвердил запись.");
                acknowledged = true;
                CheckContext();
                _serverRevision = revision = receipt.Revision;
                setRevision(revision);
                message = receipt.Message;
                confirmed = projected;
                readbackNeeded = true;
                var after = await Task.Run(() => SqlServerUndo.ReadConsistent(connection, contract, revision))
                    ?? throw new InvalidOperationException("Запись принята, но состояние для отмены не подтверждено.");
                CheckContext();
                undo?.RecordChange(contract, before, after);
                historyHead = after;
                Interlocked.Exchange(ref _undoCheckpointNeeded, 0);
                queue.Dequeue();
                edit.Completion.TrySetResult(true);
                writing = null;
                if (queue.Count > 0) continue;

                var revisionBeforeReadback = revision;
                var observed = await Task.Run(() =>
                {
                    using var conn = SqlServerDatabase.Open(connection);
                    void CheckRevision()
                    {
                        if (SqlServerDatabase.Revision(conn) != revisionBeforeReadback)
                            throw new InvalidOperationException("Документ изменился во время сверки.");
                    }
                    CheckRevision();
                    var snapshot = read(conn, contract);
                    CheckRevision();
                    return snapshot;
                });
                CheckContext();
                confirmed = observed;
                foreach (var pending in queue) observed = pending.Preview(observed);
                publish(observed);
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
            while (queue.TryDequeue(out var pending))
            {
                var inFlight = ReferenceEquals(pending, writing);
                var committed = inFlight && acknowledged;
                if (!committed) _cellRecovery.RecordFailure(pending.Recovery,
                    inFlight && sqlStarted && ex is not CostTabWriteRejected, ex.Message);
                pending.Completion.TrySetResult(committed);
            }
            publish(confirmed);
            setRevision("");
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = $"{caption}: сохранение не подтверждено — {ex.Message}";
            var historyConfirmed = false;
            try
            {
                var current = await Task.Run(() => SqlServerUndo.ReadConsistent(connection, contract, revision));
                historyConfirmed = historyHead is not null && current is not null && current.Equals(historyHead);
            }
            catch { }
            if (!historyConfirmed) undo?.Forget(contract);
        }
        finally
        {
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
        }
    }

    private sealed class CostTabWriteRejected(string message) : InvalidOperationException(message);

    private static string RequireCostTabSaved(SqlServerDatabase.SaveResult result) =>
        result.Saved ? result.Revision : throw new CostTabWriteRejected(result.Error ?? "Запись отклонена.");

    private bool _costTabDocumentReadbackPending;

    private void FlushCostTabDocumentReadback(string mode)
    {
        // Each cost tab reads its own projection against the new revision.
        // Refresh the estimate itself only when it is needed on screen.
        if (!_costTabDocumentReadbackPending || mode != "estimate") return;
        _costTabDocumentReadbackPending = false;
        RequestRefresh();
    }
}
