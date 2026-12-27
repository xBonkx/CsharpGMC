using System.Windows.Controls;
using System.Windows.Data;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row=GmcSmeta.App.EstimateView.SummaryRow;

internal static class SummaryFinancialIndexChecks
{
    private static void MixedOverlay(int count)
    {
        void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
        static CostSummaryRow Native(long id,double qty,double price) =>
            SqlServerCostSummary.MapNativeSummaryPosition(id,2,"R"+id,"m",qty,price,5d,3d,4d,null,"","","",true,null,true,null);
        var rows=Enumerable.Range(1,count).Select(i=>Native(i,2d,10d)).ToList();
        var components=new SqlServerCostSummary.SummaryComponentCosts(captureNative:true);
        var data=SqlServerCostSummary.FinalizePrivateSummaryRows(rows,default,components,openingBounds:true)!.Attach(
            new([(2L,"system",false)],rows,[],[],0m));
        var fold=CostSummaryAmounts.PrepareSnapshot(data);
        var seed=CostSummaryAmounts.TryPrepareIndexedSnapshot(fold) ?? throw new Exception("Missing indexed fold.");
        var opening=new EstimateView.SummaryProjection([],0m,0m,0m,0m,false,count,fold){IndexedAmounts=seed};
        long a=2,b=count-1;
        var ids=new HashSet<long>{a,b};
        var price=SqlServerCostSummary.PreparedMoneyRows(seed.Data,[a],
            [new(new(SqlWriteEntity.Position,a,"price"),SqlWriteValue.From(10d),SqlWriteValue.From(11.25d))]);
        var qty=SqlServerCostSummary.PreparedMoneyRows(seed.Data,[b],
            [new(new(SqlWriteEntity.Position,b,"qty"),SqlWriteValue.From(2d),SqlWriteValue.From(3.5d))]);
        Check(price.Count==1 && qty.Count==1,"Missing addressed drafts.");
        var before=EstimateView.OverlaySummaryDraftRows(data,null,null,[price,qty],CostMissingPrice.MaterialPrice,
            out var oldMask,out var cold,default)!;
        var after=EstimateView.OverlaySummaryDraftRows(data,opening,null,[price,qty],CostMissingPrice.MaterialPrice,
            out var mask,out var actual,default)!;
        int Visits(CostSummaryData source)=>CostRowPreview.IndexedCandidatesOrAll(source.Rows,ids,
            SqlServerCostSummary.PreviewRowId).Count(_=>true);
        var scanned=Visits(data); var addressed=Visits(actual!.Data);
        var slots=CostRowPreview.TryGetChangedIndices(actual.Data.Rows,after.Rows);
        Check(cold is null && ReferenceEquals(actual,seed) && scanned==count && addressed==2 &&
            slots is [var first,var last] && first==a-1 && last==b-1 && oldMask==mask &&
            CostRowPreview.TryGetChangedIndices(data.Rows,before.Rows) is null && before.Rows.SequenceEqual(after.Rows),
            "Mixed overlay did not use only the two exact native slots.");
        var canonical=CostSummaryAmounts.Calculate(before);
        Check(CostSummaryAmounts.TryUpdateSnapshot(actual,after)?.Amounts==canonical &&
            after.Rows.Zip(before.Rows).All(pair=>ReferenceEquals(pair.First,pair.Second)),
            "Incorrect native row or amount on the indexed route.");
        var observed=new List<CostSummaryRow>{Native(a,2d,11.25d),Native(b,3.5d,10d)};
        SqlServerCostSummary.FinalizePrivateSummaryRows(observed,default,components);
        var fields=new Dictionary<long,SqlPositionFeedFields>{{a,SqlPositionFeedFields.SalePrice},{b,SqlPositionFeedFields.Quantity}};
        Check(SqlServerCostSummary.TryPatchPlanningRows(data,fields,observed,out _,default) is {} checkedData &&
            CostSummaryAmounts.Calculate(checkedData)==canonical && !ReferenceEquals(checkedData.Rows[(int)a-1],after.Rows[(int)a-1]) &&
            SqlServerCostSummary.TryPatchPlanningRows(data,fields,[observed[0],observed[0]],out _,default) is null,
            "Preview diverged from addressed readback or duplicate native row admitted.");
        var prefix=CostSummaryAmounts.TryUpdateSnapshot(actual,after)!;
        Check(ReferenceEquals(EstimateView.OverlaySummaryDraftRows(data,opening,prefix,[],CostMissingPrice.None,
                out _,out var usedPrefix,default),after) && ReferenceEquals(usedPrefix,prefix),"Original replaced accepted prefix.");
        foreach(var candidate in new[]{opening with {Filtered=true},opening with {AmountSnapshot=CostSummaryAmounts.PrepareSnapshot(data)},
            opening with {AmountSnapshot=CostSummaryAmounts.PrepareSnapshot(data with {})}})
            Check(EstimateView.OverlaySummaryDraftRows(data,candidate,null,[price,qty],CostMissingPrice.None,
                out _,out var stale,default) is {} fallback && stale is null && CostSummaryAmounts.Calculate(fallback)==canonical,
                "Borrowed a partial/foreign opening or changed canonical fallback.");
        Console.WriteLine($"SUMMARY_WARM_MIXED_OVERLAY rows={count} candidates={scanned}->{addressed} delta_slots={slots!.Count} amount_parity=true addressed_readback=true stale_refused=true");
    }

    private static void PureSystemWorkOverlay()
    {
        static void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
        CostSummaryRow Native(long id,long system,double qty,double? workSell)=>SqlServerCostSummary.MapNativeSummaryPosition(id,system,"R"+id,"m",
            qty,10d,5d,3d,workSell,null,"supplier"+id,"","",true,100+id,true,200+id);
        var rows=new List<CostSummaryRow>{Native(1,2,2d,null),Native(2,2,3d,null),Native(3,3,7d,4d)};
        var data=SqlServerCostSummary.FinalizePrivateSummaryRows(rows,default,
            new SqlServerCostSummary.SummaryComponentCosts(captureNative:true),openingBounds:true)!.Attach(
                new([(2L,"visible",false),(3L,"hidden",false)],rows,[("transport",11m,19m,"trans")],[],0m));
        EstimateView.SummaryProjection Project(CostSummaryData d)
        {
            var labels=d.Systems.ToDictionary(x=>x.Id,x=>x.Label);
            return EstimateView.BuildSummaryProjection(new(d,new CostSummarySearchIndex(d.Rows,labels),labels,new HashSet<long>{2},
                "","kp","kp",false,CostMissingPrice.None,new(),new(),new()){PrepareScalarIndex=true},default);
        }
        var original=Project(data);
        var seed=EstimateView.SummaryFinancialIndex(original,data)??throw new InvalidOperationException("Missing real filtered full index.");
        Check(original.Filtered && original.Shown==2 && original.KpGroups is {Count:1} && original.KpMembership is not null &&
            original.Amounts.OtherCost==11m && original.Amounts.OtherSell==19m,"Exact real filtered predecessor required.");
        var header=original.Rows.Single(r=>r.IsSystemHeader);var total=original.Rows.Single(r=>r.IsTotalRow);
        var delta=original.KpGroups![2].CaptureMountedDelta(header)??throw new InvalidOperationException("Missing exact filtered group witness.");
        var scope=new EstimateView.CrossSummaryHeader(header,total,2,header.Name,header.MemberIds.ToArray(),false,header.MemberIds,header with {},
            delta,original.KpGroups,original.KpMembership);
        var missing=new CostMissingPriceIndex(data.Rows);
        CostSummaryData Next(CostSummaryData source,long id,double value)
        {
            var old=source.Rows.Single(p=>p.Id==id);
            var changed=SqlServerCostSummary.PreparedMoneyRows(source,[id],
                [new(new(SqlWriteEntity.Position,id,"work_sell"),SqlWriteValue.From(old.UWsell is decimal v?(object)(double)v:null),SqlWriteValue.From(value))]);
            Check(changed.Count==1,"Exact work-rate postimage required.");
            return source with {Rows=CostRowPreview.MapSelectedById(source.Rows,new HashSet<long>{id},SqlServerCostSummary.PreviewRowId,_=>changed[id]),Origin=null};
        }
        var indexed=original with {AmountSnapshot=seed};var a=Next(seed.Data,1,123d);
        Check(EstimateView.PrepareCrossSummarySparse(indexed,a,scope,null,missing,null,default)==null &&
            EstimateView.PrepareCrossSummarySparse(indexed,a,scope,null,missing,null,default,3)==null &&
            EstimateView.PrepareCrossSummarySparse(indexed,a,scope with {Delta=null},null,missing,null,default,2)==null &&
            EstimateView.PrepareCrossSummarySparse(indexed,a,scope with {MountedMembership=null},null,missing,null,default,2)==null &&
            EstimateView.PrepareCrossSummarySparse(indexed with {Shown=3},a,scope,null,missing,null,default,2)==null &&
            EstimateView.PrepareCrossSummarySparse(indexed,Next(seed.Data,3,9d),scope,null,missing,null,default,2)==null,
            "Foreign/missing/changed filter proof admitted.");
        var first=EstimateView.PrepareCrossSummarySparse(indexed,a,scope,null,missing,null,default,2)??throw new InvalidOperationException("Real single-system A not admitted.");
        var b=Next(first.Projection.AmountSnapshot.Data,2,234d);
        Check(EstimateView.PrepareCrossSummarySparse(first.Projection,b,scope,first.Labels,first.Missing,null,default,2)==null,
            "Stale pre-A group delta admitted on B prefix.");
        var second=EstimateView.PrepareCrossSummarySparse(first.Projection,b,scope,first.Labels,first.Missing,first.Deltas,default,2)??
            throw new InvalidOperationException("Real filtered B prefix not admitted.");
        foreach(var frame in new[]{first,second})
        {
            var actual=frame.Projection;var canonical=Project(actual.AmountSnapshot.Data);var exactHeader=canonical.Rows.Single(x=>x.IsSystemHeader);
            var exactTotal=canonical.Rows.Single(x=>x.IsTotalRow);
            Check(actual.Filtered && actual.Shown==2 && actual.MCost==canonical.MCost && actual.MSell==canonical.MSell &&
                actual.WCost==canonical.WCost && actual.WSell==canonical.WSell && actual.Amounts==CostSummaryAmounts.Calculate(actual.AmountSnapshot.Data) &&
                ReferenceEquals(actual.AmountSnapshot.Data.Rows.Single(x=>x.Id==3),data.Rows.Single(x=>x.Id==3)) &&
                frame.Labels[header].WSellText==exactHeader.WSellText && frame.Labels[total].WSellText==exactTotal.WSellText &&
                frame.Labels[total].TotalCostText==exactTotal.TotalCostText && frame.Labels[total].TotalSellText==exactTotal.TotalSellText,
                "Filtered group/footer or complete hidden document amount diverged from canonical projection.");
        }
        Console.WriteLine("SUMMARY_PURE_SYSTEM_WORK_INDEX exact_prefix2=true full_hidden_unchanged=true filtered_group_footer=true stale_foreign_refused=true");
    }

    internal static void Run()
    {
        PureSystemWorkOverlay();
        MixedOverlay(2500); MixedOverlay(10000);
        static void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
        const int count=2500, id=2499;
        var raw=Enumerable.Range(1,count).Select(i=>SqlServerCostSummary.MapNativeSummaryPosition(i,2,"R"+i,"m",
            2d,10d,5d,3d,4d,null,"","","",true,null,true,null)).ToList();
        var data=SqlServerCostSummary.FinalizePrivateSummaryRows(raw,default,
            new SqlServerCostSummary.SummaryComponentCosts(captureNative:true),openingBounds:true)!.Attach(
                new([(2L,"system",false)],raw,[],[],0m));
        EstimateView.SummaryProjection Project(CostSummaryData d)
        {
            var names=d.Systems.ToDictionary(s=>s.Id,s=>s.Label);
            return EstimateView.BuildSummaryProjection(new(d,new CostSummarySearchIndex(d.Rows,names),names,null,
                "","kp","kp",false,CostMissingPrice.None,new(),new(),new()),default);
        }
        var original=Project(data);
        var seed=EstimateView.SummaryFinancialIndex(original,data)??throw new Exception("Missing opening index.");
        var cold=CostSummaryAmounts.PrepareSnapshot(data);
        Check(CostSummaryAmounts.PreparedIndex(cold)==null &&
            EstimateView.SummaryFinancialIndex(original with {AmountSnapshot=cold},data)==null &&
            CostSummaryAmounts.PreparedIndex(cold)==null &&
            EstimateView.SummaryFinancialIndex(original,data with {})==null &&
            EstimateView.SummaryFinancialIndex(original with {Filtered=true},data)==null,"Borrowed or created a stale index.");
        Check(CostRowPreview.TryGetUniqueById(seed.Data.Rows,id,SqlServerCostSummary.PreviewRowId,out var row) &&
            ReferenceEquals(row,data.Rows[id-1]),"Index must resolve the exact native row.");
        var images=SqlServerCostSummary.PreparedMoneyRows(data with {Rows=[row!]},[id],
            [new(new(SqlWriteEntity.Position,id,"price"),SqlWriteValue.From(10d),SqlWriteValue.From(11d))]);
        var oldNext=SqlServerCostSummary.OverlaySummaryMoney(data,[images],CostMissingPrice.None,out _,default)!;
        var next=SqlServerCostSummary.OverlaySummaryMoney(seed.Data,[images],CostMissingPrice.None,out _,default)!;
        var header=original.Rows.Single(r=>r.IsSystemHeader);var total=original.Rows.Single(r=>r.IsTotalRow);
        var group=original.KpGroups![2];var delta=group.CaptureMountedDelta(header);
        Check(delta is not null && CostRowPreview.TryGetChangedIndices(data.Rows,oldNext.Rows)==null &&
            CostRowPreview.TryGetChangedIndices(seed.Data.Rows,next.Rows) is [var slot] && slot==id-1,"Expected one addressed edit on the complete native opening.");
        var scope=new EstimateView.CrossSummaryHeader(header,total,2,header.Name,[],false,header.MemberIds,header with {},
            delta,original.KpGroups!,original.KpMembership);
        var missing=new CostMissingPriceIndex(data.Rows);
        Check(EstimateView.PrepareCrossSummarySparse(original,oldNext,scope,null,missing,null,default)==null,
            "An unindexed opening is not a direct sparse predecessor.");
        var changed=EstimateView.PrepareCrossSummarySparse(original with {AmountSnapshot=seed},next,scope,null,missing,null,default)
            ??throw new Exception("Addressed update incorrectly required the full projection.");
        Check(changed.Projection.Amounts==CostSummaryAmounts.Calculate(next) && changed.Projection.MSell==original.MSell+2m &&
            changed.Labels.Count==2 && changed.Labels[header].MSellText==Money.Format(changed.Projection.MSell) &&
            ReferenceEquals(next.Rows[0],data.Rows[0]),"Group/total mismatch or unrelated row was replaced.");
        var grid=new DataGrid {ItemsSource=original.Rows,AutoGenerateColumns=false,IsReadOnly=true};
        grid.SelectedItem=header;
        var binding=new TextBlock();
        binding.SetBinding(TextBlock.TextProperty,new Binding("ShownMoney.Value.MSellText"){Source=total});
        var labels=changed.Labels.ToDictionary(p=>SummaryRowSequence.Identity(p.Key),p=>p.Value);
        var painted=new List<Row>();
        bool Paint(Dictionary<string,Row>? values,bool owns)=>EstimateView.PublishProjectedSummaryGroups(grid,painted,values,true,()=>owns);
        Check(Paint(labels,true) && binding.Text==Money.Format(original.MSell+2m) &&
            !Paint(null,false) && binding.Text==Money.Format(original.MSell+2m) &&
            Paint(null,true) && binding.Text==Money.Format(original.MSell) && ReferenceEquals(grid.SelectedItem,header),
            "An unrelated owner changed the preview or rejection did not restore the confirmed total.");
        Console.WriteLine("SUMMARY_WARM_FINANCIAL_INDEX rows=2500 sparse_slots=1 full_fallbacks=1->0 labels=2 stale_refused=true restored=true");
    }
}
