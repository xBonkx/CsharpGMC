using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using TrashCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    // At most one additional independently owned populated KP forward transfer.
    // The original busy/close/layout lease remains held until this task exits.
    // Independent native FIFO reservations; only confirmed publication is serialized.
    private sealed class ClosedOrdinaryTrashPair(ClosedOrdinaryShellTrash first, DocRow source, ObjectRow folder)
    {
        internal ClosedOrdinaryShellTrash First {get;}=first;
        internal DocRow Source {get;}=source;
        internal ObjectRow Folder {get;}=folder;
        internal Guid Session {get;}=Guid.NewGuid();
        internal long Generation=first.Generation;
        internal readonly TaskCompletionSource Finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal ForwardTrash? Command;
        internal PendingEmptyKpTrash? Pending;
        internal bool ProjectionInvalid;
        internal string FirstNotice="Первый КП: ожидается подтверждение SQL Server.";
        internal string SecondNotice="Второй КП: проверка.";
        internal bool FirstBusy=true,SecondBusy=true;
    }
    private ClosedOrdinaryTrashPair? _closedOrdinaryTrashPair;
    // A second unknown operation never overwrites an unknown first. Once the
    // first exact recovery settles, promote the remaining original session.
    private PendingEmptyKpTrash? _pairedTrashRecovery;

    private bool CanJoinClosedOrdinaryTrashPair(DocRow doc) =>
        _closedOrdinaryTrashPair is null && _pairedTrashRecovery is null &&
        _reverseFirstTrash is {LayoutActive:true, NativePending:true} first &&
        _closedOrdinaryShellCopy is null && !HasKpCopyToSettle &&
        _emptyKpTrashBusy && _emptyKpTrashPending is {} pending &&
        ReferenceEquals(pending.Command.Adapter,first.Prepared.Adapter) &&
        ReverseFirstTrashCurrent(first) && SqlRuntimeAdmission.Active && TrashCommand.ClientCanPrepare &&
        doc.Id!=first.Source.Id && doc.ObjectId!=first.Source.ObjectId && doc.Positions>0 &&
        IsKpTrashCandidate(doc) && DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc) &&
        _objects.Any(o=>o.Id==doc.ObjectId&&!o.Archived);

    private bool TrashPairAdmissionCurrent(ClosedOrdinaryTrashPair pair) =>
        ReferenceEquals(_closedOrdinaryTrashPair,pair) &&
        ReferenceEquals(_reverseFirstTrash,pair.First) && pair.First.NativePending &&
        _closedOrdinaryShellCopy is null && !HasKpCopyToSettle &&
        _emptyKpTrashBusy && _emptyKpTrashPending is {} firstPending &&
        ReferenceEquals(firstPending.Command.Adapter,pair.First.Prepared.Adapter) &&
        ReverseFirstTrashCurrent(pair.First) &&
        DocumentLocallyCurrent(pair.Source) && IsKpTrashCandidate(pair.Source) &&
        pair.Source.Id!=pair.First.Source.Id && pair.Source.ObjectId!=pair.First.Source.ObjectId &&
        pair.Source.Positions>0 && CanStartDocumentMutation(pair.Source) &&
        _objects.Any(o=>ReferenceEquals(o,pair.Folder)&&!o.Archived);

    private void AddClosedOrdinarySecondTrash(ContextMenu menu, TreeViewItem target, DocRow doc)
    {
        var item=ContextMenuIcons.Create(KpTrashCaption(true),"Trash",false,danger:true);
        bool Current()=>CanJoinClosedOrdinaryTrashPair(doc) &&
            _documentNodes.TryGetValue(doc.Id,out var own) && ReferenceEquals(own,target) &&
            ReferenceEquals(own.Tag,doc);
        void Availability()
        {
            item.IsEnabled=Current();
            item.ToolTip=item.IsEnabled ? "Проверить и перенести независимый КП в корзину." :
                "Перенос этого КП сейчас недоступен. Дождитесь завершения операции.";
            ToolTipService.SetShowOnDisabled(item,true);
        }
        Availability();
        menu.Opened+=(_,_)=>Availability();
        item.Click+=async (_,_) =>
        {
            if(!Current())return;
            item.IsEnabled=false; menu.IsOpen=false;
            if(!Current() || _reverseFirstTrash is not {} first ||
                _objects.SingleOrDefault(o=>o.Id==doc.ObjectId&&!o.Archived) is not {} folder)return;
            var pair=new ClosedOrdinaryTrashPair(first,doc,folder);
            // Reserve the one successor UI slot before any asynchronous capture
            // or modal callbacks, not a native ticket until both confirmations.
            _closedOrdinaryTrashPair=pair;
            RenderTrashPairNotice(pair);
            using var live=StartupTrace.LiveOperation();
            await RunClosedOrdinarySecondTrashAsync(pair);
        };
        menu.Items.Add(item);
    }

    private async Task RunClosedOrdinarySecondTrashAsync(ClosedOrdinaryTrashPair pair)
    {
        try
        {
            NeedPairCurrent();
            var first=pair.First;
            var cursor=RequireScopedShellCursor();
            ShowTrashPairSecondNotice(pair,"Проверяем КП и возможность восстановления.",busy:true,readingOrWriting:true);
            var basis=await TrashCommand.CaptureOfferedAsync(first.Connection,first.Nonce,cursor,pair.Source.Id,pair.Source.ObjectId);
            NeedPairCurrent();
            if(basis.Id!=pair.Source.Id||basis.ObjectId!=pair.Source.ObjectId||basis.Positions!=pair.Source.Positions||
                basis.Sections<=0||basis.HasProcurement||basis.HasLegacyArea||
                !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Независимый перенос этого КП не подтвержден.");
            var adapter=new TrashCommand(first.Nonce,basis,Guid.NewGuid(),pair.Session);
            if(adapter.Kind!=TrashCommand.PopulatedFixtureKind)
                throw new SqlWriteDependencyException("Независимый перенос этого КП не подтвержден.");
            var command=new ForwardTrash(adapter,adapter.Intent,basis.Cursor,basis.Id,basis.ObjectId,basis.Title,basis.ObjectName,
                "КП",adapter.ReadConfirmedEntry,Sections:basis.Sections,Positions:basis.Positions,
                ProcurementCount:basis.ProcurementCount,HasLegacyArea:basis.HasLegacyArea);
            pair.Command=command;
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command.Adapter);
            if(prepared.Intent.ProtocolEpoch!=first.Prepared.Intent.ProtocolEpoch||
                !ReferenceEquals(prepared.Adapter,command.Adapter)||!ReferenceEquals(prepared.Intent,command.Intent)||
                first.Prepared.DomainScope.ConflictsWith(prepared.DomainScope))
                throw new SqlWriteDependencyException("Перенос затрагивает уже выполняемую операцию.");
            NeedPairCurrent();
            var title="Перенос КП в корзину";
            var contents=WorkspaceDeletePresentation.SnapshotDetails(0,command.Sections,command.Positions).ToList();
            var question=$"Перенести КП «{command.Title}» из объекта «{command.ObjectName}» в корзину?\n\n"+
                "КП из корзины можно восстановить. Другие документы не затрагиваются.\n\n"+
                string.Join("\n",contents.Select(line=>"• "+line));
            ShowTrashPairSecondNotice(pair,"КП проверен. Подтвердите перенос.",busy:true);
            if(!WorkspaceDeletionDialog.Confirm(this,title,question))
            {ShowTrashPairSecondNotice(pair,"Перенос второго КП отменён.");return;}
            NeedPairCurrent();
            if(new ConfirmDeleteDialog(WorkspaceDeletePresentation.TargetLabel(command.Title,command.Id),contents,"документ"){Owner=this}.ShowDialog()!=true)
            {ShowTrashPairSecondNotice(pair,"Перенос второго КП отменён.");return;}
            NeedPairCurrent();
            if(!command.Cursor.IsCompletedContinuationOf(ScopedShellCursor)||
                first.Prepared.DomainScope.ConflictsWith(prepared.DomainScope))
                throw new SqlWriteDependencyException("Источники изменились. Откройте меню заново.");
            CancelNavigationRefresh();
            NeedPairCurrent();
            await SubmitClosedOrdinarySecondTrashAsync(pair,command,prepared);
        }
        catch(Exception ex)
        {
            LogError(ex);
            ShowTrashPairSecondNotice(pair,pair.Pending is null?ex.Message:
                "Сверьте перенос второго КП через F5; запись не будет повторена. "+ex.Message);
        }
        finally {pair.Finished.TrySetResult();}

        void NeedPairCurrent()
        {
            if(!TrashPairAdmissionCurrent(pair))
                throw new SqlWriteDependencyException("Первая операция уже изменилась. Откройте меню заново.");
        }
    }

    private async Task SubmitClosedOrdinarySecondTrashAsync(ClosedOrdinaryTrashPair pair,ForwardTrash command,SqlWritePreparedCommand prepared)
    {
        if(!TrashPairAdmissionCurrent(pair)||!ReferenceEquals(pair.Command,command)||
            !ReferenceEquals(command.Adapter,prepared.Adapter)||!ReferenceEquals(command.Intent,prepared.Intent)||
            pair.First.Prepared.DomainScope.ConflictsWith(prepared.DomainScope))
            throw new SqlWriteDependencyException("Независимый перенос не подтвержден.");
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(pair.Session,command.Cursor.ProtocolEpoch,input=>
            Task.FromResult(SqlWriteExecutor.ExecutePrepared(pair.First.Connection,input))));
        var pending=new PendingEmptyKpTrash(pair.First.Connection,pair.First.Nonce,pair.First.Server,command,
            _estimateOpenGeneration,_navigationDataGeneration,PageHost.Content,CurrentMode,pair.Session);
        OrderedWriteGate.Ticket? ticket=null;
        ContractCellSaveQueue.Receipt ack;
        try
        {
            pair.Pending=pending;
            ticket=_shellTrashOrder.Reserve(prepared.DomainScope);
            var completion=queue.EnqueueScoped(prepared,ticket);
            if(ticket.HasQueueAdmission)
            {
                StartupTrace.LiveMark("live_ui_kp_trash_pair_second_admitted");
                ShowTrashPairSecondNotice(pair,"Второй КП: ожидается подтверждение SQL Server.",busy:true,readingOrWriting:true);
            }
            ack=await completion;
        }
        catch
        {
            ticket?.DiscardIfUnused();
            if(ticket is null||!ticket.HasQueueAdmission)pair.Pending=null;
            throw;
        }
        finally {await queue.SealScopedAndDrainAsync();}
        if(!ack.RequiresScopedReconciliation(pair.Session,command.Intent)&&!ack.Saved)
        {
            pair.Pending=null;
            throw new SqlWriteDependencyException(ack.Error??"Перенос второго КП отклонен.");
        }
        if(SqlWriteReceipt.IsConfirmed(pair.Session,command.Intent,ack.ScopedResult))
            pair.Pending=pending with {Confirmed=ack.ScopedResult};
        await FinishEmptyKpTrashAsync(pair);
    }

    private ClosedOrdinaryTrashPair? ActiveTrashPair(ForwardTrash command) =>
        _closedOrdinaryTrashPair is {} pair &&
        (ReferenceEquals(command.Adapter,pair.First.Prepared.Adapter)||ReferenceEquals(command,pair.Command))?pair:null;

    private bool TrashPairNeutralCurrent(ClosedOrdinaryTrashPair pair) =>
        !pair.ProjectionInvalid && !_startupClosed && ReferenceEquals(_closedOrdinaryTrashPair,pair) &&
        ReferenceEquals(_reverseFirstTrash,pair.First) && pair.First.LayoutActive &&
        pair.First.Connection==_sqlConnectionString && pair.First.Nonce==ScopedShellNonce &&
        ReferenceEquals(pair.First.Server,_serverConn) && CurrentMode==NavigationMode.Kp &&
        DocumentsWorkspaceSurface.IsVisible && PageHost.Content is null && _openDocumentId is null &&
        NavigationTree.SelectedItem is null && pair.First.Visit==_estimateOpenGeneration &&
        pair.First.Selection==_treeSelectionVersion && ScopedShellCursor?.IsCompletedContinuationOf(pair.First.Floor)==true &&
        _closedOrdinaryShellCopy is null && !HasKpCopyToSettle && ClosedOrdinaryOtherShellIdle();

    private bool TrashPairPublicationCurrent(ClosedOrdinaryTrashPair pair,ForwardTrash command)
    {
        bool primary=ReferenceEquals(command.Adapter,pair.First.Prepared.Adapter);
        if(!primary&&!ReferenceEquals(command,pair.Command))return false;
        var source=primary?pair.First.Source:pair.Source;
        var folder=primary?pair.First.Folder:pair.Folder;
        return TrashPairNeutralCurrent(pair) && pair.Generation==_navigationDataGeneration &&
            source.Id==command.Id && source.ObjectId==command.ObjectId && DocumentLocallyCurrent(source) &&
            _objects.Any(o=>ReferenceEquals(o,folder));
    }

    private async Task<IDisposable> EnterTrashPairPublicationAsync()
    {
        await _closedOrdinaryShellPublication.WaitAsync();
        return new ClosedOrdinaryPublicationLease(_closedOrdinaryShellPublication);
    }

    private void AdvanceTrashPairPublication(ClosedOrdinaryTrashPair pair)
    {
        if(TrashPairNeutralCurrent(pair)&&_navigationDataGeneration==pair.Generation+1)
            pair.Generation=_navigationDataGeneration;
        else pair.ProjectionInvalid=true;
    }

    private void ShowTrashPairSecondNotice(ClosedOrdinaryTrashPair pair,string message,bool busy=false,bool readingOrWriting=false)
    {
        if(!ReferenceEquals(_closedOrdinaryTrashPair,pair))return;
        pair.SecondNotice=message;pair.SecondBusy=busy;
        RenderTrashPairNotice(pair);
    }

    private void RenderTrashPairNotice(ClosedOrdinaryTrashPair pair)
    {
        bool busy=pair.FirstBusy||pair.SecondBusy;
        ShowKpTrashNoticeCore($"КП «{pair.First.Source.Title}»: {pair.FirstNotice}\nКП «{pair.Source.Title}»: {pair.SecondNotice}",
            busy:busy,readingOrWriting:busy);
    }

    private async Task JoinTrashPairBeforeReleaseAsync(ClosedOrdinaryShellTrash? first)
    {
        if(first is null||_closedOrdinaryTrashPair is not {} pair||!ReferenceEquals(pair.First,first))return;
        // Never hold the publication semaphore across this await. The first
        // native receipt and its publication have already completed.
        await pair.Finished.Task;
        if(!ReferenceEquals(_closedOrdinaryTrashPair,pair))return;
        if(pair.Pending is {} pending)
        {
            // The old layout still owns both operations. Preserve a second
            // unknown receipt even when the first itself needs F5.
            _pairedTrashRecovery=pending;
        }
        _closedOrdinaryTrashPair=null;
        PromotePairedTrashRecoveryIfReady();
        var message=$"КП «{pair.First.Source.Title}»: {pair.FirstNotice}\nКП «{pair.Source.Title}»: {pair.SecondNotice}";
        if(_emptyKpTrashPending is not null)message+="\nДля сверки незавершённой операции нажмите F5.";
        ShowKpTrashNoticeCore(message);
    }

    private void PromotePairedTrashRecoveryIfReady()
    {
        if(_emptyKpTrashPending is not null||_pairedTrashRecovery is null)return;
        _emptyKpTrashPending=_pairedTrashRecovery;
        _pairedTrashRecovery=null;
        ShowKpTrashNoticeCore("Остался второй перенос для сверки. Нажмите F5; запись не будет повторена.");
    }
}
