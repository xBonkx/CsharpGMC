using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One queued, not-yet-dispatched full-graph continuation, in the same
    // scoped burst. Its recovery attempt exists before any UI callback.
    // The old A-only receipt collector must not count it as a native write.
    private sealed class DeferredFinancialTail(ScopedCellBurst burst,ScopedFinancialBasis basis,
        SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation? reservation,EditableEstimateRow row,
        object? items,long visit,Guid session,CellEditRecoveryLedger.Attempt recovery,DeferredLinkedQuantityReservation? quantity=null)
    {
        internal ScopedCellBurst Burst {get;}=burst;
        internal ScopedFinancialBasis Basis {get;}=basis;
        internal SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation? Reservation {get;}=reservation;
        internal DeferredLinkedQuantityReservation? Quantity {get;}=quantity;
        internal EstimateRow Source=>Quantity?.Source??Reservation!.Offer.Row;
        internal string Field=>Quantity is not null?"qty":Reservation!.Offer.Field;
        internal string Input=>Quantity?.Input??Reservation!.Input;
        internal SqlWriteChange Change=>Quantity?.Change??Reservation!.Change;
        internal long? Copy=>Quantity is {} q?q.Copy:Reservation!.Offer.Copy;
        internal bool FixedRootOnly=>Reservation?.Offer.FixedRootOnly==true;
        internal bool MatchesPrepared(ScopedFinancialBasis before,SqlEstimateIdentityOriginal? identity,SqlWritePreparedCommand command)=>
            Quantity is {} qty?qty.MatchesPrepared(before,identity,command):
                command.Adapter is SqlFinancialGraphCommand writer&&Reservation!.MatchesPrepared(before.Original,writer);
        internal bool MatchesReceipt(ScopedFinancialBasis before,SqlEstimateIdentityOriginal? identity,SqlWritePreparedCommand command,SqlWriteReceipt receipt,Guid session)=>
            Quantity is {} qty?qty.MatchesReceipt(before,identity,command,receipt,session):MatchesPrepared(before,identity,command);
        internal bool MatchesReadback(ScopedFinancialBasis before,ScopedFinancialBasis after,SqlWritePreparedCommand command)=>
            Quantity is {} qty?qty.MatchesReadback(before,after):command.Adapter is SqlFinancialGraphCommand writer&&writer.MatchesReadback(after.Original);
        internal bool MatchesRebase(ScopedFinancialBasis current,SqlEstimateIdentityOriginal? identity,EstimateDocument document,EstimateRow row,SqlWriteAppliedChange prior)=>
            Quantity is {} qty?identity is not null&&qty.Rebase(current,identity,document,row,prior):Reservation!.MatchesRebase(current.Original,document,row,prior);
        internal bool MatchesUnchanged(ScopedFinancialBasis current,SqlEstimateIdentityOriginal? identity,EstimateDocument document,EstimateRow row)=>
            Quantity is {} qty?identity is not null&&qty.Unchanged(current,identity,document,row):Reservation!.MatchesUnchangedTarget(current.Original,document,row);
        internal EditableEstimateRow Row {get;}=row;
        internal object? Items {get;}=items;
        internal long Visit {get;}=visit;
        internal Guid Session {get;}=session;
        internal CellEditRecoveryLedger.Attempt Recovery {get;}=recovery;
        internal Action<PendingCellOutcome>? Preview {get;set;}
        internal PendingCellDisplay.Edit? PriceToken {get;set;}
        // Other disjoint literals accepted by the same initial burst before ACK.
        internal List<DeferredFinancialTail> Following {get;}=[];
        internal ReturnedTerminalNote? TerminalNote; // exactly one terminal text; never a numeric slot
        internal IEnumerable<DeferredFinancialTail> Ordered()=>new[]{this}.Concat(Following);
    }

    // Only the exact A publication may move the existing tail to the next
    // ready owner. Never keep a second queue or dispatch before the reader.
    private sealed class DeferredFinancialReadback(DeferredFinancialTail tail,EstimateLoad loaded,long request,SqlWriteAppliedChange prior)
    {
        internal DeferredFinancialTail Tail {get;}=tail;
        internal EstimateLoad Loaded {get;}=loaded;
        internal long Request {get;}=request;
        internal SqlWriteAppliedChange Prior {get;}=prior;
        internal bool Published {get;set;}
    }
    private DeferredFinancialReadback? _deferredFinancialReadback;
    private bool DeferredFinancialPending=>DeferredLinkedLabelPending||ReverseNoteQtyPending||ReverseLabelQtyPending||_deferredFinancialReadback is not null||_scopedCellBurst?.DeferredFinancial is not null||_deferredFinancialDrain is not null||DeferredLinkedNotePending||ReturnedTerminalNotePending;

    private const int MaxLinkedLiteralBurstSteps=100;
    private const int MaxDeferredFinancialLiterals=MaxLinkedLiteralBurstSteps-1; // anchor quantity is the first step
    // One owner for the accepted literals, transferred from the initial burst
    // only by the exact published receipt. Each entry uses the existing writer
    // serially; this state never owns a SQL queue or invents a receipt.
    private sealed record DeferredDrainPublication(EstimateLoad Load,SqlWritePreparedCommand Command,SqlWriteReceipt Receipt);
    private sealed class DeferredFinancialDrain(DeferredFinancialTail[] entries)
    {
        internal List<DeferredFinancialTail> Entries {get;}=entries.ToList();
        internal DeferredFinancialTail Origin=>Entries[0];
        internal int Next {get;set;}
        internal DeferredFinancialTail Active=>Entries[Next];
        internal ScopedFinancialBasis? Before {get;set;}
        internal SqlEstimateIdentityOriginal? BeforeIdentity {get;set;}
        internal Guid? PriorOperation {get;set;}
        internal DeferredDrainPublication? Captured {get;set;}
        internal DeferredDrainPublication? Published {get;set;}
        internal IEnumerable<DeferredFinancialTail> Remaining=>Entries.Skip(Next+1);
    }
    private DeferredFinancialDrain? _deferredFinancialDrain;
    private bool OwnsDeferredFinancialDrain(SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation? reservation)=>
        reservation is not null&&_deferredFinancialDrain is {} drain&&ReferenceEquals(drain.Active.Reservation,reservation);

    private sealed record DeferredFinancialEditorOwner(ScopedCellBurst Origin,ScopedFinancialBasis Basis,
        DeferredFinancialTail? Head,DeferredFinancialDrain? Drain);

    private bool DeferredFinancialViewCurrent(EditableEstimateRow row,string field,ScopedFinancialBasis basis,EstimateDocument document,bool linkedCost=false)=>
        !_detached&&IsLoaded&&IsVisible&&IsEnabled&&(_visibleEstimateMode=="estimate"&&EstimateTablePanel.IsVisible||
            linkedCost&&_deferredLinkedNavigation is {} nav&&(DeferredMaterialsActiveCurrent(nav)||DeferredSummaryActiveCurrent(nav)))&&
        !_estimateProjectionPublishing&&!_estimateReadbackPublicationPending&&!_reloadAfterAttach&&
        !_serverConflict&&_saveError is null&&_scopedUnresolved is null&&_scopedQueue?.Blocked!=true&&
        _doc is {Kind:"kp",CompanyId:>0,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null}&&
        ReferenceEquals(basis,_scopedEstimateFinancial)&&ReferenceEquals(document,_estimate)&&
        FinancialBasisCurrent(basis,_scopedCursor)&&ReferenceEquals(_scopedIdentityCursor,_scopedCursor)&&
        _scopedEstimateIdentity is {} identity&&identity.Nonce==_scopedReadNonce&&identity.Owner==basis.Original.Identity&&
        (LinkedPhysicalRootEditor(row)||linkedCost&&_deferredLinkedNavigation is {} cross&&DeferredWriterRowCurrent(cross.Origin.Burst,row))&&ScopedInlineNoteReady&&
        _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)==true&&
        _scopedCells?.Numbers.ContainsKey((row.Id,field))!=true&&
        EstimateEditorPolicy.CellAllowed(field,false,false,false,false,false,document.Locked,false,document.BasisAllowed,_serverConflict,0);

    // Only the exact existing writer of this active reservation may be in
    // preparation, have a pending SQL ticket, or owe authoritative readback.
    // Never use an unrelated pending operation as permission to edit.
    private bool DeferredDrainAdmissionCurrent(DeferredFinancialDrain drain,ScopedFinancialBasis basis)
    {
        if(!ReferenceEquals(drain,_deferredFinancialDrain)||
            drain.Origin.Burst.Connection!=_sqlConnectionString||
            drain.Origin.Burst.Nonce!=_scopedReadNonce||drain.Origin.Session!=_scopedSession||
            _scopedCellBurst is not null||_scopedUnresolved is not null||_serverConflict||_saveError is not null||
            _scopedQueue?.Blocked==true||_scopedStageReadbacks.Count!=0||_scopedCellReadbacks.Count!=0||
            !ReferenceEquals(basis.Cursor,_scopedCursor))return false;
        if(!ReferenceEquals(drain.Before,basis))return DeferredDrainPublishedCurrent(drain,basis);
        if(_scopedConfirmedReadback is {} pending)
            return pending.HistoryOwnerCurrent&&drain.Active.Quantity is null&&pending.Command.Adapter is SqlFinancialGraphCommand graph&&
                drain.Active.Reservation!.MatchesPrepared(basis.Original,graph)&&
                _scopedUndo.Count>0&&ReferenceEquals(_scopedUndo[^1].Command,pending.Command)&&
                SqlWriteReceipt.IsConfirmed(_scopedSession,pending.Command.Intent,_scopedUndo[^1].Result);
        if(_saveAwaitingReadback||_refreshing||_reloadCancellation is not null||_publishedEstimateRevision!=_serverRevision)return false;
        return _scopedWritePending ? Volatile.Read(ref _pendingWrites) is 0 or 1&&ScopedQueuePending<=1 :
            Volatile.Read(ref _pendingWrites)==0&&ScopedQueuePending==0;
    }

    // The existing authoritative verifier has published and cleared the exact
    // same receipt. An editor can arrive before the async drain continuation
    // advances its index; this reference-bound certificate is the same owner,
    // not permission to move to an arbitrary newer graph.
    private bool DeferredDrainPublishedCurrent(DeferredFinancialDrain drain,ScopedFinancialBasis basis)=>
        ReferenceEquals(drain,_deferredFinancialDrain)&&drain.Published is {} proof&&drain.Before is {} before&&
        ReferenceEquals(proof.Load.Financial,basis)&&ReferenceEquals(proof.Load.Estimate,_estimate)&&
        ReferenceEquals(proof.Load.ScopedCursor,_scopedCursor)&&ReferenceEquals(basis.Cursor,_scopedCursor)&&
        basis.Cursor.IsCompletedContinuationOf(before.Cursor)&&!_estimateReadbackPublicationPending&&
        !_saveAwaitingReadback&&_scopedConfirmedReadback is null&&_scopedUnresolved is null&&
        !_serverConflict&&_saveError is null&&!_scopedWritePending&&Volatile.Read(ref _pendingWrites)==0&&ScopedQueuePending==0&&
        _publishedEstimateRevision==_serverRevision&&_scopedUndo.Count>0&&
        ReferenceEquals(_scopedUndo[^1].Command,proof.Command)&&ReferenceEquals(_scopedUndo[^1].Result.Receipt,proof.Receipt)&&
        proof.Command.Intent.OperationId!=drain.PriorOperation&&
        drain.Active.MatchesReceipt(before,drain.BeforeIdentity,proof.Command,proof.Receipt,_scopedSession)&&
        drain.Active.MatchesReadback(before,basis,proof.Command)&&
        SqlWriteReceipt.IsConfirmed(_scopedSession,proof.Command.Intent,_scopedUndo[^1].Result);

    private bool DeferredDrainMayShareEditor(DeferredFinancialDrain drain,SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation? active)
    {
        if(!ReferenceEquals(drain,_deferredFinancialDrain)||!ReferenceEquals(drain.Active.Reservation,active))return false;
        if(!HasActiveEstimateEdit())return true;
        if(GridEditInteraction.HasAcceptedCurrentCellEdit(EstimateGrid)&&
            EstimateGrid.CurrentCell.Item is EditableEstimateRow acceptedRow&&EstimateGrid.CurrentCell.Column is {} acceptedColumn&&
            LinkedPhysicalRootEditor(acceptedRow)&&drain.Entries.Any(e=>ReferenceEquals(e.Row,acceptedRow)&&
                e.Field==Field(acceptedColumn)))return true;
        if(active is null)return false;
        if(_scopedFormulaEdit is not {GroupFifo:null} edit)return false;
        var field=Field(edit.Column);
        if(edit.Ids is not [var id]||id==active.Offer.Row.Id||
            !ReferenceEquals(edit.Row,EstimateGrid.CurrentCell.Item)||!ReferenceEquals(edit.Column,EstimateGrid.CurrentCell.Column)||
            field is not ("price" or "purchase_price")||edit.Nonce!=_scopedReadNonce||
            edit.Connection!=_sqlConnectionString||edit.Contract!=_contractId||edit.Session!=_scopedSession||
            !ReferenceEquals(edit.Cursor,_scopedCursor)||!ReferenceEquals(edit.Financial,drain.Before)||
            !ReferenceEquals(edit.Editor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(EstimateGrid))))return false;
        // Another locally pinned, disjoint literal can be typed while the active
        // writer prepares or enters its own SQL FIFO. It is not a second writer.
        return TryDeferredFinancialEditor(edit.Row,field,out _,out var owner)&&ReferenceEquals(owner?.Drain,drain);
    }

    private async Task WaitForDeferredOwnedReadbackAsync(DeferredFinancialDrain drain,ScopedFinancialBasis? before,
        DeferredFinancialTail entry)
    {
        if(before is null)return;
        var watch=System.Diagnostics.Stopwatch.StartNew();
        while(ReferenceEquals(drain,_deferredFinancialDrain)&&ReferenceEquals(drain.Active,entry)&&
            !_detached&&!_serverConflict&&_saveError is null&&_scopedUnresolved is null&&
            entry.Session==_scopedSession&&entry.Burst.Nonce==_scopedReadNonce&&entry.Burst.Connection==_sqlConnectionString&&
            _scopedConfirmedReadback is {HistoryOwnerCurrent:true} pending&&
            entry.MatchesReceipt(before,drain.BeforeIdentity,pending.Command,pending.Receipt,_scopedSession)&&_scopedUndo.Count>0&&
            ReferenceEquals(_scopedUndo[^1].Command,pending.Command)&&SqlWriteReceipt.IsConfirmed(_scopedSession,pending.Command.Intent,_scopedUndo[^1].Result)&&
            watch.Elapsed<TimeSpan.FromSeconds(30))
        {
            // ReloadDocumentAsync may return without publication because a
            // genuine next editor is still active; the existing reload timer
            // owns the retry. Wait, without replay or blocking WPF.
            await Task.Delay(40);
        }
    }

    private bool DeferredFinancialEditorReady(EditableEstimateRow row,out SqlFinancialGraphCommand.DeferredFullGraphCell? offer,string field="price")=>
        TryDeferredFinancialEditor(row,field,out offer,out _);

    private bool TryDeferredFinancialEditor(EditableEstimateRow row,string field,out SqlFinancialGraphCommand.DeferredFullGraphCell? offer,
        out DeferredFinancialEditorOwner? owner,bool linkedCost=false)
    {
        offer=null;owner=null;
        if(field is not ("price" or "purchase_price")||_deferredFinancialReadback is not null||
            _scopedEstimateFinancial is not {} basis||_estimate is not {} document||
            !DeferredFinancialViewCurrent(row,field,basis,document,linkedCost))return false;
        ScopedCellBurst burst;DeferredFinancialTail? head=null;DeferredFinancialDrain? drain=null;
        long anchor;bool copied;
        if(_deferredFinancialDrain is {} active)
        {
            // Same original root/copy anchor for the entire sequence. The
            // currently published graph may be newer, but never forecast it.
            if(active.Active.Quantity is not null||!DeferredDrainAdmissionCurrent(active,basis)||active.Entries.Count>=MaxDeferredFinancialLiterals)return false;
            drain=active;burst=active.Origin.Burst;anchor=active.Origin.Reservation!.Offer.PriorRoot;copied=true;
        }
        else
        {
            if(_scopedCellBurst is not {CompanyRows:{} roots,LinkedQuantities:{} series,
                CostTabOwner:null,StageSnapshot:null,Arrival:null,GroupLane:null,PurchasePair:null,
                FinancialRootBasis:null,CrossNotesJoined:false,LinkedPriceSeries:null,AddressedPurchaseLane:false,ReadbackFailure:null} initial||
                roots.Count!=1||initial.Accepted.Count>1||_scopedEstimateIdentity is not {} identity||
                !ReferenceEquals(basis.LinkedQuantities,series)||!ReferenceEquals(initial.Document,document)||
                !ReferenceEquals(initial.Cursor,basis.Cursor))return false;
            burst=initial;head=burst.DeferredFinancial;anchor=roots.Single();copied=series.HasRestCopy(anchor);
            if(anchor<=0||anchor>int.MaxValue||!RowViewIndex.ByPositionId.TryGetValue((int)anchor,out var prior)||
                !series.CanReserve(identity,basis.Original,document,basis.Cursor,prior.Source)||
                burst.Accepted.Count!=0&&(burst.Accepted[0].Id!=anchor||burst.Accepted[0].Field!="qty"||
                    burst.Accepted[0].Command.Adapter is not SqlEstimateIdentityCommand {IsLinkedIndependentQuantity:true} writer||
                    writer.IsLinkedRestCopyQuantity!=copied))return false;
            if(burst.Running)
            {if(!ScopedCellBurstCurrent(burst))return false;}
            else
            {
                // The native read only owns the exact already accepted A.
                // New local literals do not change its receipt selection.
                if(!copied||!_saveAwaitingReadback||!ScopedCellBurstCurrent(burst,readingOwn:true)||
                    burst.Accepted is not [var priorWrite]||!OwnCellReceipt(burst,priorWrite)||
                    priorWrite.ConfirmedReceipt is not {} receipt||priorWrite.Command.Adapter is not SqlEstimateIdentityCommand qty||
                    series.OwnReceipt(qty,receipt,_scopedSession,identity) is null)return false;
            }
        }
        if(anchor==row.Id)return false;
        try
        {
            offer=copied?SqlFinancialGraphCommand.DeferredFullGraphCell.Capture(basis.Original,document,row.Source,anchor,field):
                field=="price"&&basis.LinkedPriceSeries is {IsAddressedOnly:true} fixedPrice?
                    SqlFinancialGraphCommand.DeferredFullGraphCell.CaptureFixedOnly(basis.Original,document,row.Source,anchor,fixedPrice):null;
        }
        catch(Exception ex) when(ex is ArgumentException or System.IO.InvalidDataException or OverflowException){return false;}
        var candidate=offer;
        if(candidate is null)return false;
        // Next advances only after the previous writer's own receipt AND exact
        // published native graph. Those completed slots no longer overlap a
        // new reservation captured from this current graph. Never overlap the
        // active slot or any not-yet-dispatched root/rest copy.
        var existing=drain is not null?drain.Entries.Skip(drain.Next):head is not null?head.Ordered():Array.Empty<DeferredFinancialTail>();
        if((drain is not null||head is not null)&&(candidate.FixedRootOnly||existing.Any(t=>t.FixedRootOnly||
            t.Source.Id==candidate.Row.Id||t.Copy==candidate.Copy||
            t.Copy==candidate.Row.Id||t.Source.Id==candidate.Copy))||
            head is not null&&head.Following.Count+1>=MaxDeferredFinancialLiterals)return false;
        owner=new(burst,basis,head,drain);
        return true;
    }

    private bool ReserveDeferredFinancialCell(EditableEstimateRow row,string input,Func<bool>? editorCurrent,Action? editorAccepted,string field="price",
        bool linkedCost=false,Func<SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation,bool>? linkedCostPaint=null)
    {
        if(!TryDeferredFinancialEditor(row,field,out var offer,out var owner,linkedCost)||offer?.Reserve(input) is not {} reservation||owner is null||
            editorCurrent?.Invoke()==false||!ReferenceEquals(offer.Original,owner.Basis.Original)||!ReferenceEquals(offer.Row,row.Source))return false;
        var burst=owner.Origin;var head=owner.Head;var drain=owner.Drain;
        var tail=new DeferredFinancialTail(burst,owner.Basis,reservation,row,EstimateGrid.ItemsSource,_scopedEstimateVisit,_scopedSession,
            _cellRecovery.Begin([row.Id],field,input,row.Source.Name));
        // Reserve before callbacks or notifications. The typed input now has
        // a recovery owner but not a SQL intent or synthetic receipt.
        if(drain is not null)drain.Entries.Add(tail);
        else if(head is null)burst.DeferredFinancial=tail;else head.Following.Add(tail);
        bool Current()=>_estimate is {} document&&DeferredFinancialViewCurrent(row,field,tail.Basis,document,linkedCost)&&
            (drain is not null?DeferredDrainAdmissionCurrent(drain,tail.Basis)&&drain.Entries.Contains(tail):
                burst.DeferredFinancial is {} owned&&owned.Ordered().Contains(tail)&&
                (burst.Running?ScopedCellBurstCurrent(burst):ScopedCellBurstCurrent(burst,readingOwn:true)&&_saveAwaitingReadback))&&
            ReferenceEquals(tail.Items,EstimateGrid.ItemsSource)&&tail.Visit==_scopedEstimateVisit&&tail.Session==_scopedSession&&
            ReferenceEquals(tail.Source,row.Source)&&editorCurrent?.Invoke()!=false;
        try
        {
            if(!Current())throw new SqlWriteDependencyException("Исходный контекст отложенной цены изменился.");
                        if(linkedCost)
            {
                if(linkedCostPaint is null||reservation.Change.Desired.Value is not double amount)throw new SqlWriteDependencyException("Exact borrowed literal preview required.");
                decimal value=Money.FromDouble(amount);
                tail.Preview=row.BeginNumericPreview(field,value>0m?EstimateVisualPolicy.Money(value):"-",value,capturePriceEdit:edit=>tail.PriceToken=edit);
            }
            else tail.Preview=BeginScopedPricePreview(row,field,input,nativeChange:reservation.Change,capturePriceEdit:edit=>tail.PriceToken=edit);
            if(tail.Preview is null||tail.PriceToken is not {} token||!row.OwnsPendingNumericEdit(field,token)||!Current())
                throw new SqlWriteDependencyException("Не удалось удержать введённую отложенную цену.");
            if(linkedCost&&(!Current()||linkedCostPaint?.Invoke(reservation)!=true))throw new SqlWriteDependencyException("Borrowed native cost projection changed.");
            try{editorAccepted?.Invoke();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
            StartupTrace.Mark(drain is not null?"ui_input_deferred_during_drain":burst.Running?"ui_input_deferred_full_graph_cell":"ui_input_deferred_during_qty_readback");
            SetStatus("Цена в очереди; точные итоги после сверки предыдущей правки.",false);
            return true;
        }
        catch(Exception ex)
        {
            if(drain is not null)drain.Entries.Remove(tail);else if(head is null)burst.DeferredFinancial=null;else head.Following.Remove(tail);
            RejectDeferredFinancial(tail,ex.Message);
            return false;
        }
    }

    private void RejectDeferredFinancial(DeferredFinancialTail tail,string error)
    {
        if(tail.PriceToken is {} token)tail.Row.CompletePendingNumericEdit(tail.Field,token,PendingCellOutcome.Rejected);
        else NotifyPendingCellOutcome(tail.Preview,PendingCellOutcome.Rejected);
        tail.Preview=null;
        tail.PriceToken=null;
        // B has not been dispatched. An unknown A never turns B into an
        // unknown COMMIT or authorizes retrying either native operation.
        _cellRecovery.RecordFailure(tail.Recovery,false,error);
        ScheduleCellRecoveryReport();
    }

    private void RejectDeferredFinancialTail(ScopedCellBurst burst,string error)
    {
        if(burst.DeferredFinancial is not {} tail)return;
        burst.DeferredFinancial=null;
        foreach(var entry in tail.Ordered())RejectDeferredFinancial(entry,error);
        RejectReturnedTerminalNote(tail,error);
    }

    // Called at the actual parent publication boundary, while old cursor,
    // attached burst, identity and receipts still belong to this editor.
    private void StageDeferredFinancialReadback(EstimateLoad loaded,bool continuation,long request)
    {
        if(_scopedCellBurst is not {} burst||burst.DeferredFinancial is not {} tail)return;
        var offer=tail.Reservation!.Offer;
        var holder=loaded.Financial;
        var doc=loaded.Estimate;
        var oldIdentity=_scopedEstimateIdentity;
        void Refuse(string reason)
        {
            StartupTrace.Mark("deferred_stage_refused_"+reason);
            RejectDeferredFinancialTail(burst,"Предыдущая правка не подтвердила исходные данные отложенной цены ("+reason+").");
        }
        StartupTrace.Mark("deferred_stage_begin");
        if(_deferredFinancialReadback is not null){Refuse("another_handoff");return;}
        if(!continuation){Refuse("continuation");return;}
        if(burst.Running){Refuse("running");return;}
        if(_serverConflict||_saveError is not null||_scopedUnresolved is not null||_scopedQueue?.Blocked==true){Refuse("failure");return;}
        if(_detached||tail.Session!=_scopedSession){Refuse("session");return;}
        if(!DeferredOriginVisitCurrent(tail)){Refuse("visit");return;}
        if(!ReferenceEquals(tail.Basis,_scopedEstimateFinancial)){Refuse("old_basis");return;}
        if(!ReferenceEquals(burst.Cursor,_scopedCursor)){Refuse("old_cursor");return;}
        if(!ReferenceEquals(burst.Document,_estimate)){Refuse("old_document");return;}
        if(!ReferenceEquals(tail.Items,EstimateGrid.ItemsSource)){Refuse("old_items");return;}
        if(!DeferredWriterParentCurrent(burst)){Refuse("visible_mode");return;}
        if(!DeferredWriterRowCurrent(burst,tail.Row)){Refuse("old_layout");return;}
        if(oldIdentity is null){Refuse("old_identity");return;}
        if(burst.Accepted is not [var prior]||burst.CompanyRows is not {Count:1} roots||!roots.Contains(offer.PriorRoot)){Refuse("accepted_prefix");return;}
        if(prior.Id!=offer.PriorRoot||prior.Field!="qty"||
            prior.Command.Adapter is not SqlEstimateIdentityCommand {IsLinkedIndependentQuantity:true} cmd ||
            cmd.IsLinkedRestCopyQuantity==offer.FixedRootOnly){Refuse("prior_adapter");return;}
        if(!OwnCellReceipt(burst,prior)||prior.ConfirmedReceipt is not {} receipt||burst.LinkedQuantities is not {} series){Refuse("prior_receipt");return;}
        if(series.OwnReceipt(cmd,receipt,tail.Session,oldIdentity) is not {} delta){Refuse("prior_literal_receipt");return;}
        if(loaded.IdentityBurstProof is not {} proof||!proof.SetEquals([receipt.OperationId])){Refuse("native_operation_proof");return;}
        if(holder?.LinkedQuantities is not {FromOwnReadback:true} retained ||
            retained.HasRestCopy(offer.PriorRoot)==offer.FixedRootOnly){Refuse("retained_qty_proof");return;}
        if(loaded.ScopedCursor is not {IsPartial:false} cursor||!ReferenceEquals(holder.Cursor,cursor)){Refuse("new_cursor");return;}
        if(!cursor.IsCompletedContinuationOf(burst.Cursor)){Refuse("new_continuation");return;}
        if(loaded.IdentityCells?.Owner!=offer.Original.Identity){Refuse("new_identity");return;}
        if(doc is null||(uint)offer.Row.SortKey>=doc.Rows.Count){Refuse("new_row_index");return;}
        if(!tail.Reservation!.MatchesRebase(holder.Original,doc,doc.Rows[offer.Row.SortKey],delta))
        {
            if(StartupTrace.Enabled)
            {
                var currentRow=doc.Rows[offer.Row.SortKey];
                StartupTrace.Sample("deferred_stage_rebase_row_flags",
                    (currentRow.Id==offer.Row.Id?1:0)|(currentRow.SystemId==offer.Row.SystemId?2:0)|
                    (currentRow.Name==offer.Row.Name&&currentRow.Unit==offer.Row.Unit?4:0)|
                    (currentRow.Qty==offer.Row.Qty&&currentRow.Price==offer.Row.Price?8:0)|
                    (currentRow.NativeReadValues==offer.Row.NativeReadValues?16:0)|
                    (holder.Original.Identity==offer.Original.Identity?32:0)|
                    (SqlLinkedFinancialGraph.IsExactCellChange(offer.Original.Graph,holder.Original.Graph,new(delta.Target,delta.Before,delta.After))?64:0));
            }
            Refuse("exact_rebase");return;
        }
        if(!tail.Reservation!.MatchesFixedOnlyRebase(holder.Original,doc,doc.Rows[offer.Row.SortKey],holder.LinkedPriceSeries)||
            tail.Following.Any(entry=> (uint)entry.Source.SortKey>=doc.Rows.Count||
                !entry.MatchesRebase(holder,loaded.IdentityCells,doc,doc.Rows[entry.Source.SortKey],delta)))
        {Refuse("fixed_only_rebase");return;}
        StartupTrace.Mark("deferred_stage_verified");
        // The new document must actually publish and verify all native
        // receipts before the reservation may transfer. Keep the existing
        // close/cache fence even across ResetScopedQueue.
        burst.DeferredFinancial=null;
        _deferredFinancialReadback=new(tail,loaded,request,delta);
        // Keep only the exact pending B edit. Reconcile may preserve it only
        // on this A-only publication and the same unchanged physical row.
    }

    private IReadOnlyDictionary<int,EstimateRowViewIndex.RetainedPriceOverlay>? CaptureDeferredPriceOverlay(EstimateDocument document,EstimateLoad? read,long request)
    {
        if(read is null||!ReferenceEquals(read.Estimate,document)||!ReferenceEquals(read.ScopedCursor,_scopedCursor)||
            !ReferenceEquals(read.Financial,_scopedEstimateFinancial)||read.Financial is not {} basis||
            _serverConflict||_saveError is not null)return null;
        if(CaptureReverseNoteQtyOverlay(document,read,request) is {} reverseOverlay)return reverseOverlay;
        if(CaptureReverseLabelQtyOverlay(document,read,request) is {} labelOverlay)return labelOverlay;
        IEnumerable<DeferredFinancialTail> entries;
        SqlWriteAppliedChange? first=null;
        DeferredFinancialDrain? captureDrain=null;DeferredDrainPublication? captured=null;
        if(_deferredFinancialReadback is {} handoff&&handoff.Request==request&&ReferenceEquals(handoff.Loaded,read))
        {
            entries=handoff.Tail.Ordered();first=handoff.Prior;
        }
        else if(_deferredFinancialDrain is {} drain&&drain.Before is {} before&&
            _scopedConfirmedReadback is {HistoryOwnerCurrent:true} pending&&
            drain.Active.MatchesReceipt(before,drain.BeforeIdentity,pending.Command,pending.Receipt,_scopedSession)&&
            _scopedUndo.Count>0&&ReferenceEquals(_scopedUndo[^1].Command,pending.Command)&&
            SqlWriteReceipt.IsConfirmed(_scopedSession,pending.Command.Intent,_scopedUndo[^1].Result)&&
            drain.Active.MatchesReadback(before,basis,pending.Command))
        {
            // Every previous slot has a confirmed exact readback. The current
            // receipt also proves this exact graph before retaining any pending
            // display. The ordinary publication checker still runs afterward.
            entries=drain.Remaining;
            captureDrain=drain;captured=new(read,pending.Command,pending.Receipt);
        }
        else return null;
        var retained=new Dictionary<int,EstimateRowViewIndex.RetainedPriceOverlay>();
        foreach(var tail in entries)
        {
            var index=tail.Source.SortKey;
            if((uint)index>=document.Rows.Count||tail.PriceToken is not {} token||
                !tail.Row.OwnsPendingNumericEdit(tail.Field,token)||!retained.TryAdd(index,new(tail.Row,document.Rows[index],token,tail.Field))||
                (first is {} prior?!tail.MatchesRebase(basis,read.IdentityCells,document,document.Rows[index],prior):
                    !tail.MatchesUnchanged(basis,read.IdentityCells,document,document.Rows[index])))return null;
        }
        if(captureDrain is not null)captureDrain.Captured=captured;
        return retained;
    }

    private void MarkDeferredFinancialPublished(EstimateLoad loaded,long request)
    {
        if(_deferredFinancialDrain is {} drain&&drain.Captured is {} candidate&&
            ReferenceEquals(candidate.Load,loaded)&&loaded.Financial is {} after&&
            ReferenceEquals(after,_scopedEstimateFinancial)&&ReferenceEquals(loaded.Estimate,_estimate)&&
            ReferenceEquals(loaded.ScopedCursor,_scopedCursor)&&!_estimateReadbackPublicationPending&&
            !_saveAwaitingReadback&&_scopedConfirmedReadback is null&&_publishedEstimateRevision==_serverRevision)
        {
            drain.Published=candidate;
            if(!DeferredDrainPublishedCurrent(drain,after))drain.Published=null;
            else {StartupTrace.Mark("deferred_drain_exact_publication");RepaintReturnedTerminalNote(drain.Origin,after);}
        }
        if(_deferredFinancialReadback is not {} handoff)return;
        long mask=(handoff.Request==request?1:0)|(ReferenceEquals(handoff.Loaded,loaded)?2:0)|
            (ReferenceEquals(loaded.Estimate,_estimate)?4:0)|(ReferenceEquals(loaded.ScopedCursor,_scopedCursor)?8:0)|
            (ReferenceEquals(loaded.Financial,_scopedEstimateFinancial)?16:0)|(!_serverConflict&&_saveError is null?32:0)|
            (!_saveAwaitingReadback&&!_estimateReadbackPublicationPending?64:0)|(_publishedEstimateRevision==_serverRevision?128:0);
        StartupTrace.Sample("deferred_publish_owner_flags",mask);
        if(mask==255){handoff.Published=true;if(loaded.Financial is {} parent)RepaintReturnedTerminalNote(handoff.Tail,parent);}
    }

    // Only after the existing reload finishes and releases its lock.
    // A canceled/stale publication is a definite unsent B, never a replay.
    private void FinishDeferredFinancialReadback(long request,CancellationToken token)
    {
        if(_deferredFinancialReadback is not {} handoff||handoff.Request!=request)return;
        var tail=handoff.Tail;
        var reservation=tail.Reservation!;
        var shown=handoff.Loaded;
        var basis=shown.Financial;
        var doc=shown.Estimate;
        var cursor=shown.ScopedCursor;
        var prior=handoff.Prior;
        var row=RowViewIndex.ByPositionId.GetValueOrDefault(reservation.Offer.Row.Id);
        var items=EstimateGrid.ItemsSource;
        long visit=_scopedEstimateVisit;
        string? refusal=null;
        bool Refuse(string reason)
        {
            refusal=reason;
            StartupTrace.Mark("deferred_finish_refused_"+reason);
            return false;
        }
        bool Current()
        {
            if(!handoff.Published)return Refuse("not_published");
            if(token.IsCancellationRequested)return Refuse("cancelled");
            if(!_reloadGate.IsLatest(request))return Refuse("new_request");
            if(_detached||!IsLoaded||!IsVisible||!IsEnabled)return Refuse("not_mounted");
            if(!DeferredWriterParentCurrent(tail.Burst))return Refuse("visible_mode");
            if(HasActiveEstimateEdit()&&(_deferredFinancialDrain is not {} drain||!DeferredDrainMayShareEditor(drain,reservation)))return Refuse("active_editor");
            if(!PhysicalRootMoneyView||_reloadAfterAttach)return Refuse("layout");
            if(_scopedCellBurst is not null||_serverConflict||_saveError is not null||_scopedUnresolved is not null||_scopedQueue?.Blocked==true)return Refuse("failure");
            // The common writer counts its OWN pending operation before its
            // existing DispatchScopedEstimateAsync owner callback. Do not
            // self-block on ScopedQueueBlocked (which includes that flag).
            // A foreign/extra pending operation must still fail closed.
            if(_scopedWritePending)
            {
                if(!ScopedIdentityHandoffReady())return Refuse("not_own_dispatch");
            }
            else if(Volatile.Read(ref _pendingWrites)!=0||ScopedQueuePending!=0||_saveAwaitingReadback||_refreshing||_reloadCancellation is not null)
                return Refuse("not_idle");
            if(tail.Session!=_scopedSession||tail.Burst.Nonce!=_scopedReadNonce||tail.Burst.Connection!=_sqlConnectionString)return Refuse("session");
            if(!DeferredWriterVisitCurrent(tail.Burst,visit))return Refuse("visit");
            if(doc is null||cursor is null||basis is null||row is null)return Refuse("no_source");
            if(!ReferenceEquals(doc,_estimate))return Refuse("new_document");
            if(!ReferenceEquals(cursor,_scopedCursor)||!ReferenceEquals(cursor,_scopedIdentityCursor))return Refuse("new_cursor");
            if(!ReferenceEquals(basis,_scopedEstimateFinancial)||!ReferenceEquals(shown.IdentityCells,_scopedEstimateIdentity))return Refuse("new_basis");
            if(!ReferenceEquals(items,EstimateGrid.ItemsSource)||!DeferredWriterRowCurrent(tail.Burst,row))return Refuse("new_items");
            if(!reservation.MatchesRebase(basis.Original,doc,row.Source,prior) ||
                !reservation.MatchesFixedOnlyRebase(basis.Original,doc,row.Source,basis.LinkedPriceSeries))return Refuse("rebase");
            return true;
        }
        if(!Current()||_scopedWritePending||_reloadCancellation is not null||_refreshing)
        {
            if(_scopedWritePending||_reloadCancellation is not null||_refreshing)Refuse("reload_not_released");
            _deferredFinancialReadback=null;
            foreach(var entry in tail.Ordered())RejectDeferredFinancial(entry,"Отложенная цена не перенесена: публикация предыдущей правки изменилась ("+refusal+").");
            RejectReturnedTerminalNote(tail,"Terminal note lost preceding numeric publication.");
            return;
        }
        StartupTrace.Mark("deferred_finish_verified");
        // Synchronous transfer of ownership to the ONE existing full-graph
        // writer. All its standard idle/owner/prepare/queue/receipt and Undo
        // checks still execute; the old tail cannot be submitted twice.
        var retained=ReferenceEquals(tail.Row,row)&&tail.PriceToken is {} priceToken&&row!.OwnsPendingNumericEdit(reservation.Offer.Field,priceToken)?priceToken:null;
        if(retained is null&&tail.PriceToken is {} oldToken)
            tail.Row.CompletePendingNumericEdit(reservation.Offer.Field,oldToken,PendingCellOutcome.Rejected);
        _deferredFinancialReadback=null;
        if(reservation.Offer.FixedRootOnly)
        {
            // The new native linked-price series and its ordinary FIFO own B,
            // not a standalone full graph command or a synthetic A+B receipt.
            if(!QueueCompanyRow(row!,row!.Id,row.Source.Name,reservation.Input,basis,null,
                linkedPrice:basis!.LinkedPriceSeries,financialEditorCurrent:Current,
                deferredSale:(reservation,tail.Recovery,retained)))
                RejectDeferredFinancial(tail,"Отложенная цена не получила подтверждённый новый редактор.");
            return;
        }
        _ = DrainDeferredFinancialAsync(tail.Ordered().ToArray(),Current);
    }
    private async Task DrainDeferredFinancialAsync(DeferredFinancialTail[] entries,Func<bool> firstOwner)
    {
        var drain=new DeferredFinancialDrain(entries);
        _deferredFinancialDrain=drain;
        int dispatched=-1;
        try
        {
            for(var i=0;i<drain.Entries.Count;i++)
            {
                drain.Next=i;
                var entry=drain.Active;var reservation=entry.Reservation;
                var field=entry.Field;
                var basis=_scopedEstimateFinancial;var doc=_estimate;var cursor=_scopedCursor;
                var items=EstimateGrid.ItemsSource;var visit=_scopedEstimateVisit;
                var row=RowViewIndex.ByPositionId.GetValueOrDefault(entry.Source.Id);
                drain.Before=basis;drain.BeforeIdentity=_scopedEstimateIdentity;drain.Captured=null;drain.Published=null;
                drain.PriorOperation=_scopedUndo.Count==0?null:_scopedUndo[^1].Command.Intent.OperationId;
                bool Current()=>ReferenceEquals(_deferredFinancialDrain,drain)&&ReferenceEquals(drain.Active,entry)&&
                    !_detached&&IsLoaded&&IsVisible&&IsEnabled&&DeferredWriterParentCurrent(entry.Burst)&&
                    DeferredDrainMayShareEditor(drain,reservation)&&PhysicalRootMoneyView&&!_reloadAfterAttach&&
                    !_serverConflict&&_saveError is null&&_scopedUnresolved is null&&_scopedConfirmedReadback is null&&
                    _scopedCellBurst is null&&_scopedQueue?.Blocked!=true&&
                    (_scopedWritePending?ScopedIdentityHandoffReady():Volatile.Read(ref _pendingWrites)==0&&
                        ScopedQueuePending==0&&!_saveAwaitingReadback&&!_refreshing&&_reloadCancellation is null)&&
                    entry.Session==_scopedSession&&entry.Burst.Nonce==_scopedReadNonce&&entry.Burst.Connection==_sqlConnectionString&&
                    DeferredWriterVisitCurrent(entry.Burst,visit)&&basis is not null&&doc is not null&&cursor is {IsPartial:false}&&row is not null&&
                    ReferenceEquals(basis,_scopedEstimateFinancial)&&ReferenceEquals(doc,_estimate)&&
                    ReferenceEquals(cursor,_scopedCursor)&&ReferenceEquals(cursor,_scopedIdentityCursor)&&
                    ReferenceEquals(items,EstimateGrid.ItemsSource)&&DeferredWriterRowCurrent(entry.Burst,row)&&
                    (entry.Quantity is {} qty?drain.BeforeIdentity is {} identity&&ReferenceEquals(identity,_scopedEstimateIdentity)&&qty.Unchanged(basis,identity,doc,row.Source):
                        reservation.MatchesUnchangedTarget(basis.Original,doc,row.Source))&&(i!=0||firstOwner());
                if(!Current())
                {
                    if(entry.Quantity is not null)StartupTrace.Mark("deferred_qty_drain_owner_refused");
                    foreach(var unsent in drain.Entries.Skip(i))RejectDeferredFinancial(unsent,"Отложенная правка потеряла подтверждённый контекст; не отправлена.");
                    return;
                }
                var token=ReferenceEquals(entry.Row,row)&&entry.PriceToken is {} pending&&row!.OwnsPendingNumericEdit(field,pending)?pending:null;
                if(token is null&&entry.PriceToken is {} obsolete)entry.Row.CompletePendingNumericEdit(field,obsolete,PendingCellOutcome.Rejected);
                // The normal writer still performs its editor-owner, prepare,
                // queue, native journal, exact readback and history checks.
                dispatched=i;
                if(entry.Quantity is not null)
                    await SubmitDeferredLinkedQuantityAsync(entry,row!,basis!,drain.BeforeIdentity!,doc!,Current,token);
                else await SubmitFinancialInputAsync(row!,field,reservation!.Input,[row!.Id],Current,ordinaryGroup:false,
                    deferred:reservation,preparedRecovery:entry.Recovery,deferredPriceEdit:token);
                await WaitForDeferredOwnedReadbackAsync(drain,basis,entry);
                var after=_scopedEstimateFinancial;
                if(_serverConflict||_saveError is not null||_scopedUnresolved is not null||_scopedConfirmedReadback is not null||
                    _saveAwaitingReadback||_scopedUndo.Count==0||after is null||cursor is null||
                    _scopedCursor is not {IsPartial:false} published||!published.IsCompletedContinuationOf(cursor)||
                    !ReferenceEquals(after.Cursor,published)||_publishedEstimateRevision!=_serverRevision||
                    _scopedUndo[^1].Command.Intent.OperationId==drain.PriorOperation||
                    !entry.MatchesReceipt(basis!,drain.BeforeIdentity,_scopedUndo[^1].Command,_scopedUndo[^1].Result.Receipt!,entry.Session)||
                    !SqlWriteReceipt.IsConfirmed(entry.Session,_scopedUndo[^1].Command.Intent,_scopedUndo[^1].Result)||
                    !(DeferredDrainPublishedCurrent(drain,after)||entry.MatchesReadback(basis!,after,_scopedUndo[^1].Command)))
                {
                    // The active writer owns its own recovery/unknown status.
                    // Only the never-dispatched followers are definite unsent.
                    foreach(var unsent in drain.Entries.Skip(i+1))RejectDeferredFinancial(unsent,"Предыдущая правка не подтверждена; отложенная не отправлена.");
                    return;
                }
                StartupTrace.Mark("deferred_literal_native_published");
            }
            StageReturnedTerminalNote(drain);
        }
        catch(Exception ex)
        {
            foreach(var unsent in drain.Entries.Skip(dispatched+1))RejectDeferredFinancial(unsent,ex.Message);
            System.Diagnostics.Trace.WriteLine(ex);
        }
        finally
        {
            RejectReturnedTerminalNote(drain.Origin,"Terminal note not sent after numeric drain ended without exact publication.");
            if(ReferenceEquals(_deferredFinancialDrain,drain))_deferredFinancialDrain=null;
            if(_returnedTerminalNoteHandoff is {} terminal&&ReferenceEquals(terminal.Drain,drain))_=DrainReturnedTerminalNoteAsync(terminal);
            UpdateUndoButtons();
            if(!HasScopedCloseBarrier&&!_serverConflict&&_saveError is null)DetachSaveCloseGuard();
            ScheduleCellRecoveryReport();
            CompleteDeferredLinkedNavigation();
        }
    }
}
