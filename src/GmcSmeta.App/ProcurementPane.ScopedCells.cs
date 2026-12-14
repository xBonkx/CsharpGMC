using System.ComponentModel;
using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ProcurementPane
{
    private readonly string? _scopedBuyNonce;
    private SqlServerProcurement.ScopedBuySnapshot? _scopedBuySnapshot;
    private readonly Guid _scopedBuySession = Guid.NewGuid();
    private readonly OrderedWriteGate _scopedBuyOrder = new();
    private sealed record ScopedBuyPending(SqlWritePreparedCommand Command, SqlWriteFeedCursor Cursor,
        Window Owner, SqlWriteExecutionResult? Result = null);
    private ScopedBuyPending? _pendingScopedBuy;

    private bool HasPublishedBuySnapshot => _scopedBuyNonce is null ? !string.IsNullOrEmpty(_revision) : _scopedBuySnapshot is not null;
    private bool CanStartScopedBuyCell => _scopedBuyNonce is not null && IsLoaded && IsVisible && IsEnabled &&
        !_batchBusy && !_buyFilterPending && !_needsReloadAfterAttach && _pendingScopedBuy is null &&
        _ordinaryReloadCancellation is null && _snapshotDay == DateTime.Today &&
        _scopedBuySnapshot is { Originals.Count: > 0 };

    private bool TryGetScopedBuyOriginal(ProcurementPreviewRow row, string field, out SqlProcurementFieldOriginal? original)
    {
        original = null;
        if (!CanStartScopedBuyCell || !CurrentBuyingRow(row) || _scopedBuySnapshot is not { } basis) return false;
        SqlProcurementField? column = field switch
        {
            "cost_price" => SqlProcurementField.FactCost,
            "note" => SqlProcurementField.Note,
            "order_ref" => SqlProcurementField.OrderRef,
            "due_date" => SqlProcurementField.DueDate,
            "stage" => SqlProcurementField.Stage,
            _ => null
        };
        return column is { } f && basis.Originals.TryGetValue((row.PositionId, f), out original);
    }

    private void UpdateScopedBuyGrid()
    {
        if (_scopedBuyNonce is not null)
            BuyGrid.IsReadOnly = _batchBusy || _pendingScopedBuy is not null ||
                _scopedBuySnapshot is not { Originals.Count: > 0 };
    }

    private bool TrySubmitScopedBuyCell(SqlProcurementFieldOriginal original, string input)
    {
        if (!CanStartScopedBuyCell || _scopedBuySnapshot is not { } basis ||
            !basis.Originals.TryGetValue((original.PositionId, original.Field), out var displayed) ||
            !ReferenceEquals(original, displayed) || basis.Cursor.ProtocolEpoch != original.ProtocolEpoch ||
            Window.GetWindow(this) is not { } owner) return false;
        try
        {
            var command = SqlProcurementFieldCommand.CreateOwnedSchema32(_scopedBuyNonce!, original,
                Guid.NewGuid(), _scopedBuySession, input, _snapshotDay);
            if (command.Intent.Changes.All(c => c.Expected.Equals(c.Desired))) return true;
            var pending = new ScopedBuyPending(SqlWriteExecutor.Prepare(command.Intent, command), basis.Cursor, owner);
            _pendingScopedBuy = pending;
            owner.Closing += ScopedBuyOwnerClosing;
            _ = CompleteScopedBuyAsync(pending, dispatch: true);
            return true;
        }
        catch (Exception ex) { SetStatus("Неверная правка: " + ex.Message); return false; }
    }

    private void ScopedBuyOwnerClosing(object? sender, CancelEventArgs e)
    {
        if (_pendingScopedBuy is not null) e.Cancel = true;
    }

    private void ClearScopedBuyPending()
    {
        if (_pendingScopedBuy is { } pending) pending.Owner.Closing -= ScopedBuyOwnerClosing;
        _pendingScopedBuy = null;
    }

    private bool RequireScopedBuyReadback(ScopedBuyPending pending, SqlServerProcurement.ScopedBuySnapshot current)
    {
        var result = pending.Result ?? throw new InvalidOperationException("Нет квитанции закупок.");
        if (pending.Command.Adapter is not SqlProcurementFieldCommand command)
            throw new InvalidOperationException("Неизвестная операция закупок.");
        var expected = command.AdvanceConfirmed(_scopedBuySession, result);
        return expected.All(o => current.Originals.TryGetValue((o.PositionId, o.Field), out var actual) &&
            o.SameEvidence(actual));
    }

    private Task RecoverScopedBuyAsync() =>
        _pendingScopedBuy is { } pending && !_batchBusy
            ? CompleteScopedBuyAsync(pending, dispatch: false) : Task.CompletedTask;

    private async Task CompleteScopedBuyAsync(ScopedBuyPending pending, bool dispatch)
    {
        var nonce = _scopedBuyNonce ?? throw new InvalidOperationException("Нет допуска S-01.");
        _batchBusy = true;
        try
        {
            await Task.Yield();
            CancelBuyFilter();
            CancelMovementHistory();
            UpdateScopedBuyGrid();
            UpdateHistoryButtons();
            SetStatus(dispatch ? "Фоновая запись закупок…" : "Сверка записи закупок…");
            var result = pending.Result;
            if (dispatch)
            {
                var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_scopedBuySession, pending.Cursor.ProtocolEpoch,
                    c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString, c))));
                ContractCellSaveQueue.Receipt ack;
                try { ack = await queue.EnqueueScoped(pending.Command, _scopedBuyOrder.Reserve()); }
                finally { await queue.SealScopedAndDrainAsync(); }
                result = ack.ScopedResult;
                if (!ack.Saved && !ack.UnknownCommit && result is null)
                {
                    ClearScopedBuyPending();
                    await TryReloadAsync(preserveStatus: true);
                    SetStatus(ack.Error ?? "Запись не отправлена.");
                    return;
                }
                if (ack.UnknownCommit) result = null;
            }
            if (result is null || result.State == SqlWriteExecutionState.Unconfirmed)
                result = await Task.Run(() => SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString, nonce, pending.Command.Intent));
            if (SqlWriteReceipt.IsConfirmed(_scopedBuySession, pending.Command.Intent, result))
            {
                _pendingScopedBuy = pending with { Result = result };
                if (!await ReloadAsync(preserveStatus: true))
                    SetStatus("SQL подтвердил запись. Используйте «Сверить запись закупок».");
            }
            else if (result.State is SqlWriteExecutionState.Rejected or SqlWriteExecutionState.ConfirmedFenced)
            {
                ClearScopedBuyPending();
                await TryReloadAsync(preserveStatus: true);
                SetStatus("Запись не выполнена: " + result.ErrorType + ". Повторите ввод после обновления.");
            }
            else SetStatus("Исход записи неизвестен. Используйте «Сверить запись закупок»; повторная отправка запрещена.");
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message + (_pendingScopedBuy is not null ? " Используйте «Сверить запись закупок»." : ""));
        }
        finally
        {
            _batchBusy = false;
            UpdateScopedBuyGrid();
            UpdateHistoryButtons();
            if (_categoryRefreshPending && _pendingScopedBuy is null) RequestBuyFilter();
        }
    }
}
