using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Explicit owned schema32 binding. Ordinary EstimateView construction keeps
    // the legacy route; only this exact nonce may use the scoped discount FIFO.
    private string? _scopedReadNonce;
    private SqlWriteFeedCursor? _scopedCursor;
    private SqlContractDiscountCommand.Original? _scopedDiscountOriginal;
    private readonly Guid _scopedSession = Guid.NewGuid();
    private readonly OrderedWriteGate _scopedOrder = new();
    private ContractCellSaveQueue? _scopedQueue;
    private bool _scopedWritePending;

    internal string? ScopedNonce => _scopedReadNonce;
    internal SqlWriteFeedCursor? ScopedCursor => _scopedCursor;
    internal decimal? ScopedDiscountRate =>
        _scopedDiscountOriginal is { } original ? (decimal)original.Rate : null;

    private int ScopedQueuePending => _scopedQueue?.PendingCount ?? 0;
    private bool ScopedQueueBlocked => _scopedWritePending || _scopedQueue?.Blocked == true;

    private sealed record EstimateLoad(
        EstimateDocument? Estimate, string Revision, UndoSnapshot? Undo, SpecRevisionHead? SpecHead,
        DocRow? Metadata, DocRow? StageParent, CellWriteBaseline? CellBaseline,
        SqlWriteFeedCursor? ScopedCursor = null,
        SqlContractDiscountCommand.Original? DiscountOriginal = null);

    // The displayed document and the exact discount original come from one
    // owned Snapshot and cursor. The dialog never guesses a rate or member set.
    private Task<EstimateLoad> ReadOwnedEstimateSnapshotAsync(string nonce, CancellationToken token) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(_sqlConnectionString, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct);
            var document = EstimateReader.LoadSqlAsync(conn, _contractId, ct, tx, includeDiscount: true)
                .GetAwaiter().GetResult();
            var metadata = Workspace.ReadDocumentMetadata(conn, _contractId, ct, tx)
                ?? throw new InvalidOperationException("Документ удалён или недоступен.");
            SqlContractDiscountCommand.Original? discount = null;
            try { discount = SqlContractDiscountCommand.CaptureInSnapshot(conn, tx, _contractId, ct); }
            catch (SqlWriteDependencyException) { /* unsupported forms stay read-only */ }
            return new EstimateLoad(document, "s1:" + cursor.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                null, null, metadata, null, null, cursor, discount);
        }, token);

    private bool ScopedDiscountReady(EstimateDocument estimate) =>
        _scopedReadNonce is not null && _scopedCursor is not null &&
        _scopedDiscountOriginal is { } original && original.ContractId == _contractId &&
        ReferenceEquals(estimate, _estimate) && !estimate.Locked && !_detached &&
        IsLoaded && IsEnabled && !_serverConflict && !_scopedWritePending &&
        _scopedQueue?.Blocked != true && _saveError is null && !_saveAwaitingReadback &&
        Volatile.Read(ref _pendingWrites) == 0 && _reloadCancellation is null && !_refreshing &&
        original.Rate == (double)estimate.Totals.DiscountPercent;

    // The scoped queue belongs to one published snapshot. A fresh snapshot
    // must never inherit an earlier burst policy, block or epoch.
    private void ResetScopedQueue()
    {
        var queue = _scopedQueue;
        _scopedQueue = null;
        if (queue is not null) _ = queue.SealScopedAndDrainAsync();
    }

    private async Task ApplyScopedDiscountAsync(EstimateDocument estimate,
        EstimateDiscountInput.Preview result, string connectionString, int contractId)
    {
        if (_scopedReadNonce is not { } nonce || _scopedDiscountOriginal is not { } original ||
            _scopedCursor is not { } cursor || !result.OnTotal || !ScopedDiscountReady(estimate) ||
            contractId != _contractId || !string.Equals(connectionString, _sqlConnectionString, StringComparison.Ordinal))
        {
            SetStatus("Скидка недоступна: контекст S-01 изменился. Обновите смету.", true);
            return;
        }
        // The displayed rate must still be the exact rate captured with the
        // displayed document. A newer peer rate is rejected before SQL.
        if ((decimal)original.Rate != estimate.Totals.DiscountPercent)
        {
            SetStatus("Ставка скидки изменилась. Обновите смету.", true);
            return;
        }

        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        _scopedWritePending = true;
        var pending = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // structural financial edit: full reload
        SetStatus($"Сохранение… ({pending})", false);

        string? failure = null;
        var confirmed = false;
        try
        {
            var command = SqlContractDiscountCommand.CreateOwnedSchema32(nonce, original,
                result.Percent, Guid.NewGuid(), _scopedSession);
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            // Keep the local reference: tab unload may drop the field while
            // this exact command is still in the shared FIFO.
            var queue = _scopedQueue ??= new ContractCellSaveQueue(new SqlWriteQueueMode(
                _scopedSession, cursor.ProtocolEpoch,
                submitted => Task.FromResult(SqlWriteExecutor.ExecutePrepared(connectionString, submitted))));
            var receipt = await queue.EnqueueScoped(prepared, _scopedOrder.Reserve());
            await queue.WhenIdleAsync();
            var execution = receipt.ScopedResult;
            var unknown = receipt.UnknownCommit;
            if (unknown || execution is null)
            {
                // Journal lookup/fence only; a possible COMMIT is never replayed.
                execution = await Task.Run(() =>
                    SqlWriteExecutor.ReconcileOwnedSchema32(connectionString, nonce, prepared.Intent));
            }
            if (execution is not null &&
                SqlWriteReceipt.IsConfirmed(_scopedSession, prepared.Intent, execution))
                confirmed = true;
            else
                failure = receipt.Error ?? "SQL Server не подтвердил скидку.";
            if (!receipt.Saved)
            {
                await queue.SealScopedAndDrainAsync();
                if (ReferenceEquals(_scopedQueue, queue)) _scopedQueue = null;
            }
        }
        catch (Exception ex) { failure = ex.Message; }
        finally
        {
            _scopedWritePending = false;
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                if (confirmed)
                {
                    _saveAwaitingReadback = true;
                    _saveError = null;
                    SetStatus("Скидка записана, идёт сверка…", false);
                }
                else
                {
                    _saveError = failure ?? "Скидка не применена";
                    _serverConflict = true;
                    _saveAwaitingReadback = true;
                    SetStatus("Ошибка: " + _saveError, true);
                    _reloadTimer.Start(); // authoritative readback only; never replay
                }
            }
        }

        if (!confirmed) return;
        // Mandatory authoritative readback of the displayed document. The
        // exact original is refreshed inside the same owned Snapshot.
        await ReloadDocumentAsync();
        if (_scopedDiscountOriginal is not { } after || (decimal)after.Rate != result.Percent)
        {
            _saveError = "SQL не подтвердил скидку после повторного чтения.";
            _saveAwaitingReadback = true;
            _serverConflict = true;
            SetStatus("Ошибка: " + _saveError, true);
        }
    }
}
