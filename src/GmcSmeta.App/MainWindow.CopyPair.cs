using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    // One ordinary neutral copy may admit one independent ordinary copy.
    // Native operations retain separate exact owners. Only publication is gated.
    // The existing one-target Undo follows user admission order, not ACK order.
    private enum CopyPairOutcome { NotSubmitted, Pending, NonApplied, Applied }
    private sealed record CopyPairPublished(KpCopyOrigin Origin,SqlKpCopyCommand Command,
        SqlWriteExecutionResult Result,Guid Session,SqlWriteFeedCursor Cursor,ObjectRow Folder,DocRow Target);
    private sealed class ClosedOrdinaryCopyPair(ClosedOrdinaryShellCopy first,DocRow source,ObjectRow folder)
    {
        internal ClosedOrdinaryShellCopy First {get;}=first;
        internal DocRow Source {get;}=source;
        internal ObjectRow Folder {get;}=folder;
        internal Guid Session {get;}=Guid.NewGuid();
        internal long Generation=first.Generation;
        internal readonly TaskCompletionSource Finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal IDisposable? Layout;
        internal bool LayoutActive;
        internal bool ProjectionInvalid;
        internal SqlKpCopyCommand? SecondCommand;
        internal PendingKpCopy? SecondPending;
        internal CopyPairOutcome FirstOutcome=CopyPairOutcome.Pending,SecondOutcome=CopyPairOutcome.NotSubmitted;
        internal CopyPairPublished? FirstPublished,SecondPublished;
        internal string FirstNotice="Ожидается подтверждение SQL Server.";
        internal string SecondNotice="Проверка источника.";
    }
    private ClosedOrdinaryCopyPair? _closedOrdinaryCopyPair;
    private bool CopyPairLayoutActive=>_closedOrdinaryCopyPair is {LayoutActive:true};

    private bool CanJoinClosedOrdinaryCopyPair(DocRow target) =>
        _closedOrdinaryCopyPair is null && _closedOrdinaryShellCopy is {NativePending:true,Overlapped:false,ReverseFirst:null} first &&
        _kpCopyBusy && _kpCopyPending is {IsUndo:false} pending &&
        ReferenceEquals(pending.Command,first.Copy.Adapter) && pending.Session==_kpCopySession && pending.Session==pending.Command.Intent.ClientSessionId &&
        pending.Command.IsOrdinaryIndependentReceiptCopy &&
        first.Origin.TreeAdmission is {RetainedOwner:null} &&
        first.Origin.Page is null && PageHost.Content is null && _openDocumentId is null &&
        NavigationTree.SelectedItem is null && RootLayout.IsEnabled &&
        ClosedOrdinaryNeutralCurrent(first) && ClosedOrdinaryOtherShellIdle() &&
        !HasForwardTrashToSettle && _reverseFirstTrash is null && _closedOrdinaryTrashPair is null &&
        IsKpTrashCandidate(first.Origin.Source) && first.Origin.Source.Positions>0 &&
        DocumentLocallyCurrent(first.Origin.Source) && _objects.Any(o=>ReferenceEquals(o,first.Origin.Folder)) &&
        target.Id!=first.Origin.Source.Id && target.ObjectId!=first.Origin.Source.ObjectId &&
        target.Positions>0 && IsKpTrashCandidate(target) && OrdinaryCopyKp(target) &&
        DocumentLocallyCurrent(target) && CanStartDocumentMutation(target) &&
        _objects.Any(o=>o.Id==target.ObjectId&&!o.Archived);

    private bool CopyPairAdmissionCurrent(ClosedOrdinaryCopyPair pair) =>
        ReferenceEquals(_closedOrdinaryCopyPair,pair) && pair.LayoutActive &&
        ReferenceEquals(_closedOrdinaryShellCopy,pair.First) && pair.First.NativePending &&
        !pair.First.Overlapped && pair.First.ReverseFirst is null &&
        _kpCopyBusy && _kpCopyPending is {IsUndo:false} pending &&
        ReferenceEquals(pending.Command,pair.First.Copy.Adapter) && pending.Session==_kpCopySession && pending.Session==pending.Command.Intent.ClientSessionId &&
        pending.Command.IsOrdinaryIndependentReceiptCopy &&
        ClosedOrdinaryNeutralCurrent(pair.First) && CopyPairNeutralCurrent(pair) &&
        pair.Source.Id!=pair.First.Origin.Source.Id && pair.Source.ObjectId!=pair.First.Origin.Source.ObjectId &&
        pair.Source.Positions>0 && IsKpTrashCandidate(pair.Source) && OrdinaryCopyKp(pair.Source) &&
        DocumentLocallyCurrent(pair.Source) && CanStartDocumentMutation(pair.Source) &&
        _objects.Any(o=>ReferenceEquals(o,pair.Folder)&&!o.Archived) &&
        DocumentLocallyCurrent(pair.First.Origin.Source) && _objects.Any(o=>ReferenceEquals(o,pair.First.Origin.Folder));

    private sealed class CopyPairLayoutLease(MainWindow shell,ClosedOrdinaryCopyPair pair,bool header,bool workspace,bool splitter):IDisposable
    {
        private bool disposed;
        public void Dispose()
        {
            if(disposed)return;disposed=true;
            if(!ReferenceEquals(shell._closedOrdinaryCopyPair,pair))return;
            pair.LayoutActive=false;
            if(shell._startupClosed)return;
            shell.SidebarHeaderControls.IsEnabled=header;
            shell.WorkspaceControls.IsEnabled=workspace;
            shell.SidebarSplitter.IsEnabled=splitter;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private IDisposable EnterCopyPairLayout(ClosedOrdinaryCopyPair pair)
    {
        var lease=new CopyPairLayoutLease(this,pair,SidebarHeaderControls.IsEnabled,WorkspaceControls.IsEnabled,SidebarSplitter.IsEnabled);
        pair.LayoutActive=true;
        try
        {
            SidebarHeaderControls.IsEnabled=false;WorkspaceControls.IsEnabled=false;SidebarSplitter.IsEnabled=false;
            CommandManager.InvalidateRequerySuggested();
            if(!CopyPairAdmissionCurrent(pair))throw new SqlWriteDependencyException("Владелец независимого копирования изменился.");
            return lease;
        }
        catch{lease.Dispose();throw;}
    }

    // Called only by the already-probed actual tree item, before its normal
    // RunOwnedKpCopyAsync path. Never opens an estimate or a second form later.
    private bool TryStartClosedOrdinaryCopyPair(DocRow target,Func<bool> targetCurrent)
    {
        if(!CanJoinClosedOrdinaryCopyPair(target)||!targetCurrent()||
            _closedOrdinaryShellCopy is not {} first ||
            _objects.SingleOrDefault(o=>o.Id==target.ObjectId&&!o.Archived) is not {} folder)
            return false;
        var pair=new ClosedOrdinaryCopyPair(first,target,folder);
        _closedOrdinaryCopyPair=pair; // reserve before any modal/async reentry
        try{pair.Layout=EnterCopyPairLayout(pair);}
        catch(Exception ex)
        {
            _closedOrdinaryCopyPair=null;LogError(ex);ShowKpCopyNotice(ex.Message);return true;
        }
        RenderCopyPairNotice(pair);
        _=RunClosedOrdinarySecondCopyAsync(pair);
        return true;
    }

    private ContextMenu BuildClosedOrdinaryCopyPairMenu()
    {
        var menu=new ContextMenu();
        var item=ContextMenuIcons.Create("Создать копию КП (вариант)…","Duplicate",false);
        item.ToolTip="Выполняются два независимых копирования. Дождитесь подтверждения.";
        ToolTipService.SetShowOnDisabled(item,true);menu.Items.Add(item);
        return menu;
    }

    private async Task RunClosedOrdinarySecondCopyAsync(ClosedOrdinaryCopyPair pair)
    {
        using var live=StartupTrace.LiveOperation();
        try
        {
            NeedCurrent();
            var first=pair.First.Origin;
            var route=first.Route;
            var cursor=RequireScopedShellCursor();
            var basis=await SqlKpCopyCommand.CaptureAsync(route.Connection,route.Nonce!,pair.Source.ObjectId,pair.Source.Id,cursor);
            NeedCurrent();
            if(!basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor)||
                basis.ObjectId!=pair.Source.ObjectId||basis.SourceId!=pair.Source.Id||basis.Name!=pair.Folder.Name||
                !Equals(DocumentMetadata(pair.Source),DocumentMetadata(basis.SourceDocument)))
                throw new SqlWriteDependencyException("Исходный КП изменился. Откройте копирование заново.");
            var dialog=new ContractDialog(basis.Name,[(pair.Source.Id,basis.SourceDocument.Title,"kp")],
                basis.Companies,[new ObjectTag("","Как в исходном КП")],kind:"kp",copyFromId:pair.Source.Id,
                defaultCompany:basis.SourceCompanyId??0L,allowCopy:true,allowExcelImport:false){Owner=this};
            dialog.Title=dialog.CaptionText.Text="Создать копию КП (вариант)";
            dialog.KindCombo.IsEnabled=dialog.EmptyRadio.IsEnabled=dialog.CopyRadio.IsEnabled=dialog.SourceCombo.IsEnabled=false;
            dialog.TagCombo.IsEnabled=false;
            ShowCopyPairNotice(pair,second:true,"Укажите параметры новой копии.");
            if(dialog.ShowDialog()!=true)
            {ShowCopyPairNotice(pair,second:true,"Создание второй копии отменено.");return;}
            NeedCurrent();
            if(dialog.ImportExcelRequested||dialog.Result is not {Kind:"kp",BaseContractId:null,AgreementId:null,AnnexNumber:""} value||
                value.CopyFrom!=pair.Source.Id||!basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Источник или параметры копии изменились.");
            var input=new SqlServerWorkspace.NewContractData("kp",value.Number,value.Date,value.Name,value.CompanyId,null);
            var command=new SqlKpCopyCommand(route.Nonce!,basis,input,Guid.NewGuid(),pair.Session);
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            if(!command.IsOrdinaryIndependentReceiptCopy||!ReferenceEquals(prepared.Adapter,command)||
                !ReferenceEquals(prepared.Intent,command.Intent)||prepared.Intent.ProtocolEpoch!=pair.First.Copy.Intent.ProtocolEpoch||
                pair.First.Copy.DomainScope.ConflictsWith(prepared.DomainScope))
                throw new SqlWriteDependencyException("Копирование затрагивает уже выполняемую операцию.");
            CancelNavigationRefresh();
            NeedCurrent();
            var admission=new TreeKpCopyAdmission(first.Server,null,first.Route.NavigationGeneration,pair.First.Selection,
                cursor,()=>CopyPairAdmissionCurrent(pair),null);
            // The borrowed admission is only local UI evidence; never used to
            // authorize the native adapter or post-ACK projection.
            var origin=new KpCopyOrigin(first.Route,first.Server,null,pair.Source,pair.Folder,pair.Generation,admission);
            pair.SecondCommand=command;
            await SubmitClosedOrdinarySecondCopyAsync(pair,new(origin,command,pair.Session),prepared);
        }
        catch(Exception ex)
        {
            LogError(ex);
            ShowCopyPairNotice(pair,second:true,pair.SecondPending is null?ex.Message:
                "Результат второй копии требует сверки через F5; запись не будет повторена. "+ex.Message);
        }
        finally{pair.Finished.TrySetResult();}

        void NeedCurrent()
        {
            if(!CopyPairAdmissionCurrent(pair))
                throw new SqlWriteDependencyException("Первое копирование уже изменилось. Откройте меню заново.");
        }
    }

    private async Task SubmitClosedOrdinarySecondCopyAsync(ClosedOrdinaryCopyPair pair,PendingKpCopy pending,
        SqlWritePreparedCommand prepared)
    {
        var command=pending.Command;
        if(!CopyPairAdmissionCurrent(pair)||!ReferenceEquals(pair.SecondCommand,command)||
            !ReferenceEquals(prepared.Adapter,command)||!ReferenceEquals(prepared.Intent,command.Intent)||
            pending.Session!=pair.Session||command.Intent.ClientSessionId!=pair.Session||pair.First.Copy.DomainScope.ConflictsWith(prepared.DomainScope))
            throw new SqlWriteDependencyException("Независимое копирование не подтверждено.");
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(pair.Session,command.Intent.ProtocolEpoch!.Value,
            submitted=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(pending.Origin.Route.Connection,submitted))));
        OrderedWriteGate.Ticket? ticket=null;
        ContractCellSaveQueue.Receipt ack;
        try
        {
            pair.SecondPending=pending;
            ticket=_shellTrashOrder.Reserve(prepared.DomainScope);
            var completion=queue.EnqueueScoped(prepared,ticket);
            if(ticket.HasQueueAdmission)
            {
                pair.SecondOutcome=CopyPairOutcome.Pending;
                StartupTrace.LiveMark("live_ui_kp_copy_pair_second_admitted");
                ShowCopyPairNotice(pair,second:true,"Ожидается подтверждение SQL Server.");
            }
            ack=await completion;
        }
        catch
        {
            if(ticket?.HasQueueAdmission!=true){pair.SecondPending=null;pair.SecondOutcome=CopyPairOutcome.NotSubmitted;}
            throw;
        }
        finally
        {
            ticket?.DiscardIfUnused();await queue.SealScopedAndDrainAsync();
        }
        if(!ack.RequiresScopedReconciliation(pair.Session,command.Intent)&&!ack.Saved)
        {
            pair.SecondPending=null;RecordCopyPairNonApplication(pair,command);
            throw new SqlWriteDependencyException(ack.Error??"Создание второй копии отклонено.");
        }
        if(SqlWriteReceipt.IsConfirmed(pair.Session,command.Intent,ack.ScopedResult))
            pair.SecondPending=pending with {Confirmed=ack.ScopedResult};
        await FinishOwnedKpCopyAsync(pair.SecondPending!,secondSlot:pair);
    }

    private ClosedOrdinaryCopyPair? ActiveCopyPair(SqlKpCopyCommand command) =>
        _closedOrdinaryCopyPair is {} pair &&
        (ReferenceEquals(command,pair.First.Copy.Adapter)||ReferenceEquals(command,pair.SecondCommand))?pair:null;

    private bool CopyPairNeutralCurrent(ClosedOrdinaryCopyPair pair) =>
        !pair.ProjectionInvalid && !_startupClosed && ReferenceEquals(_closedOrdinaryCopyPair,pair) &&
        ReferenceEquals(_closedOrdinaryShellCopy,pair.First) && !pair.First.Overlapped && pair.First.ReverseFirst is null &&
        KpCopyShellCurrent(pair.First.Origin) && CurrentMode==NavigationMode.Kp && DocumentsWorkspaceSurface.IsVisible &&
        PageHost.Content is null && _openDocumentId is null && NavigationTree.SelectedItem is null &&
        pair.First.Origin.Route.NavigationGeneration==_estimateOpenGeneration &&
        pair.First.Selection==_treeSelectionVersion && pair.Generation==_navigationDataGeneration &&
        !HasForwardTrashToSettle && _reverseFirstTrash is null && _closedOrdinaryTrashPair is null &&
        ClosedOrdinaryOtherShellIdle();

    private bool CopyPairPublicationCurrent(ClosedOrdinaryCopyPair pair,PendingKpCopy pending)
    {
        bool first=ReferenceEquals(pending.Command,pair.First.Copy.Adapter);
        if(!first&&!ReferenceEquals(pending.Command,pair.SecondCommand))return false;
        var source=first?pair.First.Origin.Source:pair.Source;
        var folder=first?pair.First.Origin.Folder:pair.Folder;
        return CopyPairNeutralCurrent(pair) && pending.Command.IsOrdinaryIndependentReceiptCopy &&
            pending.Session==pending.Command.Intent.ClientSessionId && pending.Session==(first?_kpCopySession:pair.Session) &&
            ReferenceEquals(pending.Origin.Source,source) && ReferenceEquals(pending.Origin.Folder,folder) &&
            pending.Command.IndependentReceiptBasis.SourceId==source.Id &&
            pending.Command.IndependentReceiptBasis.ObjectId==folder.Id &&
            DocumentLocallyCurrent(source) && _objects.Any(o=>ReferenceEquals(o,folder));
    }

    private async Task<IDisposable> EnterCopyPairPublicationAsync()
    {
        await _closedOrdinaryShellPublication.WaitAsync();
        return new ClosedOrdinaryPublicationLease(_closedOrdinaryShellPublication);
    }

    private void AdvanceCopyPairPublication(ClosedOrdinaryCopyPair pair)
    {
        // Exactly the just-published target object may advance the pair. Check
        // the complete neutral owner at the resulting next generation.
        if(_navigationDataGeneration!=pair.Generation+1){pair.ProjectionInvalid=true;return;}
        pair.Generation=_navigationDataGeneration;
        if(!CopyPairNeutralCurrent(pair))pair.ProjectionInvalid=true;
    }

    private void RecordCopyPairNonApplication(ClosedOrdinaryCopyPair pair,SqlKpCopyCommand command)
    {
        bool second=ReferenceEquals(command,pair.SecondCommand);
        if(second)pair.SecondOutcome=CopyPairOutcome.NonApplied;
        else if(ReferenceEquals(command,pair.First.Copy.Adapter))pair.FirstOutcome=CopyPairOutcome.NonApplied;
        else throw new SqlWriteDependencyException("Владелец копии изменился.");
        ShowCopyPairNotice(pair,second,"Копия не создана. Запись не повторена.");
    }

    private void RecordCopyPairApplied(ClosedOrdinaryCopyPair pair,PendingKpCopy pending,SqlWriteExecutionResult result,
        SqlWriteFeedCursor cursor,long id,ObjectRow? folder=null,DocRow? target=null)
    {
        bool second=ReferenceEquals(pending.Command,pair.SecondCommand);
        if(!second&&!ReferenceEquals(pending.Command,pair.First.Copy.Adapter))
            throw new SqlWriteDependencyException("Владелец копии изменился.");
        CopyPairPublished? published=null;
        if(folder is not null&&target is not null&&target.Id==id&&target.ObjectId==folder.Id&&
            folder.Id==pending.Origin.Folder.Id&&CopyPairNeutralCurrent(pair)&&
            _objects.Any(o=>ReferenceEquals(o,folder))&&_docs.Any(d=>ReferenceEquals(d,target))&&
            cursor.IsCompletedContinuationOf(ScopedShellCursor))
            published=new(pending.Origin,pending.Command,result,pending.Session,cursor,folder,target);
        else pair.ProjectionInvalid=true;
        if(second){pair.SecondOutcome=CopyPairOutcome.Applied;pair.SecondPublished=published;}
        else{pair.FirstOutcome=CopyPairOutcome.Applied;pair.FirstPublished=published;}
        ShowCopyPairNotice(pair,second,published is not null?
            $"Копия создана (ID {id}). Список обновлен.":$"Копия подтверждена (ID {id}). Обновите список F5.");
    }

    private void ShowCopyPairNotice(ClosedOrdinaryCopyPair pair,bool second,string message)
    {
        if(!ReferenceEquals(_closedOrdinaryCopyPair,pair))return;
        if(second)pair.SecondNotice=message;else pair.FirstNotice=message;
        RenderCopyPairNotice(pair);
    }
    private void RenderCopyPairNotice(ClosedOrdinaryCopyPair pair)
    {
        ShowKpCopyNotice($"КП «{pair.First.Origin.Source.Title}»: {pair.FirstNotice}\nКП «{pair.Source.Title}»: {pair.SecondNotice}");
    }

    // Called by first operation cleanup and later F5 cleanup. Never await B
    // while holding the publication semaphore; no native work waits here.
    private async Task<ClosedOrdinaryCopyPair?> DrainCopyPairBeforeUnlockAsync()
    {
        if(_closedOrdinaryCopyPair is not {} pair)return null;
        await pair.Finished.Task;
        pair.Layout?.Dispose();pair.Layout=null;
        if(_kpCopyPending is null&&pair.SecondPending is {} saved)
        {
            _kpCopyPending=saved;pair.SecondPending=null; // exact original intent/session/receipt, never re-enqueue
        }
        if(_kpCopyPending is not null||pair.SecondPending is not null)
        {
            // Existing global pending/close/F5 barrier remains true. Neither
            // target opens or exposes Undo until both native outcomes settle.
            ShowKpCopyNotice($"КП «{pair.First.Origin.Source.Title}»: {pair.FirstNotice}\nКП «{pair.Source.Title}»: {pair.SecondNotice}\nДля сверки незавершённого копирования нажмите F5.");
            return null;
        }
        return pair;
    }

    private void FinishCopyPairPresentation(ClosedOrdinaryCopyPair pair)
    {
        if(!ReferenceEquals(_closedOrdinaryCopyPair,pair)||_kpCopyPending is not null||pair.SecondPending is not null||pair.LayoutActive)return;
        // A later successful user admission B is the sole Undo target even
        // when B ACK arrived first. A is eligible only if B did not apply.
        var chosen=pair.SecondOutcome==CopyPairOutcome.Applied?pair.SecondPublished:
            (pair.SecondOutcome is CopyPairOutcome.NotSubmitted or CopyPairOutcome.NonApplied) && pair.FirstOutcome==CopyPairOutcome.Applied?
                pair.FirstPublished:null;
        bool known=(pair.FirstOutcome is CopyPairOutcome.Applied or CopyPairOutcome.NonApplied) &&
            pair.SecondOutcome!=CopyPairOutcome.Pending;
        bool exact=known&&chosen is not null&&CopyPairNeutralCurrent(pair)&&
            ScopedShellCursor?.IsCompletedContinuationOf(chosen.Cursor)==true&&
            _objects.Any(o=>ReferenceEquals(o,chosen.Folder))&&_docs.Any(d=>ReferenceEquals(d,chosen.Target))&&
            chosen.Session!=Guid.Empty&&chosen.Session==chosen.Command.Intent.ClientSessionId;
        _closedOrdinaryCopyPair=null;
        if(!exact)
        {
            if(pair.FirstOutcome==CopyPairOutcome.Applied||pair.SecondOutcome==CopyPairOutcome.Applied)
                ShowKpCopyNotice("Копирование подтверждено. Обновите список F5; автоматическое открытие и отмена не подтверждены.");
            return;
        }
        var own=chosen!;
        // All previous UI guards have been released. This is the one ordinary
        // exact auto-open allowed after both known outcomes, never before.
        try
        {
            OpenEstimate(own.Target.Id);
            if(_openDocumentId==own.Target.Id&&PageHost.Content is EstimateView editor&&
                editor.ScopedNonce==own.Origin.Route.Nonce&&KpCopyShellCurrent(own.Origin)&&
                IsCurrentEstimatePage(own.Target.Id,own.Folder.Id,editor))
            {
                var undo=new OwnKpCopyUndo(own.Origin,own.Target.Id,own.Command,own.Result,own.Session,
                    ReadOwnedKpCopyUndoEligibilityAsync(own.Command,own.Origin.Route.Connection,own.Session,own.Result,own.Cursor));
                _kpCopyUndo=undo;
                _=ObserveOwnedKpCopyUndoEligibilityAsync(undo);
                ShowKpCopyNotice($"Копия создана (ID {own.Target.Id}).");
            }
            else ShowKpCopyNotice($"Копия создана (ID {own.Target.Id}). Обновите список F5.");
        }
        catch(Exception ex)
        {
            LogError(ex);
            ShowKpCopyNotice($"Копия создана (ID {own.Target.Id}). Обновите список F5.");
        }
    }
}
