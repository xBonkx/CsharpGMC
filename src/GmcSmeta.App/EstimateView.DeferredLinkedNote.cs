using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record DeferredLinkedNoteTail(ScopedCellBurst Burst,ScopedFinancialBasis Opening,SqlEstimateIdentityOriginal Identity,
        ScopedCellInput Anchor,EditableEstimateRow Row,EstimateRow Source,long Copy,SqlNoteWriteBaseline Note,
        object? Items,long Visit,Guid Session,string Input,SqlWriteValue Desired,CellEditRecoveryLedger.Attempt Recovery);
    private sealed record DeferredLinkedNoteHandoff(DeferredLinkedNoteTail Tail,EstimateLoad Loaded,long Request,SqlWriteReceipt Receipt)
    {
        internal bool Published {get;set;}
    }
    private sealed record DeferredLinkedNoteTransfer(DeferredLinkedNoteTail Tail,SqlNoteWriteBaseline Native,Func<bool> Owner,bool ReturnedTerminal=false);
    private DeferredLinkedNoteHandoff? _deferredLinkedNoteReadback;
    private bool DeferredLinkedNotePending=>_scopedCellBurst?.DeferredLinkedNote is not null||_deferredLinkedNoteReadback is not null;

    private bool TryDeferredLinkedNote(EditableEstimateRow row,out ScopedCellBurst? burst,out ScopedFinancialBasis? basis,
        out SqlEstimateIdentityOriginal? identity,out ScopedCellInput? anchor,out SqlNoteWriteBaseline? note,out long copy)
    {
        burst=null;basis=null;identity=null;anchor=null;note=null;copy=0;
        if(DeferredFinancialPending||_deferredLinkedNavigation is not null||_visibleEstimateMode!="estimate"||
            _scopedCellBurst is not {Running:true,CompanyRows:{Count:1} roots,LinkedQuantities:{} series,Accepted:[var prior],
                DeferredFinancial:null,DeferredLinkedNote:null,CostTabOwner:null,StageSnapshot:null,Arrival:null,GroupLane:null,PurchasePair:null,
                FinancialRootBasis:null,CrossNotesJoined:false,LinkedPriceSeries:null,AddressedPurchaseLane:false,ReadbackFailure:null} active||
            _scopedEstimateFinancial is not {} parent||_scopedEstimateIdentity is not {} original||_estimate is not {} document||
            !ReferenceEquals(active.Document,document)||!ReferenceEquals(active.Cursor,parent.Cursor)||!ReferenceEquals(parent.LinkedQuantities,series)||
            !ReferenceEquals(_scopedIdentityCursor,parent.Cursor)||!ScopedCellBurstCurrent(active)||!FinancialBasisCurrent(parent,_scopedCursor)||
            !LinkedPhysicalRootEditor(row)||_scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)!=true||
            prior.Id!=roots.Single()||prior.Field!="qty"||prior.Completion.IsCompleted||prior.ConfirmedReceipt is not null||
            prior.Command.Adapter is not SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true} writer||
            !ReferenceEquals(prior.Command.Intent,writer.Intent)||!series.MatchesForwardCommand(writer,original,prior.Id)||!ScopedQueueIntentCurrent(prior.Command,active.Connection,active.Nonce,active.Cursor.ProtocolEpoch)||
            parent.Original.Graph.CachedLinkedTopology is not {} topology||topology.Incoming(prior.Id) is not [var priorCopy]||
            topology.Incoming(row.Id) is not [var child]||new[]{prior.Id,priorCopy,row.Id,child}.Distinct().Count()!=4||
            _scopedCells?.Notes.TryGetValue(row.Id,out var displayedNote)!=true||!displayedNote.IsIndependentCompanyRootNote||
            !AddressedNoteNative(parent,row.Id,displayedNote)||row.Source.Note!=(displayedNote.OriginalNote.Value as string??"")||
            !EstimateEditorPolicy.CellAllowed("note",row.IsVirtual,row.IsSystem,row.IsSub,row.IsGroup,row.IsAreaSummary,
                false,document.SmrMode=="pos",document.BasisAllowed,_serverConflict,0))return false;
        burst=active;basis=parent;identity=original;anchor=prior;note=displayedNote;copy=child;return true;
    }
    private bool DeferredLinkedNoteEditorReady(EditableEstimateRow row)=>
        TryReturnedTerminalNote(row,out _,out _,out _)||TryDeferredLinkedNote(row,out _,out _,out _,out _,out _,out _);
    private bool ReserveDeferredLinkedNote(EditableEstimateRow row,string input,Func<bool>? editorCurrent)
    {
        if(_deferredLinkedNavigation is {Mode:"estimate"})return ReserveReturnedTerminalNote(row,input,editorCurrent);
        if(!TryDeferredLinkedNote(row,out var burst,out var parent,out var identity,out var anchor,out var note,out long copy)||
            editorCurrent?.Invoke()!=true||_scopedTextEdit is not {} edit||!ReferenceEquals(edit.Row,row)||Field(edit.Column)!="note"||
            !ReferenceEquals(edit.Original,note)||!ReferenceEquals(edit.Cursor,parent!.Cursor)||edit.Session!=_scopedSession||
            edit.Nonce!=burst!.Nonce||edit.Connection!=burst.Connection||edit.Contract!=_contractId)return false;
        try
        {
            var desired=note!.DesiredFromInput(input);
            if(desired.Equals(note.OriginalNote))return true;
            var tail=new DeferredLinkedNoteTail(burst,parent,identity!,anchor!,row,row.Source,copy,note,EstimateGrid.ItemsSource,
                _scopedEstimateVisit,_scopedSession,input,desired,_cellRecovery.Begin([row.Id],"note",input,row.Source.Name));
            burst.DeferredLinkedNote=tail;
            StartupTrace.Mark("ui_input_deferred_linked_note");
            return true;
        }
        catch(Exception ex){SetStatus(ex.Message,true);return false;}
    }
    private void RejectDeferredLinkedNote(DeferredLinkedNoteTail tail,string error)
    {
        if(ReferenceEquals(tail.Row.Source,tail.Source)&&tail.Row.Note==tail.Input)
            tail.Row.Note=tail.Note.OriginalNote.Value as string??"";
        _cellRecovery.RecordFailure(tail.Recovery,false,error);ScheduleCellRecoveryReport();
    }
    private void RejectDeferredLinkedNoteTail(ScopedCellBurst burst,string error)
    {
        if(burst.DeferredLinkedNote is not {} tail)return;
        burst.DeferredLinkedNote=null;RejectDeferredLinkedNote(tail,error);
    }
    private void StageDeferredLinkedNoteReadback(EstimateLoad loaded,bool continuation,long request)
    {
        if(_scopedCellBurst is not {} burst||burst.DeferredLinkedNote is not {} tail)return;
        var prior=tail.Anchor;
        if(!continuation||burst.Running||_deferredLinkedNoteReadback is not null||_serverConflict||_saveError is not null||_scopedUnresolved is not null||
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
            loaded.IdentityCells?.Owner!=tail.Identity.Owner||basis.Original.Identity!=tail.Opening.Original.Identity||
            !SqlLinkedFinancialGraph.IsExactCellChange(tail.Opening.Original.Graph,basis.Original.Graph,new(delta.Target,delta.Before,delta.After))||
            loaded.Estimate is not {} doc||(uint)tail.Source.SortKey>=doc.Rows.Count||
            doc.Rows[tail.Source.SortKey] is not {} next||next.Id!=tail.Source.Id||next.SystemId!=tail.Source.SystemId||
            next.Name!=tail.Source.Name||next.Unit!=tail.Source.Unit||next.Note!=tail.Source.Note)
        {RejectDeferredLinkedNoteTail(burst,"Deferred note lost its exact preceding quantity publication.");return;}
        burst.DeferredLinkedNote=null;_deferredLinkedNoteReadback=new(tail,loaded,request,receipt);
        StartupTrace.Mark("deferred_linked_note_exact_stage");
    }
    private void MarkDeferredLinkedNotePublished(EstimateLoad loaded,long request)
    {
        if(_deferredLinkedNoteReadback is {} h&&h.Request==request&&ReferenceEquals(h.Loaded,loaded)&&
            ReferenceEquals(loaded.Estimate,_estimate)&&ReferenceEquals(loaded.ScopedCursor,_scopedCursor)&&
            ReferenceEquals(loaded.Financial,_scopedEstimateFinancial)&&!_serverConflict&&_saveError is null&&
            !_saveAwaitingReadback&&!_estimateReadbackPublicationPending&&_publishedEstimateRevision==_serverRevision)h.Published=true;
    }
    private void FinishDeferredLinkedNoteReadback(long request,CancellationToken token)
    {
        if(_deferredLinkedNoteReadback is {} h&&h.Request==request)_=DrainDeferredLinkedNoteAsync(h,token);
        else if(token.IsCancellationRequested&&_reloadGate.IsLatest(request)&&_scopedCellBurst is {Running:false} canceled)
            RejectDeferredLinkedNoteTail(canceled,"Deferred note not sent after canceled preceding publication.");
    }
    private async Task DrainDeferredLinkedNoteAsync(DeferredLinkedNoteHandoff h,CancellationToken token)
    {
        var tail=h.Tail;var basis=h.Loaded.Financial!;var doc=h.Loaded.Estimate!;var cursor=h.Loaded.ScopedCursor!;
        var row=RowViewIndex.ByPositionId.GetValueOrDefault(tail.Row.Id);var items=EstimateGrid.ItemsSource;var source=row?.Source;
        long visit=_scopedEstimateVisit;var kinds=_scopedFeedKinds;
        bool DisplayOwned()=> !_detached&&tail.Session==_scopedSession&&visit==_scopedEstimateVisit&&_visibleEstimateMode=="estimate"&&!HasActiveEstimateEdit()&&ReferenceEquals(doc,_estimate)&&ReferenceEquals(items,EstimateGrid.ItemsSource)&&
            row is not null&&ReferenceEquals(row.Source,source)&&ReferenceEquals(RowViewIndex.ByPositionId.GetValueOrDefault(tail.Row.Id),row)&&
            source?.Note==tail.Source.Note;
        bool Owner()=>h.Published&&!token.IsCancellationRequested&&_reloadGate.IsLatest(h.Request)&&DisplayOwned()&&IsLoaded&&IsVisible&&IsEnabled&&
            _visibleEstimateMode=="estimate"&&tail.Session==_scopedSession&&tail.Burst.Nonce==_scopedReadNonce&&tail.Burst.Connection==_sqlConnectionString&&
            visit==_scopedEstimateVisit&&ReferenceEquals(doc,_estimate)&&ReferenceEquals(cursor,_scopedCursor)&&ReferenceEquals(cursor,_scopedIdentityCursor)&&
            ReferenceEquals(basis,_scopedEstimateFinancial)&&ReferenceEquals(h.Loaded.IdentityCells,_scopedEstimateIdentity)&&ReferenceEquals(items,EstimateGrid.ItemsSource)&&
            row is not null&&ReferenceEquals(RowViewIndex.ByPositionId.GetValueOrDefault(tail.Row.Id),row)&&row.Source.Note==tail.Source.Note&&
            row.Source.Id==tail.Source.Id&&row.Source.SystemId==tail.Source.SystemId&&row.Source.Name==tail.Source.Name&&row.Source.Unit==tail.Source.Unit;
        bool Current()=>ReferenceEquals(h,_deferredLinkedNoteReadback)&&Owner()&&!HasActiveEstimateEdit()&&_scopedCellBurst is null&&
            !_serverConflict&&_saveError is null&&_scopedUnresolved is null&&_scopedQueue?.Blocked!=true&&!_scopedWritePending&&
            Volatile.Read(ref _pendingWrites)==0&&ScopedQueuePending==0&&!_saveAwaitingReadback&&!_refreshing&&_reloadCancellation is null&&
            _scopedUndo.Count>0&&ReferenceEquals(_scopedUndo[^1].Command,tail.Anchor.Command)&&
            ReferenceEquals(_scopedUndo[^1].Result.Receipt,h.Receipt)&&SqlWriteReceipt.IsConfirmed(_scopedSession,tail.Anchor.Command.Intent,_scopedUndo[^1].Result);
        DeferredLinkedNoteTransfer? transfer=null;
        try
        {
            if(!Current())throw new SqlWriteDependencyException("Deferred note publication owner changed.");
            // Keep the accepted raw text visible on the exact new row; this is only preview, not a native note baseline.
            row!.Note=tail.Input;
            var native=await SqlFeedSnapshot.RunOwnedSchema32Async(tail.Burst.Connection,tail.Burst.Nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:cursor,sealLinkedRead:true);
                if(checkpoint.HistoryLost||!checkpoint.Cursor.IsSameCompletedCheckpoint(cursor)||
                    kinds is null||!checkpoint.EnabledKinds.SetEquals(kinds)||!checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind))return null;
                var fresh=SqlFinancialGraphOriginal.Capture(conn,tx,basis.Original.Identity.ContractId,tail.Burst.Nonce,estimateCells:true,token:ct,sealLinkedRead:true);
                if(fresh.Identity!=basis.Original.Identity||!SqlLinkedFinancialGraph.Same(fresh.Graph,basis.Original.Graph)||
                    !fresh.IsLinkedReadIn(tx)||!checkpoint.IsLinkedReadIn(tx)||fresh.Graph.LinkedTopology(ct).Incoming(tail.Source.Id) is not [var copy]||copy!=tail.Copy)return null;
                var note=SqlPlainPositionRead.ReadSchema32Notes(conn,tx,[(fresh.Identity.ContractId,(long)tail.Source.Id)],ct,field:"note",estimateScalarOnly:true).SingleOrDefault();
                if(note is null||!note.IsIndependentCompanyRootNote||!SqlPlainPositionRead.SameIdentity(note,tail.Note)||
                    !note.OriginalNote.Equals(tail.Note.OriginalNote)||!note.DesiredFromInput(tail.Input).Equals(tail.Desired)||
                    SqlFinancialGraphCommand.AddressedPurchase.Capture(conn,tx,fresh,tail.Source.Id) is not {} proof||!proof.MatchesNoteNative(fresh,note))return null;
                using var command=new SqlCommand("SELECT TOP (2) id FROM dbo.positions WHERE stage_src=@root ORDER BY id",conn,tx);
                command.Parameters.Add("@root",System.Data.SqlDbType.BigInt).Value=tail.Source.Id;
                using var cancel=SqlReadCancellation.Register(command,ct);
                using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,ct);
                return reader.Read()&&reader.GetInt64(0)==tail.Copy&&!reader.Read()?note:null;
            },token);
            if(native is null||!Current()||!AddressedNoteNative(basis,tail.Source.Id,native)||
                _scopedCells?.Notes.TryGetValue(tail.Source.Id,out var shown)!=true||!SqlPlainPositionRead.SameIdentity(shown,native)||
                !shown.OriginalNote.Equals(native.OriginalNote))throw new SqlWriteDependencyException("Deferred note native role changed.");
            // Exactly one transfer; normal addressed writer retains all existing checks.
            _deferredLinkedNoteReadback=null;
            row!.Note=tail.Input;
            transfer=new(tail,native,Owner);
            if(!QueueCompanyRow(row,row.Id,row.Source.Name,tail.Input,basis,null,addressedNote:native,
                deferredNote:transfer))
            {
                transfer=null;
                if(DisplayOwned()&&row.Note==tail.Input)row.Note=native.OriginalNote.Value as string??"";
                throw new SqlWriteDependencyException("Deferred note transfer refused.");
            }
            StartupTrace.Mark("deferred_linked_note_transferred");
        }
        catch(Exception ex)
        {
            if(ReferenceEquals(_deferredLinkedNoteReadback,h))_deferredLinkedNoteReadback=null;
            // A synchronous error after normal queue adoption is not proof of an unsent note.
            if(transfer is not null&&_scopedCellBurst is {AddressedPurchaseLane:true,CompanyRows:{} roots} adopted&&
                ReferenceEquals(adopted.DeferredLinkedNoteTransfer,transfer)&&
                roots.SetEquals([tail.Source.Id])&&ReferenceEquals(adopted.Document,doc)&&ReferenceEquals(adopted.Cursor,cursor)&&
                adopted.Nonce==tail.Burst.Nonce&&adopted.Connection==tail.Burst.Connection)
            {
                _serverConflict=true;_saveError??="Deferred note transfer outcome requires reconciliation.";
                _cellRecovery.RecordFailure(tail.Recovery,true,ex.Message);ScheduleCellRecoveryReport();if(DisplayOwned())RequestRefresh();return;
            }
            if(DisplayOwned()&&row!.Note==tail.Input)row.Note=tail.Note.OriginalNote.Value as string??"";
            RejectDeferredLinkedNote(tail,ex.Message);
        }
    }
}
