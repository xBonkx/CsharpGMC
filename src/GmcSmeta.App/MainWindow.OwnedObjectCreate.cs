using System.ComponentModel;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using CreateCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectCreateCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private readonly Guid _objectCreateSession = Guid.NewGuid();
    private bool _objectCreateBusy, _objectCreateClosingAttached;
    private PendingObjectCreate? _objectCreatePending;
    private sealed record PendingObjectCreate(string Connection, string Nonce, SqlWriteFeedCursor Cursor,
        Func<bool> CanOpenCard, CreateCommand Command, SqlWriteExecutionResult? Confirmed = null);

    private bool CanOfferOwnedObjectCreate => !_startupClosed && _serverConn is not null &&
        ScopedShellNonce is not null && (_objectCreatePending is not null || ScopedShellCursor is { IsPartial:false });

    private void ObjectCreateClosing(object? sender, CancelEventArgs args)
    {
        if (args.Cancel || !_objectCreateBusy && _objectCreatePending is null) return;
        args.Cancel = true;
        if (!_objectCreateBusy && _objectCreatePending is { } pending)
            _ = RunOwnedObjectCreateAsync(pending.Nonce, closeRecovery: true);
    }

    private async Task RunOwnedObjectCreateAsync(string nonce, bool closeRecovery = false, Action<ObjectRow>? onCreated = null)
    {
        if (!_ready || _startupClosed || _objectCreateBusy || _sqlConnectionString is not { } connection ||
            _serverConn is not { } server || nonce != ScopedShellNonce) return;
        if (!_objectCreateClosingAttached)
        {
            Closing += ObjectCreateClosing;
            _objectCreateClosingAttached = true;
        }
        _objectCreateBusy = true;
        try
        {
            if (_objectCreatePending is { } pending)
            {
                await ResolveOwnedObjectCreateAsync(pending, allowOpen: !closeRecovery, onCreated: onCreated);
                return; // Recovery never opens the form or submits another INSERT.
            }
            if (closeRecovery || !CanLeaveScopedEstimate() || ScopedShellCursor is not { IsPartial:false } shown) return;
            var visit = _estimateOpenGeneration;
            var page = PageHost.Content;
            var mode = CurrentMode;
            bool Current() => WorkspaceNavigationPolicy.CanContinueCommand(visit, _estimateOpenGeneration,
                    connection, _sqlConnectionString, _startupClosed, _ready) &&
                ReferenceEquals(page, PageHost.Content) && ReferenceEquals(server, _serverConn) &&
                mode == CurrentMode && nonce == ScopedShellNonce &&
                ScopedShellCursor?.IsCompletedContinuationOf(shown) == true && CanLeaveScopedEstimate();

            var basis = await CreateCommand.CaptureAsync(connection, nonce, shown);
            if (!Current() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor)) return;
            var dialog = new ObjectDialog(basis.Choices, mode: mode) { Owner = this };
            if (onCreated is not null) dialog.Title = dialog.Heading.Text = "Новый объект";
            if (dialog.ShowDialog() != true || dialog.Values is not { } value || !Current() ||
                !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor)) return;
            var command = new CreateCommand(nonce, basis, value, Guid.NewGuid(), _objectCreateSession);
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_objectCreateSession, basis.Cursor.ProtocolEpoch,
                submitted => Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection, submitted))));
            var next = new PendingObjectCreate(connection, nonce, basis.Cursor, Current, command);
            OrderedWriteGate.Ticket? ticket = null;
            ContractCellSaveQueue.Receipt ack;
            _objectCreatePending = next;
            try
            {
                ticket = _shellTrashOrder.Reserve();
                ack = await queue.EnqueueScoped(prepared, ticket);
            }
            catch
            {
                ticket?.DiscardIfUnused();
                if (ticket is null || !ticket.HasQueueAdmission) _objectCreatePending = null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }

            if (!ack.RequiresScopedReconciliation(_objectCreateSession, command.Intent))
            {
                if (!ack.Saved)
                {
                    _objectCreatePending = null;
                    throw new SqlWriteDependencyException(ack.Error ?? "Создание объекта отклонено.");
                }
                _objectCreatePending = next with { Confirmed = ack.ScopedResult };
            }
            await ResolveOwnedObjectCreateAsync(_objectCreatePending!, onCreated: onCreated);
        }
        catch (Exception ex)
        {
            LogError(ex);
            if (!_startupClosed)
            {
                var title = CurrentMode == NavigationMode.Kp ? "Новый объект" : "Новый договор";
                var message = _objectCreatePending is null ? ex.Message :
                    $"Нажмите «{title}» для сверки прежней записи. Повторная запись не выполняется. " + ex.Message;
                StatusText.Text = title + ": " + message;
                MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally { _objectCreateBusy = false; }
    }

    private async Task ResolveOwnedObjectCreateAsync(PendingObjectCreate pending, bool allowOpen = true, Action<ObjectRow>? onCreated = null)
    {
        bool SameShell() => !_startupClosed && pending.Connection == _sqlConnectionString &&
            pending.Nonce == ScopedShellNonce && ScopedShellCursor?.IsCompletedContinuationOf(pending.Cursor) == true;
        if (!SameShell()) throw new SqlWriteDependencyException("Вернитесь в исходное подключение объекта.");
        var intent = pending.Command.Intent;
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection, pending.Nonce, intent));
        // Do not settle or publish a recovery result into another shell state.
        if (!SameShell()) throw new SqlWriteDependencyException("Вернитесь в исходное подключение объекта.");
        if (SqlWriteReceipt.IsConfirmedNonApplication(_objectCreateSession, intent, result, journalOnly: true))
        {
            _objectCreatePending = null;
            StatusText.Text = "Объект не создан. Можно повторить создание.";
            return;
        }
        _ = SqlWriteReceipt.RequireConfirmed(_objectCreateSession, intent, result);
        _objectCreatePending = pending with { Confirmed = result };
        var created = await pending.Command.ReadConfirmedAsync(pending.Connection, _objectCreateSession, result);
        _objectCreatePending = null;
        if (!SameShell()) return;
        if (allowOpen && pending.CanOpenCard() && created.Cursor.IsCompletedContinuationOf(ScopedShellCursor) &&
            created.Navigation is { } fresh && !fresh.Object.Archived && fresh.Object.Id == created.Id)
        {
            PublishScopedObjectRows(fresh);
            if (pending.CanOpenCard() && created.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
            {
                if (onCreated is not null) onCreated(fresh.Object);
                else SelectObjectFromNavigation(fresh.Object, scopedNavigation: fresh);
                return;
            }
        }
        StatusText.Text = "Создание карточки подтверждено. Для проверки списка нажмите F5.";
    }
}
