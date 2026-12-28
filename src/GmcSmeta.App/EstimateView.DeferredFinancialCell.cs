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
        SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation reservation,EditableEstimateRow row,
        object? items,long visit,Guid session,CellEditRecoveryLedger.Attempt recovery)
    {
        internal ScopedCellBurst Burst {get;}=burst;
        internal ScopedFinancialBasis Basis {get;}=basis;
        internal SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation Reservation {get;}=reservation;
        internal EditableEstimateRow Row {get;}=row;
        internal object? Items {get;}=items;
        internal long Visit {get;}=visit;
        internal Guid Session {get;}=session;
        internal CellEditRecoveryLedger.Attempt Recovery {get;}=recovery;
        internal Action<PendingCellOutcome>? Preview {get;set;}
        internal PendingCellDisplay.Edit? PriceToken {get;set;}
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
    private bool DeferredFinancialPending=>_deferredFinancialReadback is not null||_scopedCellBurst?.DeferredFinancial is not null;

    private bool DeferredFinancialEditorReady(EditableEstimateRow row,out SqlFinancialGraphCommand.DeferredFullGraphCell? offer)
    {
        offer=null;
        if(_deferredFinancialReadback is not null||_scopedCellBurst is not {Running:true,CompanyRows:{} roots,LinkedQuantities:{} series,
                DeferredFinancial:null,CostTabOwner:null,StageSnapshot:null,Arrival:null,GroupLane:null,PurchasePair:null,
                FinancialRootBasis:null,CrossNotesJoined:false,LinkedPriceSeries:null,AddressedPurchaseLane:false} burst||
            roots.Count!=1||burst.Accepted.Count>1||_scopedEstimateFinancial is not {} basis||
            _scopedEstimateIdentity is not {} identity||!ReferenceEquals(basis.LinkedQuantities,series)||
            !ReferenceEquals(_scopedIdentityCursor,burst.Cursor)||!FinancialBasisCurrent(basis,burst.Cursor)||
            identity.Nonce!=burst.Nonce||!ScopedCellBurstCurrent(burst)||
            _doc is not {Kind:"kp",CompanyId:>0,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null}||
            !LinkedPhysicalRootEditor(row)||!ScopedInlineNoteReady||
            _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true||
            _scopedCells?.Numbers.ContainsKey((row.Id,"price"))==true||
            !EstimateEditorPolicy.CellAllowed("price",false,false,false,false,false,burst.Document.Locked,false,
                burst.Document.BasisAllowed,_serverConflict,0))return false;
        long a=roots.Single();
        bool copied=series.HasRestCopy(a);
        if(a==row.Id||a<=0||a>int.MaxValue||
            !RowViewIndex.ByPositionId.TryGetValue((int)a,out var prior)||
            !series.CanReserve(identity,basis.Original,burst.Document,burst.Cursor,prior.Source)||
            burst.Accepted.Count!=0&&(burst.Accepted[0].Id!=a||burst.Accepted[0].Field!="qty"||
                burst.Accepted[0].Command.Adapter is not SqlEstimateIdentityCommand {IsLinkedIndependentQuantity:true} writer ||
                writer.IsLinkedRestCopyQuantity!=copied))return false;
        try
        {
            offer=copied
                ? SqlFinancialGraphCommand.DeferredFullGraphCell.Capture(basis.Original,burst.Document,row.Source,a)
                : basis.LinkedPriceSeries is {IsAddressedOnly:true} fixedPrice
                    ? SqlFinancialGraphCommand.DeferredFullGraphCell.CaptureFixedOnly(basis.Original,burst.Document,row.Source,a,fixedPrice) : null;
        }
        catch(Exception ex) when(ex is ArgumentException or System.IO.InvalidDataException or OverflowException){return false;}
        return offer is not null;
    }

    private bool ReserveDeferredFinancialCell(EditableEstimateRow row,string input,Func<bool>? editorCurrent,Action? editorAccepted)
    {
        if(!DeferredFinancialEditorReady(row,out var offer)||offer?.Reserve(input) is not {} reservation||
            editorCurrent?.Invoke()==false||_scopedCellBurst is not {} burst||_scopedEstimateFinancial is not {} basis||
            !ReferenceEquals(offer.Original,basis.Original)||!ReferenceEquals(offer.Row,row.Source))return false;
        var tail=new DeferredFinancialTail(burst,basis,reservation,row,EstimateGrid.ItemsSource,_scopedEstimateVisit,_scopedSession,
            _cellRecovery.Begin([row.Id],"price",input,row.Source.Name));
        // Reserve before any overlay/binding callback or background CPU. The
        // typed input is now recoverable even though it has no SQL intent yet.
        burst.DeferredFinancial=tail;
        bool Current()=>ReferenceEquals(burst.DeferredFinancial,tail)&&ScopedCellBurstCurrent(burst)&&
            ReferenceEquals(tail.Basis,_scopedEstimateFinancial)&&ReferenceEquals(tail.Items,EstimateGrid.ItemsSource)&&
            tail.Visit==_scopedEstimateVisit&&tail.Session==_scopedSession&&
            ReferenceEquals(tail.Reservation.Offer.Row,row.Source)&&
            LinkedPhysicalRootEditor(row)&&editorCurrent?.Invoke()!=false;
        try
        {
            if(!Current())throw new SqlWriteDependencyException("Владелец отложенной цены изменился.");
            tail.Preview=BeginScopedPricePreview(row,"price",input,nativeChange:reservation.Change,capturePriceEdit:edit=>tail.PriceToken=edit);
            if(tail.Preview is null||tail.PriceToken is not {} token||!row.OwnsPendingPriceEdit(token)||!Current())throw new SqlWriteDependencyException("Не удалось удержать отложенную цену.");
            // Like other prepared FIFO reservations, this marks the precise
            // WPF editor as locally accepted, NOT a SQL receipt or a new writer.
            try{editorAccepted?.Invoke();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
            StartupTrace.Mark("ui_input_deferred_full_graph_cell");
            // Do not make up a sum while the full native graph still conflicts.
            SetStatus("Цена в очереди; общие итоги после проверки предыдущей правки.",false);
            return true;
        }
        catch(Exception ex)
        {
            RejectDeferredFinancialTail(burst,ex.Message);
            return false;
        }
    }

    private void RejectDeferredFinancial(DeferredFinancialTail tail,string error)
    {
        if(tail.PriceToken is {} token)tail.Row.CompletePendingPriceEdit(token,PendingCellOutcome.Rejected);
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
        RejectDeferredFinancial(tail,error);
    }

    // Called at the actual parent publication boundary, while old cursor,
    // attached burst, identity and receipts still belong to this editor.
    private void StageDeferredFinancialReadback(EstimateLoad loaded,bool continuation,long request)
    {
        if(_scopedCellBurst is not {} burst||burst.DeferredFinancial is not {} tail)return;
        var offer=tail.Reservation.Offer;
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
        if(tail.Visit!=_scopedEstimateVisit){Refuse("visit");return;}
        if(!ReferenceEquals(tail.Basis,_scopedEstimateFinancial)){Refuse("old_basis");return;}
        if(!ReferenceEquals(burst.Cursor,_scopedCursor)){Refuse("old_cursor");return;}
        if(!ReferenceEquals(burst.Document,_estimate)){Refuse("old_document");return;}
        if(!ReferenceEquals(tail.Items,EstimateGrid.ItemsSource)){Refuse("old_items");return;}
        if(_visibleEstimateMode!="estimate"||!EstimateTablePanel.IsVisible){Refuse("visible_mode");return;}
        if(!LinkedPhysicalRootEditor(tail.Row)){Refuse("old_layout");return;}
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
        if(!tail.Reservation.MatchesRebase(holder.Original,doc,doc.Rows[offer.Row.SortKey],delta))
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
        if(!tail.Reservation.MatchesFixedOnlyRebase(holder.Original,doc,doc.Rows[offer.Row.SortKey],holder.LinkedPriceSeries))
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

    private EstimateRowViewIndex.RetainedPriceOverlay? CaptureDeferredPriceOverlay(EstimateDocument document,EstimateLoad? read,long request)
    {
        if(_deferredFinancialReadback is not {} handoff||handoff.Request!=request||
            !ReferenceEquals(handoff.Loaded,read)||!ReferenceEquals(read.Estimate,document)||
            !ReferenceEquals(read.ScopedCursor,_scopedCursor)||!ReferenceEquals(read.Financial,_scopedEstimateFinancial)||
            read.Financial is not {} basis||_serverConflict||_saveError is not null||
            handoff.Tail.PriceToken is not {} token||!handoff.Tail.Row.OwnsPendingPriceEdit(token))return null;
        var tail=handoff.Tail;
        var old=tail.Reservation.Offer.Row;
        if(!ReferenceEquals(tail.Row.Source,old)||(uint)old.SortKey>=document.Rows.Count||
            !tail.Reservation.MatchesRebase(basis.Original,document,document.Rows[old.SortKey],handoff.Prior))return null;
        return new(tail.Row,document.Rows[old.SortKey],token);
    }

    private void MarkDeferredFinancialPublished(EstimateLoad loaded,long request)
    {
        if(_deferredFinancialReadback is not {} handoff)return;
        long mask=(handoff.Request==request?1:0)|(ReferenceEquals(handoff.Loaded,loaded)?2:0)|
            (ReferenceEquals(loaded.Estimate,_estimate)?4:0)|(ReferenceEquals(loaded.ScopedCursor,_scopedCursor)?8:0)|
            (ReferenceEquals(loaded.Financial,_scopedEstimateFinancial)?16:0)|(!_serverConflict&&_saveError is null?32:0)|
            (!_saveAwaitingReadback&&!_estimateReadbackPublicationPending?64:0)|(_publishedEstimateRevision==_serverRevision?128:0);
        StartupTrace.Sample("deferred_publish_owner_flags",mask);
        if(mask==255)handoff.Published=true;
    }

    // Only after the existing reload finishes and releases its lock.
    // A canceled/stale publication is a definite unsent B, never a replay.
    private void FinishDeferredFinancialReadback(long request,CancellationToken token)
    {
        if(_deferredFinancialReadback is not {} handoff||handoff.Request!=request)return;
        var tail=handoff.Tail;
        var reservation=tail.Reservation;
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
            if(_visibleEstimateMode!="estimate"||!EstimateTablePanel.IsVisible)return Refuse("visible_mode");
            if(HasActiveEstimateEdit())return Refuse("active_editor");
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
            if(visit!=_scopedEstimateVisit)return Refuse("visit");
            if(doc is null||cursor is null||basis is null||row is null)return Refuse("no_source");
            if(!ReferenceEquals(doc,_estimate))return Refuse("new_document");
            if(!ReferenceEquals(cursor,_scopedCursor)||!ReferenceEquals(cursor,_scopedIdentityCursor))return Refuse("new_cursor");
            if(!ReferenceEquals(basis,_scopedEstimateFinancial)||!ReferenceEquals(shown.IdentityCells,_scopedEstimateIdentity))return Refuse("new_basis");
            if(!ReferenceEquals(items,EstimateGrid.ItemsSource)||!LinkedPhysicalRootEditor(row))return Refuse("new_items");
            if(!reservation.MatchesRebase(basis.Original,doc,row.Source,prior) ||
                !reservation.MatchesFixedOnlyRebase(basis.Original,doc,row.Source,basis.LinkedPriceSeries))return Refuse("rebase");
            return true;
        }
        if(!Current()||_scopedWritePending||_reloadCancellation is not null||_refreshing)
        {
            if(_scopedWritePending||_reloadCancellation is not null||_refreshing)Refuse("reload_not_released");
            _deferredFinancialReadback=null;
            RejectDeferredFinancial(tail,"Отложенная цена не перенесена: публикация предыдущей правки изменилась ("+refusal+").");
            return;
        }
        StartupTrace.Mark("deferred_finish_verified");
        // Synchronous transfer of ownership to the ONE existing full-graph
        // writer. All its standard idle/owner/prepare/queue/receipt and Undo
        // checks still execute; the old tail cannot be submitted twice.
        var retained=ReferenceEquals(tail.Row,row)&&tail.PriceToken is {} priceToken&&row!.OwnsPendingPriceEdit(priceToken)?priceToken:null;
        if(retained is null&&tail.PriceToken is {} oldToken)
            tail.Row.CompletePendingPriceEdit(oldToken,PendingCellOutcome.Rejected);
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
        _ = SubmitFinancialInputAsync(row!,"price",reservation.Input,[row!.Id],Current,ordinaryGroup:false,
            deferred:reservation,preparedRecovery:tail.Recovery,deferredPriceEdit:retained);
    }
}
