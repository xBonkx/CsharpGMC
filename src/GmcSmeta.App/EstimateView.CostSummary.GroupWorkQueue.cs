using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Immutable complete selected members occupy the existing FIFO lane before
    // CPU preparation. The native selector checks that exact membership again.
    private sealed record SummaryGroupWorkReservation(ScopedSummaryInlineEdit Edit,string Field,string Input,
        CellEditRecoveryLedger.Attempt Recovery)
    {
        internal SqlWritePreparedCommand? Prepared { get; set; }
        internal bool ExactMembership { get; set; }
    }
    private sealed class SummaryGroupWorkLane(Func<bool> owner)
    {
        internal Func<bool> Owner { get; } = owner;
        internal List<SummaryGroupWorkReservation> Reservations { get; } = new();
        internal HashSet<long> Members { get; } = new();
        internal HashSet<long> Systems { get; } = new();
        internal HashSet<long> FullMembers { get; } = new();
    }

    // Search-only selectors may continue on this same group lane. A missing
    // price filter can change membership on edit; keep it on its existing route.
    private bool SummaryGroupSearchScope => ScopedSummaryUnfiltered ||
        !_summaryMissingOn && _summarySelectedSystems.Count==0 && !string.IsNullOrWhiteSpace(SummarySearch.Text);

    private bool SummaryGroupWorkAvailable(SummaryRow row,string column)
    {
        if(column is not ("w_ucost" or "w_usell") || row is not {Kind:"system",SystemId:>0,
            IsTransport:false,IsFact:false,IsWork:false,HasKids:false,SupplierGroupKey:null,SupplierMixed:false} ||
            !OrdinaryEstimateMoneyOwner || !SummarySupplierSelectionDocument || _doc.CompanyId is not null ||
            _visibleEstimateMode!="summary" || !SummaryPanel.IsVisible || !SummaryDisplayCurrent ||
            _summaryMode!="kp" || _summarySort!="kp" || !SummaryGroupSearchScope || _summaryReadOnlyShape ||
            _summaryConfirmedOrder is not null || _summarySupplierDialogOpen || _summaryProjection.IsPending ||
            _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            _estimate is not { } doc || _scopedCursor is not {IsPartial:false} floor ||
            _scopedSummaryCursor is not {IsPartial:false} cursor || !cursor.IsSameCompletedCheckpoint(floor) ||
            _summaryFeedObserved?.IsSameCompletedCheckpoint(floor)!=true ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            _scopedSummaryNumbers is not { } numbers || _scopedCells is not { } kp ||
            _scopedSummarySuppliers is not { } suppliers || _costSummaryData is not { } data ||
            _summaryAggregateBaseline is not { } baseline || !ReferenceEquals(baseline.AmountSnapshot.Data,data) ||
            !SummaryRowMounted(row) || row.MemberIds.Length is <1 or >SqlNoteWriteBaseline.MaxRefreshPositions ||
            row.MemberIds.Distinct().Count()!=row.MemberIds.Length ||
            ScopedSummaryNumericField(column) is not { } field)return false;
        if(_scopedCellBurst is { } burst)
        {
            if(burst.SummaryGroupLane is not { } lane || !burst.Running || !ScopedCellBurstCurrent(burst,"summary") ||
                lane.Reservations.Count>=SqlWriteQueueMode.MaxPendingCommands ||
                row.MemberIds.Length>SqlNoteWriteBaseline.MaxRefreshPositions-lane.Members.Count ||
                lane.Systems.Contains(row.SystemId) || row.MemberIds.Any(lane.Members.Contains))return false;
        }
        else if(!ScopedSummaryInputReady(doc))return false;
        foreach(var id in row.MemberIds)
        {
            if(id<=0 || !numbers.Numbers.TryGetValue((id,field),out var cell) ||
                !kp.Numbers.TryGetValue((id,"purchase_price"),out var parent) ||
                cell.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
                cell.Identity.ContractId!=_contractId || cell.Identity.ObjectId!=_objectId || cell.Identity.SystemId!=row.SystemId ||
                cell.Identity.ProtocolEpoch!=cursor.ProtocolEpoch || cell.FormulaEvidence.Value is not null ||
                !SqlPlainPositionRead.SameIdentity(cell.Identity,parent.Identity) ||
                !suppliers.TryGetValue(id,out var witness) || !VacantSummarySupplier(witness) || witness.Source.Length!=0 ||
                witness.SystemId!=row.SystemId || witness.ObjectId!=_objectId ||
                (witness.PositionName??"")!=(cell.Identity.Name.Value as string??"") ||
                (witness.Unit??"")!=(cell.Identity.Unit.Value as string??""))return false;
        }
        return true;
    }

    private static bool ExactGroupWorkCommand(SummaryGroupWorkReservation reservation,SqlWritePreparedCommand prepared)
    {
        var ids=reservation.Edit.MemberIds;
        return reservation.ExactMembership && prepared.Adapter is SqlPurchasePriceKeyCommand number &&
            number.OwnedSummarySystemWorkId==reservation.Edit.Selector.SystemId &&
            !number.IsOwnedSummarySupplierWorkCost && ReferenceEquals(number.Intent,prepared.Intent) &&
            SqlPositionNumericPolicy.Column(number.Field)==reservation.Field &&
            number.MatchesOwnedGroupComposition(ids) && prepared.Intent.AtomicGroupId is not null &&
            prepared.Intent.Changes.Count==ids.Length && prepared.Intent.Changes.All(c=>
                c.Target.Entity==SqlWriteEntity.Position && c.Target.Field==reservation.Field &&
                reservation.Edit.NumericOriginals?.Numbers.TryGetValue((c.Target.Id,reservation.Field),out var original)==true &&
                c.Expected.Equals(original.Value)) && reservation.Recovery.PositionIds.SequenceEqual(ids);
    }

    private static bool GroupWorkEnqueue(ScopedCellBurst burst,long id,string field,SqlWritePreparedCommand prepared,
        CellEditRecoveryLedger.Attempt? recovery) => burst.SummaryGroupLane is { } lane &&
        burst.Accepted.Count<lane.Reservations.Count && lane.Reservations[burst.Accepted.Count] is { } own &&
        ReferenceEquals(own.Prepared,prepared) && ReferenceEquals(own.Recovery,recovery) && own.Field==field &&
        own.Edit.MemberIds[0]==id && ExactGroupWorkCommand(own,prepared) &&
        burst.Accepted.All(a=>!a.Command.DomainScope.ConflictsWith(prepared.DomainScope));

    private static bool GroupWorkAccepted(ScopedCellBurst burst,ScopedCellInput item) =>
        burst.SummaryGroupLane is { } lane && lane.Reservations.Any(r=>ReferenceEquals(r.Prepared,item.Command) &&
            ReferenceEquals(r.Recovery,item.Recovery) && r.Edit.MemberIds[0]==item.Id && r.Field==item.Field && ExactGroupWorkCommand(r,item.Command));

    private bool CompleteGroupWorkReceipts(ScopedCellBurst burst) => burst is {Running:false,SummaryGroupLane:{ } lane,Arrival:null} &&
        lane.Reservations.Count==burst.Accepted.Count && burst.Accepted.Count>0 && burst.Next==burst.Accepted.Count &&
        burst.Pending.Count==0 && burst.Preparation.IsCompletedSuccessfully && _scopedCellReadbacks.Count==burst.Accepted.Count &&
        burst.Accepted.Select((a,i)=>ReferenceEquals(lane.Reservations[i].Prepared,a.Command) && GroupWorkAccepted(burst,a) &&
            OwnCellReceipt(burst,a)).All(x=>x);

    private bool? TryQueueSummaryGroupWork(ScopedSummaryInlineEdit edit,string input)
    {
        if(!SummaryGroupWorkAvailable(edit.Row,edit.Field))return _scopedCellBurst?.SummaryGroupLane is null?null:false;
        if(!ScopedSummaryInlineAdmissionCurrent(edit) || _estimate is not { } doc || edit.Data is not { } data ||
            ScopedSummaryNumericField(edit.Field) is not { } field || _scopedCells is not { } kp ||
            _scopedSummarySuppliers is not { } suppliers)return false;
        var plan=SummaryRatePlan(edit);var session=_scopedSession;var source=SummaryGrid.ItemsSource;
        var filter=_summaryTransportFilterVersion;var baseline=_summaryAggregateBaseline;
        var options=CaptureSummaryProjectionOptions();
        bool Owner()=>session==_scopedSession && OrdinaryEstimateMoneyOwner && SummarySupplierSelectionDocument &&
            _visibleEstimateMode=="summary" && SummaryPanel.IsVisible && SummaryDisplayOwnerCurrent &&
            _summaryMode=="kp" && _summarySort=="kp" && SummaryGroupSearchScope && edit.Unfiltered==ScopedSummaryUnfiltered &&
            SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(),options) && !_summaryReadOnlyShape &&
            !_summarySupplierDialogOpen && !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
            filter==_summaryTransportFilterVersion && ReferenceEquals(source,SummaryGrid.ItemsSource) &&
            edit.Visit==_summaryFeedVisit && edit.LoadVersion==_summaryLoadVersion && ReferenceEquals(data,_costSummaryData) &&
            ReferenceEquals(baseline,_summaryAggregateBaseline) && ReferenceEquals(edit.NumericOriginals,_scopedSummaryNumbers) &&
            ReferenceEquals(kp,_scopedCells) && ReferenceEquals(suppliers,_scopedSummarySuppliers) &&
            ReferenceEquals(edit.Cursor,_scopedSummaryCursor) && ReferenceEquals(edit.Owner,_scopedCursor) &&
            _summaryFeedObserved?.IsSameCompletedCheckpoint(edit.Observed)==true &&
            ReferenceEquals(doc,_estimate) && edit.Nonce==_scopedReadNonce && edit.Connection==_sqlConnectionString;
        var burst=_scopedCellBurst;
        if(burst is null)
        {
            var origin=new ScopedCellBurst(doc,edit.Owner,edit.Nonce,edit.Connection,null)
                {SummaryGroupLane=new(Owner),CostTabOwner=Owner,CanProjectEstimateMoney=false};
            origin.CostTabReadOwner=()=>!origin.Running && _saveAwaitingReadback && !_scopedWritePending &&
                (Owner() || ReferenceEquals(origin,_scopedCellBurst) && CompleteGroupWorkReceipts(origin) &&
                    OrdinaryEstimateMoneyOwner && SummarySupplierSelectionDocument && session==_scopedSession &&
                    _visibleEstimateMode=="summary" && SummaryPanel.IsVisible && filter==_summaryTransportFilterVersion &&
                    ReferenceEquals(doc,_estimate) && ReferenceEquals(origin.Cursor,_scopedCursor) &&
                    ReferenceEquals(source,SummaryGrid.ItemsSource) && ReferenceEquals(data,_costSummaryData) &&
                    NavigableCellTab is {Mode:"summary",Navigated:true,SummaryOriginReturn:{ } returned} tab &&
                    ReferenceEquals(tab.Burst,origin) && ReferenceEquals(tab.Grid,SummaryGrid) && ReferenceEquals(tab.Rows,source) && returned());
            burst=origin;
        }
        if(burst.SummaryGroupLane is not { } lane || !lane.Owner() || !Owner())return false;
        var queue=GetOrCreateScopedQueue(burst.Connection,burst.Cursor.ProtocolEpoch);
        var recovery=_cellRecovery.Begin(edit.MemberIds,field,input,edit.Row.Name);
        var reservation=new SummaryGroupWorkReservation(edit,field,input,recovery);
        _scopedCellBurst=burst;
        lane.Reservations.Add(reservation);
        lane.Systems.Add(edit.Selector.SystemId);
        foreach(var id in edit.MemberIds)lane.Members.Add(id);
        burst.Pending.Add((edit.MemberIds[0],field));
        var lookup=SummaryDisplayLookup(data);
        Action<PendingCellOutcome>? entered=null;
        burst.Preparation=Prepare(burst.Preparation);
        if(!burst.Running)StartCellBurst(burst,queue);
        if(Owner() && lane.Owner())entered=BeginScopedSummarySalePreview(edit,input);
        return true;

        async Task Prepare(Task prior)
        {
            await Task.Yield();
            try
            {
                await prior;
                bool Current()=>Owner() && lane.Owner() && ScopedCellBurstCurrent(burst,"summary",reserved:true) &&
                    ScopedSummaryInlineAdmissionCurrent(edit);
                if(!Current())throw new SqlWriteDependencyException("Summary group input owner changed.");
                var (prepared,draft,rates,label,fullMembers)=await Task.Run(()=>
                {
                    var cmd=PrepareScopedSummaryRateCommand(plan,input,session);
                    // The worker verifies both the selected physical rows and
                    // the original full group from the same authoritative
                    // snapshot. The SQL writer independently rechecks it.
                    var full=data.Rows.Where(r=>r.SystemId==plan.SystemId).Select(r=>r.Id).ToArray();
                    if(cmd.Adapter is not SqlPurchasePriceKeyCommand number ||
                        !number.MatchesOwnedSummarySystemWorkSelection(plan.SystemId,plan.MemberIds,full))
                        throw new SqlWriteDependencyException("Complete Summary group membership differs.");
                    var rows=SqlServerCostSummary.PreparedMoneyRows(lookup,edit.MemberIds,cmd.Intent.Changes);
                    var frame=EstimateGroups.PreparedRates(edit.MemberIds,field,cmd.Intent.Changes,financialGraph:false);
                    var money=PrepareSummaryMoneyDraft(cmd,rows);
                    var shown=money is {Complete:true,FixedDocument:true} && frame is not null
                        ? PreparedSummaryMoneyLabel(edit.Selector.Kind,edit.Selector.PositionId,edit.Selector.IsTransport,edit.MemberIds,rows):null;
                    if(shown is null || rows.Count!=edit.MemberIds.Length || rows.Values.Any(r=>r is not
                        {Id:>0,Work:false,Kids:false,Fact:false,ProcurementIdentityKnown:true,NativeProcurementId:null,
                            FactPrice:null,ComponentCost:0m,Supplier.Length:0} || r.SystemId!=edit.Selector.SystemId))
                        throw new SqlWriteDependencyException("Exact ordinary group money scope changed.");
                    return (cmd,money,frame,shown,full);
                });
                // Hidden members are never writes, but their selector proof
                // also must be disjoint before anything reaches the FIFO.
                if(!Current() || fullMembers.Any(lane.FullMembers.Contains))
                    throw new SqlWriteDependencyException("Complete Summary group membership overlaps.");
                lane.FullMembers.UnionWith(fullMembers);
                reservation.ExactMembership=true;
                reservation.Prepared=prepared;
                if(!Current() || !ScopedQueueIntentCurrent(prepared,edit.Connection,edit.Nonce,edit.Owner.ProtocolEpoch) ||
                    !EnqueueScopedBurstInput(burst,edit.MemberIds[0],field,input,edit.Row.Name,prepared,()=>
                    {
                        if(!Current())return null;
                        var cell=BeginAdmittedSummaryGroupRate(edit,rates,label,burst);
                        return WithSummaryDraft(cell,prepared,draft,groupEdit:edit);
                    },CaptureScopedSummaryAckIdleRow(doc,edit.Owner,edit.MemberIds),preparedRecovery:recovery))
                    throw new SqlWriteDependencyException("Exact Summary group FIFO admission refused.");
            }
            catch(Exception ex)
            {
                // No later reserved group can acquire a ticket after this refusal.
                _serverConflict=true;_saveError??=ex.Message;
                burst.Pending.Remove((edit.MemberIds[0],field));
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
