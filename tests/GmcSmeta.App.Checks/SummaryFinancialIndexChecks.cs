using System.Windows.Controls;
using System.Windows.Data;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row=GmcSmeta.App.EstimateView.SummaryRow;

internal static class SummaryFinancialIndexChecks
{
    internal static void Run()
    {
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
