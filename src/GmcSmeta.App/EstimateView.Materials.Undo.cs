using System.Threading;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // All material mutations share the document writer and exact revision-fenced
    // snapshots. A supplier/price/markup change must become one undo step.
    private async Task<T> RunMaterialsWriteWithUndoAsync<T>(Func<T> writer, Func<T, string?> revisionOf)
    {
        var expected = _serverRevision;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var undo = MainWindow.Undo;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback();
        UpdateUndoButtons();
        var acquired = false;
        try
        {
            await _writeLock.WaitWithoutBaselineAsync();
            acquired = true;
            if (_detached || _serverConflict || _serverRevision != expected ||
                _contractId != contract || !ActiveEstimateWriter())
                throw new InvalidOperationException("Документ изменился до сохранения материалов.");
            var before = await Task.Run(() => SqlServerUndo.ReadConsistent(connection, contract, expected))
                ?? throw new InvalidOperationException("Не удалось подтвердить состояние до правки. Изменения не записаны.");
            var result = await Task.Run(writer);
            var revision = revisionOf(result);
            if (!string.IsNullOrWhiteSpace(revision) && revision != expected)
            {
                UndoSnapshot? after = null;
                try { after = await Task.Run(() => SqlServerUndo.ReadConsistent(connection, contract, revision)); }
                catch { /* The write is committed; never report it as an uncommitted failure. */ }
                if (after is not null && ReferenceEquals(undo, MainWindow.Undo))
                {
                    undo?.RecordChange(contract, before, after);
                    Interlocked.Exchange(ref _undoCheckpointNeeded, 0);
                }
                else
                {
                    undo?.Forget(contract);
                    _serverConflict = true;
                    _saveAwaitingReadback = true;
                    _saveError = "Изменения сохранены, но снимок отмены не подтверждён. Выполняется обновление.";
                    RequestRefresh();
                }
            }
            return result;
        }
        finally
        {
            if (acquired) _writeLock.Release();
            Interlocked.Decrement(ref _pendingWrites);
            UpdateUndoButtons();
        }
    }
}
