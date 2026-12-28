using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One retained, read-only recovery of an already-confirmed native FIFO.
    // The failed publication still retires the editable revision; this token
    // can never authorize an editor or dispatch another write.
    private readonly record struct ConfirmedReadbackFailureOwner(CellReadback? Readback,EstimateDocument Document,ScopedCells Cells,
        (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[] Writes,ScopedCellBurst Burst,
        ContractCellSaveQueue Queue,SqlWriteFeedCursor Cursor,SqlWriteFeedCursor? Observed,
        SqlWriteFeedCursor? AttachFloor,string Nonce,string Connection,int Contract,Guid Session,long Visit,
        string Mode,string Revision);
    private sealed class ConfirmedReadbackFailure(ConfirmedReadbackFailureOwner owner)
    {
        internal ConfirmedReadbackFailureOwner Owner {get;}=owner;
        internal bool ReadStarted {get;set;}
    }

    private bool ConfirmedReadbackOwnerCurrent(ConfirmedReadbackFailureOwner owner) =>
        _saveAwaitingReadback && !_serverConflict && _saveError is null && _scopedUnresolved is null &&
        !_scopedWritePending && Volatile.Read(ref _pendingWrites)==0 && ScopedQueuePending==0 &&
        !_estimateReadbackPublicationPending && !_detached && IsLoaded && IsVisible && IsEnabled &&
        !_reloadAfterAttach && !HasActiveEstimateEdit() && !HasActiveCostGridEdit() &&
        !_moveOwnedReadback && _deletePreview is null && _movePreview is null && _bulkInsertPreview is null &&
        !DeferredFinancialPending && !_inlineStagesOn && !_stageReadbackRequired &&
        _scopedStageReadbacks.Count==0 && _scopedConfirmedReadback is null &&
        ReferenceEquals(owner.Burst,_scopedCellBurst) && ReferenceEquals(owner.Queue,_scopedQueue) &&
        !owner.Queue.Blocked && ReferenceEquals(owner.Document,_estimate) && !owner.Document.Locked &&
        ReferenceEquals(owner.Cells,_scopedCells) && ReferenceEquals(owner.Cursor,_scopedCursor) &&
        !owner.Cursor.IsPartial && ReferenceEquals(owner.Observed,_scopedFeedCursor) &&
        ReferenceEquals(owner.AttachFloor,_scopedAttachFloor) && owner.Nonce==_scopedReadNonce &&
        owner.Connection==_sqlConnectionString && owner.Contract==_contractId && owner.Session==_scopedSession &&
        owner.Visit==_scopedEstimateVisit && owner.Mode==_visibleEstimateMode && owner.Revision==_serverRevision &&
        ReferenceEquals(owner.Burst.Document,owner.Document) && ReferenceEquals(owner.Burst.Cursor,owner.Cursor) &&
        owner.Burst.Nonce==owner.Nonce && owner.Burst.Connection==owner.Connection && owner.Burst.Arrival is null &&
        owner.Burst.StageSnapshot is null && !owner.Burst.Running && owner.Burst.Pending.Count==0 &&
        owner.Burst.Preparation.IsCompletedSuccessfully && owner.Burst.Next==owner.Burst.Accepted.Count &&
        owner.Burst.Accepted.Count is >=1 and <=SqlWriteQueueMode.MaxPendingCommands &&
        _scopedCellReadbackEpoch==owner.Cursor.ProtocolEpoch &&
        !(_financialRootPassive is {} cross && ReferenceEquals(cross.Burst,owner.Burst)) &&
        (owner.Mode=="estimate" ? owner.Burst.CostTabOwner is null :
            owner.Mode is ("materials" or "summary" or "totals") &&
            (owner.Burst.CostTabReadOwner??owner.Burst.CostTabOwner)?.Invoke()==true);

    // Reconstruct the same original native packet, with all existing route
    // proofs from CollectCellReadback. Only its revision check may recognize
    // the retained read-only token; every editor keeps requiring publication.
    private bool CanCollectRetainedConfirmedReadback(ConfirmedReadbackFailure? retained) =>
        retained is not null && _publishedEstimateRevision.Length==0 &&
        _refreshing && _reloadCancellation is {IsCancellationRequested:false} &&
        ReferenceEquals(retained.Owner.Burst.ReadbackFailure,retained) && ConfirmedReadbackOwnerCurrent(retained.Owner);

    // A pure native identity FIFO intentionally uses the canonical full reader.
    // It may retain that same read after an exception, without inventing cells.
    private bool FullIdentityReadbackReady(ScopedCellBurst burst) =>
        _visibleEstimateMode=="estimate" &&
        burst is {FinancialRootBasis:null,GroupLane:null,PurchasePair:null,CompanyRows:null,AddressedPurchaseLane:false,
            LinkedPriceSeries:null,Arrival:null,StageSnapshot:null} && OrdinaryIdentityTextPrefix(burst);

    private bool SameConfirmedReadback(ConfirmedReadbackFailureOwner owner,CellReadback? fresh)
    {
        var before=owner.Readback;
        static bool SameJournal(SqlWriteReceipt[]? a,SqlWriteReceipt[]? b) =>
            a is null ? b is null : b is not null && a.Length==b.Length &&
                a.Zip(b).All(x=>ReferenceEquals(x.First,x.Second));
        static bool SameFifo((ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[]? a,
            (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[]? b) =>
            a is null ? b is null : b is not null && a.Length==b.Length &&
                a.Zip(b).All(x=>ReferenceEquals(x.First.Adapter,x.Second.Adapter)&&ReferenceEquals(x.First.Receipt,x.Second.Receipt));
        static bool SameNotes(IReadOnlyDictionary<long,SqlNoteWriteBaseline>? a,
            IReadOnlyDictionary<long,SqlNoteWriteBaseline>? b) =>
            a is null ? b is null : b is not null && a.Count==b.Count &&
                a.All(p=>b.TryGetValue(p.Key,out var value)&&ReferenceEquals(value,p.Value));

        if((before is null)!=(fresh is null) || before is null && !FullIdentityReadbackReady(owner.Burst))return false;
        if(before is not null && fresh is not null && (!ReferenceEquals(fresh.Document,before.Document) || !ReferenceEquals(fresh.Cells,before.Cells) ||
            !ReferenceEquals(fresh.FinancialRootOriginal,before.FinancialRootOriginal) ||
            !ReferenceEquals(fresh.CompanyFirstMaterialPair?.Supplier,before.CompanyFirstMaterialPair?.Supplier) ||
            !ReferenceEquals(fresh.CompanyFirstMaterialPair?.Number,before.CompanyFirstMaterialPair?.Number) ||
            !ReferenceEquals(fresh.CompanyFirstMaterialPair?.Command,before.CompanyFirstMaterialPair?.Command) ||
            !ReferenceEquals(fresh.LinkedPriceSeries,before.LinkedPriceSeries) ||
            !ReferenceEquals(fresh.FinancialNoteSeries,before.FinancialNoteSeries) ||
            !ReferenceEquals(fresh.FinancialIdentitySource,before.FinancialIdentitySource) ||
            !ReferenceEquals(fresh.Expense,before.Expense) || !ReferenceEquals(fresh.HeaderOriginal,before.HeaderOriginal) ||
            !ReferenceEquals(fresh.MixedTotals,before.MixedTotals) || !Equals(fresh.Structure,before.Structure) ||
            fresh.MixedRootCount!=before.MixedRootCount || !(fresh.MixedRootSlots??[]).SequenceEqual(before.MixedRootSlots??[]) ||
            !SameNotes(fresh.FinancialNoteOriginals,before.FinancialNoteOriginals) || fresh.SummaryGroupWork!=before.SummaryGroupWork ||
            !ReferenceEquals(fresh.GroupSource?.Basis,before.GroupSource?.Basis) || !ReferenceEquals(fresh.GroupSource?.Identity,before.GroupSource?.Identity) ||
            fresh.GroupSource?.Mode!=before.GroupSource?.Mode || fresh.MaterialsScalarGroupWork!=before.MaterialsScalarGroupWork ||
            !SameJournal(before.Journal,fresh.Journal) || !SameFifo(before.ParentFifo,fresh.ParentFifo) ||
            !SameFifo(before.Writes,fresh.Writes)))
            return false;

        // Exact durable-positive completions in actual accepted order, not
        // just the terminal targets or matching currently displayed values.
        var writes=fresh?.Writes??owner.Writes;
        if(writes.Length!=owner.Burst.Accepted.Count || !SameFifo(owner.Writes,writes))return false;
        var terminal=new Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>();
        for(int i=0;i<writes.Length;i++)
        {
            var input=owner.Burst.Accepted[i];
            if(!input.Completion.IsCompletedSuccessfully ||
                !ScopedQueueIntentCurrent(input.Command,owner.Connection,owner.Nonce,owner.Cursor.ProtocolEpoch) ||
                !SqlWriteReceipt.IsConfirmed(owner.Session,input.Command.Intent,input.Completion.Result.ScopedResult) ||
                input.ConfirmedReceipt is not {Changes.Count:>0} receipt ||
                !ReferenceEquals(receipt,input.Completion.Result.ScopedResult?.Receipt) ||
                !ReferenceEquals(writes[i].Adapter,input.Command.Adapter) ||
                !ReferenceEquals(writes[i].Receipt,receipt))return false;
            terminal[receipt.Changes[0].Target]=(input.Command.Adapter,receipt);
        }
        return terminal.Count==_scopedCellReadbacks.Count && terminal.All(p=>
            _scopedCellReadbacks.TryGetValue(p.Key,out var held) &&
            ReferenceEquals(p.Value.Adapter,held.Adapter) && ReferenceEquals(p.Value.Receipt,held.Receipt));
    }

    private void TryRetainConfirmedReadbackFailure(ConfirmedReadbackFailureOwner owner,long request,
        CancellationTokenSource cancellation)
    {
        try
        {
            // Validate against the original published revision before the
            // catch retires it. Rejected native evidence is not retryable.
            if(!_reloadGate.IsLatest(request) || cancellation.IsCancellationRequested ||
                !ReferenceEquals(_reloadCancellation,cancellation) || !_refreshing ||
                _publishedEstimateRevision!=owner.Revision || owner.Revision.Length==0 ||
                owner.Burst.ReadbackFailure is not null || !ConfirmedReadbackOwnerCurrent(owner) ||
                !SameConfirmedReadback(owner,CaptureCellReadback()))return;
            owner.Burst.ReadbackFailure=new(owner);
            if(!_reloadTimer.IsEnabled)RetryEstimatePublication();
            TraceRequiredReadback("confirmed_read_failure_retry_armed");
        }
        catch(Exception ex)
        {
            TraceRequiredReadback("confirmed_read_failure_retry_refused_"+ex.GetType().Name);
        }
    }

    private bool TryCaptureRetainedConfirmedReadback(ConfirmedReadbackFailure retained,long request,
        CancellationTokenSource cancellation,out CellReadback? readback)
    {
        readback=null;
        if(!_reloadGate.IsLatest(request) || !ReferenceEquals(_reloadCancellation,cancellation) ||
            !CanCollectRetainedConfirmedReadback(retained))return false;
        var fresh=CompleteCellReadback(CollectCellReadbackCore(retained));
        if(!SameConfirmedReadback(retained.Owner,fresh))return false;
        // The original native Snapshot and publication still have to prove
        // the entire ordered journal and postimage. Retention already
        // scheduled the one automatic retry. An explicitly requested (or
        // superseding) exact read may still check the same receipts.
        TraceRequiredReadback(retained.ReadStarted?"confirmed_read_failure_retry_read_again":"confirmed_read_failure_retry_read");
        retained.ReadStarted=true;
        readback=fresh;return true;
    }
}
