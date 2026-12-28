using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Purely a display frame. The first merged sale has its actual prepared
    // command; the independent quantity tail owns sealed issued tokens only.
    // No early native command, receipt, readback or navigation authority.
    private sealed record PendingSameMoneyFrame(SummaryMoneyDraft[] Drafts,CostGroupReservation[] Reservations,
        SqlWritePreparedCommand Group,IReadOnlyList<SqlWriteChange>[] Literals,Func<bool> Current);

    private PendingSameMoneyFrame? CapturePendingSameMoney(SummaryProjection baseline,DataGrid grid,Func<bool> current)
    {
        if(!current() || _summaryMode!="same" || _summarySort!="kp" || !ScopedSummaryUnfiltered ||
            _summaryReadOnlyShape || _summaryConfirmedOrder is not null || _summaryMissingOn ||
            baseline.Filtered || !baseline.AmountSnapshot.Exact || !ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot) ||
            _costSummaryData is not {} data || !ReferenceEquals(data,baseline.AmountSnapshot.Data) ||
            _scopedCellBurst is not {SummaryGroupLane:{CompanyBasis:{} basis} lane,Arrival:null} burst ||
            !ReferenceEquals(basis,_scopedSummaryFinancial) || basis.FinancialRoots is not {} roots ||
            !lane.Owner() || lane.RefusedTailError is not null || lane.Reservations.Count is <3 or >SqlWriteQueueMode.MaxPendingCommands ||
            burst.Accepted.Count<1 || burst.Accepted.Count>=lane.Reservations.Count ||
            _summaryMoneyDrafts.Count!=lane.Reservations.Count ||
            grid.ItemsSource is not {} items || grid.Items.Filter is not null ||
            grid.Items.SortDescriptions.Count!=0 || grid.Items.GroupDescriptions?.Count is >0)return null;
        var accepted=burst.Accepted.ToArray();
        var slots=lane.Reservations.ToArray();
        var first=slots[0];var group=accepted[0].Command;
        // The vacant scenario keeps its former path. The separately proved
        // positive group-first lane may contain both positive and vacant qty
        // slots, but each must retain its own immutable opening source.
        var retainedSuppliers=lane.RetainedSameSuppliers;
        var forwardRoles=retainedSuppliers is null?null:new SummaryGroupNativeSource[slots.Length];
        var forwardRows=retainedSuppliers is null?null:new CostSummaryRow[slots.Length][];
        if(retainedSuppliers is not null && (!ReferenceEquals(retainedSuppliers,_scopedSummarySuppliers) ||
            first.SameNumericSource is not {RetainedSuppliers:{} firstSuppliers} || !ReferenceEquals(firstSuppliers,retainedSuppliers)))return null;
        if(first is not {Key:{Mode:SqlCostGroupMode.Same},Field:"price",SummaryMarkup:false,SummaryMissingMayChange:false,
                FinancialReservation:null,MemberIds.Length:>=2,Row:SummaryRow merged,FullMembership:{} full} ||
            !merged.IsMerged || SummaryGroupKey(merged,"same")!=first.Key || !first.MemberIds.SequenceEqual(full) ||
            group.Adapter is not SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true,IsIndependentSummaryMaterialPriceGroup:true} writer ||
            writer.IndependentGroupOwner!=basis.Original.Identity || group.FixtureNonce!=basis.Original.FixtureNonce ||
            !SqlServerCostSummary.UnsignedMaterialOwner(group,_contractId) ||
            SqlSummarySamePendingMoney.SaleGroupLiterals(basis.Original,first.MemberIds,group.Intent.Changes) is not {} sale)return null;

        var byToken=new Dictionary<SqlFinancialGraphCommand.FinancialRootSeries.Reservation,KeyValuePair<Guid,SummaryMoneyDraft>>(ReferenceEqualityComparer.Instance);
        foreach(var pair in _summaryMoneyDrafts)
            if(pair.Value.RootReservation is {} token && !byToken.TryAdd(token,pair))return null;
        if(byToken.Count!=slots.Length-1)return null;

        var drafts=new KeyValuePair<Guid,SummaryMoneyDraft>[slots.Length];
        var literals=new IReadOnlyList<SqlWriteChange>[slots.Length];
        var scopes=new List<SqlWriteScopePlan>();
        var ids=new HashSet<long>();var viewGeneration=_summaryViewRestoreGeneration;
        var nativeNumbers=_scopedSummaryNumbers;
        for(int i=0;i<slots.Length;i++)
        {
            var slot=slots[i];
            if(slot.Row is not SummaryRow row || slot.RefusedBeforeTicket || !slot.MemberIds.SequenceEqual(row.MemberIds) ||
                !ReferenceEquals(slot.Originals,nativeNumbers) || !SummaryMountedAt(row,slot.SummarySlot) ||
                slot.MemberIds.Any(id=>!ids.Add(id)) || ids.Count>SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers ||
                // A real prepared first group already built this exact immutable
                // membership index on its worker. Never scan/build it on Enter.
                CostViewGroups.SummarySame.Existing(data.Rows,MaterialsMerge.IdentityKey(row.Name,row.Unit)) is not {} nativeMembersForDisplay)return null;
            if(forwardRoles is null)
            {
                if(SummarySameVacantNumericSource(row,singleton:i!=0,slot.Field) is not {} vacancy ||
                    !ReferenceEquals(vacancy.Writer,basis) || !ReferenceEquals(vacancy.Display,baseline.AmountSnapshot))return null;
            }
            else
            {
                if(slot.SameNumericSource is not {} held ||
                    (held.RetainedSuppliers is not null && !ReferenceEquals(held.RetainedSuppliers,retainedSuppliers)) ||
                    (i==0 && held.RetainedSuppliers is null) ||
                    ForwardSameMoneyRows(held,basis,slot.MemberIds) is not {} heldMembers)return null;
                // Recheck the same complete native membership against its
                // actual warm index, not the current supplier caption or
                // a projected copy of the row.
                var live=held.RetainedSuppliers is null?SummarySameVacantNumericSource(row,singleton:i!=0,slot.Field):
                    SummarySameRetainedNumericSource(row,singleton:i!=0,slot.Field);
                if(live is null || !ReferenceEquals(live.RetainedSuppliers,held.RetainedSuppliers) ||
                    !ReferenceEquals(live.SourceOnlyQuantityIdentity,held.SourceOnlyQuantityIdentity) ||
                    ForwardSameMoneyRows(live,basis,slot.MemberIds) is not {} liveMembers ||
                    !heldMembers.SequenceEqual(liveMembers,ReferenceEqualityComparer.Instance))return null;
                forwardRoles[i]=held;forwardRows![i]=heldMembers;
            }
            if(i<accepted.Length)
            {
                var item=accepted[i];
                if(!GroupWorkMatches(slot,item) || !PendingOrConfirmedPrice(item) ||
                    slot.FullMembership is not {} nativeMembers || !nativeMembers.SequenceEqual(slot.MemberIds) ||
                    !ExactGroupWorkCommand("summary",slot,item.Command,nativeMembers) ||
                    item.Command.Intent.ClientSessionId!=_scopedSession ||
                    item.Command.Intent.ProtocolEpoch!=burst.Cursor.ProtocolEpoch ||
                    !_summaryMoneyDrafts.TryGetValue(item.Command.Intent.OperationId,out var own) ||
                    !ReferenceEquals(own.DisplayWriter,item.Command) || !ReferenceEquals(own.Inputs,item.Command.Intent.Changes))return null;
                drafts[i]=new(item.Command.Intent.OperationId,own);
            }
            else if(slot.Prepared is not null || slot.FullMembership is not null || slot.ConflictFreePrefix is not null)return null;

            SqlWriteScopePlan scope;
            if(i==0)
            {
                if(drafts[0].Value is not {GroupLabel:not null,RootReservation:null,PriceOwner:null,GroupCombined:null})return null;
                literals[0]=sale;scope=group.DomainScope;
            }
            else
            {
                if(slot is not {Key:null,Field:"qty",FinancialReservation:{} token,MemberIds:[var id]} ||
                    !ReferenceEquals(slot.FinancialBasis,basis) || token.Position!=id || token.Input!=slot.Input ||
                    // The actual issued token's role is checked below,
                    // after resolving its exact original mounted row.
                    roots.ReservationScope(basis.Original,token) is not {} exactScope ||
                    !byToken.TryGetValue(token,out var pending) ||
                    (i<accepted.Length ? !ReferenceEquals(pending.Value,drafts[i].Value) || pending.Key!=drafts[i].Key :
                        pending.Value.DisplayWriter is not null || pending.Value.RootWriter is not null ||
                        pending.Value.Inputs is not [var proposed] || !ReferenceEquals(proposed,token.Change)) ||
                    pending.Value is not {PriceOwner:{} leaf,RootDisplay:{} shown,Rows.Count:1,RootCombined:{} combined} ||
                    !ReferenceEquals(leaf,row) || !ReferenceEquals(combined,pending.Value.Rows) || !ReferenceEquals(row.ShownMoney.Value,shown) ||
                    !_addressedSummaryBefore.TryGetValue(pending.Value,out var opening) || opening.Id!=id ||
                    nativeMembersForDisplay.Take(2).ToArray() is not [var nativeRow] ||
                    !ReferenceEquals(nativeRow,opening))return null;
                var quantity=forwardRoles is null ? SqlSummarySamePendingMoney.QuantityLiteral(basis.Original,roots,token,allowFormula:true) :
                    SameQuantityChange(forwardRoles[i],basis,token,opening);
                if(quantity is null || opening.NativeSaleValues is not {} native || !native.MatchesSaleBefore("qty",quantity.Expected) ||
                    pending.Value.Rows.GetValueOrDefault(id) is not {} next ||
                    next.Qty!=Money.FromDouble((double)quantity.Desired.Value!))return null;
                drafts[i]=pending;literals[i]=[quantity];scope=exactScope;
            }
            if(drafts[i].Value is not {Complete:true,Text:false,TextRows:null,TextBase:null,FixedDocument:false,AwaitStandaloneGroup:false} draft ||
                draft.Rows.Count!=slot.MemberIds.Length || !draft.Rows.Keys.Order().SequenceEqual(slot.MemberIds.Order()) ||
                scopes.Any(prior=>prior.ConflictsWith(scope)))return null;
            scopes.Add(scope);
        }
        if(!ids.SetEquals(lane.Members) || !lane.FullMembers.SetEquals(slots.Take(accepted.Length).SelectMany(r=>r.MemberIds)) ||
            retainedSuppliers is not null && !SqlSummarySameNumericSelection.DisjointForwardSameProcurements(
                retainedSuppliers,forwardRows![0],forwardRows.Skip(1).SelectMany(r=>r).ToArray()))return null;
        // Exact no-navigation owner and unchanged retained draft/token objects.
        // Tails can independently promote after ACK; a new generation runs the
        // regular prepared projection, never this obsolete partial frame.
        bool Owns()
        {
            if(!current() || !ReferenceEquals(burst,_scopedCellBurst) || !ReferenceEquals(lane,burst.SummaryGroupLane) ||
                !lane.Owner() || lane.RefusedTailError is not null || viewGeneration!=_summaryViewRestoreGeneration ||
                !ReferenceEquals(basis,_scopedSummaryFinancial) || !ReferenceEquals(items,grid.ItemsSource) ||
                !ReferenceEquals(nativeNumbers,_scopedSummaryNumbers) || burst.Accepted.Count!=accepted.Length ||
                lane.Reservations.Count!=slots.Length || _summaryMoneyDrafts.Count!=drafts.Length ||
                !ReferenceEquals(lane.RetainedSameSuppliers,retainedSuppliers) ||
                retainedSuppliers is not null && !ReferenceEquals(retainedSuppliers,_scopedSummarySuppliers))return false;
            for(int i=0;i<slots.Length;i++)
                if(!ReferenceEquals(slots[i],lane.Reservations[i]) || slots[i].RefusedBeforeTicket ||
                    !_summaryMoneyDrafts.TryGetValue(drafts[i].Key,out var draft) || !ReferenceEquals(draft,drafts[i].Value) ||
                    slots[i].Row is not SummaryRow row || !SummaryMountedAt(row,slots[i].SummarySlot) ||
                    !slots[i].MemberIds.SequenceEqual(row.MemberIds) ||
                    forwardRoles is not null && (!ReferenceEquals(slots[i].SameNumericSource,forwardRoles[i]) ||
                        !ReferenceEquals(ForwardSameMoneyRows(forwardRoles[i],basis,slots[i].MemberIds),forwardRows![i])) ||
                    (i<accepted.Length ? !ReferenceEquals(accepted[i],burst.Accepted[i]) ||
                        !GroupWorkMatches(slots[i],accepted[i]) || !PendingOrConfirmedPrice(accepted[i]) :
                        slots[i].Prepared is not null || slots[i].FullMembership is not null || slots[i].ConflictFreePrefix is not null) ||
                    (i!=0 && !ReferenceEquals(row.ShownMoney.Value,draft.RootDisplay)))return false;
            return true;
        }
        return Owns()?new(drafts.Select(d=>d.Value).ToArray(),slots,group,literals,Owns):null;
    }

    private sealed record PendingSameMoneyResult(PreparedSummaryProjection View,Dictionary<string,SummaryRow> Groups,ContractTotals Contract);

    private static PendingSameMoneyResult? PreparePendingSameMoney(PendingSameMoneyFrame frame,SummaryProjection baseline,
        EstimateDocument estimate,SummaryProjectionOptions options,SummaryPreparationCache cache,SummaryRawProjection? raw,CancellationToken token)
    {
        var data=baseline.AmountSnapshot.Data;
        var maps=frame.Drafts.Select(d=>d.Rows).ToArray();
        var next=OverlaySummaryDraftRows(data,baseline,null,maps,options.MissingMask,out var sameMembers,out var projectionBasis,token);
        if(next is null || !sameMembers ||
            SqlServerCostSummary.PreviewContract(estimate,data,frame.Literals,token) is not {} contract)return null;
        next=next with {DocumentTotals=contract,SmrContract=contract.Smr,Origin=null};
        var rawDisplay=raw is null?null:SummaryRawForecastProjection(data,next,raw.Publication,raw.Cursor,[frame.Group],token,baseline);
        var ids=maps.SelectMany(m=>m.Keys).ToHashSet();
        var groups=new Dictionary<string,SummaryRow>(StringComparer.Ordinal);
        // Singleton row-local money already belongs to its typed reservation.
        // Publish only the affected merged group and the canonical whole footer.
        var projected=PrepareSummaryProjection(next,options,token,
            projectionBasis is null?cache:cache with {Amounts=projectionBasis},rawSales:rawDisplay,aggregateReady:row=>
            {
                if(row.IsTotalRow||row.IsMerged&&row.MemberIds.Any(ids.Contains))
                    groups.Add(SummaryRowSequence.Identity(row),row);
            });
        return projected.Result is {Filtered:false,AmountSnapshot.Exact:true} && projected.Result.Shown==baseline.Shown && groups.Count==2
            ? new(projected,groups,contract):null;
    }
}