using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryLegalMixedPriceExchangeTests
{
    private static (SqlFinancialGraphOriginal Basis,SqlFinancialGraphCommand.LinkedSaleBasis Legal,
        SqlSummaryPriceExchange.Source Sale,SqlSummaryPriceExchange.Source Plan) Book(string kind,string annex)
    {
        const long owner=1;
        var id=new SqlSectionIdentity(owner,9,Guid.NewGuid(),"special",kind,8,24,kind=="dop"?20L:null,annex,
            "00000000000000AA",kind=="dop"?"ДС-1":"Д-20",kind=="dop"?"Д-20":null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity entity,long key,string field,object? value)=>cells[new(entity,key,field)]=SqlWriteValue.From(value);
        void C(string field,object? value)=>Set(SqlWriteEntity.Contract,owner,field,value);
        C("object_id",9L);C("kind",kind);C("stage_of",null);C("locked",false);C("stage_rest",false);C("form",id.Form);
        Set(SqlWriteEntity.Object,9,"archived",false);Set(SqlWriteEntity.System,2,"contract_id",owner);
        Set(SqlWriteEntity.System,2,"name","Раздел");
        var rows=Enumerable.Range(10,2).Select(i=>
        {
            void P(string field,object? value)=>Set(SqlWriteEntity.Position,i,field,value);
            P("system_id",2L);P("name","Материал "+i);P("unit","шт");P("qty",2d);
            P("parent_id",null);P("stage_src",null);P("out_of_kp",false);P("price",12.5d);
            P("purchase_price",i==10?1.25d:null);
            P("formulas",i==10?" { \"qty\": \"=1+1\", \"purchase_price\": \"=1+0.25\" } ":null);
            return new CostSummaryRow(i,2,"Материал "+i,"шт",2m,"",i==10?2.5m:0m,25m,
                0m,0m,true,false,false,false,i==10?1.25m:null,12.5m,null,null,false,null,false,false)
                {ProcurementIdentityKnown=true,NativeProcurementId=i==11?91L:null,Plan=i==10?1.25m:null};
        }).ToArray();
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),id,new(owner,cells))
            {EstimateCells=true,SummaryLink=new(id.Number,annex,kind=="dop"?"":null)};
        var document=new SqlServerKsContractScope.Document(owner,9,kind,id.Number!,"",id.BaseContractId,"",20,"","");
        var docs=kind=="dop"?new[]{new SqlServerKsContractScope.Document(20,9,"main","Д-20","",null,"",20,""),document}:new[]{document};
        var scope=new SqlServerKsContractScope.Scope(owner,"Д-20",docs,[]){LegalAgreementId=24,Storage=new(null,null,null)};
        var legal=new SqlFinancialGraphCommand.LinkedSaleBasis(original,id,scope,[new(2,owner,null,0)],"native-peer",
            new Dictionary<long,(SqlWriteValue Smr,SqlWriteValue Transport)>());
        var data=new CostSummaryData([(2L,"Раздел",false)],rows,[],[],0)
            {Origin=new((int)owner,"server","db","fixture",false)};
        var cursor=new SqlWriteFeedCursor(id.ProtocolEpoch,7,5,19);
        var sale=Assert.IsType<SqlSummaryPriceExchange.Source>(SqlSummaryPriceExchange.CaptureLinkedSale(legal,data,cursor,"server","db"));
        var plan=Assert.IsType<SqlSummaryPriceExchange.Source>(SqlSummaryPriceExchange.CapturePriceOffers(original,data,cursor,"server","db",null).Plan);
        return (original,legal,sale,plan);
    }

    [Theory]
    [InlineData("main","",true,true)]
    [InlineData("main","7",true,true)]
    [InlineData("dop","",true,true)]
    [InlineData("dop","2",true,false)]
    [InlineData("main","7",false,true)]
    public void SameNativeLegalBookKeepsOneGraphReceiptAndExactOwnUndo(string kind,string annex,bool sell,bool plan)
    {
        var (basis,legal,saleSource,planSource)=Book(kind,annex);
        var mixed=Assert.IsType<SqlSummaryPriceExchange.MixedSource>(SqlSummaryPriceExchange.CaptureLegalMixed(saleSource,planSource));
        var sales=sell?new Dictionary<long,string>{{10,"17.25"}}:new Dictionary<long,string>();
        var plans=plan?new Dictionary<long,string>{{10,"2.75"}}:new Dictionary<long,string>();
        var session=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateSummaryMixedExchange(mixed,sales,plans,Guid.NewGuid(),session);
        Assert.True(command.IsSummaryPlanClear);
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="linked_sale_legal");
        Assert.Equal(2,command.Intent.Expectations.Count(e=>e.Target.Field=="summary_plan_independent_root_owner"));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Entity==SqlWriteEntity.Procurement && e.Target.Id==91 &&
            e.Target.Field=="cost_price" && e.Expected.Value is null);
        var map=new SqlWriteTarget(SqlWriteEntity.Position,10,"formulas");
        var after=command.ExpectedGraph.Cells[map];
        Assert.Equal(SqlFormulaKeyEvidence.Read(basis.Graph.Cells[map],"qty"),SqlFormulaKeyEvidence.Read(after,"qty"));
        if(plan)Assert.Null(SqlFormulaKeyEvidence.Read(after,"purchase_price").Value);
        else Assert.Equal(basis.Graph.Cells[map],after);
        Assert.Equal(sell?17.25d:12.5d,command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,10,"price")].Value);
        Assert.Equal(plan?2.75d:1.25d,command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,10,"purchase_price")].Value);
        Assert.Equal(command.Intent.Changes.Count,command.Intent.Changes.Select(c=>c.Target).Distinct().Count());
        Assert.DoesNotContain(command.Intent.Changes,c=>c.Target.Id==11);
        Assert.Equal(legal.Legal,SqlFinancialGraphCommand.ProjectLinkedSaleLegal(legal,command.ExpectedGraph));
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var undo=command.CreateInverse(session,result,Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(basis.Graph,undo.ExpectedGraph));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Field=="linked_sale_legal");
    }

    [Theory]
    [InlineData("main","7")]
    [InlineData("dop","")]
    public void MissingOrForeignMemberCannotComposeLegalBooks(string kind,string annex)
    {
        var (basis,legal,sale,plan)=Book(kind,annex);
        Assert.Null(SqlSummaryPriceExchange.CaptureLegalMixed(sale with {Rows=sale.Rows.SkipLast(1).ToArray()},plan));
        Assert.Null(SqlSummaryPriceExchange.CaptureLegalMixed(sale,plan with {PlanBasis=basis with {Identity=basis.Identity with {Locked=true}}}));
        foreach(var field in new[]{"parent_id","stage_src"})
        {
            var cells=basis.Graph.Cells.ToDictionary();
            cells[new(SqlWriteEntity.Position,11,field)]=SqlWriteValue.From(10L);
            var changed=basis with {Graph=new(1,cells)};
            Assert.Null(SqlSummaryPriceExchange.CaptureLegalMixed(sale with {LinkedSale=legal with {Original=changed}},
                plan with {PlanBasis=changed}));
        }
        var actCells=basis.Graph.Cells.ToDictionary();
        actCells[new(SqlWriteEntity.Act,80,"signed")]=SqlWriteValue.From(true);
        var withAct=basis with {Graph=new(1,actCells)};
        Assert.Null(SqlSummaryPriceExchange.CaptureLegalMixed(sale with {LinkedSale=legal with {Original=withAct}},
            plan with {PlanBasis=withAct}));
        var mixed=SqlSummaryPriceExchange.CaptureLegalMixed(sale,plan)!;
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.CreateSummaryMixedExchange(mixed,
            new Dictionary<long,string>{{99,"12"}},new Dictionary<long,string>(),Guid.NewGuid(),Guid.NewGuid()));
    }
}
