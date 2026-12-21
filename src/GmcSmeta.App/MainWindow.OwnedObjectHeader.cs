using System.ComponentModel;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using HeaderCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectHeaderCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private sealed record PendingObjectHeader(string Connection,string Nonce,int ObjectId,long NavigationGeneration,
        SqlWriteFeedCursor Cursor,HeaderCommand Command,NavigationMode StartMode,SqlWriteExecutionResult? Confirmed=null,
        int Direction=0,ObjectHeaderHistory? HistorySource=null);
    private sealed record ObjectHeaderHistory(string Connection,string Nonce,int ObjectId,
        SqlWriteFeedCursor Cursor,HeaderCommand Command,SqlWriteExecutionResult Result);
    private sealed record ObjectHeaderContext(ObjectRow Object,DocumentFileRoute Route,NavigationMode Mode,
        long DataGeneration,bool Page);
    private sealed record OwnedRenameDraft(ObjectHeaderContext Context,HeaderCommand.RenameBasis Basis);
    private OwnedRenameDraft? _ownedPageRenameDraft;
    private PendingObjectHeader? _objectHeaderPending;
    private readonly Guid _objectHeaderSession=Guid.NewGuid();
    private bool _objectHeaderBusy;
    private readonly List<ObjectHeaderHistory> _objectHeaderUndo=new();
    private readonly List<ObjectHeaderHistory> _objectHeaderRedo=new();

    private static bool HeaderHistoryOwner(ObjectHeaderHistory entry,string connection,string nonce,int id) =>
        entry.Connection==connection && entry.Nonce==nonce && entry.ObjectId==id;

    private ObjectHeaderHistory? GetOwnedObjectHeaderHistory(ObjectRow target,string nonce,bool undo)
    {
        if (_objectHeaderBusy || _objectHeaderPending is not null || _ownedPageRenameDraft is not null ||
            CaptureOwnedObjectHeaderContext(target,nonce,page:false) is not { } context)
            return null;
        var source=undo ? _objectHeaderUndo : _objectHeaderRedo;
        var entry=source.LastOrDefault(h=>HeaderHistoryOwner(h,context.Route.Connection,nonce,target.Id));
        return entry is not null && context.Route.Cursor?.IsCompletedContinuationOf(entry.Cursor)==true
            ? entry : null;
    }

    private async Task RunOwnedObjectHeaderHistoryAsync(ObjectRow target,string nonce,ObjectHeaderHistory source,bool undo)
    {
        if (!ReferenceEquals(GetOwnedObjectHeaderHistory(target,nonce,undo),source) ||
            CaptureOwnedObjectHeaderContext(target,nonce,page:false) is not { } context ||
            context.Route.Cursor is not { } cursor)
        {
            StatusText.Text="История объекта или контекст изменились. Откройте меню заново.";
            return;
        }
        _objectHeaderBusy=true;
        try
        {
            // Invert the confirmed own receipt, never the freshly displayed header.
            var inverse=source.Command.CreateInverse(_objectHeaderSession,source.Result,Guid.NewGuid());
            await SubmitOwnedObjectHeaderAsync(context,cursor,inverse,undo ? -1 : 1,source);
        }
        catch(Exception ex) { ReportOwnedObjectHeaderError(ex); }
        finally { _objectHeaderBusy=false; }
    }

    private void ClearOwnedObjectHeaderHistory(PendingObjectHeader pending)
    {
        _objectHeaderUndo.RemoveAll(h=>HeaderHistoryOwner(h,pending.Connection,pending.Nonce,pending.ObjectId));
        _objectHeaderRedo.RemoveAll(h=>HeaderHistoryOwner(h,pending.Connection,pending.Nonce,pending.ObjectId));
    }

    private void SettleOwnedObjectHeaderHistory(PendingObjectHeader pending,SqlWriteExecutionResult result,
        SqlWriteFeedCursor? cursor,bool current)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(_objectHeaderSession,pending.Command.Intent,result);
        if (!current || cursor is null || !cursor.IsCompletedContinuationOf(pending.Cursor))
        {
            ClearOwnedObjectHeaderHistory(pending);
            return;
        }
        if (!receipt.Changes.Any(c=>!c.Before.Equals(c.After))) return;
        bool Own(ObjectHeaderHistory h)=>HeaderHistoryOwner(h,pending.Connection,pending.Nonce,pending.ObjectId);
        if (pending.Direction==0)
            _objectHeaderRedo.RemoveAll(Own);
        else
        {
            var source=pending.Direction<0 ? _objectHeaderUndo : _objectHeaderRedo;
            var index=source.FindLastIndex(h=>Own(h));
            if (index<0 || !ReferenceEquals(source[index],pending.HistorySource))
            {
                ClearOwnedObjectHeaderHistory(pending);
                return;
            }
            source.RemoveAt(index);
        }
        // Never retain an old history generation or a different object's redo as
        // evidence for this entry. Bound both stacks across the whole shell.
        _objectHeaderUndo.RemoveAll(h=>Own(h) && !cursor.IsCompletedContinuationOf(h.Cursor));
        _objectHeaderRedo.RemoveAll(h=>Own(h) && !cursor.IsCompletedContinuationOf(h.Cursor));
        var target=pending.Direction<0 ? _objectHeaderRedo : _objectHeaderUndo;
        target.Add(new(pending.Connection,pending.Nonce,pending.ObjectId,cursor,pending.Command,result));
        if (target.Count>100) target.RemoveAt(0);
    }

    private void GuardOwnedObjectHeaderClose(object? sender,CancelEventArgs e)
    {
        if (!_objectHeaderBusy && _objectHeaderPending is null) return;
        e.Cancel=true;
        StatusText.Text="Завершите запись или сверку свойств объекта перед закрытием.";
        if (!_objectHeaderBusy && _objectHeaderPending is { } pending)
            _=OpenOwnedObjectHeaderAsync(pending.ObjectId,pending.Nonce);
    }

    private async Task OpenOwnedObjectHeaderAsync(int id,string nonce,bool folderAndTagOnly=false,
        bool requireUnambiguousLegalCard=false)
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
            if (_ownedPageRenameDraft is not null ||
                _objects.FirstOrDefault(o=>o.Id==id) is not { } selected ||
                (folderAndTagOnly ? !CanOpenOwnedObjectLegalCard(selected) : CurrentMode!=NavigationMode.Kp) ||
                CaptureOwnedObjectHeaderContext(selected,nonce,page:folderAndTagOnly) is not { } context)
                return;
            bool IsCurrent()=>OwnedObjectHeaderCurrent(context);
            var basis=await HeaderCommand.CaptureDialogAsync(context.Route.Connection,nonce,id,displayed:context.Route.Cursor,
                requireUnambiguousLegalCard: folderAndTagOnly && requireUnambiguousLegalCard);
            if(!IsCurrent() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor)) return;
            var dialog=new ObjectDialog(basis.DisplayTags,basis.Display,mode:context.Mode,
                folderAndTagOnly:folderAndTagOnly) {Owner=this};
            if(dialog.ShowDialog()!=true || dialog.Values is not { } values || !IsCurrent()) return;
            var input=folderAndTagOnly ? basis.Display with { Folder=values.Folder,Form=values.Form } : values;
            var command=HeaderCommand.Create(nonce,basis.SelectForm(values.Form),input,Guid.NewGuid(),_objectHeaderSession,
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
        if (name.Length==0 || name==draft.Basis.Name) return;
        if(!OwnedObjectHeaderCurrent(draft.Context))
            throw new SqlWriteDependencyException("Контекст объекта изменился. Введённое имя: "+name);
        var command=HeaderCommand.CreateRename(draft.Context.Route.Nonce!,draft.Basis,name,Guid.NewGuid(),_objectHeaderSession);
        await SubmitOwnedObjectHeaderAsync(draft.Context,draft.Basis.Cursor,command);
    }

    private async Task SubmitOwnedObjectHeaderAsync(ObjectHeaderContext context,SqlWriteFeedCursor cursor,HeaderCommand command,
        int direction=0,ObjectHeaderHistory? historySource=null)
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
        var pending=new PendingObjectHeader(connection,nonce,context.Object.Id,context.Route.NavigationGeneration,cursor,command,context.Mode,
            Direction:direction,HistorySource:historySource);
        _objectHeaderPending=pending; // before dispatch, retained across shell navigation/errors
        ContractCellSaveQueue.Receipt ack;
        OrderedWriteGate.Ticket? reservation=null;
        try
        {
            reservation=_shellTrashOrder.Reserve();
            ack=await queue.EnqueueScoped(prepared,reservation);
        }
        catch
        {
            reservation?.DiscardIfUnused();
            if(reservation is null || !reservation.HasQueueAdmission) _objectHeaderPending=null;
            throw;
        }
        finally { await queue.SealScopedAndDrainAsync(); }
        var unknown=ack.RequiresScopedReconciliation(_objectHeaderSession,command.Intent);
        if(!unknown && !ack.Saved && ack.ScopedResult is null)
        {
            _objectHeaderPending=null;
            throw new InvalidOperationException(ack.Error??"Изменение не отправлено.");
        }
        await ResolveOwnedObjectHeaderAsync(pending,unknown ? null : ack.ScopedResult);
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
        var queriedJournal=!SqlWriteReceipt.IsConfirmed(_objectHeaderSession,command.Intent,result) &&
            !SqlWriteReceipt.IsConfirmedNonApplication(_objectHeaderSession,command.Intent,result,journalOnly:false);
        if(queriedJournal)
            result=await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection,pending.Nonce,command.Intent));
        if(!ReferenceEquals(_objectHeaderPending,pending)) return;
        if(SqlWriteReceipt.IsConfirmedNonApplication(_objectHeaderSession,command.Intent,result,journalOnly:queriedJournal))
        {
            if (pending.Direction!=0 && pending.HistorySource is { } history &&
                HeaderHistoryOwner(history,pending.Connection,pending.Nonce,pending.ObjectId) &&
                pending.Cursor.IsCompletedContinuationOf(history.Cursor) &&
                command.IsRejectedHistoryEvidence(result))
            {
                ClearOwnedObjectHeaderHistory(pending);
                _objectHeaderPending=null;
                StatusText.Text="Реквизиты или тип объекта изменились. Отмена или повтор не выполнены, история сброшена.";
                return;
            }
            _objectHeaderPending=null;
            var input=!command.IsEmptyMode && command.Intent.Changes.Count==1
                ? " Введённое имя: "+command.Intent.Changes[0].Desired.Value : "";
            StatusText.Text=command.IsEmptyMode
                ? "Перенос не записан. Обновите список и откройте меню папки заново."
                : "Изменение не записано. Откройте свойства заново."+input;
            return;
        }
        if(result is null || !SqlWriteReceipt.IsConfirmed(_objectHeaderSession,command.Intent,result))
            throw new InvalidOperationException("Нужна точная квитанция сохранения.");
        // Preserve the receipt before the first fallible presentation read.
        // Recovery of a confirmed command never consults the journal or dispatches again.
        _objectHeaderPending=pending with {Confirmed=result};
        bool SameShell()=>!_startupClosed && pending.Connection==_sqlConnectionString && pending.Nonce==ScopedShellNonce;
        if(!SameShell())
            throw new SqlWriteDependencyException("Вернитесь в исходное подключение для чтения результата.");
        bool SamePage()=>SameShell() && pending.NavigationGeneration==_estimateOpenGeneration && !_objectCardTransitionPending &&
            ReferenceEquals(PageHost.Content,ObjectPage) && _selectedObject?.Id==pending.ObjectId &&
            _openDocumentId is null && CurrentMode!=NavigationMode.Archive;
        bool SameMoveTarget()=>command.IsEmptyMode && SameShell() && pending.NavigationGeneration==_estimateOpenGeneration &&
            !_objectCardTransitionPending && CurrentMode==pending.StartMode;
        bool SameTarget()=>command.IsEmptyMode ? SameMoveTarget() : SamePage();
        var samePage=SameTarget();
        var current=false;
        SqlWriteFeedCursor? proofCursor=null;
        if(samePage)
        {
            // Prove the receipt and read the card in one Snapshot, not in two
            // independently changing database views.
            var mode=CurrentMode;
            var displayed=RequireScopedShellCursor();
            var read=await SqlFeedSnapshot.RunOwnedSchema32Async(pending.Connection,pending.Nonce,(conn,tx,ct)=>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
                var matches=command.IsConfirmedCurrent(conn,tx,pending.Cursor,cursor,_objectHeaderSession,result,ct);
                var navigation=matches ? Workspace.ReadScopedObjectNavigation(conn,tx,pending.ObjectId,null,cursor,ct,command.IsEmptyMode ? command.EmptyModeDestination : mode) : null;
                return (Cursor:cursor,Current:matches,Navigation:navigation);
            },default);
            if(!SameTarget() || CurrentMode!=mode || !read.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Карточка изменилась во время чтения результата.");
            current=read.Current;
            if(read.Navigation is { } fresh)
            {
                PublishScopedObjectRows(fresh);
                SettleOwnedObjectHeaderHistory(pending,result,read.Cursor,current);
                _objectHeaderPending=null;
                // A new edit can start during the write or readback. ShowObject's guard
                // is too late: selecting the folder already changes mode and clears search.
                if(command.IsEmptyMode && PageHost.Content is EstimateView { CanTransferDocument:false })
                {
                    RefreshNavigation();
                    StatusText.Text="Папка перенесена. Текущая смета осталась открыта.";
                    return;
                }
                if(SameMoveTarget()) SelectObjectFromNavigation(fresh.Object,scopedNavigation:fresh);
                else
                {
                    RefreshNavigation();
                    if(!command.IsEmptyMode)
                        if(SamePage()) ShowObject(fresh.Object,fresh); // existing owned snapshot path, without a second SQL card read
                }
                StatusText.Text="Запись подтверждена и сверена с SQL.";
                return;
            }
        }
        if(!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось при чтении результата.");

        // Includes confirmed writes followed by peer deletion/archive or
        // navigation to another document. Publish current navigation only.
        await ReloadNavigationDataAsync(SameShell);
        if(!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось при чтении результата.");
        if(!samePage)
        {
            // The navigation refresh and receipt proof are different Snapshots.
            // Verify after refresh and retain the actual proof cursor, never
            // attach an older proof to a newer navigation generation. If the
            // proof is ahead of the displayed cursor, history waits for refresh.
            var displayed=RequireScopedShellCursor();
            var proof=await SqlFeedSnapshot.RunOwnedSchema32Async(pending.Connection,pending.Nonce,(conn,tx,ct)=>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
                return (Cursor:cursor,Current:command.IsConfirmedCurrent(conn,tx,pending.Cursor,cursor,_objectHeaderSession,result,ct));
            },default);
            if(!SameShell() || ScopedShellCursor?.IsCompletedContinuationOf(displayed)!=true)
                throw new SqlWriteDependencyException("Контекст истории объекта изменился при сверке.");
            current=proof.Current;
            proofCursor=proof.Cursor;
        }
        RefreshNavigation();
        SettleOwnedObjectHeaderHistory(pending,result,proofCursor,current);
        _objectHeaderPending=null;
        if(SamePage())
        {
            // A peer may have changed, archived or removed this object.
            // Never leave its old writable card displayed as a current result.
            if(_objects.FirstOrDefault(o=>o.Id==pending.ObjectId && !o.Archived) is { } fresh)
                ShowObject(fresh);
            else ShowEmptyPage();
        }
        StatusText.Text=current?"Запись подтверждена. Навигация обновлена.":
            "Запись подтверждена, но свойства объекта уже изменились.";
    }
}
