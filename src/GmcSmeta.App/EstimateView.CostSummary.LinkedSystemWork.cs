using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One whole mounted unfiltered System, not the ordinary grouped
    // independent-root writer and not a one-member synthetic group.
    // Same exact read-only optional acquisition used by AN scalar. The
    // full AO route remains the safe fallback before native dispatch only.
    private static async Task<SqlFinancialGraphCommand?> TryPrepareLinkedSummarySystemWorkNativeAsync(LinkedSummarySystemWorkOffer offer,
        string nonce,string connection,string input,Guid session)
    {
        try
        {
            return await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:offer.Tab.Cursor);
                if(checkpoint.HistoryLost||!checkpoint.Cursor.IsSameCompletedCheckpoint(offer.Parent.Cursor)||
                    !checkpoint.Cursor.IsSameCompletedCheckpoint(offer.Tab.Cursor)||!checkpoint.EnabledKinds.Contains(SqlFinancialGraphCommand.FixtureKind))return null;
                return SqlFinancialGraphCommand.TryPrepareAddressedLinkedSystemWork(conn,tx,offer.Native,offer.Tab.Cursor,input,Guid.NewGuid(),session,ct);
            },default);
        }
        catch(SqlException){return null;}
    }

    private sealed record LinkedSummarySystemWorkOffer(ScopedFinancialBasis Parent,ScopedFinancialBasis Tab,
        SqlFinancialGraphCommand.LinkedSystemWorkOpening Native,Func<bool> Owner);

    private LinkedSummarySystemWorkOffer? CaptureLinkedSummarySystemWork(SummaryRow row,string column,EstimateDocument document,
        LinkedSummaryWorkLane? continuation=null,LinkedSummarySystemTail? rebasing=null)
    {
        // Only this concrete lane/terminal tail may use the borrowed opening
        // or its exactly confirmed fresh native rebase. No generic predicate.
        bool ContinuationCurrent()=>continuation is {} lane&&(rebasing is null ?
            LinkedSummaryWorkOpeningCurrent(lane)&&lane.Following.Count==0&&lane.SystemFollowing is null :
            _scopedEstimateFinancial is {} parentNow&&_scopedSummaryFinancial is {} tabNow&&OwnsLinkedSystemTail(lane,rebasing,parentNow,tabNow));
        if(column is not ("w_ucost" or "w_usell")||!LinkedSummaryWorkSurface()||
            (continuation is null ? rebasing is not null||!ScopedSummaryInputReady(document)||_linkedSummaryWorkLane is not null : !ContinuationCurrent())||
            document.SmrMode!="sum"||row is not
                {Kind:"system",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,SupplierGroupKey:null,MemberIds.Length:>=2 and <=8}||
            row.SystemId<=0||!SummaryRowMounted(row)||!SummaryDisplayOwnerCurrent||
            _scopedEstimateFinancial is not {} parent||_scopedSummaryFinancial is not {} tab||
            !FinancialBasisCurrent(parent,_scopedCursor)||!FinancialBasisCurrent(tab,_scopedSummaryCursor)||
            !parent.Cursor.IsSameCompletedCheckpoint(tab.Cursor)||parent.LinkedQuantities is not {} series||
            _scopedEstimateIdentity is not {} identity||!ReferenceEquals(_scopedIdentityCursor,parent.Cursor)||
            _costSummaryData is not {} data||_summaryAggregateBaseline is not {Filtered:false} baseline||
            !baseline.AmountSnapshot.Exact||baseline.Shown!=data.Rows.Count||!ReferenceEquals(data,baseline.AmountSnapshot.Data)||
            !ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot)||
            _summaryPublishedKpMembership is not {} membership||_summaryPublishedKpGroups is not {} groups||
            !ReferenceEquals(groups,membership.Groups)||
            !membership.Matches(MakeSummaryProjectionInput(data,_summarySearchIndex,_summaryLabels,CaptureSummaryProjectionOptions()) with
                {RawSales=CaptureSummaryRawProjection(data)})||
            groups.GetValueOrDefault(row.SystemId) is not {} group||group.CaptureMountedDelta(row) is not {} delta||
            delta.Count!=row.MemberIds.Length||SummaryGrid.ItemsSource is not {} source)return null;
        var ids=row.MemberIds.ToArray();
        if(ids.Any(id=>id<=0)||ids.Distinct().Count()!=ids.Length||
            !CostViewGroups.SummarySystem.Members(data.Rows,row.SystemId).Select(r=>r.Id).ToHashSet().SetEquals(ids))return null;
        foreach(var id in ids)
        {
            if(!delta.Contains(id)||!CostRowPreview.TryGetUniqueById(data.Rows,id,SqlServerCostSummary.PreviewRowId,out var n)||
                n is not {ProcurementIdentityKnown:true,NativeProcurementId:null,Fact:false,FactPrice:null,Kids:false,Work:false,NativeCostValues:{} raw}||
                n.SystemId!=row.SystemId||n.Supplier.Length!=0||raw is not {SupplierKnown:true,SupplierId:null}||
                document.PositionsInOrder.FirstOrDefault(x=>x.Id==id) is not {} root||root.SystemId!=row.SystemId||
                root.Name!=n.Name||root.Unit!=n.Unit||!series.CanReserve(identity,parent.Original,document,parent.Cursor,root))return null;
            foreach(var field in new[]{"work_cost","work_sell"})
            {
                var target=new SqlWriteTarget(SqlWriteEntity.Position,id,field);
                if(!parent.Original.Graph.Cells.TryGetValue(target,out var old)||
                    !tab.Original.Graph.Cells.TryGetValue(target,out var peer)||!old.Equals(peer)||!raw.MatchesBefore(field,old))return null;
            }
        }
        var proofs=series.CaptureLinkedSystemWorkPairs(identity,parent.Original,document,parent.Cursor,ids);
        if(proofs is null||SqlFinancialGraphCommand.LinkedSystemWorkOpening.Capture(parent.Original,tab.Original,parent.Cursor,row.SystemId,
            ScopedSummaryNumericField(column)!,ids,proofs) is not {} native)return null;
        var session=_scopedSession;var nonce=_scopedReadNonce;var connection=_sqlConnectionString;var contract=_contractId;
        var visit=_summaryFeedVisit;var filter=_summaryTransportFilterVersion;var load=_summaryLoadVersion;
        bool Owner()=>LinkedSummaryWorkSurface()&&(continuation is null||ContinuationCurrent())&&ReferenceEquals(document,_estimate)&&document.SmrMode=="sum"&&
            session==_scopedSession&&nonce==_scopedReadNonce&&connection==_sqlConnectionString&&contract==_contractId&&
            visit==_summaryFeedVisit&&filter==_summaryTransportFilterVersion&&load==_summaryLoadVersion&&
            ReferenceEquals(parent,_scopedEstimateFinancial)&&ReferenceEquals(tab,_scopedSummaryFinancial)&&
            ReferenceEquals(identity,_scopedEstimateIdentity)&&ReferenceEquals(parent.Cursor,_scopedIdentityCursor)&&
            ReferenceEquals(parent.Cursor,_scopedCursor)&&ReferenceEquals(tab.Cursor,_scopedSummaryCursor)&&
            ReferenceEquals(source,SummaryGrid.ItemsSource)&&SummaryRowMounted(row)&&SummaryDisplayOwnerCurrent&&
            ReferenceEquals(data,_costSummaryData)&&ReferenceEquals(baseline,_summaryAggregateBaseline)&&
            ReferenceEquals(baseline.AmountSnapshot,_summaryPublishedAmounts)&&ReferenceEquals(membership,_summaryPublishedKpMembership)&&
            ReferenceEquals(groups,_summaryPublishedKpGroups)&&ReferenceEquals(group,groups.GetValueOrDefault(row.SystemId))&&
            ReferenceEquals(delta,group.Delta)&&ids.AsSpan().SequenceEqual(row.MemberIds);
        return Owner()?new(parent,tab,native,Owner):null;
    }
}