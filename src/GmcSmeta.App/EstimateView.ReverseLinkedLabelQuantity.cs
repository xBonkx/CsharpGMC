using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One ordinary meaningful KP name followed by one distinct copied root literal.
    // Native generated catalog identity must precede the fresh copied quantity writer.
    private sealed record ReverseLabelQtyTail(DeferredFinancialTail Entry,SqlEstimateIdentityOriginal Identity,
        ScopedCellInput Anchor,SqlWriteChange Label,long AnchorCopy,IReadOnlySet<string> Kinds);
    private sealed record ReverseLabelQtyNative(ReverseLabelQtyTail Tail,SqlWriteReceipt Receipt,
        ScopedFinancialBasis Basis,SqlEstimateIdentityOriginal Identity,EstimateDocument Document);
    private sealed record ReverseLabelQtyHandoff(ReverseLabelQtyNative Native,EstimateLoad Loaded,long Request)
    {
        internal bool Published {get;set;}
        internal bool Dispatching {get;set;}
    }
    private ReverseLabelQtyHandoff? _reverseLabelQtyReadback;
    private bool ReverseLabelQtyPending=>_scopedCellBurst?.ReverseLabelQty is not null||_reverseLabelQtyReadback is not null;
    private bool OwnsReverseLabelQtyDispatch(DeferredLinkedQuantityReservation? reservation)=>
        reservation is not null&&_reverseLabelQtyReadback is {Published:true,Dispatching:true} h&&
        ReferenceEquals(h.Native.Tail.Entry.Quantity,reservation);

    private bool TryReverseLabelQty(EditableEstimateRow row,out ScopedCellBurst? burst,out ScopedFinancialBasis? basis,
        out SqlEstimateIdentityOriginal? identity,out ScopedCellInput? anchor,out SqlWriteChange? label,out long anchorCopy,out long copy)
    {
        burst=null;basis=null;identity=null;anchor=null;label=null;anchorCopy=copy=0;
        if(DeferredFinancialPending||_deferredLinkedNavigation is not null||LinkedSummaryWorkPending||
            _scopedCellBurst is not {Running:true,CompanyRows:null,AddressedPurchaseLane:false,Accepted:[var prior],
                LinkedQuantities:null,DeferredFinancial:null,DeferredLinkedNote:null,ReverseNoteQty:null,ReverseLabelQty:null,DeferredLinkedLabel:null,DeferredLinkedNoteTransfer:null,
                CostTabOwner:null,StageSnapshot:null,Arrival:null,GroupLane:null,PurchasePair:null,FinancialRootBasis:null,
                CrossNotesJoined:false,LinkedPriceSeries:null,ReadbackFailure:null} active||
            _scopedEstimateFinancial is not {LinkedQuantities:{} series} parent||_scopedEstimateIdentity is not {} original||
            _estimate is not {} document||_scopedFeedKinds is not {} kinds||!kinds.Contains(SqlSchema32NoteCommand.CommandKind)||
            !ReferenceEquals(active.Document,document)||!ReferenceEquals(active.Cursor,parent.Cursor)||!ScopedCellBurstCurrent(active)||
            !ReferenceEquals(_scopedIdentityCursor,parent.Cursor)||!FinancialBasisCurrent(parent,_scopedCursor)||
            !DeferredFinancialViewCurrent(row,"qty",parent,document)||!NeedsIdentityQuantity(row.Id)||
            prior.Field!="name"||prior.Completion.IsCompleted||prior.ConfirmedReceipt is not null||
            prior.Command.Adapter is not SqlEstimateIdentityCommand {IsCostTabRootText:false} writer||
            !ReferenceEquals(prior.Command.Intent,writer.Intent)||!writer.MatchesOrdinaryTextQueueOriginal(original,prior.Id,"name")||
            !OrdinaryIdentityTextPrefix(active,row.Id)||!ScopedQueueIntentCurrent(prior.Command,active.Connection,active.Nonce,active.Cursor.ProtocolEpoch)||
            !original.Rows.TryGetValue(prior.Id,out var priorRow)||prior.Command.Intent.Changes is not [var delta]||
            !SqlEstimateIdentityCommand.TryLinkedExistingKeyText(priorRow,"name",delta.Desired.Value as string??"",out var exact)||exact!=delta||
            parent.Original.Graph.CachedLinkedTopology is not {} topology||topology.Incoming(prior.Id) is not [var priorCopy]||
            topology.Incoming(row.Id) is not [var child]||new[]{prior.Id,priorCopy,row.Id,child}.Distinct().Count()!=4||
            !series.HasRestCopy(prior.Id)||!series.HasRestCopy(row.Id)||
            RowViewIndex.ByPositionId.GetValueOrDefault((int)prior.Id) is not {} priorDisplay||priorDisplay.Source.Id!=prior.Id||
            !series.CanReserve(original,parent.Original,document,parent.Cursor,priorDisplay.Source)||!series.CanReserve(original,parent.Original,document,parent.Cursor,row.Source))return false;
        burst=active;basis=parent;identity=original;anchor=prior;label=delta;anchorCopy=priorCopy;copy=child;return true;
    }
    private bool ReverseLabelQtyEditorReady(EditableEstimateRow row)=>TryReverseLabelQty(row,out _,out _,out _,out _,out _,out _,out _);
    private bool ReserveReverseLabelQty(EditableEstimateRow row,string input,Func<bool>? editorCurrent,Action? editorAccepted)
    {
        if(!TryReverseLabelQty(row,out var burst,out var parent,out var identity,out var anchor,out var label,out long anchorCopy,out long copy)||
            editorCurrent?.Invoke()==false||_estimate is not {} document||parent!.LinkedQuantities is not {} series||
            !series.TryLiteral(identity!,parent.Original,document,parent.Cursor,row.Source,input,out var change)||
            !series.HasDisplayOperands(row.Source,change)||parent.Original.Graph.CaptureDeferredPositionPair(row.Id,copy) is not {} raw)return false;
        var reservation=new DeferredLinkedQuantityReservation(parent,identity!,row.Source,copy,anchor!.Id,input,change,raw);
        var entry=new DeferredFinancialTail(burst!,parent,null,row,EstimateGrid.ItemsSource,_scopedEstimateVisit,_scopedSession,
            _cellRecovery.Begin([row.Id],"qty",input,row.Source.Name),reservation);
        var tail=new ReverseLabelQtyTail(entry,identity!,anchor,label!,anchorCopy,_scopedFeedKinds!.ToHashSet());
        burst!.ReverseLabelQty=tail;
        bool Current()=>ReferenceEquals(burst,_scopedCellBurst)&&ReferenceEquals(burst.ReverseLabelQty,tail)&&burst.Running&&
            ScopedCellBurstCurrent(burst)&&ReferenceEquals(parent,_scopedEstimateFinancial)&&ReferenceEquals(identity,_scopedEstimateIdentity)&&
            ReferenceEquals(document,_estimate)&&DeferredFinancialViewCurrent(row,"qty",parent,document)&&
            ReferenceEquals(entry.Items,EstimateGrid.ItemsSource)&&entry.Visit==_scopedEstimateVisit&&entry.Session==_scopedSession&&
            ReferenceEquals(entry.Source,row.Source)&&editorCurrent?.Invoke()!=false;
        try
        {
            if(!Current())throw new SqlWriteDependencyException("Deferred quantity after name lost opening owner.");
            entry.Preview=BeginScopedPricePreview(row,"qty",input,nativeChange:change,capturePriceEdit:edit=>entry.PriceToken=edit);
            if(entry.Preview is null||entry.PriceToken is not {} paint||!row.OwnsPendingNumericEdit("qty",paint)||!Current())
                throw new SqlWriteDependencyException("Deferred quantity after name lost opening preview.");
            try{editorAccepted?.Invoke();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
            StartupTrace.Mark("ui_input_reverse_label_qty");return true;
        }
        catch(Exception ex){burst.ReverseLabelQty=null;RejectDeferredFinancial(entry,ex.Message);return false;}
    }
    private void RejectReverseLabelQtyTail(ScopedCellBurst burst,string error)
    {
        if(burst.ReverseLabelQty is not {} tail)return;
        burst.ReverseLabelQty=null;RejectDeferredFinancial(tail.Entry,error);
    }

    // Called on dispatcher before the actual complete Snapshot. Only an own
    // settled A can require a new positive native quantity series; no fake seal.
    private ReverseLabelQtyTail? CaptureReverseLabelQtyOpening(ScopedFinancialBasis? parent,SqlEstimateIdentityOriginal? identity,
        SqlWriteFeedCursor? floor,CellReadback? sparse)
    {
        if(_scopedCellBurst?.ReverseLabelQty is not {} tail)return null;
        // Ordinary identity text deliberately has no CellReadback sparse packet.
        // Retain only the exact existing one-receipt collector and require full native read.
        if(_scopedCellBurst is not {Running:false} burst||burst.Accepted is not [var prior]||
            !ReferenceEquals(prior,tail.Anchor)||!ReferenceEquals(parent,tail.Entry.Basis)||!ReferenceEquals(identity,tail.Identity)||
            !ReferenceEquals(floor,burst.Cursor)||!ReferenceEquals(floor,parent?.Cursor)||
            tail.Entry.Session!=_scopedSession||!OrdinaryIdentityTextPrefix(burst)||!OwnCellReceipt(burst,prior)||
            prior.ConfirmedReceipt is not {} receipt||sparse is not null||_scopedCellReadbacks.Count!=1||
            !_scopedCellReadbacks.TryGetValue(tail.Label.Target,out var own)||!ReferenceEquals(own.Adapter,prior.Command.Adapter)||!ReferenceEquals(own.Receipt,receipt)||
            _scopedFeedKinds is not {} kinds||!kinds.SetEquals(tail.Kinds))
        {StartupTrace.Mark("reverse_label_qty_capture_refused");return null;}
        StartupTrace.Mark("reverse_label_qty_capture_exact");return tail;
    }
    private static ReverseLabelQtyNative? ConfirmReverseLabelQtyNative(ReverseLabelQtyTail? tail,SqlConnection conn,SqlTransaction tx,
        SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,ScopedFinancialBasis? basis,SqlEstimateIdentityOriginal? identity,
        EstimateDocument document,ScopedCells? cells,CancellationToken token)
    {
        if(tail is null)return null;
        try{var proof=ConfirmReverseLabelQtyNativeCore(tail,conn,tx,checkpoint,basis,identity,document,cells,token);
            if(proof is null)StartupTrace.Mark("reverse_label_qty_native_full_refused");return proof;}
        catch(Exception ex) when(ex is SqlWriteDependencyException or SqlException or System.IO.InvalidDataException or ArgumentException or FormatException or OverflowException)
        {StartupTrace.Mark("reverse_label_qty_native_full_refused");return null;}
    }
    private static ReverseLabelQtyNative? ConfirmReverseLabelQtyNativeCore(ReverseLabelQtyTail tail,SqlConnection conn,SqlTransaction tx,
        SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,ScopedFinancialBasis? basis,SqlEstimateIdentityOriginal? identity,
        EstimateDocument document,ScopedCells? cells,CancellationToken token)
    {
        if(basis?.LinkedQuantities is not {FromOwnReadback:false} series||identity is null||
            tail.Anchor.ConfirmedReceipt is not {} receipt||tail.Anchor.Command.Adapter is not SqlEstimateIdentityCommand writer||
            tail.Anchor.Completion is not {IsCompletedSuccessfully:true}||tail.Anchor.Completion.Result.ScopedResult is not {} result||
            !ReferenceEquals(result.Receipt,receipt)||!writer.MatchesOrdinaryTextQueueOriginal(tail.Identity,tail.Anchor.Id,"name")||
            !LinkedCompanyTextTerminal(identity,tail.Anchor.Command,result,tail.Entry.Session)||
            checkpoint.HistoryLost||!checkpoint.EnabledKinds.SetEquals(tail.Kinds)||!checkpoint.IsLinkedReadIn(tx)||
            !ReferenceEquals(checkpoint.Cursor,basis.Cursor)||!basis.Original.IsLinkedReadIn(tx)||
            basis.Original.Identity!=tail.Entry.Basis.Original.Identity||identity.Owner!=tail.Identity.Owner||identity.Nonce!=tail.Identity.Nonce||
            !tail.Entry.Basis.Original.Graph.HasCompleteNativeSnapshot||!basis.Original.Graph.HasCompleteNativeSnapshot||
            !SqlLinkedFinancialGraph.Same(tail.Entry.Basis.Original.Graph.ProjectCell(tail.Label),basis.Original.Graph)||
            receipt.GeneratedIdentity is not {} payload||!tail.Identity.Rows.TryGetValue(tail.Anchor.Id,out var old)||old.Catalog.Value is not long oldId||oldId<=0||
            writer.DecodeProof(payload,new SqlWriteGeneratedIds.RequestIdentity(tail.Anchor.Command.Intent)) is not {} artifact||artifact.Count!=1||
            !artifact.TryGetValue(tail.Anchor.Id,out var catalog)||catalog.Before!=oldId||catalog.After is not long actualId||actualId<=0||actualId==oldId||
            identity.Rows.Count!=tail.Identity.Rows.Count||!identity.Rows.All(p=>tail.Identity.Rows.TryGetValue(p.Key,out var previous)&&
                p.Value==(p.Key==tail.Anchor.Id?previous with {Name=tail.Label.Desired,Catalog=SqlWriteValue.From(actualId)}:previous))||
            basis.Original.Graph.CachedLinkedTopology is not {} topology||topology.Incoming(tail.Anchor.Id) is not [var copy]||copy!=tail.AnchorCopy||
            (uint)tail.Entry.Source.SortKey>=document.Rows.Count||
            tail.Entry.Quantity is not {} quantity||!series.HasRestCopy(quantity.Source.Id)||
            !quantity.Unchanged(basis,identity,document,document.Rows[quantity.Source.SortKey]))return null;
        // The resolver's actual receipt binds this native catalog key; no guessed generated ID.
        var key=Catalog.Key(tail.Label.Desired.Value as string,old.Unit.Value as string);
        using(var query=new SqlCommand("SELECT id,[key],name,unit FROM dbo.catalog_items WHERE [key]=@key;",conn,tx))
        {
            query.Parameters.Add("@key",System.Data.SqlDbType.NVarChar,600).Value=key;
            using var cancel=SqlReadCancellation.Register(query,token);
            using var reader=SqlReadCancellation.ExecuteReader(query,token);
            if(SqlEstimateIdentityCommand.DecodeLinkedCatalogKeyProbe(reader,key) is not {State:SqlEstimateIdentityCommand.LinkedCatalogKeyState.Present,Id:long nativeId}||nativeId!=actualId)return null;
        }
        var floor=tail.Entry.Basis.Cursor;
        var page=checkpoint.Window is {} window&&window.HasValidContinuationFrom(floor)?window:SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,floor,token:token);
        if(!page.Cursor.IsSameCompletedCheckpoint(basis.Cursor)||!page.ProvesCellWrites(floor,[receipt],exactFifo:true,ownedIdentityTextReceipts:[receipt]))return null;
        StartupTrace.Mark("reverse_label_qty_native_full_exact");return new(tail,receipt,basis,identity,document);
    }
    private void StageReverseLabelQtyReadback(EstimateLoad loaded,bool continuation,long request)
    {
        if(_scopedCellBurst is not {} burst||burst.ReverseLabelQty is not {} tail)return;
        var entry=tail.Entry;
        if(!continuation||burst.Running||_reverseLabelQtyReadback is not null||_serverConflict||_saveError is not null||_scopedUnresolved is not null||
            _detached||entry.Session!=_scopedSession||entry.Visit!=_scopedEstimateVisit||_visibleEstimateMode!="estimate"||
            !ReferenceEquals(entry.Basis,_scopedEstimateFinancial)||!ReferenceEquals(tail.Identity,_scopedEstimateIdentity)||
            !ReferenceEquals(burst.Cursor,_scopedCursor)||!ReferenceEquals(burst.Document,_estimate)||!ReferenceEquals(entry.Items,EstimateGrid.ItemsSource)||
            !ReferenceEquals(entry.Row.Source,entry.Source)||!ReferenceEquals(RowViewIndex.ByPositionId.GetValueOrDefault(entry.Row.Id),entry.Row)||
            entry.PriceToken is not {} paint||!entry.Row.OwnsPendingNumericEdit("qty",paint)||
            burst.Accepted is not [var prior]||!ReferenceEquals(prior,tail.Anchor)||!OwnCellReceipt(burst,prior)||
            loaded.IdentityBurstProof is not {} writes||!writes.SetEquals([prior.ConfirmedReceipt!.OperationId])||loaded.ReverseLabelQtyNative is not {} proof||!ReferenceEquals(proof.Tail,tail)||!ReferenceEquals(proof.Receipt,prior.ConfirmedReceipt)||
            !ReferenceEquals(proof.Basis,loaded.Financial)||!ReferenceEquals(proof.Identity,loaded.IdentityCells)||!ReferenceEquals(proof.Document,loaded.Estimate)||
            !ReferenceEquals(loaded.ScopedCursor,proof.Basis.Cursor)||!proof.Basis.Cursor.IsCompletedContinuationOf(burst.Cursor))
        {StartupTrace.Mark("reverse_label_qty_stage_refused");RejectReverseLabelQtyTail(burst,"Deferred quantity lost its exact preceding name publication.");return;}
        burst.ReverseLabelQty=null;_reverseLabelQtyReadback=new(proof,loaded,request);StartupTrace.Mark("reverse_label_qty_stage_exact");
    }
    private IReadOnlyDictionary<int,EstimateRowViewIndex.RetainedPriceOverlay>? CaptureReverseLabelQtyOverlay(EstimateDocument document,EstimateLoad read,long request)
    {
        if(_reverseLabelQtyReadback is not {Dispatching:false} handoff||handoff.Request!=request||!ReferenceEquals(handoff.Loaded,read))return null;
        var entry=handoff.Native.Tail.Entry;var index=entry.Source.SortKey;
        if((uint)index>=document.Rows.Count||entry.PriceToken is not {} token||!entry.Row.OwnsPendingNumericEdit("qty",token)||
            entry.Quantity?.Unchanged(handoff.Native.Basis,handoff.Native.Identity,document,document.Rows[index])!=true)return null;
        return new Dictionary<int,EstimateRowViewIndex.RetainedPriceOverlay>{{index,new(entry.Row,document.Rows[index],token,"qty")}};
    }
    private void MarkReverseLabelQtyPublished(EstimateLoad loaded,long request)
    {
        if(_reverseLabelQtyReadback is {Dispatching:false} h&&h.Request==request&&ReferenceEquals(h.Loaded,loaded)&&
            ReferenceEquals(loaded.Estimate,_estimate)&&ReferenceEquals(loaded.ScopedCursor,_scopedCursor)&&
            ReferenceEquals(loaded.Financial,_scopedEstimateFinancial)&&!_serverConflict&&_saveError is null&&
            !_saveAwaitingReadback&&!_estimateReadbackPublicationPending&&_publishedEstimateRevision==_serverRevision)h.Published=true;
    }
    private void FinishReverseLabelQtyReadback(long request,CancellationToken token)
    {
        if(_reverseLabelQtyReadback is {Dispatching:false} h&&h.Request==request)_=DrainReverseLabelQtyAsync(h,token);
        else if(token.IsCancellationRequested&&_reloadGate.IsLatest(request)&&_scopedCellBurst is {Running:false} canceled)
            RejectReverseLabelQtyTail(canceled,"Deferred quantity not sent after canceled name publication.");
    }
    private async Task DrainReverseLabelQtyAsync(ReverseLabelQtyHandoff h,CancellationToken token)
    {
        var native=h.Native;var entry=native.Tail.Entry;var reservation=entry.Quantity!;
        var basis=native.Basis;var identity=native.Identity;var doc=native.Document;var cursor=basis.Cursor;
        var row=RowViewIndex.ByPositionId.GetValueOrDefault(entry.Source.Id);var items=EstimateGrid.ItemsSource;var source=row?.Source;
        long visit=_scopedEstimateVisit;
        bool SameHandoffView()=>ReferenceEquals(_reverseLabelQtyReadback,h)&&!_detached&&entry.Session==_scopedSession&&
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
            if(!Current()||!reservation.Unchanged(basis,identity,doc,row!.Source))throw new SqlWriteDependencyException("Deferred quantity after name lost fresh native owner.");
            var prepared=await Task.Run(()=>
            {
                var writer=basis.LinkedQuantities!.Prepare(identity,basis.Original,doc,cursor,source!,reservation.Input,Guid.NewGuid(),entry.Session);
                return SqlWriteExecutor.Prepare(writer.Intent,writer);
            });
            if(!Current()||!reservation.MatchesPrepared(basis,identity,prepared))throw new SqlWriteDependencyException("Deferred quantity after name lost exact adapter.");
            preview=entry.PriceToken is {} paint&&ReferenceEquals(row,entry.Row)&&row!.OwnsPendingNumericEdit("qty",paint)
                ? outcome=>row.CompletePendingNumericEdit("qty",paint,outcome):BeginScopedPricePreview(row!,"qty",reservation.Input,nativeChange:reservation.Change);
            if(preview is null||!Current())throw new SqlWriteDependencyException("Deferred quantity after name lost preview.");
            h.Dispatching=true;
            handed=true;
            // Same existing writer, exact reservation, existing recovery id; no second attempt.
            await SubmitScopedCellAsync(prepared,[row!.Id],source!.Name,"qty",reservation.Input,Owner,preview,
                preparedRecovery:entry.Recovery,deferredQuantityOwner:reservation);
            if(_scopedUndo.Count>0&&ReferenceEquals(_scopedUndo[^1].Command,prepared)&&
                _scopedUndo[^1].Result.Receipt is {} own&&SqlWriteReceipt.IsConfirmed(entry.Session,prepared.Intent,_scopedUndo[^1].Result)&&
                reservation.MatchesReceipt(basis,identity,prepared,own,entry.Session)&&_scopedEstimateFinancial is {} after&&
                reservation.MatchesReadback(basis,after)&&!_saveAwaitingReadback&&!_serverConflict&&_saveError is null)
                StartupTrace.Mark("reverse_label_qty_confirmed_exact");
            else StartupTrace.Mark("reverse_label_qty_dispatch_returned_without_exact_readback");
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
            if(ReferenceEquals(_reverseLabelQtyReadback,h))_reverseLabelQtyReadback=null;
            if(!HasUnsettledCacheWrites)DetachSaveCloseGuard();
            if(!_detached&&IsLoaded){UpdateUndoButtons();System.Windows.Input.CommandManager.InvalidateRequerySuggested();}
        }
    }
}
