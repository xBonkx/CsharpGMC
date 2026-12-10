using System.Threading;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Only the transaction's actual receipt proves the local write.
    private async Task<SqlServerDatabase.SaveResult> RunMaterialsWriteWithUndoAsync(
        Func<SqlServerDatabase.SaveResult> writer)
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
            SqlServerDatabase.SaveResult result;
            try { result = await Task.Run(writer); }
            catch
            {
                // SQL may have committed; never retry or synthesize history.
                undo?.Forget(contract);
                _serverConflict = true;
                _saveAwaitingReadback = true;
                _saveError = "Исход сохранения материалов неизвестен. Требуется сверка.";
                RequestRefresh();
                throw;
            }
            if (result.Saved && result.Revision != expected && undo is not null &&
                ReferenceEquals(undo, MainWindow.Undo) && connection == _sqlConnectionString)
            {
                if (result.CellBefore is { } before && result.CellAfter is { } after)
                    await Task.Run(() => undo.RecordChange(contract, before, after));
                else
                    undo.Forget(contract);
                Interlocked.Exchange(ref _undoCheckpointNeeded, 0);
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
