using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryExchangeStageProbeTests
{
    private static SqlFinancialGraphOriginal Standalone()
    {
        var owner=new SqlSectionIdentity(1,9,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity e,long id,string f,object? v) => cells[new(e,id,f)]=SqlWriteValue.From(v);
        Set(SqlWriteEntity.Contract,1,"object_id",9L); Set(SqlWriteEntity.Contract,1,"kind","kp");
        Set(SqlWriteEntity.Contract,1,"stage_of",null); Set(SqlWriteEntity.Contract,1,"locked",false);
        Set(SqlWriteEntity.Contract,1,"form",""); Set(SqlWriteEntity.Object,9,"archived",false);
        Set(SqlWriteEntity.System,2,"contract_id",1L);
        foreach(var id in new long[]{10,11})
        {
            Set(SqlWriteEntity.Position,id,"system_id",2L); Set(SqlWriteEntity.Position,id,"stage_src",null);
            Set(SqlWriteEntity.Position,id,"price",id==10 ? 12.5d : null); Set(SqlWriteEntity.Position,id,"formulas",null);
        }
        return new(Guid.NewGuid().ToString("N"),owner,new(1,cells));
    }

    [Fact]
    public void SkippingEmptyStageProbePreservesWholeGraphGuardAndExactTwoPriceUndo()
    {
        var original=Standalone();
        Assert.True(SqlSummaryPriceExchange.OnlyOrdinaryOwner(original));
        var session=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateCells(original,"price",
            new Dictionary<long,string>{{10,"15.75"},{11,"0"}},Guid.NewGuid(),session);
        var intent=SqlWriteExecutor.Prepare(command.Intent,command).Intent;
        Assert.Contains(intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Contract,1,"financial_graph"));
        Assert.Contains(command.PrepareScope(intent).Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Contract,1,
            SqlWriteScopeRole.Membership) && r.Mode==SqlWriteLockMode.Shared);
        Assert.True(command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,10,"price")].MatchesNative(15.75d));
        Assert.True(command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,11,"price")].MatchesNative(0d));
        var post=original with { Graph=command.ExpectedGraph };
        Assert.True(command.MatchesReadback(post));
        var changed=post.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        changed.Add(new(SqlWriteEntity.Contract,8,"stage_of"),SqlWriteValue.From(1L));
        var newStage=post with { Graph=new(1,changed) };
        Assert.False(SqlSummaryPriceExchange.OnlyOrdinaryOwner(newStage));
        Assert.False(command.MatchesReadback(newStage));
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlanWorkbookBindsCreatedProcurementWithNoInvoiceBeforeWritingAndUndoing(bool clear)
    {
        decimal? before=clear ? 1.25m : null;
        var original=Standalone();
        var cells=original.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        cells[new(SqlWriteEntity.System,2,"name")]=SqlWriteValue.From("Зал");
        void P(string field,object? value)=>cells[new(SqlWriteEntity.Position,10,field)]=SqlWriteValue.From(value);
        P("name","Лист"); P("unit","м"); P("qty",1d); P("purchase_price",clear ? (object)1.25d : null);
        P("parent_id",null); P("out_of_kp",false);
        original=original with {Graph=new(1,cells)};
        var cursor=new SqlWriteFeedCursor(original.Identity.ProtocolEpoch,7,5,19);
        var row=new CostSummaryRow(10,2,"Лист","м",1m,"",before??0m,0,0,0,false,false,false,false,
            before,12.5m,null,null,false,before,false,false) {ProcurementIdentityKnown=true,NativeProcurementId=91};
        var data=new CostSummaryData([(2L,"Зал",false)],[row],[],[],0){Origin=new(1,"server","db","fixture",false)};
        SqlSummaryPriceExchange.Source? Capture(CostSummaryRow r)=>
            SqlSummaryPriceExchange.CapturePrices(original,data with {Rows=[r]},cursor,"server","db").Plan;
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(Capture(row));
        Assert.NotEqual(source.Owner,Capture(row with {NativeProcurementId=null})!.Owner);
        Assert.NotEqual(source.Owner,Capture(row with {NativeProcurementId=92})!.Owner);
        Assert.Null(Capture(row with {Fact=true,FactPrice=0m}));
        var session=Guid.NewGuid();
        var cmd=SqlFinancialGraphCommand.CreateSummaryPlanExchange(source,new Dictionary<long,string>{{10,clear ? "" : "5"}},Guid.NewGuid(),session);
        Assert.Equal(clear ? (decimal?)null : 5m,
            SqlServerCostSummary.PreparedMoneyRows(data,[10],cmd.Intent.Changes)[10].Plan);
        Assert.True(cmd.ExpectedGraph.Cells[new(SqlWriteEntity.Position,10,"purchase_price")].MatchesNative(clear ? null : (object)5d));
        var intent=SqlWriteExecutor.Prepare(cmd.Intent,cmd).Intent;
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undo=cmd.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        foreach (var direction in new[]{cmd,undo})
        {
            Assert.True(direction.RequiresSummaryClearFactProof);
            Assert.Contains(direction.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,10,"material_plan_procurement_id") && e.Expected.MatchesNative(91L));
            Assert.Contains(direction.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,91,"cost_price") && e.Expected.Value is null);
            Assert.DoesNotContain(direction.Intent.Changes,c=>c.Target.Entity==SqlWriteEntity.Procurement);
        }
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
    }

    [Fact]
    public void CompanyOrUnknownIdentityCannotSupplyTheEmptyStageProof()
    {
        var original=Standalone();
        Assert.False(SqlSummaryPriceExchange.OnlyOrdinaryOwner(original with { Identity=original.Identity with { CompanyId=3 } }));
        Assert.False(SqlSummaryPriceExchange.OnlyOrdinaryOwner(original with { Identity=original.Identity with { StageOf=1 } }));
        var incomplete=original.Graph.Cells.Where(c=>c.Key.Field!="object_id").ToDictionary(c=>c.Key,c=>c.Value);
        Assert.False(SqlSummaryPriceExchange.OnlyOrdinaryOwner(original with { Graph=new(1,incomplete) }));
    }
}
