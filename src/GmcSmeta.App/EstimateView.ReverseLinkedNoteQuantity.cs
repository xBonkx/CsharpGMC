using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One ordinary addressed KP note followed by one distinct copied root literal.
    // A note is not a financial graph cell; its native receipt is a separate proof.
    private sealed record ReverseNoteQtyTail(DeferredFinancialTail Entry,SqlEstimateIdentityOriginal Identity,
        ScopedCellInput Anchor,SqlNoteWriteBaseline Note,long AnchorCopy,IReadOnlySet<string> Kinds);
    private sealed record ReverseNoteQtyNative(ReverseNoteQtyTail Tail,SqlWriteReceipt Receipt,
        ScopedFinancialBasis Basis,SqlEstimateIdentityOriginal Identity,EstimateDocument Document);
    private sealed record ReverseNoteQtyHandoff(ReverseNoteQtyNative Native,EstimateLoad Loaded,long Request)
    {
        internal bool Published {get;set;}
        internal bool Dispatching {get;set;}
    }
    private ReverseNoteQtyHandoff? _reverseNoteQtyReadback;
    private bool ReverseNoteQtyPending=>_scopedCellBurst?.ReverseNoteQty is not null||_reverseNoteQtyReadback is not null;
    private bool OwnsReverseNoteQtyDispatch(DeferredLinkedQuantityReservation? reservation)=>
        reservation is not null&&_reverseNoteQtyReadback is {Published:true,Dispatching:true} h&&
        ReferenceEquals(h.Native.Tail.Entry.Quantity,reservation);

    private bool TryReverseNoteQty(EditableEstimateRow row,out ScopedCellBurst? burst,out ScopedFinancialBasis? basis,
        out SqlEstimateIdentityOriginal? identity,out ScopedCellInput? anchor,out SqlNoteWriteBaseline? note,out long anchorCopy,out long copy)
    {
        burst=null;basis=null;identity=null;anchor=null;note=null;anchorCopy=copy=0;
        if(DeferredFinancialPending||_deferredLinkedNavigation is not null||LinkedSummaryWorkPending||
            _scopedCellBurst is not {Running:true,CompanyRows:{Count:1} roots,AddressedPurchaseLane:true,Accepted:[var prior],
                LinkedQuantities:null,DeferredFinancial:null,DeferredLinkedNote:null,ReverseNoteQty:null,DeferredLinkedNoteTransfer:null,
                CostTabOwner:null,StageSnapshot:null,Arrival:null,GroupLane:null,PurchasePair:null,FinancialRootBasis:null,
                CrossNotesJoined:false,LinkedPriceSeries:null,ReadbackFailure:null} active||
            _scopedEstimateFinancial is not {LinkedQuantities:{} series} parent||_scopedEstimateIdentity is not {} original||
            _estimate is not {} document||_scopedFeedKinds is not {} kinds||!kinds.Contains(SqlSchema32NoteCommand.CommandKind)||
            !ReferenceEquals(active.Document,document)||!ReferenceEquals(active.Cursor,parent.Cursor)||!ScopedCellBurstCurrent(active)||
            !DeferredFinancialViewCurrent(row,"qty",parent,document)||!NeedsIdentityQuantity(row.Id)||
            prior.Id!=roots.Single()||prior.Field!="note"||prior.Completion.IsCompleted||prior.ConfirmedReceipt is not null||
            prior.Command.Adapter is not SqlSchema32NoteCommand writer||AddressedInputTarget(parent,prior.Command)!=prior.Id||
            !ReferenceEquals(prior.Command.Intent,writer.Intent)||!ScopedQueueIntentCurrent(prior.Command,active.Connection,active.Nonce,active.Cursor.ProtocolEpoch)||
            _scopedCells?.Notes.TryGetValue(prior.Id,out var priorNote)!=true||!AddressedNoteNative(parent,prior.Id,priorNote)||
            parent.Original.Graph.CachedLinkedTopology is not {} topology||topology.Incoming(prior.Id) is not [var priorCopy]||
            topology.Incoming(row.Id) is not [var child]||new[]{prior.Id,priorCopy,row.Id,child}.Distinct().Count()!=4||
            !series.HasRestCopy(row.Id)||!series.CanReserve(original,parent.Original,document,parent.Cursor,row.Source))return false;
        burst=active;basis=parent;identity=original;anchor=prior;note=priorNote;anchorCopy=priorCopy;copy=child;return true;
    }
    private bool ReverseNoteQtyEditorReady(EditableEstimateRow row)=>TryReverseNoteQty(row,out _,out _,out _,out _,out _,out _,out _);
    private bool ReserveReverseNoteQty(EditableEstimateRow row,string input,Func<bool>? editorCurrent,Action? editorAccepted)
    {
        if(!TryReverseNoteQty(row,out var burst,out var parent,out var identity,out var anchor,out var note,out long anchorCopy,out long copy)||
            editorCurrent?.Invoke()==false||_estimate is not {} document||parent!.LinkedQuantities is not {} series||
            !series.TryLiteral(identity!,parent.Original,document,parent.Cursor,row.Source,input,out var change)||
            !series.HasDisplayOperands(row.Source,change)||parent.Original.Graph.CaptureDeferredPositionPair(row.Id,copy) is not {} raw)return false;
        var reservation=new DeferredLinkedQuantityReservation(parent,identity!,row.Source,copy,anchor!.Id,input,change,raw);
        var entry=new DeferredFinancialTail(burst!,parent,null,row,EstimateGrid.ItemsSource,_scopedEstimateVisit,_scopedSession,
            _cellRecovery.Begin([row.Id],"qty",input,row.Source.Name),reservation);
        var tail=new ReverseNoteQtyTail(entry,identity!,anchor,note!,anchorCopy,_scopedFeedKinds!.ToHashSet());
        burst!.ReverseNoteQty=tail;
        bool Current()=>ReferenceEquals(burst,_scopedCellBurst)&&ReferenceEquals(burst.ReverseNoteQty,tail)&&burst.Running&&
            ScopedCellBurstCurrent(burst)&&ReferenceEquals(parent,_scopedEstimateFinancial)&&ReferenceEquals(identity,_scopedEstimateIdentity)&&
            ReferenceEquals(document,_estimate)&&DeferredFinancialViewCurrent(row,"qty",parent,document)&&
            ReferenceEquals(entry.Items,EstimateGrid.ItemsSource)&&entry.Visit==_scopedEstimateVisit&&entry.Session==_scopedSession&&
            ReferenceEquals(entry.Source,row.Source)&&editorCurrent?.Invoke()!=false;
        try
        {
            if(!Current())throw new SqlWriteDependencyException("Deferred quantity after note lost opening owner.");
            entry.Preview=BeginScopedPricePreview(row,"qty",input,nativeChange:change,capturePriceEdit:edit=>entry.PriceToken=edit);
            if(entry.Preview is null||entry.PriceToken is not {} paint||!row.OwnsPendingNumericEdit("qty",paint)||!Current())
                throw new SqlWriteDependencyException("Deferred quantity after note lost opening preview.");
            try{editorAccepted?.Invoke();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
            StartupTrace.Mark("ui_input_reverse_note_qty");return true;
        }
        catch(Exception ex){burst.ReverseNoteQty=null;RejectDeferredFinancial(entry,ex.Message);return false;}
    }
    private void RejectReverseNoteQtyTail(ScopedCellBurst burst,string error)
    {
        if(burst.ReverseNoteQty is not {} tail)return;
        burst.ReverseNoteQty=null;RejectDeferredFinancial(tail.Entry,error);
    }

    // Called on dispatcher before the actual complete Snapshot. Only an own
    // settled A can require a new positive native quantity series; no fake seal.
    private ReverseNoteQtyTail? CaptureReverseNoteQtyOpening(ScopedFinancialBasis? parent,SqlEstimateIdentityOriginal? identity,
        SqlWriteFeedCursor? floor,CellReadback? sparse)
    {
        if(_scopedCellBurst is not {Running:false,ReverseNoteQty:{} tail} burst||burst.Accepted is not [var prior]||
            !ReferenceEquals(prior,tail.Anchor)||!ReferenceEquals(parent,tail.Entry.Basis)||!ReferenceEquals(identity,tail.Identity)||
            !ReferenceEquals(floor,burst.Cursor)||!ReferenceEquals(floor,parent?.Cursor)||
            tail.Entry.Session!=_scopedSession||!ExactAddressedInputPrefix(burst)||!OwnAddressedInput(burst,parent!,prior)||
            prior.ConfirmedReceipt is not {} receipt||sparse?.Writes is not [(var adapter,var own)]||
            !ReferenceEquals(adapter,prior.Command.Adapter)||!ReferenceEquals(own,receipt)||
            _scopedFeedKinds is not {} kinds||!kinds.SetEquals(tail.Kinds))return null;
        return tail;
    }
    private static ReverseNoteQtyNative? ConfirmReverseNoteQtyNative(ReverseNoteQtyTail? tail,SqlConnection conn,SqlTransaction tx,
        SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,ScopedFinancialBasis? basis,SqlEstimateIdentityOriginal? identity,
        EstimateDocument document,ScopedCells? cells,CancellationToken token)
    {
        if(tail is null)return null;
        try{return ConfirmReverseNoteQtyNativeCore(tail,conn,tx,checkpoint,basis,identity,document,cells,token);}
        catch(Exception ex) when(ex is SqlWriteDependencyException or SqlException or System.IO.InvalidDataException or ArgumentException or FormatException or OverflowException)
        {StartupTrace.Mark("reverse_note_qty_native_full_refused");return null;}
    }
    private static ReverseNoteQtyNative? ConfirmReverseNoteQtyNativeCore(ReverseNoteQtyTail tail,SqlConnection conn,SqlTransaction tx,
        SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,ScopedFinancialBasis? basis,SqlEstimateIdentityOriginal? identity,
        EstimateDocument document,ScopedCells? cells,CancellationToken token)
    {
        if(basis?.LinkedQuantities is not {FromOwnReadback:false} series||identity is null||
            tail.Anchor.ConfirmedReceipt is not {} receipt||tail.Anchor.Command.Adapter is not SqlSchema32NoteCommand writer||
            checkpoint.HistoryLost||!checkpoint.EnabledKinds.SetEquals(tail.Kinds)||!checkpoint.IsLinkedReadIn(tx)||
            !ReferenceEquals(checkpoint.Cursor,basis.Cursor)||!basis.Original.IsLinkedReadIn(tx)||
            basis.Original.Identity!=tail.Entry.Basis.Original.Identity||identity.Owner!=tail.Identity.Owner||
            !SqlLinkedFinancialGraph.Same(basis.Original.Graph,tail.Entry.Basis.Original.Graph)||
            cells?.Notes.GetValueOrDefault(tail.Anchor.Id) is not {} actual||!AddressedNoteNative(basis,tail.Anchor.Id,actual)||
            !SqlPlainPositionRead.SameIdentity(actual,tail.Note)||!writer.MatchesEstimateTextReadback(receipt,actual)||
            basis.Original.Graph.CachedLinkedTopology is not {} topology||topology.Incoming(tail.Anchor.Id) is not [var copy]||copy!=tail.AnchorCopy||
            (uint)tail.Entry.Source.SortKey>=document.Rows.Count||
            tail.Entry.Quantity is not {} quantity||!series.HasRestCopy(quantity.Source.Id)||
            !quantity.Unchanged(basis,identity,document,document.Rows[quantity.Source.SortKey]))return null;
        var floor=tail.Entry.Basis.Cursor;
        var page=checkpoint.Window is {} window&&window.HasValidContinuationFrom(floor)?window:SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,floor,token:token);
        if(!page.Cursor.IsSameCompletedCheckpoint(basis.Cursor)||!page.ProvesCellWrites(floor,[receipt],exactFifo:true))return null;
        StartupTrace.Mark("reverse_note_qty_native_full_exact");return new(tail,receipt,basis,identity,document);
    }
    private void StageReverseNoteQtyReadback(EstimateLoad loaded,bool continuation,long request)
    {
        if(_scopedCellBurst is not {} burst||burst.ReverseNoteQty is not {} tail)return;
        var entry=tail.Entry;
        if(!continuation||burst.Running||_reverseNoteQtyReadback is not null||_serverConflict||_saveError is not null||_scopedUnresolved is not null||
            _detached||entry.Session!=_scopedSession||entry.Visit!=_scopedEstimateVisit||_visibleEstimateMode!="estimate"||
            !ReferenceEquals(entry.Basis,_scopedEstimateFinancial)||!ReferenceEquals(tail.Identity,_scopedEstimateIdentity)||
            !ReferenceEquals(burst.Cursor,_scopedCursor)||!ReferenceEquals(burst.Document,_estimate)||!ReferenceEquals(entry.Items,EstimateGrid.ItemsSource)||
            !ReferenceEquals(entry.Row.Source,entry.Source)||!ReferenceEquals(RowViewIndex.ByPositionId.GetValueOrDefault(entry.Row.Id),entry.Row)||
            entry.PriceToken is not {} paint||!entry.Row.OwnsPendingNumericEdit("qty",paint)||
            burst.Accepted is not [var prior]||!ReferenceEquals(prior,tail.Anchor)||!OwnAddressedInput(burst,entry.Basis,prior)||
            loaded.ReverseNoteQtyNative is not {} proof||!ReferenceEquals(proof.Tail,tail)||!ReferenceEquals(proof.Receipt,prior.ConfirmedReceipt)||
            !ReferenceEquals(proof.Basis,loaded.Financial)||!ReferenceEquals(proof.Identity,loaded.IdentityCells)||!ReferenceEquals(proof.Document,loaded.Estimate)||
            !ReferenceEquals(loaded.ScopedCursor,proof.Basis.Cursor)||!proof.Basis.Cursor.IsCompletedContinuationOf(burst.Cursor))
        {RejectReverseNoteQtyTail(burst,"Deferred quantity lost its exact preceding note publication.");return;}
        burst.ReverseNoteQty=null;_reverseNoteQtyReadback=new(proof,loaded,request);
    }
    private IReadOnlyDictionary<int,EstimateRowViewIndex.RetainedPriceOverlay>? CaptureReverseNoteQtyOverlay(EstimateDocument document,EstimateLoad read,long request)
    {
        if(_reverseNoteQtyReadback is not {Dispatching:false} handoff||handoff.Request!=request||!ReferenceEquals(handoff.Loaded,read))return null;
        var entry=handoff.Native.Tail.Entry;var index=entry.Source.SortKey;
        if((uint)index>=document.Rows.Count||entry.PriceToken is not {} token||!entry.Row.OwnsPendingNumericEdit("qty",token)||
            entry.Quantity?.Unchanged(handoff.Native.Basis,handoff.Native.Identity,document,document.Rows[index])!=true)return null;
        return new Dictionary<int,EstimateRowViewIndex.RetainedPriceOverlay>{{index,new(entry.Row,document.Rows[index],token,"qty")}};
    }
    private void MarkReverseNoteQtyPublished(EstimateLoad loaded,long request)
    {
        if(_reverseNoteQtyReadback is {Dispatching:false} h&&h.Request==request&&ReferenceEquals(h.Loaded,loaded)&&
            ReferenceEquals(loaded.Estimate,_estimate)&&ReferenceEquals(loaded.ScopedCursor,_scopedCursor)&&
            ReferenceEquals(loaded.Financial,_scopedEstimateFinancial)&&!_serverConflict&&_saveError is null&&
            !_saveAwaitingReadback&&!_estimateReadbackPublicationPending&&_publishedEstimateRevision==_serverRevision)h.Published=true;
    }
    private void FinishReverseNoteQtyReadback(long request,CancellationToken token)
    {
        if(_reverseNoteQtyReadback is {Dispatching:false} h&&h.Request==request)_=DrainReverseNoteQtyAsync(h,token);
        else if(token.IsCancellationRequested&&_reloadGate.IsLatest(request)&&_scopedCellBurst is {Running:false} canceled)
            RejectReverseNoteQtyTail(canceled,"Deferred quantity not sent after canceled note publication.");
    }
    private async Task DrainReverseNoteQtyAsync(ReverseNoteQtyHandoff h,CancellationToken token)
    {
        var native=h.Native;var entry=native.Tail.Entry;var reservation=entry.Quantity!;
        var basis=native.Basis;var identity=native.Identity;var doc=native.Document;var cursor=basis.Cursor;
        var row=RowViewIndex.ByPositionId.GetValueOrDefault(entry.Source.Id);var items=EstimateGrid.ItemsSource;var source=row?.Source;
        long visit=_scopedEstimateVisit;
        bool SameHandoffView()=>ReferenceEquals(_reverseNoteQtyReadback,h)&&!_detached&&entry.Session==_scopedSession&&
            entry.Burst.Nonce==_scopedReadNonce&&entry.Burst.Connection==_sqlConnectionString&&visit==_scopedEstimateVisit&&
            _contractId==basis.Original.Identity.ContractId&&_objectId==basis.Original.Identity.ObjectId;
        bool Owner()=>SameHandoffView()&&h.Published&&!token.IsCancellationRequested&&_reloadGate.IsLatest(h.Request)&&
            IsLoaded&&IsVisible&&IsEnabled&&_visibleEstimateMode=="estimate"&&EstimateTablePanel.IsVisible&&
            _scopedFeedKinds is {} enabled&&enabled.SetEquals(native.Tail.Kinds)&&
            !_estimateProjectionPublishing&&!_estimateReadbackPublicationPending&&!_reloadAfterAttach&&!_saveAwaitingReadback&&
            _publishedEstimateRevision==_serverRevision&&
            ReferenceEquals(doc,_estimate)&&ReferenceEquals(cursor,_scopedCursor)&&ReferenceEquals(cursor,_scopedIdentityCursor)&&
            ReferenceEquals(basis,_scopedEstimateFinancial)&&ReferenceEquals(identity,_scopedEstimateIdentity)&&
            ReferenceEquals(items,EstimateGrid.ItemsSource)&&row is not null&&ReferenceEquals(row.Source,source)&&
            ReferenceEquals(RowViewIndex.ByPositionId.GetValueOrDefault(entry.Source.Id),row)&&!HasActiveEstimateEdit()&&
            !_serverConflict&&_saveError is null&&_scopedUnresolved is null&&_scopedQueue?.Blocked!=true;
        bool Current()=>Owner()&&_scopedCellBurst is null&&!_scopedWritePending&&Volatile.Read(ref _pendingWrites)==0&&ScopedQueuePending==0&&
            !_saveAwaitingReadback&&!_refreshing&&_reloadCancellation is null&&_scopedUndo.Count>0&&
            ReferenceEquals(_scopedUndo[^1].Command,native.Tail.Anchor.Command)&&ReferenceEquals(_scopedUndo[^1].Result.Receipt,native.Receipt)&&
            SqlWriteReceipt.IsConfirmed(_scopedSession,native.Tail.Anchor.Command.Intent,_scopedUndo[^1].Result);
        Action<PendingCellOutcome>? preview=null;
        bool handed=false;
        try
        {
            if(!Current()||!reservation.Unchanged(basis,identity,doc,row!.Source))throw new SqlWriteDependencyException("Deferred quantity after note lost fresh native owner.");
            var prepared=await Task.Run(()=>
            {
                var writer=basis.LinkedQuantities!.Prepare(identity,basis.Original,doc,cursor,source!,reservation.Input,Guid.NewGuid(),entry.Session);
                return SqlWriteExecutor.Prepare(writer.Intent,writer);
            });
            if(!Current()||!reservation.MatchesPrepared(basis,identity,prepared))throw new SqlWriteDependencyException("Deferred quantity after note lost exact adapter.");
            preview=entry.PriceToken is {} paint&&ReferenceEquals(row,entry.Row)&&row!.OwnsPendingNumericEdit("qty",paint)
                ? outcome=>row.CompletePendingNumericEdit("qty",paint,outcome):BeginScopedPricePreview(row!,"qty",reservation.Input,nativeChange:reservation.Change);
            if(preview is null||!Current())throw new SqlWriteDependencyException("Deferred quantity after note lost preview.");
            h.Dispatching=true;
            handed=true;
            // Same existing writer, exact reservation, existing recovery id; no second attempt.
            await SubmitScopedCellAsync(prepared,[row!.Id],source!.Name,"qty",reservation.Input,Owner,preview,
                preparedRecovery:entry.Recovery,deferredQuantityOwner:reservation);
            if(_scopedUndo.Count>0&&ReferenceEquals(_scopedUndo[^1].Command,prepared)&&
                _scopedUndo[^1].Result.Receipt is {} own&&SqlWriteReceipt.IsConfirmed(entry.Session,prepared.Intent,_scopedUndo[^1].Result)&&
                reservation.MatchesReceipt(basis,identity,prepared,own,entry.Session)&&_scopedEstimateFinancial is {} after&&
                reservation.MatchesReadback(basis,after)&&!_saveAwaitingReadback&&!_serverConflict&&_saveError is null)
                StartupTrace.Mark("reverse_note_qty_confirmed_exact");
            else StartupTrace.Mark("reverse_note_qty_dispatch_returned_without_exact_readback");
        }
        catch(Exception ex)
        {
            if(!handed){NotifyPendingCellOutcome(preview,PendingCellOutcome.Rejected);RejectDeferredFinancial(entry,ex.Message);}
            else
            {
                // The ordinary submitted writer owns reconciliation. Only the exact still-mounted
                // handoff may acquire a conflict barrier here; never fence a displaced owner.
                _cellRecovery.RecordFailure(entry.Recovery,true,ex.Message);
                if(SameHandoffView())
                {
                    _serverConflict=true;_saveError??="Deferred quantity outcome requires reconciliation.";
                    ScheduleCellRecoveryReport();
                }
            }
        }
        finally
        {
            if(ReferenceEquals(_reverseNoteQtyReadback,h))_reverseNoteQtyReadback=null;
            if(!HasUnsettledCacheWrites)DetachSaveCloseGuard();
            if(!_detached&&IsLoaded){UpdateUndoButtons();System.Windows.Input.CommandManager.InvalidateRequerySuggested();}
        }
    }
}
