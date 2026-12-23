using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public sealed partial class CatalogWindow
{
    private Button? _renameButton, _undoRenameButton;
    private readonly Guid _renameSession = Guid.NewGuid();
    private readonly OrderedWriteGate _renameOrder = new();
    private SqlCatalogRenameCommand.Basis? _renameBasis;
    private sealed record RenameAttempt(SqlCatalogRenameCommand Command, bool IsUndo, SqlWriteExecutionResult? Ack = null);
    private RenameAttempt? _pendingRename, _undoRename;

    private void AddOwnedRenameActions(DockPanel bar)
    {
        _renameButton = WorkspaceWindowUi.Button("Переименовать…", async (_,_) => await PrepareRenameAsync(false));
        _undoRenameButton = WorkspaceWindowUi.Button("Отменить переименование", async (_,_) => await PrepareRenameAsync(true));
        var buttons = WorkspaceWindowUi.Buttons(_renameButton,_undoRenameButton);
        DockPanel.SetDock(buttons,Dock.Right);
        bar.Children.Add(buttons);
        SetRenameBasis(null);
        ReferenceWindowOperation.ProtectOwnerCloseWhile(this, () => _pendingRename is not null || _writing);
    }

    private bool OwnsSelectedRename(SqlServerWorkspaceNavigation.CatalogEntry entry,
        SqlServerWorkspaceNavigation.CatalogPageBasis page, SqlWriteFeedCursor cursor) =>
        !_closed && !_writing && _pendingRename is null && _catalogRouteCurrent() &&
        ReferenceEquals(entry,Selected) && ReferenceEquals(page,_catalogPage) &&
        ReferenceEquals(cursor,_catalogObservedCursor) && cursor.IsCompletedContinuationOf(_liveCatalogCursor?.Invoke());

    private void SetRenameBasis(SqlCatalogRenameCommand.Basis? basis)
    {
        _renameBasis = basis;
        if (_renameButton is null || _undoRenameButton is null) return;
        _renameButton.Visibility = basis is null ? Visibility.Collapsed : Visibility.Visible;
        _undoRenameButton.Visibility = basis is not null && _undoRename is { } own &&
            own.Command.Matches(basis) ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task PrepareRenameAsync(bool undo)
    {
        if (_catalogNonce is null || Selected is not { } entry || _renameBasis is not { } basis || basis.Item.Id != entry.Id ||
            _catalogPage is not { } page || !OwnsSelectedRename(entry,page,basis.Cursor)) return;
        try
        {
            SqlCatalogRenameCommand command;
            if (undo)
            {
                if (_undoRename is not { Ack: { } receipt } own) return;
                command = own.Command.Inverse(_renameSession,receipt,basis);
            }
            else
            {
                var values=PromptRename(entry,()=>OwnsSelectedRename(entry,page,basis.Cursor));
                if (values is not { } pair ||
                    SqlCatalogRenameCommand.FromEditor(basis,pair.Name,pair.Unit,Guid.NewGuid(),_renameSession) is not { } edit) return;
                command = edit;
            }
            if (!ReferenceEquals(basis,_renameBasis) || !OwnsSelectedRename(entry,page,basis.Cursor)) return;
            await WriteOrResolveRenameAsync(command,undo);
        }
        catch (Exception ex) { if (!_closed) WorkspaceWindowUi.Error(this,ex,"Справочник"); }
    }

    private async Task WriteOrResolveRenameAsync(SqlCatalogRenameCommand? command, bool undo)
    {
        if (_closed || _writing || !_catalogRouteCurrent()) return;
        _writing = true;
        string? status = null;
        try
        {
            if (command is not null)
            {
                if (_pendingRename is not null || !ReferenceEquals(command.Original,_renameBasis)) return;
                var prepared = SqlWriteExecutor.Prepare(command.Intent,command);
                var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_renameSession, command.Original.Cursor.ProtocolEpoch,
                    c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString,c))));
                var ticket = _renameOrder.Reserve();
                _pendingRename = new(command,undo);
                try
                {
                    if (!_catalogRouteCurrent() || !command.Original.Cursor.IsCompletedContinuationOf(_liveCatalogCursor?.Invoke()))
                        throw new SqlWriteDependencyException("Изменился владелец справочника.");
                    var result = await queue.EnqueueScoped(prepared,ticket);
                    if (!result.RequiresScopedReconciliation(_renameSession,command.Intent))
                    {
                        if (!result.Saved) { _pendingRename = null; throw new InvalidOperationException(result.Error ?? "Запись отклонена."); }
                        _pendingRename = _pendingRename with { Ack = result.ScopedResult };
                    }
                }
                catch
                {
                    ticket.DiscardIfUnused();
                    if (!ticket.HasQueueAdmission) _pendingRename = null;
                    throw;
                }
                finally { await queue.SealScopedAndDrainAsync(); }
            }
            var pending = _pendingRename;
            if (pending is null || !_catalogRouteCurrent()) return;
            command = pending.Command;
            var floor = RequireCatalogReadFloor(command.Original.Cursor);
            var ack = pending.Ack ?? await Task.Run(() =>
                SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString,command.FixtureNonce,command.Intent));
            if (!ReferenceEquals(pending,_pendingRename) || !_catalogRouteCurrent()) return;
            if (SqlWriteReceipt.IsConfirmedNonApplication(_renameSession,command.Intent,ack,journalOnly:true))
            {
                _pendingRename = null;
                status = "Запись не выполнена. Данные обновлены.";
                return;
            }
            SqlWriteReceipt.RequireConfirmed(_renameSession,command.Intent,ack);
            _pendingRename = pending = pending with { Ack = ack };
            var read = await command.ReadbackAsync(_connectionString,floor);
            if (!ReferenceEquals(pending,_pendingRename) || !_catalogRouteCurrent() ||
                !read.Cursor.IsCompletedContinuationOf(RequireCatalogReadFloor(floor))) return;
            var matches = read.Item is not null && command.Matches(new(command.FixtureNonce,read.Cursor,read.Item));
            _undoRename = matches && !pending.IsUndo ? pending : null;
            _pendingRename = null;
            status = matches ? pending.IsUndo ? "Переименование отменено." : "Переименование сохранено." :
                "Запись подтверждена журналом, но текущая позиция уже отличается.";
        }
        catch (Exception ex) { if (!_closed) WorkspaceWindowUi.Error(this,ex,"Переименование номенклатуры"); }
        finally
        {
            _writing = false;
            SetRenameBasis(null);
            if (!_closed && _catalogRouteCurrent())
            {
                if (_pendingRename is null)
                {
                    await ReloadAsync();
                    if (status is not null && !_closed) _count.Text = status;
                }
                else _count.Text = "Исход не подтверждён. Нажмите «Обновить»: только сверка, без повторного переименования.";
            }
        }
    }
}
