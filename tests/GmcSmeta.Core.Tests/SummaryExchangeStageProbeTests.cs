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
    public void PlanWorkbookAtExistingRowLimitKeepsEveryNativeRangeInOneReceiptAndInverse()
    {
        var original=Standalone();
        var count=SqlSummaryPriceExchange.MaxPlanChanges;
        Assert.True(count>SqlSummaryPriceExchange.MaxChanges);
        Assert.InRange(count,257,SqlSummaryPriceExchange.MaxRows);
        var cells=original.Graph.Cells.Where(c=>c.Key.Entity!=SqlWriteEntity.Position).ToDictionary(c=>c.Key,c=>c.Value);
        cells[new(SqlWriteEntity.System,2,"name")]=SqlWriteValue.From("Зал");
        var rows=Enumerable.Range(10,count).Select(i=>
        {
            void P(string field,object? value)=>cells[new(SqlWriteEntity.Position,i,field)]=SqlWriteValue.From(value);
            P("system_id",2L); P("name","Материал"); P("unit","м");
            P("qty",1d); P("price",10d); P("purchase_price",null);
            P("parent_id",null); P("stage_src",null); P("out_of_kp",false); P("formulas",null);
            return new CostSummaryRow(i,2,"Материал","м",1m,"",0m,10m,0m,0m,true,false,false,false,
                null,10m,null,null,false,null,false,false)
                {ProcurementIdentityKnown=true,NativeProcurementId=i%2==0?10000L+i:null};
        }).ToArray();
        original=original with {Graph=new(1,cells)};
        var cursor=new SqlWriteFeedCursor(original.Identity.ProtocolEpoch,7,5,19);
        var data=new CostSummaryData([(2L,"Зал",false)],rows,[],[],0)
            {Origin=new(1,"server","db","fixture",false)};
        var (sale,captured)=SqlSummaryPriceExchange.CapturePrices(original,data,cursor,"server","db");
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(captured);
        Assert.Equal(SqlSummaryPriceExchange.MaxChanges,sale!.ChangeLimit);
        Assert.Equal(count,source.ChangeLimit);
        Assert.Equal(count,source.Rows.Length);
        var changes=source.Rows.ToDictionary(r=>r.Id,r=>"5");
        var session=Guid.NewGuid();
        var cmd=SqlFinancialGraphCommand.CreateSummaryPlanExchange(source,changes,Guid.NewGuid(),session);
        var intent=SqlWriteExecutor.Prepare(cmd.Intent,cmd).Intent;
        var targets=source.Rows.Select(r=>r.PlanProof).ToArray();
        Assert.Equal(count,intent.Changes.Count(c=>c.Target.Field=="purchase_price"));
        Assert.Equal(count,intent.Expectations.Count(c=>c.Target.Field=="material_plan_procurement_id"));
        var witnesses=intent.Expectations.Where(c=>c.Target.Field=="material_plan_procurement_id")
            .ToDictionary(c=>c.Target.Id,c=>c.Expected);
        Assert.All(targets,t=>Assert.True(witnesses[t.Row.Position].MatchesNative(t.ProcurementId)));
        Assert.True(cmd.RequiresSummaryClearFactProof);
        var preview=SqlServerCostSummary.PreparedMoneyRows(data,changes.Keys.ToArray(),intent.Changes);
        Assert.Equal(count,preview.Count);
        Assert.All(preview.Values,r=>Assert.Equal(5m,r.MCost));
        var applied=intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)).ToArray();
        Assert.Throws<InvalidOperationException>(()=>new SqlWriteReceipt(intent,applied.SkipLast(1)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,applied));
        var undo=cmd.CreateInverse(session,ack,Guid.NewGuid());
        _=SqlWriteExecutor.Prepare(undo.Intent,undo);
        Assert.True(undo.RequiresSummaryClearFactProof);
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
        var reverse=new SqlWriteReceipt(undo.Intent,undo.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,reverse),Guid.NewGuid());
        Assert.True(redo.RequiresSummaryClearFactProof);
        Assert.True(SqlLinkedFinancialGraph.Same(cmd.ExpectedGraph,redo.ExpectedGraph));

        using var facts=new System.Data.DataTable();
        facts.Columns.Add("pos",typeof(long));
        facts.Columns.Add("procurement",typeof(long));
        facts.Columns.Add("fact",typeof(double));
        foreach(var t in targets) facts.Rows.Add(t.Row.Position,(object?)t.ProcurementId??DBNull.Value,DBNull.Value);
        bool Proof()
        {
            using var reader=facts.CreateDataReader();
            return SqlFinancialGraphCommand.IsExactSummaryPlanClearFacts(reader,targets);
        }
        Assert.True(Proof());
        // A concurrent invoice near the end (well beyond the old 256 cap)
        // must invalidate the entire import, not only this row.
        facts.Rows[count-1]["fact"]=0d;
        Assert.False(Proof());
        facts.Rows[count-1]["fact"]=DBNull.Value;
        facts.Rows[count-1]["procurement"]=999999L;
        Assert.False(Proof());
        var oversized=changes.Append(new KeyValuePair<long,string>(count+10L,"6")).ToDictionary();
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.CreateSummaryPlanExchange(source,oversized,Guid.NewGuid(),session));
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
