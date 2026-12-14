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
        Window Owner, int Direction = 0, SqlWriteExecutionResult? Result = null);
    private sealed record ScopedBuyHistory(SqlWritePreparedCommand Command, SqlWriteExecutionResult Result);
    private readonly List<ScopedBuyHistory> _scopedBuyUndo = new();
    private readonly List<ScopedBuyHistory> _scopedBuyRedo = new();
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
            "supplier" => SqlProcurementField.Supplier,
            _ => null
        };
        return column is { } f && basis.Originals.TryGetValue((row.PositionId, f), out original);
    }

    private void UpdateScopedBuyGrid()
    {
        if (_scopedBuyNonce is not null)
        {
            BuyGrid.IsReadOnly = _batchBusy || _pendingScopedBuy is not null ||
                _scopedBuySnapshot is not { Originals.Count: > 0 };
            UpdateScopedSupplierButton();
        }
    }

    private bool TrySubmitScopedBuyCell(SqlProcurementFieldOriginal original, string input)
    {
        if (!CanStartScopedBuyCell || _scopedBuySnapshot is not { } basis ||
            !basis.Originals.TryGetValue((original.PositionId, original.Field), out var displayed) ||
            !ReferenceEquals(original, displayed) || basis.Cursor.ProtocolEpoch != original.ProtocolEpoch ||
            !IsLoaded) return false;
        try
        {
            SqlProcurementFieldCommand command;
            if (original.Field == SqlProcurementField.Supplier)
            {
                if (!SqlSupplierChoice.TryResolveDirectoryName(basis.Suppliers, input, out var choice))
                    throw new InvalidOperationException("Выберите однозначное существующее имя поставщика. Создание новых записей не допускается.");
                command = SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(_scopedBuyNonce!, [original],
                    Guid.NewGuid(), _scopedBuySession, choice, Guid.NewGuid());
            }
            else command = SqlProcurementFieldCommand.CreateOwnedSchema32(_scopedBuyNonce!, original,
                Guid.NewGuid(), _scopedBuySession, input, _snapshotDay);
            return SubmitScopedBuyCommand(command, basis);
        }
        catch (Exception ex) { SetStatus("Неверная правка: " + ex.Message); return false; }
    }

    private bool SubmitScopedBuyCommand(SqlProcurementFieldCommand command, SqlServerProcurement.ScopedBuySnapshot basis,
        int direction = 0)
    {
        if (!CanStartScopedBuyCell || !ReferenceEquals(basis, _scopedBuySnapshot) ||
            command.Intent.ClientSessionId != _scopedBuySession || command.Intent.ProtocolEpoch != basis.Cursor.ProtocolEpoch ||
            Window.GetWindow(this) is not { } owner) return false;
        if (command.Intent.Changes.All(c => c.Expected.Equals(c.Desired))) return true;
        var pending = new ScopedBuyPending(SqlWriteExecutor.Prepare(command.Intent, command), basis.Cursor, owner, direction);
        _pendingScopedBuy = pending;
        owner.Closing += ScopedBuyOwnerClosing;
        _ = CompleteScopedBuyAsync(pending, dispatch: true);
        return true;
    }

    private static IEnumerable<string> ScopedSupplierNames(SqlServerProcurement.ScopedBuySnapshot basis) =>
        basis.Suppliers?.Select(s => s.Name) ?? Enumerable.Empty<string>();

    private bool TryGetScopedSupplierSelection(ProcurementPreviewRow[] selected,
        out SqlProcurementFieldOriginal[] originals)
    {
        originals = [];
        if (!CanStartScopedBuyCell || _scopedBuySnapshot is not { } basis ||
            selected.Length is < 1 or > SqlProcurementFieldCommand.MaxPositions ||
            !CurrentBuyingSelection(selected)) return false;
        var found = new List<SqlProcurementFieldOriginal>(selected.Length);
        foreach (var row in selected)
        {
            if (!basis.Originals.TryGetValue((row.PositionId, SqlProcurementField.Supplier), out var original)) return false;
            found.Add(original);
        }
        originals = found.ToArray();
        return true;
    }

    private void UpdateScopedSupplierButton()
    {
        if (_scopedBuyNonce is not null && ProcurementSupplierButton is not null)
            ProcurementSupplierButton.IsEnabled = TryGetScopedSupplierSelection(
                GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray(), out _);
    }

    private void AssignScopedBuySupplier()
    {
        if (_scopedBuySnapshot is not { } basis) return;
        var selected = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        if (!TryGetScopedSupplierSelection(selected, out var originals)) return;
        var initial = originals.Select(o => o.SupplierName ?? "").Distinct(StringComparer.Ordinal).ToArray();
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var dialog = new PromptDialog("Поставщик для выделенных", "Существующий поставщик (пусто — очистить):",
            initial.Length == 1 ? initial[0] : "") { Owner = Window.GetWindow(this) };
        dialog.EnableSupplierCompletion(ScopedSupplierNames(basis));
        if (dialog.ShowDialog() != true) return;
        if (!ReferenceEquals(basis, _scopedBuySnapshot) || attachment != _attachmentGeneration ||
            generation != _reloadGeneration || !TryGetScopedSupplierSelection(selected, out var current) ||
            !originals.SequenceEqual(current))
        { SetStatus("Выбор или данные изменились. Повторите назначение поставщика."); return; }
        try
        {
            if (!SqlSupplierChoice.TryResolveDirectoryName(basis.Suppliers, dialog.Value, out var choice))
                throw new InvalidOperationException("Поставщик отсутствует или имя неоднозначно. Обновите справочник.");
            var command = SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(_scopedBuyNonce!, originals,
                Guid.NewGuid(), _scopedBuySession, choice, Guid.NewGuid());
            if (!SubmitScopedBuyCommand(command, basis)) SetStatus("Контекст закупок изменился.");
        }
        catch (Exception ex) { SetStatus(ex.Message); }
    }

    private bool CanScopedBuyHistory(bool undo) => CanStartScopedBuyCell &&
        !GridEditInteraction.HasPendingEdit(BuyGrid) && (undo ? _scopedBuyUndo : _scopedBuyRedo).Count > 0;

    private void RunScopedBuyHistory(bool undo)
    {
        if (!CanScopedBuyHistory(undo) || _scopedBuySnapshot is not { } basis) return;
        var previous = (undo ? _scopedBuyUndo : _scopedBuyRedo)[^1];
        try
        {
            if (previous.Command.Adapter is not SqlProcurementFieldCommand command)
                throw new InvalidOperationException("Операция закупок необратима.");
            // Never replace the inverse's original with newly read peer data.
            var inverse = command.CreateInverse(_scopedBuySession, previous.Result, Guid.NewGuid());
            if (!SubmitScopedBuyCommand(inverse, basis, undo ? -1 : 1))
                SetStatus("Контекст закупок изменился.");
        }
        catch (Exception ex) { SetStatus(ex.Message); }
    }

    private void RecordScopedBuyHistory(ScopedBuyPending pending)
    {
        var result = pending.Result ?? throw new InvalidOperationException("Нет квитанции закупок.");
        var receipt = SqlWriteReceipt.RequireConfirmed(_scopedBuySession, pending.Command.Intent, result);
        if (!receipt.Changes.Any(c => !c.Before.Equals(c.After))) return;
        var entry = new ScopedBuyHistory(pending.Command, result);
        if (pending.Direction == 0)
        {
            _scopedBuyRedo.Clear();
            Append(_scopedBuyUndo);
        }
        else
        {
            var source = pending.Direction < 0 ? _scopedBuyUndo : _scopedBuyRedo;
            if (source.Count == 0) throw new InvalidOperationException("История закупок изменилась.");
            source.RemoveAt(source.Count - 1);
            Append(pending.Direction < 0 ? _scopedBuyRedo : _scopedBuyUndo);
        }
        void Append(List<ScopedBuyHistory> stack)
        {
            stack.Add(entry);
            if (stack.Count > 100) stack.RemoveAt(0);
        }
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
