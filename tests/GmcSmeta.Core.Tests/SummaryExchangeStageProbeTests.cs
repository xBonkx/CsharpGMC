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
