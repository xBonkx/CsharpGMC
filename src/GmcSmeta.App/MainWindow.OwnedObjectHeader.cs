using System.ComponentModel;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using HeaderCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectHeaderCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private sealed record PendingObjectHeader(string Connection,string Nonce,int ObjectId,long NavigationGeneration,
        SqlWriteFeedCursor Cursor,HeaderCommand Command,SqlWriteExecutionResult? Confirmed=null);
    private sealed record ObjectHeaderContext(ObjectRow Object,DocumentFileRoute Route,NavigationMode Mode,
        long DataGeneration,bool Page);
    private sealed record OwnedRenameDraft(ObjectHeaderContext Context,HeaderCommand.RenameBasis Basis);
    private OwnedRenameDraft? _ownedPageRenameDraft;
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
            if (_ownedPageRenameDraft is not null || CurrentMode!=NavigationMode.Kp ||
                _objects.FirstOrDefault(o=>o.Id==id) is not { } selected ||
                CaptureOwnedObjectHeaderContext(selected,nonce,page:false) is not { } context)
                return;
            bool IsCurrent()=>OwnedObjectHeaderCurrent(context);
            var basis=await HeaderCommand.CaptureDialogAsync(context.Route.Connection,nonce,id,displayed:context.Route.Cursor);
            if(!IsCurrent() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor)) return;
            var dialog=new ObjectDialog(basis.DisplayTags,basis.Display,mode:NavigationMode.Kp) {Owner=this};
            if(dialog.ShowDialog()!=true || dialog.Values is not { } values || !IsCurrent()) return;
            var command=HeaderCommand.Create(nonce,basis.SelectForm(values.Form),values,Guid.NewGuid(),_objectHeaderSession,
                preserveUnchangedDisplay:true);
            await SubmitOwnedObjectHeaderAsync(context,basis.Cursor,command);
        }
        catch(Exception ex) { ReportOwnedObjectHeaderError(ex); }
        finally { _objectHeaderBusy=false; }
    }

    private ObjectHeaderContext? CaptureOwnedObjectHeaderContext(ObjectRow target,string nonce,bool page)
    {
        if (_sqlConnectionString is not { } connection || ScopedShellNonce!=nonce ||
            CaptureDocumentFileRoute(connection) is not { } route || route.Cursor is null)
            return null;
        var context=new ObjectHeaderContext(target,route,CurrentMode,_navigationDataGeneration,page);
        return OwnedObjectHeaderCurrent(context) ? context : null;
    }

    private bool OwnedObjectHeaderCurrent(ObjectHeaderContext context) =>
        !context.Object.Archived && context.Mode!=NavigationMode.Archive && context.Mode==CurrentMode &&
        !_objectCardTransitionPending && context.DataGeneration==_navigationDataGeneration &&
        DocumentFileRouteCurrent(context.Route) && _objects.Any(o=>Equals(o,context.Object)) &&
        (!context.Page || ReferenceEquals(PageHost.Content,ObjectPage) && _selectedObject?.Id==context.Object.Id);

    // F2 and the tree menu retain their existing prompt; page rename stays inline.
    // Both use the same narrow original and the same FIFO/recovery as Properties.
    private async Task RenameOwnedObjectAsync(ObjectRow target,string nonce,bool page)
    {
        if (_objectHeaderBusy || _startupClosed) return;
        if (_objectHeaderPending is not null)
        {
            await OpenOwnedObjectHeaderAsync(target.Id,nonce);
            return;
        }
        if (_ownedPageRenameDraft is not null ||
            CaptureOwnedObjectHeaderContext(target,nonce,page) is not { } context) return;
        _objectHeaderBusy=true;
        try
        {
            var basis=await HeaderCommand.CaptureRenameAsync(context.Route.Connection,nonce,target.Id,context.Route.Cursor!);
            if(!OwnedObjectHeaderCurrent(context) || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
                !StringComparer.Ordinal.Equals(basis.Name,target.Name))
            {
                StatusText.Text="Имя или контекст объекта изменились. Обновите список.";
                return;
            }
            if(page)
            {
                _ownedPageRenameDraft=new(context,basis);
                ShowPageRenameEditor(basis.Name);
                return;
            }
            var dialog=new PromptDialog("Переименовать объект","Название объекта",basis.Name) {Owner=this};
            if(dialog.ShowDialog()!=true || !OwnedObjectHeaderCurrent(context)) return;
            await SubmitOwnedObjectRenameAsync(new(context,basis),dialog.Value.Trim());
        }
        catch(Exception ex) { ReportOwnedObjectHeaderError(ex); }
        finally { _objectHeaderBusy=false; }
    }

    private async Task SaveOwnedPageRenameAsync(OwnedRenameDraft draft,string name)
    {
        if (_objectHeaderBusy || _objectHeaderPending is not null) return;
        _objectHeaderBusy=true;
        try { await SubmitOwnedObjectRenameAsync(draft,name); }
        catch(Exception ex) { ReportOwnedObjectHeaderError(ex); }
        finally { _objectHeaderBusy=false; }
    }

    private async Task SubmitOwnedObjectRenameAsync(OwnedRenameDraft draft,string name)
    {
        if (name.Length==0 || name==draft.Basis.Name || !OwnedObjectHeaderCurrent(draft.Context)) return;
        var command=HeaderCommand.CreateRename(draft.Context.Route.Nonce!,draft.Basis,name,Guid.NewGuid(),_objectHeaderSession);
        await SubmitOwnedObjectHeaderAsync(draft.Context,draft.Basis.Cursor,command);
    }

    private async Task SubmitOwnedObjectHeaderAsync(ObjectHeaderContext context,SqlWriteFeedCursor cursor,HeaderCommand command)
    {
        // Recheck the exact modal/inline context and cursor immediately before dispatch.
        if (_objectHeaderPending is not null || !OwnedObjectHeaderCurrent(context) ||
            ScopedShellCursor?.IsCompletedContinuationOf(context.Route.Cursor)==false ||
            !cursor.IsCompletedContinuationOf(ScopedShellCursor))
            throw new SqlWriteDependencyException("Изменился исходный снимок объекта.");
        if (command.Intent.Changes.All(c=>c.Expected.Equals(c.Desired)))
        {
            StatusText.Text="Изменений нет.";
            return;
        }
        var connection=context.Route.Connection;
        var nonce=context.Route.Nonce!;
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(_objectHeaderSession,cursor.ProtocolEpoch,
            submitted=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection,submitted))));
        var pending=new PendingObjectHeader(connection,nonce,context.Object.Id,context.Route.NavigationGeneration,cursor,command);
        _objectHeaderPending=pending; // before dispatch, retained across shell navigation/errors
        ContractCellSaveQueue.Receipt ack;
        try { ack=await queue.EnqueueScoped(prepared,_objectHeaderOrder.Reserve()); }
        finally { await queue.SealScopedAndDrainAsync(); }
        if(!ack.Saved && !ack.UnknownCommit && ack.ScopedResult is null)
        {
            _objectHeaderPending=null;
            throw new InvalidOperationException(ack.Error??"Изменение не отправлено.");
        }
        await ResolveOwnedObjectHeaderAsync(pending,ack.UnknownCommit ? null : ack.ScopedResult);
    }

    private void ReportOwnedObjectHeaderError(Exception ex)
    {
        LogError(ex);
        StatusText.Text=_objectHeaderPending switch
        {
            null => "Свойства объекта: "+ex.Message,
            {Confirmed:not null} => "Запись подтверждена. Откройте «Свойства» для повторного чтения без записи.",
            _ => "Исход записи неизвестен. Откройте «Свойства» для сверки без повторной записи."
        };
    }

    private async Task ResolveOwnedObjectHeaderAsync(PendingObjectHeader pending,SqlWriteExecutionResult? result=null)
    {
        var command=pending.Command;
        if(!ReferenceEquals(_objectHeaderPending,pending)) return;
        result??=pending.Confirmed;
        var queriedJournal=result is not {HasConsistentEvidence:true} || result.State==SqlWriteExecutionState.Unconfirmed;
        if(queriedJournal)
            result=await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection,pending.Nonce,command.Intent));
        if(!ReferenceEquals(_objectHeaderPending,pending)) return;
        if(result is {HasConsistentEvidence:true} &&
            (result.State==SqlWriteExecutionState.ConfirmedFenced || !queriedJournal && result.State==SqlWriteExecutionState.Rejected))
        {
            _objectHeaderPending=null;
            StatusText.Text="Изменение не записано. Откройте свойства заново.";
            return;
        }
        if(result is null || !SqlWriteReceipt.IsConfirmed(_objectHeaderSession,command.Intent,result))
            throw new InvalidOperationException("Нужна точная квитанция сохранения.");
        // Preserve the receipt before the first fallible presentation read.
        // Recovery of a confirmed command never consults the journal or dispatches again.
        _objectHeaderPending=pending with {Confirmed=result};
        var current=await command.IsConfirmedCurrentAsync(pending.Connection,pending.Cursor,_objectHeaderSession,result);
        _objectHeaderPending=null;
        if(!_startupClosed && pending.Connection==_sqlConnectionString && pending.Nonce==ScopedShellNonce)
        {
            if(pending.NavigationGeneration==_estimateOpenGeneration && !_objectCardTransitionPending &&
                ReferenceEquals(PageHost.Content,ObjectPage) && _selectedObject is { } selected &&
                selected.Id==pending.ObjectId && _openDocumentId is null && CurrentMode!=NavigationMode.Archive)
                ShowObject(selected); // existing owned snapshot path; never ReloadAndSelect legacy
            else
                await ReloadNavigationAfterWriteAsync(rebuildTree:true); // don't redirect a different visible document
        }
        StatusText.Text=current?"Запись подтверждена и сверена с SQL.":
            "Запись подтверждена, но свойства объекта уже изменились.";
    }
}
