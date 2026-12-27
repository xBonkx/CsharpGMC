using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using System.Runtime.CompilerServices;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record CostGroupKey(SqlCostGroupMode Mode,long System,string Name,string Unit,string? Supplier=null)
    {
        internal bool Matches(long system,string? name,string? unit,string? supplier=null)=>Mode==SqlCostGroupMode.System ? system==System :
            (Mode!=SqlCostGroupMode.SupplierSame || string.Equals(Supplier,supplier,StringComparison.Ordinal)) &&
            MaterialsMerge.IdentityKey(name,unit)==(Name,Unit);
    }

    private static CostGroupKey? SummaryGroupKey(SummaryRow row,string mode)
    {
        if(mode=="kp" && row.Kind=="system" && row.SystemId>0 && row.SupplierGroupKey is null)
            return new(SqlCostGroupMode.System,row.SystemId,"","");
        if(mode!="same" || row.Kind!="pos")return null;
        var (name,unit)=MaterialsMerge.IdentityKey(row.Name,row.Unit);
        return new(SqlCostGroupMode.Same,0,name,unit);
    }

    // Immutable complete selected members occupy the existing FIFO lane before
    // CPU preparation. The native selector checks that exact membership again.
    private sealed record CostGroupReservation(CostGroupKey Key,long[] MemberIds,ScopedCells Originals,string Field,string Input,
        object Row,
        CellEditRecoveryLedger.Attempt Recovery)
    {
        internal SqlWritePreparedCommand? Prepared { get; set; }
        internal long[]? FullMembership { get; set; }
        internal SqlWritePreparedCommand[]? ConflictFreePrefix { get; set; }
        internal int SummarySlot { get; init; } = -1;
    }
    private sealed class CostGroupLane(string mode,Func<bool> owner)
    {
        internal string Mode { get; } = mode;
        internal Func<bool> Owner { get; } = owner;
        internal List<CostGroupReservation> Reservations { get; } = new();
        internal HashSet<long> Members { get; } = new();
        internal HashSet<long> FullMembers { get; } = new();
    }

    private sealed record PreparedCostGroupWork(SqlWritePreparedCommand Command,long[] FullMembers,
        Func<Func<bool>,Action<PendingCellOutcome>?> Paint);

    // Both cost tabs can consume the exact admitted company root operands
    // already held by their owned Snapshot, without a new SQL lookup.
    private static (SqlPurchasePriceOriginal Sale,SqlPurchasePriceOriginal Plan)? VacantCompanyGroupPrices(
        ScopedFinancialBasis financial,long id)
    {
        var basis=financial.Original;
        var owner=basis.Identity;
        if(!SqlNoteWriteBaseline.IsIndependentNumericOwner(owner) ||
            basis.IndependentCompanyQuantities?.Contains(id)!=true ||
            financial.FinancialRoots is not {} roots || !roots.CanReserve(basis,id,"price") ||
            !roots.CanReserve(basis,id,"purchase_price") || !roots.Operands.TryGetValue(id,out var operand) ||
            operand.ProcurementId is not null || operand.Fact.Value is not null)return null;
        var identity=operand.Sale.Identity.WithNumericOwner(owner);
        return (new(identity,operand.Sale.Price,operand.Sale.Formulas,SqlPositionNumericField.SalePrice),
            new(identity,operand.Plan.Price,operand.Plan.Formulas,SqlPositionNumericField.PurchasePrice));
    }

    // Text and system selectors are stable under a rate edit. The command
    // retains their displayed subset and independently verifies the full native
    // group. Only the missing-price filter can change membership on edit.
    private bool SummaryGroupSearchScope => !_summaryMissingOn;

    private bool SummaryGroupOrderScope => _summaryMode is "kp" or "same";

    // WPF queries availability several times per keypress. Reuse only the
    // immutable native part, never the current editor, view or FIFO admission.
    private sealed record SummaryGroupNativeProof(CostGroupKey Key,string Field,long Contract,long Object,
        Guid Epoch,SqlSectionIdentity? Owner,long[] Members);
    private readonly ConditionalWeakTable<ScopedCells,SummaryGroupNativeProof> _summaryGroupNative=new();

    private bool SummaryGroupWorkAvailable(SummaryRow row,string column,bool readingOwn=false)
    {
        if(!IsScopedSummaryRate(column) || SummaryGroupKey(row,_summaryMode) is not {} key ||
            row is not {IsTransport:false,HasKids:false} || !OrdinaryEstimateMoneyOwner ||
            _visibleEstimateMode!="summary" || !SummaryPanel.IsVisible || !(readingOwn?SummaryDisplayOwnerCurrent:SummaryDisplayCurrent) ||
            !SummaryGroupOrderScope || !SummaryGroupSearchScope || _summaryReadOnlyShape ||
            _summaryConfirmedOrder is not null || _summarySupplierDialogOpen || _summaryProjection.IsPending ||
            _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            _estimate is not { } doc || _scopedCursor is not {IsPartial:false} floor ||
            _scopedSummaryCursor is not {IsPartial:false} cursor || !cursor.IsSameCompletedCheckpoint(floor) ||
            _summaryFeedObserved?.IsSameCompletedCheckpoint(floor)!=true ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            _scopedSummaryNumbers is not { } numbers || _scopedCells is null || _costSummaryData is not { } data ||
            !ReferenceEquals(_scopedIdentityCursor,floor) || _scopedEstimateIdentity?.Owner is not { } nativeOwner ||
            _scopedStructureIdentity!=nativeOwner || nativeOwner.CompanyId!=_doc.CompanyId ||
            _doc.CompanyId is not null && !SqlNoteWriteBaseline.IsIndependentNumericOwner(nativeOwner) ||
            _summaryAggregateBaseline is not { } baseline || !ReferenceEquals(baseline.AmountSnapshot.Data,data) ||
            !SummaryRowMounted(row) || row.MemberIds.Length is <1 or >SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            ScopedSummaryNumericField(column) is not { } field)return false;
        if(_scopedCellBurst is { } burst)
        {
            if(burst.SummaryGroupLane is not { } lane || !CostGroupLaneAvailable(burst,"summary",readingOwn) ||
                lane.Reservations.Count>=SqlWriteQueueMode.MaxPendingCommands)return false;
            var cohort=lane.Reservations.Where(r=>r.Key==key).ToArray();
            if(cohort.Length==0)
            {
                if(row.MemberIds.Length>SqlPurchasePriceKeyCommand.MaxOwnedPositions-lane.Members.Count ||
                    row.MemberIds.Any(lane.Members.Contains))return false;
            }
            else if(cohort.Any(r=>!ReferenceEquals(r.Originals,numbers) ||
                !r.MemberIds.SequenceEqual(row.MemberIds) || r.Field==field ||
                r.Field is ("price" or "purchase_price") && field is ("price" or "purchase_price")))return false;
        }
        else if(!ScopedSummaryInputReady(doc))return false;
        var members=row.MemberIds;
        var owner=_doc.CompanyId is null?null:nativeOwner;
        if(members.Length>1 && _summaryGroupNative.TryGetValue(numbers,out var cached) &&
            cached.Key==key && cached.Field==field && cached.Contract==_contractId && cached.Object==_objectId &&
            cached.Epoch==cursor.ProtocolEpoch && cached.Owner==owner && members.AsSpan().SequenceEqual(cached.Members))return true;
        var seen=members.Length>1?new HashSet<long>(members.Length):null;
        foreach(var id in members)
        {
            if(id<=0 || seen is not null && !seen.Add(id) || !numbers.Numbers.TryGetValue((id,field),out var cell) ||
                cell.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
                cell.Identity.ContractId!=_contractId || cell.Identity.ObjectId!=_objectId ||
                cell.Identity.ProtocolEpoch!=cursor.ProtocolEpoch || cell.Identity.NumericOwner!=owner ||
                !key.Matches(cell.Identity.SystemId,cell.Identity.Name.Value as string,cell.Identity.Unit.Value as string))return false;
        }
        // The live row exposes a mutable array. Retain one private copy per
        // publication, so an in-place replacement/reorder cannot pass by reference.
        if(seen is not null)_summaryGroupNative.AddOrUpdate(numbers,new(key,field,_contractId,_objectId,
            cursor.ProtocolEpoch,owner,members.ToArray()));
        return true;
    }

    private static bool ExactGroupWorkCommand(string mode,CostGroupReservation reservation,SqlWritePreparedCommand prepared,long[] fullMembership)
    {
        var ids=reservation.MemberIds;
        if(prepared.Adapter is not SqlPurchasePriceKeyCommand number ||
            !(mode=="summary" ? number.IsIndependentSummaryNumericGroup :
                mode=="materials" && number.IsIndependentSummaryMaterialPriceGroup &&
                number.MatchesOwnedSummaryNumericSelection(reservation.Key.Mode,reservation.Key.System,
                    reservation.Key.Name,reservation.Key.Unit,ids,fullMembership,reservation.Key.Supplier)) ||
            !ReferenceEquals(number.Intent,prepared.Intent) || SqlPositionNumericPolicy.Column(number.Field)!=reservation.Field ||
            !number.MatchesOwnedGroupComposition(ids) || prepared.Intent.AtomicGroupId is null ||
            !reservation.Recovery.PositionIds.SequenceEqual(ids))return false;
        var formula=SqlPositionNumericPolicy.HasFormula(number.Field);
        var targets=new HashSet<SqlWriteTarget>();
        return prepared.Intent.Changes.Count==ids.Length*(formula?2:1) && prepared.Intent.Changes.All(c=>
            c.Target.Entity==SqlWriteEntity.Position && targets.Add(c.Target) &&
            reservation.Originals.Numbers.TryGetValue((c.Target.Id,reservation.Field),out var original) &&
            (c.Target.Field==reservation.Field && c.Expected.Equals(original.Value) ||
                formula && c.Target.Field==SqlPositionNumericPolicy.FormulaTarget(number.Field) && c.Expected.Equals(original.FormulaEvidence))) &&
            targets.Select(t=>t.Id).ToHashSet().SetEquals(ids);
    }

    private static bool GroupWorkEnqueue(ScopedCellBurst burst,long id,string field,SqlWritePreparedCommand prepared,
        CellEditRecoveryLedger.Attempt? recovery) => burst.GroupLane is { } lane &&
        burst.Accepted.Count<lane.Reservations.Count && lane.Reservations[burst.Accepted.Count] is { } own &&
        ReferenceEquals(own.Prepared,prepared) && ReferenceEquals(own.Recovery,recovery) && own.Field==field &&
        own.MemberIds[0]==id && own.FullMembership is not null && own.ConflictFreePrefix is {} prefix &&
        GroupWorkPrefixCurrent(burst,prefix);

    private static bool GroupWorkPrefixCurrent(ScopedCellBurst burst,SqlWritePreparedCommand[] prefix)
    {
        if(burst.Accepted.Count!=prefix.Length)return false;
        for(var i=0;i<prefix.Length;i++)
            if(!ReferenceEquals(prefix[i],burst.Accepted[i].Command))return false;
        return true;
    }

    private static bool GroupWorkMatches(CostGroupReservation reservation,ScopedCellInput item) =>
        ReferenceEquals(reservation.Prepared,item.Command) && ReferenceEquals(reservation.Recovery,item.Recovery) &&
        reservation.MemberIds[0]==item.Id && reservation.Field==item.Field &&
        reservation.FullMembership is not null && reservation.ConflictFreePrefix is not null;

    private static bool GroupWorkAccepted(ScopedCellBurst burst,ScopedCellInput item) =>
        burst.GroupLane is { } lane && lane.Reservations.Any(r=>GroupWorkMatches(r,item));

    // The previous group may reach its own terminal ACK while the next
    // exact editor is still open. That editor correctly defers readback;
    // it must also be able to append to the confirmed but unpublished FIFO.
    // An active, unpublished reader can be superseded only by BeginningEdit
    // after proving the whole positive group prefix and the exact new selector.
    private bool CostGroupLaneAvailable(ScopedCellBurst burst,string mode,bool readingOwn=false) =>
        readingOwn ? CanContinueCostGroupReadback(burst,mode) :
        burst.Running ? burst.GroupLane?.Mode==mode && ScopedCellBurstCurrent(burst,mode) :
            CompleteIdleCostGroupLane(burst,mode);

    private bool CompleteIdleCostGroupLane(ScopedCellBurst burst,string mode) =>
        !burst.Running && burst.GroupLane?.Mode==mode && _saveAwaitingReadback && !_scopedWritePending &&
        ScopedQueuePending==0 && ScopedCellBurstCurrent(burst,mode) && CompleteGroupWorkReceipts(burst);

    private bool CompleteGroupWorkReceipts(ScopedCellBurst burst) => burst is {Running:false,GroupLane:{ } lane,Arrival:null} &&
        lane.Reservations.Count==burst.Accepted.Count && burst.Accepted.Count>0 && burst.Next==burst.Accepted.Count &&
        burst.Pending.Count==0 && burst.Preparation.IsCompletedSuccessfully && _scopedCellReadbacks.Count==burst.Accepted.Count &&
        ExactGroupWorkReceiptPrefix(burst,burst.Accepted.Count);

    private bool ExactGroupWorkReceiptPrefix(ScopedCellBurst burst,int count) =>
        burst.GroupLane is {} lane && count>0 && count<=burst.Accepted.Count && count<=lane.Reservations.Count &&
        burst.Accepted.Take(count).Select((a,i)=>GroupWorkMatches(lane.Reservations[i],a) &&
            lane.Reservations[i].ConflictFreePrefix!.Length==i && OwnCellReceipt(burst,a)).All(x=>x);

    private static bool CostGroupReadOwnerCurrent(InputReadback lease,string mode) =>
        lease.Burst.GroupLane is {} lane && lane.Mode==mode && lane.Owner() &&
        lease.Count==lease.Burst.Accepted.Count;

    private bool CanContinueCostGroupReadback(ScopedCellBurst burst,string mode) =>
        _inputReadback is {} lease && lease.Mode==mode && ReferenceEquals(lease.Burst,burst) &&
        CostGroupReadOwnerCurrent(lease,mode) && InputVisitCurrent(lease) &&
        CanContinueInputReadback(lease.Request,lease.Read,burst);

    private bool TryContinueCostGroupReadback(string mode) => TryContinueScopedInputReadback(mode,costGroupReadback:true);

    private bool? TryQueueSummaryGroupWork(ScopedSummaryInlineEdit edit,string input,Action? onReserved=null)
    {
        if(!SummaryGroupWorkAvailable(edit.Row,edit.Field))return _scopedCellBurst?.SummaryGroupLane is null?null:false;
        if(!ScopedSummaryInlineAdmissionCurrent(edit) || _estimate is not { } doc || edit.Data is not { } data ||
            ScopedSummaryNumericField(edit.Field) is not { } field || _scopedCells is not { } kp ||
            SummaryGroupKey(edit.Row,edit.Mode) is not {} key)return false;
        var plan=SummaryRatePlan(edit);var session=_scopedSession;var source=SummaryGrid.ItemsSource;
        var filter=_summaryTransportFilterVersion;var baseline=_summaryAggregateBaseline;
        var options=CaptureSummaryProjectionOptions();
        bool Owner()=>session==_scopedSession && OrdinaryEstimateMoneyOwner &&
            _visibleEstimateMode=="summary" && SummaryPanel.IsVisible && SummaryDisplayOwnerCurrent &&
            _summaryMode==edit.Mode && SummaryGroupOrderScope && SummaryGroupSearchScope && edit.Unfiltered==ScopedSummaryUnfiltered &&
            SummaryOptionsStillCurrent(options) && !_summaryReadOnlyShape &&
            !_summarySupplierDialogOpen && !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
            filter==_summaryTransportFilterVersion && ReferenceEquals(source,SummaryGrid.ItemsSource) &&
            edit.Visit==_summaryFeedVisit && edit.LoadVersion==_summaryLoadVersion && ReferenceEquals(data,_costSummaryData) &&
            ReferenceEquals(baseline,_summaryAggregateBaseline) && ReferenceEquals(edit.NumericOriginals,_scopedSummaryNumbers) &&
            ReferenceEquals(kp,_scopedCells) &&
            ReferenceEquals(edit.Cursor,_scopedSummaryCursor) && ReferenceEquals(edit.Owner,_scopedCursor) &&
            _summaryFeedObserved?.IsSameCompletedCheckpoint(edit.Observed)==true &&
            ReferenceEquals(doc,_estimate) && edit.Nonce==_scopedReadNonce && edit.Connection==_sqlConnectionString;
        var burst=_scopedCellBurst;
        if(burst is null)
        {
            var origin=new ScopedCellBurst(doc,edit.Owner,edit.Nonce,edit.Connection,null)
                {GroupLane=new("summary",Owner),CostTabOwner=Owner,CanProjectEstimateMoney=false};
            origin.CostTabReadOwner=()=>!origin.Running && _saveAwaitingReadback && !_scopedWritePending &&
                (Owner() || ReferenceEquals(origin,_scopedCellBurst) && CompleteGroupWorkReceipts(origin) &&
                    OrdinaryEstimateMoneyOwner && session==_scopedSession &&
                    _visibleEstimateMode=="summary" && SummaryPanel.IsVisible && filter==_summaryTransportFilterVersion &&
                    ReferenceEquals(doc,_estimate) && ReferenceEquals(origin.Cursor,_scopedCursor) &&
                    ReferenceEquals(source,SummaryGrid.ItemsSource) && ReferenceEquals(data,_costSummaryData) &&
                    NavigableCellTab is {Mode:"summary",Navigated:true,SummaryOriginReturn:{ } returned} tab &&
                    ReferenceEquals(tab.Burst,origin) && ReferenceEquals(tab.Grid,SummaryGrid) && ReferenceEquals(tab.Rows,source) && returned());
            burst=origin;
        }
        if(burst.SummaryGroupLane is not { } lane || !lane.Owner() || !Owner() ||
            edit.NumericOriginals is not { } originals)return false;
        var lookup=SummaryDisplayLookup(data);
        return QueueCostGroup(burst,new(key,edit.MemberIds,originals,field,input,edit.Row,
            _cellRecovery.Begin(edit.MemberIds,field,input,edit.Row.Name)){SummarySlot=_summaryLastMountedSlot},edit.Row.Name,Owner,
            ()=>ScopedSummaryInlineAdmissionCurrent(edit),()=>BeginScopedSummarySalePreview(edit,input),
            priorWriters=>
            {
                var cmd=PrepareScopedSummaryRateCommand(plan,input,session,independentGroupRates:true);
                var full=data.Rows.Where(r=>key.Matches(r.SystemId,r.Name,r.Unit)).Select(r=>r.Id).ToArray();
                if(cmd.Adapter is not SqlPurchasePriceKeyCommand number ||
                    !number.MatchesOwnedSummaryNumericSelection(key.Mode,key.System,key.Name,key.Unit,plan.MemberIds,full))
                    throw new SqlWriteDependencyException("Complete Summary group membership differs.");
                var rows=SqlServerCostSummary.PreparedMoneyRows(lookup,edit.MemberIds,cmd.Intent.Changes);
                var frame=EstimateGroups.PreparedRates(edit.MemberIds,field,cmd.Intent.Changes,financialGraph:false);
                var money=PrepareSummaryMoneyDraft(cmd,rows);
                var jointWriters=priorWriters.Append(number).ToArray();
                var joint=priorWriters.Length==0?rows:SqlServerCostSummary.ComposeSummaryPriceInputs(lookup,jointWriters);
                if(joint is null)throw new SqlWriteDependencyException("Independent Summary group fields changed.");
                if(priorWriters.Length!=0)money=money with {GroupCombined=(jointWriters,joint)};
                var shown=money is {Complete:true} && frame is not null
                    ? PreparedSummaryMoneyLabel(edit.Selector.Kind,edit.Selector.PositionId,edit.Selector.IsTransport,edit.MemberIds,joint):null;
                if(shown is null || rows.Count!=edit.MemberIds.Length || rows.Values.Any(r=>r is not
                    {Id:>0,Kids:false,ProcurementIdentityKnown:true,ComponentCost:0m} ||
                    field=="purchase_price" && (r.Fact || r.FactPrice is not null) || !key.Matches(r.SystemId,r.Name,r.Unit)))
                    throw new SqlWriteDependencyException("Exact ordinary group money scope changed.");
                return new(cmd,full,current=>
                {
                    if(!current())return null;
                    var cell=BeginAdmittedSummaryGroupRate(edit,frame,shown,burst);
                    if(cell is not null && money.GroupCombined is not null && current())
                        ReplaceSummaryAggregateLabel(SummaryAggregateLabels,_summaryPaintedGroups,edit.Row,shown);
                    return WithSummaryDraft(cell,cmd,money,groupEdit:edit);
                });
            },()=>CaptureScopedSummaryAckIdleRow(doc,edit.Owner,edit.MemberIds),onReserved);
    }

    // Both cost tabs reserve the same kind of grouped edit before CPU work.
    // Only the native selector, renderer and terminal read route are tab-specific.
    private bool QueueCostGroup(ScopedCellBurst burst,CostGroupReservation reservation,string caption,Func<bool> owner,
        Func<bool> editCurrent,Func<Action<PendingCellOutcome>?> beginEntered,
        Func<SqlPurchasePriceKeyCommand[],PreparedCostGroupWork> prepare,Func<Action?>? finishRow=null,Action? onReserved=null)
    {
        if(burst.GroupLane is not { } lane || !lane.Owner() || !owner())return false;
        var (key,ids,_,field,input,_,recovery)=reservation;
        var queue=GetOrCreateScopedQueue(burst.Connection,burst.Cursor.ProtocolEpoch);
        _scopedCellBurst=burst;
        lane.Reservations.Add(reservation);
        lane.Members.UnionWith(ids);
        burst.Pending.Add((ids[0],field));
        // This is the actual immutable reservation, before any WPF preview or
        // status callback can reenter CellEditEnding for its existing editor.
        onReserved?.Invoke();
        Action<PendingCellOutcome>? entered=null;
        burst.Preparation=PrepareReserved(burst.Preparation);
        if(!burst.Running)StartCellBurst(burst,queue);
        if(owner() && lane.Owner())entered=beginEntered();
        return true;

        async Task PrepareReserved(Task prior)
        {
            await Task.Yield();
            try
            {
                await prior;
                bool Current()=>owner() && lane.Owner() && ScopedCellBurstCurrent(burst,lane.Mode,reserved:true) && editCurrent();
                if(!Current())throw new SqlWriteDependencyException("Cost group input owner changed.");
                var priorCohort=lane.Reservations.TakeWhile(r=>!ReferenceEquals(r,reservation)).Where(r=>r.Key==key).ToArray();
                if(priorCohort.Any(r=>r.Prepared?.Adapter is not SqlPurchasePriceKeyCommand || r.FullMembership is null))
                    throw new SqlWriteDependencyException("Exact preceding cost group is missing.");
                var priorWriters=priorCohort.Select(r=>(SqlPurchasePriceKeyCommand)r.Prepared!.Adapter).ToArray();
                // Earlier preparations have now completed and own real FIFO
                // tickets. Freeze that prefix; a later reservation cannot
                // publish its command before this preparation has finished.
                var prefix=burst.Accepted.Select(a=>a.Command).ToArray();
                var (prepared,fullMembers,paint)=await Task.Run(()=>
                {
                    var result=prepare(priorWriters);
                    // This immutable command's complete member/operand proof
                    // is expensive for a large group. Check it once before
                    // publishing the reservation, not again for every ACK
                    // or every previously accepted draft on the dispatcher.
                    if(!ExactGroupWorkCommand(lane.Mode,reservation,result.Command,result.FullMembers))
                        throw new SqlWriteDependencyException("Exact cost group command differs from its reservation.");
                    if(prefix.Any(p=>p.DomainScope.ConflictsWith(result.Command.DomainScope)))
                        throw new SqlWriteDependencyException("Exact cost group command conflicts with the accepted FIFO.");
                    return result;
                });
                // Hidden members may be shared only by the same independently
                // proved selector; another group must remain physically disjoint.
                if(!Current() || !GroupWorkPrefixCurrent(burst,prefix) || (priorCohort.Length==0 ? fullMembers.Any(lane.FullMembers.Contains) :
                    priorCohort.Any(r=>!r.FullMembership!.SequenceEqual(fullMembers))))
                    throw new SqlWriteDependencyException("Complete cost group membership overlaps or changed.");
                lane.FullMembers.UnionWith(fullMembers);
                reservation.FullMembership=fullMembers;
                reservation.ConflictFreePrefix=prefix;
                reservation.Prepared=prepared;
                if(!Current() || !ScopedQueueIntentCurrent(prepared,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
                    !EnqueueScopedBurstInput(burst,ids[0],field,input,caption,prepared,()=>paint(Current),
                        finishRow?.Invoke(),preparedRecovery:recovery))
                    throw new SqlWriteDependencyException("Exact cost group FIFO admission refused.");
            }
            catch(Exception ex)
            {
                // No later reserved group can acquire a ticket after this refusal.
                _serverConflict=true;_saveError??=ex.Message;
                burst.Pending.Remove((ids[0],field));
                _cellRecovery.RecordFailure(recovery,false,ex.Message);
                InvalidateScopedBurstMoney(burst);
                ScheduleCellRecoveryReport();
            }
            finally
            {
                // A successfully admitted group has replaced this tentative
                // token. Otherwise release exactly its local input on failure.
                NotifyPendingCellOutcome(entered,PendingCellOutcome.Rejected);
            }
        }
    }
}
