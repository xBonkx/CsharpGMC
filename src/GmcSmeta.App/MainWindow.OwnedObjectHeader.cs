using System.ComponentModel;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using HeaderCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectHeaderCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private sealed record PendingObjectHeader(string Connection,string Nonce,int ObjectId,long NavigationGeneration,
        SqlWriteFeedCursor Cursor,HeaderCommand Command);
    private PendingObjectHeader? _objectHeaderPending;
    private readonly Guid _objectHeaderSession=Guid.NewGuid();
    private readonly OrderedWriteGate _objectHeaderOrder=new();
    private bool _objectHeaderBusy;

    private void GuardOwnedObjectHeaderClose(object? sender,CancelEventArgs e)
    {
        if (!_objectHeaderBusy && _objectHeaderPending is null) return;
        e.Cancel=true;
        StatusText.Text="Завершите запись или сверку свойств объекта перед закрытием.";
        if (!_objectHeaderBusy && _objectHeaderPending is { } pending)
            _=OpenOwnedObjectHeaderAsync(pending.ObjectId,pending.Nonce);
    }

    private async Task OpenOwnedObjectHeaderAsync(int id,string nonce)
    {
        if (_objectHeaderBusy || _startupClosed) return;
        _objectHeaderBusy=true;
        try
        {
            if (_objectHeaderPending is { } previous)
            {
                if (previous.Connection!=_sqlConnectionString || previous.Nonce!=ScopedShellNonce)
                    throw new InvalidOperationException("Вернитесь в исходную тестовую базу для сверки.");
                await ResolveOwnedObjectHeaderAsync(previous);
                return; // do not reopen/resend the modal upon a recovery click
            }
            if (_sqlConnectionString is not { } connection || ScopedShellNonce!=nonce ||
                CurrentMode!=NavigationMode.Kp || _objectCardTransitionPending || !ReferenceEquals(PageHost.Content,ObjectPage) ||
                id<=0 || _selectedObject is not { Archived:false } selected || selected.Id!=id)
                return;
            var generation=_estimateOpenGeneration;
            bool IsCurrent()=>!_startupClosed && ScopedShellNonce==nonce && _sqlConnectionString==connection &&
                CurrentMode==NavigationMode.Kp && !_objectCardTransitionPending && ReferenceEquals(PageHost.Content,ObjectPage) &&
                _estimateOpenGeneration==generation && _selectedObject is { Archived:false } current && current.Id==id;
            var displayed=RequireScopedShellCursor();
            var basis=await HeaderCommand.CaptureDialogAsync(connection,nonce,id,displayed:displayed);
            if(!IsCurrent() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor)) return;
            var dialog=new ObjectDialog(basis.DisplayTags,basis.Display,mode:NavigationMode.Kp) {Owner=this};
            if(dialog.ShowDialog()!=true || dialog.Values is not { } values || !IsCurrent()) return;
            var command=HeaderCommand.Create(nonce,basis.SelectForm(values.Form),values,Guid.NewGuid(),_objectHeaderSession,
                preserveUnchangedDisplay:true);
            if (command.Intent.Changes.All(c=>c.Expected.Equals(c.Desired)))
            {
                StatusText.Text="Изменений нет.";
                return;
            }
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(_objectHeaderSession,basis.Cursor.ProtocolEpoch,
                submitted=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection,submitted))));
            var pending=new PendingObjectHeader(connection,nonce,id,generation,basis.Cursor,command);
            _objectHeaderPending=pending; // before dispatch, retained across shell navigation/errors
            ContractCellSaveQueue.Receipt ack;
            try { ack=await queue.EnqueueScoped(prepared,_objectHeaderOrder.Reserve()); }
            finally { await queue.SealScopedAndDrainAsync(); }
            if(!ack.Saved && !ack.UnknownCommit && ack.ScopedResult is null)
            {
                _objectHeaderPending=null;
                throw new InvalidOperationException(ack.Error??"Изменение не отправлено.");
            }
            await ResolveOwnedObjectHeaderAsync(pending,ack.ScopedResult);
        }
        catch(Exception ex)
        {
            LogError(ex);
            StatusText.Text=_objectHeaderPending is null ? "Свойства объекта: "+ex.Message :
                "Исход записи неизвестен. Откройте «Свойства» для сверки без повторной записи.";
        }
        finally { _objectHeaderBusy=false; }
    }

    private async Task ResolveOwnedObjectHeaderAsync(PendingObjectHeader pending,SqlWriteExecutionResult? result=null)
    {
        var command=pending.Command;
        if(!ReferenceEquals(_objectHeaderPending,pending)) return;
        if(result is null || result.State==SqlWriteExecutionState.Unconfirmed)
            result=await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection,pending.Nonce,command.Intent));
        if(!ReferenceEquals(_objectHeaderPending,pending)) return;
        if(result.State is SqlWriteExecutionState.Rejected or SqlWriteExecutionState.ConfirmedFenced)
        {
            _objectHeaderPending=null;
            StatusText.Text="Изменение не записано. Откройте свойства заново.";
            return;
        }
        if(!SqlWriteReceipt.IsConfirmed(_objectHeaderSession,command.Intent,result))
            throw new InvalidOperationException("Нужна точная квитанция сохранения.");
        // A confirmed receipt remains terminal even if the owner was archived
        // or the network drops during the follow-up presentation read.
        _objectHeaderPending=null;
        bool current;
        try
        {
            current=await command.IsConfirmedCurrentAsync(pending.Connection,pending.Cursor,_objectHeaderSession,result);
        }
        catch(Exception ex)
        {
            LogError(ex);
            StatusText.Text="Запись подтверждена. Свежие свойства не перечитаны.";
            return;
        }
        if(!_startupClosed && pending.Connection==_sqlConnectionString && pending.Nonce==ScopedShellNonce &&
            pending.NavigationGeneration==_estimateOpenGeneration && !_objectCardTransitionPending &&
            ReferenceEquals(PageHost.Content,ObjectPage) && _selectedObject is { } selected &&
            selected.Id==pending.ObjectId && _openDocumentId is null &&
            CurrentMode==NavigationMode.Kp)
            ShowObject(selected); // existing owned snapshot path; never ReloadAndSelect legacy
        StatusText.Text=current?"Свойства сохранены и сверены.":
            "Запись подтверждена, но свойства объекта уже изменились.";
    }
}
