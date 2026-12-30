using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record DeferredLinkedLabelTail(ScopedCellBurst Burst,ScopedFinancialBasis Opening,SqlEstimateIdentityOriginal Identity,
        ScopedCellInput Anchor,EditableEstimateRow Row,EstimateRow Source,long Copy,SqlEstimateIdentityOriginal.Row Native,
        IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> Pair,string Field,string Input,SqlWriteChange Change,bool ExistingOtherKey,
        object? Items,long Visit,Guid Session,IReadOnlySet<string> Kinds,CellEditRecoveryLedger.Attempt Recovery);
    private sealed record DeferredLinkedLabelHandoff(DeferredLinkedLabelTail Tail,EstimateLoad Loaded,long Request,SqlWriteReceipt Receipt)
    {
        internal bool Published {get;set;}
        internal SqlWritePreparedCommand? Prepared {get;set;}
    }
    private DeferredLinkedLabelHandoff? _deferredLinkedLabelReadback;
    private sealed record DeferredLinkedLabelPrepared(SqlWritePreparedCommand Command,SqlFinancialGraphOriginal NativeBefore);
    private bool DeferredLinkedLabelPending=>_scopedCellBurst?.DeferredLinkedLabel is not null||_deferredLinkedLabelReadback is not null;
    private bool OwnsDeferredLinkedLabelDispatch(DeferredLinkedLabelHandoff? h)=>h is {Published:true,Prepared:not null}&&ReferenceEquals(h,_deferredLinkedLabelReadback);
    private bool DeferredLinkedLabelPreparedCurrent(DeferredLinkedLabelHandoff h,SqlWritePreparedCommand prepared)=>
        OwnsDeferredLinkedLabelDispatch(h)&&ReferenceEquals(h.Prepared,prepared)&&prepared.Adapter is SqlEstimateIdentityCommand {IsCostTabRootText:false} writer&&
        ReferenceEquals(prepared.Intent,writer.Intent)&&
        (h.Tail.ExistingOtherKey?
            (writer.IsLinkedExistingKeyText&&!writer.IsLinkedRetainedCatalogText&&writer.RetainedCatalogId is null&&!writer.IsLinkedNewKeyText&&
                writer.ExistingKeyCatalogBefore==(h.Tail.Native.Catalog.Value as long?)&&writer.ExistingKeyCatalogAfter is >0&&
                writer.ExistingKeyCatalogAfter!=writer.ExistingKeyCatalogBefore)||
            (h.Tail.Field=="name"&&writer.IsLinkedNewKeyText&&!writer.IsLinkedRetainedCatalogText&&!writer.IsLinkedExistingKeyText&&writer.RetainedCatalogId is null&&
                writer.NewKeyCreatedCatalogId is null&&writer.NewKeyCatalogBefore==(h.Tail.Native.Catalog.Value as long?)&&writer.NewKeyCatalogAfter is null):
            writer.IsLinkedRetainedCatalogText&&!writer.IsLinkedExistingKeyText&&!writer.IsLinkedNewKeyText&&writer.RetainedCatalogId==(h.Tail.Native.Catalog.Value as long?))&&
        prepared.Intent.AtomicGroupId is null&&prepared.Intent.ClientSessionId==h.Tail.Session&&prepared.Intent.Changes.SequenceEqual([h.Tail.Change]);

    private bool TryDeferredLinkedLabel(EditableEstimateRow row,string field,out ScopedCellBurst? burst,out ScopedFinancialBasis? basis,
        out SqlEstimateIdentityOriginal? identity,out ScopedCellInput? anchor,out SqlEstimateIdentityOriginal.Row? native,out long copy)
    {
        burst=null;basis=null;identity=null;anchor=null;native=null;copy=0;
        if(field is not ("name" or "unit")||_inlineStagesOn||_visibleEstimateMode!="estimate"||DeferredFinancialPending||_deferredLinkedNavigation is not null||LinkedSummaryWorkPending||
            _scopedCellBurst is not {Running:true,CompanyRows:{Count:1} roots,LinkedQuantities:{} series,Accepted:[var prior],
                DeferredFinancial:null,DeferredLinkedNote:null,ReverseNoteQty:null,DeferredLinkedLabel:null,CostTabOwner:null,
                StageSnapshot:null,Arrival:null,GroupLane:null,PurchasePair:null,FinancialRootBasis:null,CrossNotesJoined:false,
                LinkedPriceSeries:null,AddressedPurchaseLane:false,ReadbackFailure:null} active||
            _scopedEstimateFinancial is not {} parent||_scopedEstimateIdentity is not {} original||_estimate is not {} document||
            !ReferenceEquals(active.Document,document)||!ReferenceEquals(active.Cursor,parent.Cursor)||!ReferenceEquals(parent.LinkedQuantities,series)||
            !ReferenceEquals(_scopedIdentityCursor,parent.Cursor)||!ScopedCellBurstCurrent(active)||!FinancialBasisCurrent(parent,_scopedCursor)||
            !LinkedPhysicalRootEditor(row)||!LinkedCompanyEstimateRootTextReady(original,row.Id,field,document,_doc)||
            _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)!=true||
            prior.Id!=roots.Single()||prior.Field!="qty"||prior.Completion.IsCompleted||prior.ConfirmedReceipt is not null||
            prior.Command.Adapter is not SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true} writer||
            !ReferenceEquals(prior.Command.Intent,writer.Intent)||!series.MatchesForwardCommand(writer,original,prior.Id)||
            !ScopedQueueIntentCurrent(prior.Command,active.Connection,active.Nonce,active.Cursor.ProtocolEpoch)||
            parent.Original.Graph.CachedLinkedTopology is not {} topology||topology.Incoming(prior.Id) is not [var priorCopy]||
            topology.Incoming(row.Id) is not [var child]||new[]{prior.Id,priorCopy,row.Id,child}.Distinct().Count()!=4||
            !series.HasRestCopy(row.Id)||!series.CanReserve(original,parent.Original,document,parent.Cursor,row.Source)||
            !original.Rows.TryGetValue(row.Id,out var own)||own.Catalog.Value is not long bound||bound<=0||own.Manual.Value is not null||
            !EstimateEditorPolicy.CellAllowed(field,row.IsVirtual,row.IsSystem,row.IsSub,row.IsGroup,row.IsAreaSummary,
                false,document.SmrMode=="pos",document.BasisAllowed,_serverConflict,0))return false;
        burst=active;basis=parent;identity=original;anchor=prior;native=own;copy=child;return true;
    }
    private bool DeferredLinkedLabelEditorReady(EditableEstimateRow row,string field)=>TryDeferredLinkedLabel(row,field,out _,out _,out _,out _,out _,out _);
    private bool ReserveDeferredLinkedLabel(EditableEstimateRow row,string field,string input,Func<bool>? editorCurrent)
    {
        if(!TryDeferredLinkedLabel(row,field,out var burst,out var parent,out var identity,out var anchor,out var native,out long copy)||
            editorCurrent?.Invoke()!=true||_scopedTextEdit is not {} edit||!ReferenceEquals(edit.Row,row)||Field(edit.Column)!=field||
            !ReferenceEquals(edit.Original,identity)||!ReferenceEquals(edit.Cursor,parent!.Cursor)||edit.Session!=_scopedSession||
            edit.Nonce!=burst!.Nonce||edit.Connection!=burst.Connection||edit.Contract!=_contractId)return false;
        var retained=SqlEstimateIdentityCommand.TryLinkedRetainedText(native!,field,input,out var change);
        if(!retained&&!SqlEstimateIdentityCommand.TryLinkedExistingKeyText(native!,field,input,out change)||change is null||
            parent.Original.Graph.CaptureDeferredPositionPair(row.Id,copy) is not {} raw)return false;
        var tail=new DeferredLinkedLabelTail(burst,parent,identity!,anchor!,row,row.Source,copy,native!,raw,field,input,change,!retained,
            EstimateGrid.ItemsSource,_scopedEstimateVisit,_scopedSession,_scopedFeedKinds!.ToHashSet(),_cellRecovery.Begin([row.Id],field,input,row.Source.Name));
        burst.DeferredLinkedLabel=tail;
        if(retained)StartupTrace.Mark("ui_input_deferred_linked_label");else StartupTrace.Mark("ui_input_deferred_linked_other_key_label");
        return true;
    }
    private static void RestoreDeferredLinkedLabel(DeferredLinkedLabelTail tail,EditableEstimateRow row)
    {
        var old=tail.Change.Expected.Value as string??"";var desired=tail.Change.Desired.Value as string??"";
        if(tail.Field=="name"&&(row.Name==desired||row.Name==tail.Input))row.Name=old;
        if(tail.Field=="unit"&&(row.Unit==desired||row.Unit==tail.Input))row.Unit=old;
    }
    private void RejectDeferredLinkedLabelTail(ScopedCellBurst burst,string error)
    {
        if(burst.DeferredLinkedLabel is not {} tail)return;
        burst.DeferredLinkedLabel=null;
        if(!_detached&&tail.Session==_scopedSession&&tail.Visit==_scopedEstimateVisit&&_visibleEstimateMode=="estimate"&&
            ReferenceEquals(tail.Items,EstimateGrid.ItemsSource)&&ReferenceEquals(tail.Burst.Document,_estimate)&&
            ReferenceEquals(tail.Row.Source,tail.Source)&&ReferenceEquals(RowViewIndex.ByPositionId.GetValueOrDefault(tail.Source.Id),tail.Row))
            RestoreDeferredLinkedLabel(tail,tail.Row);
        _cellRecovery.RecordFailure(tail.Recovery,false,error);ScheduleCellRecoveryReport();
    }
    private bool DeferredLinkedLabelUnchanged(DeferredLinkedLabelTail tail,ScopedFinancialBasis basis,SqlEstimateIdentityOriginal identity,EstimateRow next)=>
        identity.Owner==tail.Identity.Owner&&identity.Nonce==tail.Identity.Nonce&&basis.Original.Identity==tail.Opening.Original.Identity&&
        identity.Rows.TryGetValue(tail.Source.Id,out var native)&&native==tail.Native&&!identity.HasChildren(tail.Source.Id)&&
        next.Id==tail.Source.Id&&next.SystemId==tail.Source.SystemId&&next.Name==tail.Source.Name&&next.Unit==tail.Source.Unit&&next.Note==tail.Source.Note&&
        basis.Original.Graph.CachedLinkedTopology is {} topology&&topology.Incoming(tail.Source.Id) is [var copy]&&copy==tail.Copy&&
        tail.Pair.All(e=>basis.Original.Graph.Cells.TryGetValue(e.Key,out var value)&&value.Equals(e.Value));
    private void StageDeferredLinkedLabelReadback(EstimateLoad loaded,bool continuation,long request)
    {
        if(_scopedCellBurst is not {} burst||burst.DeferredLinkedLabel is not {} tail)return;
        var prior=tail.Anchor;
        if(!continuation||burst.Running||_deferredLinkedLabelReadback is not null||_serverConflict||_saveError is not null||_scopedUnresolved is not null||
            _detached||tail.Session!=_scopedSession||tail.Visit!=_scopedEstimateVisit||_visibleEstimateMode!="estimate"||
            !ReferenceEquals(tail.Opening,_scopedEstimateFinancial)||!ReferenceEquals(tail.Identity,_scopedEstimateIdentity)||
            !ReferenceEquals(burst.Cursor,_scopedCursor)||!ReferenceEquals(burst.Document,_estimate)||!ReferenceEquals(tail.Items,EstimateGrid.ItemsSource)||
            !ReferenceEquals(tail.Row.Source,tail.Source)||!ReferenceEquals(RowViewIndex.ByPositionId.GetValueOrDefault(tail.Row.Id),tail.Row)||
            burst.Accepted is not [var accepted]||!ReferenceEquals(accepted,prior)||!OwnCellReceipt(burst,prior)||
            prior.ConfirmedReceipt is not {} receipt||prior.Command.Adapter is not SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true} writer||
            burst.LinkedQuantities?.OwnReceipt(writer,receipt,tail.Session,tail.Identity) is not {} delta||
            loaded.IdentityBurstProof is not {} proof||!proof.SetEquals([receipt.OperationId])||
            loaded.Financial is not {} basis||basis.LinkedQuantities is not {FromOwnReadback:true} retained||!retained.HasRestCopy(prior.Id)||
            loaded.ScopedCursor is not {IsPartial:false} cursor||!ReferenceEquals(basis.Cursor,cursor)||!cursor.IsCompletedContinuationOf(burst.Cursor)||
            loaded.IdentityCells is not {} identity||!SqlLinkedFinancialGraph.IsExactCellChange(tail.Opening.Original.Graph,basis.Original.Graph,new(delta.Target,delta.Before,delta.After))||
            loaded.Estimate is not {} doc||(uint)tail.Source.SortKey>=doc.Rows.Count||!DeferredLinkedLabelUnchanged(tail,basis,identity,doc.Rows[tail.Source.SortKey])||
            loaded.EnabledKinds is not {} kinds||!kinds.SetEquals(tail.Kinds))
        {RejectDeferredLinkedLabelTail(burst,"Deferred spelling lost exact preceding quantity publication.");return;}
        burst.DeferredLinkedLabel=null;_deferredLinkedLabelReadback=new(tail,loaded,request,receipt);
        StartupTrace.Mark("deferred_linked_label_exact_stage");
    }
    private void MarkDeferredLinkedLabelPublished(EstimateLoad loaded,long request)
    {
        if(_deferredLinkedLabelReadback is {} h&&h.Request==request&&ReferenceEquals(h.Loaded,loaded)&&
            ReferenceEquals(loaded.Estimate,_estimate)&&ReferenceEquals(loaded.ScopedCursor,_scopedCursor)&&ReferenceEquals(loaded.Financial,_scopedEstimateFinancial)&&
            ReferenceEquals(loaded.IdentityCells,_scopedEstimateIdentity)&&!_serverConflict&&_saveError is null&&!_saveAwaitingReadback&&
            !_estimateReadbackPublicationPending&&_publishedEstimateRevision==_serverRevision)h.Published=true;
    }
    private void FinishDeferredLinkedLabelReadback(long request,CancellationToken token)
    {
        if(_deferredLinkedLabelReadback is {Prepared:null} h&&h.Request==request)_=DrainDeferredLinkedLabelAsync(h,token);
        else if(token.IsCancellationRequested&&_reloadGate.IsLatest(request)&&_scopedCellBurst is {Running:false} canceled)
            RejectDeferredLinkedLabelTail(canceled,"Deferred spelling not sent after canceled quantity publication.");
    }
    private void TraceDeferredLinkedLabelConfirmation(DeferredLinkedLabelHandoff h,ScopedFinancialBasis basis,DeferredLinkedLabelPrepared nativePrepared)
    {
        if(!StartupTrace.Enabled)return;
        long mask=0;
        try
        {
            var tail=h.Tail;var prepared=nativePrepared.Command;var nativeBefore=nativePrepared.NativeBefore;
            if(_scopedUndo.Count>=2&&ReferenceEquals(_scopedUndo[^2].Command,tail.Anchor.Command)&&
                ReferenceEquals(_scopedUndo[^2].Result.Receipt,h.Receipt)&&SqlWriteReceipt.IsConfirmed(tail.Session,tail.Anchor.Command.Intent,_scopedUndo[^2].Result))mask|=1;
            if(_scopedUndo.Count>0&&ReferenceEquals(_scopedUndo[^1].Command,prepared)&&_scopedEstimateIdentity is {} terminal&&
                LinkedCompanyTextTerminal(terminal,prepared,_scopedUndo[^1].Result,tail.Session))mask|=2;
            if(ReferenceEquals(h,_deferredLinkedLabelReadback)&&h.Published&&ReferenceEquals(h.Prepared,prepared)&&
                !_detached&&IsLoaded&&IsVisible&&IsEnabled&&tail.Session==_scopedSession&&tail.Burst.Nonce==_scopedReadNonce&&tail.Burst.Connection==_sqlConnectionString&&
                _visibleEstimateMode=="estimate"&&EstimateTablePanel.IsVisible&&!HasActiveEstimateEdit()&&!_saveAwaitingReadback&&_scopedConfirmedReadback is null&&
                !_serverConflict&&_saveError is null&&_scopedUnresolved is null&&!_scopedWritePending&&Volatile.Read(ref _pendingWrites)==0&&
                ScopedQueuePending==0&&_scopedQueue?.Blocked!=true&&_scopedCellBurst is null&&!_refreshing&&_reloadCancellation is null&&!_estimateReadbackPublicationPending&&
                !_estimateProjectionPublishing&&!_reloadAfterAttach&&_publishedEstimateRevision==_serverRevision)mask|=4;
            if(_scopedEstimateFinancial is {} after&&_scopedEstimateIdentity is {} observed&&_estimate is {} document&&
                ReferenceEquals(after.Cursor,_scopedCursor)&&ReferenceEquals(after.Cursor,_scopedIdentityCursor)&&after.Cursor.IsCompletedContinuationOf(basis.Cursor)&&
                _scopedFeedCursor?.IsSameCompletedCheckpoint(after.Cursor)==true&&
                document.ContractId==basis.Original.Identity.ContractId&&observed.Owner==after.Original.Identity&&observed.Nonce==nativeBefore.FixtureNonce&&
                after.Original.Identity==nativeBefore.Identity&&nativeBefore.Identity==basis.Original.Identity&&
                after.Original.FixtureNonce==nativeBefore.FixtureNonce&&nativeBefore.FixtureNonce==basis.Original.FixtureNonce&&
                nativeBefore.Graph.HasCompleteNativeSnapshot&&after.Original.Graph.HasCompleteNativeSnapshot&&
                SqlLinkedFinancialGraph.Same(nativeBefore.Graph,basis.Original.Graph))
            {
                mask|=8;
                if(!tail.Change.Expected.Equals(tail.Change.Desired)&&nativeBefore.Graph.Cells.TryGetValue(tail.Change.Target,out var old)&&old.Equals(tail.Change.Expected)&&
                    SqlLinkedFinancialGraph.Same(nativeBefore.Graph.ProjectCell(tail.Change),after.Original.Graph))mask|=16;
            }
            StartupTrace.Sample("deferred_linked_label_confirmation_mask",mask);
            StartupTrace.Mark(mask==31?"deferred_linked_label_confirmed_exact":"deferred_linked_label_dispatch_returned_without_exact_readback");
        }
        catch(Exception)
        {
            // Optional diagnostics must never turn a completed write into a conflict.
            StartupTrace.Mark("deferred_linked_label_diagnostic_comparison_refused");
        }
    }

    private async Task DrainDeferredLinkedLabelAsync(DeferredLinkedLabelHandoff h,CancellationToken token)
    {
        var tail=h.Tail;var basis=h.Loaded.Financial!;var identity=h.Loaded.IdentityCells!;var doc=h.Loaded.Estimate!;var cursor=basis.Cursor;
        var row=RowViewIndex.ByPositionId.GetValueOrDefault(tail.Source.Id);var items=EstimateGrid.ItemsSource;var source=row?.Source;
        long visit=_scopedEstimateVisit;
        bool SameView()=>ReferenceEquals(h,_deferredLinkedLabelReadback)&&!_detached&&tail.Session==_scopedSession&&
            tail.Burst.Nonce==_scopedReadNonce&&tail.Burst.Connection==_sqlConnectionString&&visit==_scopedEstimateVisit&&
            _contractId==basis.Original.Identity.ContractId&&_objectId==basis.Original.Identity.ObjectId;
        bool DisplayOwned()=>SameView()&&_visibleEstimateMode=="estimate"&&EstimateTablePanel.IsVisible&&!HasActiveEstimateEdit()&&
            ReferenceEquals(doc,_estimate)&&ReferenceEquals(items,EstimateGrid.ItemsSource)&&row is not null&&ReferenceEquals(row.Source,source)&&
            ReferenceEquals(RowViewIndex.ByPositionId.GetValueOrDefault(tail.Source.Id),row);
        bool Owner()=>h.Published&&!token.IsCancellationRequested&&_reloadGate.IsLatest(h.Request)&&DisplayOwned()&&IsLoaded&&IsVisible&&IsEnabled&&
            ReferenceEquals(cursor,_scopedCursor)&&ReferenceEquals(cursor,_scopedIdentityCursor)&&ReferenceEquals(basis,_scopedEstimateFinancial)&&
            ReferenceEquals(identity,_scopedEstimateIdentity)&&_scopedFeedKinds is {} kinds&&kinds.SetEquals(tail.Kinds)&&
            !_estimateProjectionPublishing&&!_estimateReadbackPublicationPending&&!_reloadAfterAttach&&!_saveAwaitingReadback&&_publishedEstimateRevision==_serverRevision&&
            !_serverConflict&&_saveError is null&&_scopedUnresolved is null&&_scopedQueue?.Blocked!=true;
        bool Current()=>Owner()&&_scopedCellBurst is null&&!_scopedWritePending&&Volatile.Read(ref _pendingWrites)==0&&ScopedQueuePending==0&&
            !_refreshing&&_reloadCancellation is null&&_scopedUndo.Count>0&&ReferenceEquals(_scopedUndo[^1].Command,tail.Anchor.Command)&&
            ReferenceEquals(_scopedUndo[^1].Result.Receipt,h.Receipt)&&SqlWriteReceipt.IsConfirmed(_scopedSession,tail.Anchor.Command.Intent,_scopedUndo[^1].Result)&&
            source is not null&&DeferredLinkedLabelUnchanged(tail,basis,identity,source)&&LinkedCompanyEstimateTextNative(identity,basis.Original,source,_doc,doc.Form,tail.Field);
        bool handed=false;
        try
        {
            if(!Current())throw new SqlWriteDependencyException("Deferred spelling lost mounted quantity publication.");
            if(tail.Field=="name")row!.Name=tail.Change.Desired.Value as string??"";else row!.Unit=tail.Change.Desired.Value as string??"";
            var nativePrepared=await SqlFeedSnapshot.RunOwnedSchema32Async(tail.Burst.Connection,tail.Burst.Nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:cursor,sealLinkedRead:true);
                if(checkpoint.HistoryLost||!checkpoint.Cursor.IsSameCompletedCheckpoint(cursor)||!checkpoint.EnabledKinds.SetEquals(tail.Kinds))return null;
                var fresh=SqlFinancialGraphOriginal.Capture(conn,tx,basis.Original.Identity.ContractId,tail.Burst.Nonce,estimateCells:true,token:ct,sealLinkedRead:true);
                if(fresh.Identity!=basis.Original.Identity||!SqlLinkedFinancialGraph.Same(fresh.Graph,basis.Original.Graph))return null;
                var writer=tail.ExistingOtherKey?
                    SqlEstimateIdentityCommand.TryCreateLinkedOtherKeyLabel(conn,tx,identity,fresh,checkpoint,tail.Source.Id,tail.Copy,
                        tail.Field,tail.Input,tail.Change,Guid.NewGuid(),tail.Session,ct):
                    SqlEstimateIdentityCommand.TryCreateLinkedRetainedLabel(conn,tx,identity,fresh,checkpoint,tail.Source.Id,tail.Copy,
                        tail.Field,tail.Input,tail.Change,Guid.NewGuid(),tail.Session,ct);
                return writer is null?null:new DeferredLinkedLabelPrepared(SqlWriteExecutor.Prepare(writer.Intent,writer),fresh);
            },token);
            if(nativePrepared is null||!Current())throw new SqlWriteDependencyException(tail.ExistingOtherKey?
                "Deferred name not sent: catalog key or native owner could not be verified (no catalog created).":
                "Deferred spelling native pair/catalog proof changed.");
            var prepared=nativePrepared.Command;
            h.Prepared=prepared;
            if(!DeferredLinkedLabelPreparedCurrent(h,prepared))throw new SqlWriteDependencyException("Deferred spelling exact adapter refused.");
            handed=true;
            await SubmitScopedCellAsync(prepared,[row!.Id],source!.Name,tail.Field,tail.Input,Owner,
                outcome=>{if(outcome==PendingCellOutcome.Rejected&&DisplayOwned())RestoreDeferredLinkedLabel(tail,row);},
                preparedRecovery:tail.Recovery,linkedLabelDispatch:h);
            TraceDeferredLinkedLabelConfirmation(h,basis,nativePrepared);
        }
        catch(Exception ex)
        {
            _cellRecovery.RecordFailure(tail.Recovery,handed,ex.Message);
            if(!handed&&DisplayOwned())RestoreDeferredLinkedLabel(tail,row!);
            if(SameView())
            {
                if(handed){_serverConflict=true;_saveError??="Deferred spelling outcome requires reconciliation.";}
                ScheduleCellRecoveryReport();
            }
        }
        finally
        {
            if(ReferenceEquals(h,_deferredLinkedLabelReadback))_deferredLinkedLabelReadback=null;
            if(!HasUnsettledCacheWrites)DetachSaveCloseGuard();
            if(!_detached&&IsLoaded){UpdateUndoButtons();System.Windows.Input.CommandManager.InvalidateRequerySuggested();}
        }
    }
}
