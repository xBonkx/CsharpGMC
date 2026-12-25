using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedStageClientMoneyTests
{
    [Theory]
    [InlineData("sum",false,false)]
    [InlineData("pos",false,true)]
    [InlineData("percent",true,false)]
    [InlineData("systems",true,true)]
    public void NativeParentAndStageUseSeparateCanonicalTerms(string mode,bool top,bool round)
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Put(SqlWriteEntity e,long id,string f,object? v)=>cells[new(e,id,f)]=SqlWriteValue.From(v);
        string form="reviewed";
        Put(SqlWriteEntity.Tag,90,"key",form);
        Put(SqlWriteEntity.Tag,90,"rules",$"{{\"vat_top\":{top.ToString().ToLowerInvariant()},\"round_rows\":{round.ToString().ToLowerInvariant()}}}");
        Put(SqlWriteEntity.Object,7,"archived",false);
        foreach(long id in new[]{1L,2L})
        {
            void C(string f,object? v)=>Put(SqlWriteEntity.Contract,id,f,v);
            C("object_id",7L);C("kind","kp");C("stage_of",id==1?null:1L);C("stage_rest",false);
            C("stage_sum",null);C("locked",false);C("form",form);C("material_tag_id",90L);
            C("smr_mode",mode);C("smr_amount",10d);C("smr_percent",10d);C("transport_amount",5d);C("pnr_amount",2d);
            long sy=id+10,p=id+20;
            Put(SqlWriteEntity.System,sy,"contract_id",id);Put(SqlWriteEntity.System,sy,"smr_amount",8d);
            Put(SqlWriteEntity.System,sy,"stage_sys_src",id==1?null:11L);
            Put(SqlWriteEntity.Position,p,"system_id",sy);Put(SqlWriteEntity.Position,p,"parent_id",null);
            Put(SqlWriteEntity.Position,p,"stage_src",id==1?null:21L);Put(SqlWriteEntity.Position,p,"out_of_kp",false);
            Put(SqlWriteEntity.Position,p,"qty",id==1?4d:2d);Put(SqlWriteEntity.Position,p,"price",25.125d);
            Put(SqlWriteEntity.Position,p,"work_price",3d);
        }
        var original=new SqlLinkedFinancialGraph.Snapshot(1,cells);
        var terms=new Dictionary<long,(SqlWriteValue Vat,SqlWriteValue Discount)> {
            [1]=(SqlWriteValue.From(20d),SqlWriteValue.From(5d)),[2]=(SqlWriteValue.From(10d),SqlWriteValue.From(3d))};
        var orders=new Dictionary<long,long?>{[21]=1,[22]=1};
        var model=Assert.IsType<LinkedStageClientMoney>(LinkedStageClientMoney.FromNative(original,terms,orders));
        var after=new SqlLinkedFinancialGraph.Snapshot(1,cells.ToDictionary());
        var next=after.Cells.ToDictionary();
        next[new(SqlWriteEntity.Position,21,"price")]=SqlWriteValue.From(30.125d);
        next[new(SqlWriteEntity.Position,22,"price")]=SqlWriteValue.From(30.125d);
        var projected=new SqlLinkedFinancialGraph.Snapshot(1,next);
        var frame=Assert.IsType<LinkedStageClientMoney.Frame>(model.Project(original,projected,default));
        Assert.Equal(2,frame.After.Count);
        Assert.Equal(20m,frame.After[1].Totals.VatRate);Assert.Equal(10m,frame.After[2].Totals.VatRate);
        Assert.Equal(5m,frame.After[1].Totals.DiscountPercent);Assert.Equal(3m,frame.After[2].Totals.DiscountPercent);
        Assert.Equal(120.5m,frame.After[1].Totals.Materials);
        Assert.Equal(60.25m,frame.After[2].Totals.Materials);
        Assert.Equal(top,frame.After[2].VatTop);
        Assert.Null(model.Project(after,projected,default)); // exact original reference
        Assert.Null(LinkedStageClientMoney.FromNative(original,terms,new Dictionary<long,long?>{[21]=1}));
        next[new(SqlWriteEntity.Contract,2,"locked")]=SqlWriteValue.From(true);
        Assert.Null(model.Project(original,new(1,next),default));
    }

    [Fact]
    public void ActualThreeDisplayPathsRetainOneFullIntentAndUseCanonicalParentProjection()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var common=File.ReadAllText(Path.Combine(db,"SqlLinkedFinancialGraph.ClientMoney.cs"));
        Assert.Contains("Totals.CalculateOne(rules,header,sy,rows,rows.Length)",common);
        Assert.Contains("SELECT p.id,p.[order]",common);
        Assert.DoesNotContain("SELECT p.id,p.qty,p.price",common);
        Assert.Contains("model.Project(original.Graph,expected,token)",common);
        Assert.Contains("model.MatchesOrder(row.Id,coordinate.Order)",common);
        var kp=File.ReadAllText(Path.Combine(app,"EstimateView.FinancialGraph.cs"));
        Assert.Contains("linked.PreviewLinkedClientMoney(document,CancellationToken.None,ids)",kp);
        var shared=File.ReadAllText(Path.Combine(db,"SqlServerCostSummary.ContractPreview.cs"));
        Assert.Contains("linked.PreviewLinkedClientMoney(estimate,token,materials:materials,summary:summary)",shared);
        Assert.Contains("ReferenceEquals(operation,rootWriter.Intent.Changes)",shared);
        var materials=File.ReadAllText(Path.Combine(app,"EstimateView.Materials.PricePreview.cs"));
        Assert.Contains("Inputs = changes, NativeWriter=linked is not null?writer:null",materials);
        var summary=File.ReadAllText(Path.Combine(app,"EstimateView.CostSummary.Aggregates.cs"));
        Assert.Contains("Inputs:prepared.Intent.Changes,RootWriter:writer",summary);
        Assert.Contains("graph.LinkedParentChanges(rows.Keys.ToArray())",summary);
    }
}
