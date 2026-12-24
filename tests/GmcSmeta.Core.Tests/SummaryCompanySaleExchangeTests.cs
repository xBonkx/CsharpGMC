using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryCompanySaleExchangeTests
{
    private static (SqlFinancialGraphOriginal Original,CostSummaryData Data,SqlWriteFeedCursor Cursor) Sample()
    {
        var owner=new SqlSectionIdentity(1,9,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=SqlWriteValue.From(value);
        Set(SqlWriteEntity.Contract,1,"object_id",9L); Set(SqlWriteEntity.Contract,1,"kind","kp");
        Set(SqlWriteEntity.Contract,1,"stage_of",null); Set(SqlWriteEntity.Contract,1,"locked",false);
        Set(SqlWriteEntity.Contract,1,"form",""); Set(SqlWriteEntity.Object,9,"archived",false);
        Set(SqlWriteEntity.System,2,"contract_id",1L); Set(SqlWriteEntity.System,2,"name","Раздел");
        var rows=Enumerable.Range(10,5).Select(id=>
        {
            void P(string field,object? value)=>Set(SqlWriteEntity.Position,id,field,value);
            var price=id==11?(double?)null:12.5d;
            P("system_id",2L); P("name","Материал " + id); P("unit","м");
            P("qty",2d); P("parent_id",null); P("stage_src",null); P("out_of_kp",false); P("price",price);
            P("formulas",id==10?" { \"purchase_price\": \"=3*4\" } ":id==13?"{\"price\":\"=10+2.5\"}":null);
            return new CostSummaryRow(id,2,"Материал " + id,"м",2m,"",0m,price is double n?(decimal)n*2m:0m,
                0m,0m,true,false,false,false,null,(decimal)(price??0),null,null,false,null,false,false)
                {ProcurementIdentityKnown=true,NativeProcurementId=id==14?91L:null};
        }).ToArray();
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),owner,new(1,cells))
            {IndependentCompanyQuantities=new HashSet<long>{10,11,12,13}};
        var data=new CostSummaryData([(2L,"Раздел",false)],rows,[],[],0)
            {Origin=new(1,"server","db","fixture",false)};
        return (original,data,new(owner.ProtocolEpoch,7,5,19));
    }

    [Fact]
    public void CompanyWorkbookUsesOneNativeGraphReceiptAndExactOriginalFormulaMap()
    {
        var (original,data,cursor)=Sample();
        var offered=SqlSummaryPriceExchange.CapturePrices(original,data,cursor,"server","db");
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(offered.Sale);
        Assert.Null(offered.Plan);
        Assert.Same(original,source.CompanySaleBasis);
        Assert.Equal(new long[]{10,11,12},source.Rows.Select(r=>r.Id));
        Assert.False(SqlSummaryPriceExchange.OnlyOrdinaryOwner(original));
        Assert.True(SqlSummaryPriceExchange.MatchesCompanySaleSource(source,original));
        Assert.False(SqlSummaryPriceExchange.MatchesCompanySaleSource(source,original with
            { IndependentCompanyQuantities=new HashSet<long>{10,11,13} }));
        Assert.False(SqlSummaryPriceExchange.MatchesCompanySaleSource(source,original with
            { Identity=original.Identity with { CompanyId=99 } }));

        var session=Guid.NewGuid();
        var inputs=new Dictionary<long,string>{{10,"15.75"},{11,"0"}};
        SqlFinancialGraphCommand Create(SqlSummaryPriceExchange.Source s,IReadOnlyDictionary<long,string>? changes=null)=>
            SqlFinancialGraphCommand.CreateSummaryCompanySaleExchange(s,changes??inputs,Guid.NewGuid(),session);
        var command=Create(source);
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        var proof=Assert.Single(prepared.Intent.Expectations.Where(e=>e.Target.Field=="company_sale_exchange_roots"));
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Contract,1,"company_sale_exchange_roots"),proof.Target);
        Assert.All(command.Intent.Changes,c=>Assert.True(c.Target.Entity==SqlWriteEntity.Position &&
            c.Target.Id is 10 or 11 && c.Target.Field is "price" or "formulas"));
        foreach(var id in new long[]{10,11,12})
            Assert.Equal(original.Graph.Cells[new(SqlWriteEntity.Position,id,"formulas")],
                command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,id,"formulas")]);
        Assert.True(command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,11,"price")].MatchesNative(0d));
        var projected=SqlServerCostSummary.PreparedMoneyRows(data,[10,11],command.Intent.Changes);
        Assert.Equal(31.5m,projected[10].MSell);
        Assert.Equal(0m,projected[11].MSell);
        var receipt=new SqlWriteReceipt(prepared.Intent,prepared.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var undo=command.CreateInverse(session,ack,Guid.NewGuid());
        Assert.Contains(proof,undo.Intent.Expectations);
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
        var reverse=new SqlWriteReceipt(undo.Intent,undo.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,reverse),Guid.NewGuid());
        Assert.Contains(proof,redo.Intent.Expectations);
        Assert.True(SqlLinkedFinancialGraph.Same(command.ExpectedGraph,redo.ExpectedGraph));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Graph="stale"}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Rows=[source.Rows[0],source.Rows[1],source.Rows[1]]}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Rows=[source.Rows[0] with {Price=13m},source.Rows[1],source.Rows[2]]}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source,new Dictionary<long,string>{{13,"25"}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source,new Dictionary<long,string>{{10,"=15.75"}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source,new Dictionary<long,string>{{10,""}}));

        Assert.Null(SqlSummaryPriceExchange.Capture(original,data with {Origin=null},cursor,"server","db"));
        Assert.Null(SqlSummaryPriceExchange.Capture(original,data with {Rows=[data.Rows[0] with {NativeProcurementId=91}]},cursor,"server","db"));
        Assert.Null(SqlSummaryPriceExchange.Capture(original with {IndependentCompanyQuantities=null},data,cursor,"server","db"));
        Assert.Null(SqlSummaryPriceExchange.Capture(original with {Identity=original.Identity with {Locked=true}},data,cursor,"server","db"));
        var changed=original.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        changed[new(SqlWriteEntity.ActLine,23,"position_id")]=SqlWriteValue.From(10L);
        Assert.Null(SqlSummaryPriceExchange.Capture(original with {Graph=new(1,changed)},data,cursor,"server","db"));
    }

    [Fact]
    public void MultiRootWriteProofReusesEveryNativeAbsenceAndRefusesIncompleteOrAreaRows()
    {
        var point=SqlFinancialGraphCommand.DirectCompanyQuantitySql(lockAbsence:true);
        var batch=SqlFinancialGraphCommand.DirectCompanyQuantitySql(lockAbsence:true,lockedPositionsCount:3);
        Assert.Equal(point.Replace("AND p.id=@position","AND p.id IN (@root0,@root1,@root2)",StringComparison.Ordinal),batch);
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,lockedPositionsCount:3));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,lockedPositionsCount:2,snapshotPositionsCount:1));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,lockedPositionsCount:2,knownChildrenCount:1));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,lockedPositionsCount:SqlWriteQueueMode.MaxPendingCommands+1));
        // ScriptedReader models SQL nvarchar GetChars and GetString on the
        // same value; DataTableReader.GetChars expects a char[]-typed column.
        List<object?[]> rows=[[11L,null],[12L,"{\"m2\":null}"],[10L,"{}"]];
        bool Proof()
        {
            using var reader=ScriptedReader.Of((["id","extra_json"],rows.ToArray()));
            return SqlFinancialGraphCommand.DecodeExactIndependentCompanyRows(reader,[10,11,12]);
        }
        Assert.True(Proof());
        rows[1][1]="{\"m2\":{}}"; Assert.False(Proof());
        rows[1][1]="{"; Assert.False(Proof());
        rows[1][1]="{}"; rows[1][0]=10L; Assert.False(Proof());
        rows[1][0]=13L; Assert.False(Proof());
        rows.RemoveAt(1); Assert.False(Proof());

        var db=Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db");
        var writer=File.ReadAllText(Path.Combine(db,"SqlFinancialGraphCommand.cs"));
        Assert.Contains("externalGuard:companySaleRows is not null ? (conn,tx) => RequireCompanySaleExchangeRows",writer);
        Assert.Contains("if (estimateRootQuantity is null && !catalogPurchase) externalGuard?.Invoke(conn,tx);",writer);
        Assert.Contains("SqlWriteReceiptStore.Record(conn,tx,intent,receipt);\n        externalGuard?.Invoke(conn,tx);",writer);
        Assert.Contains("externalGuard:externalGuard,extraDependencies:extraDependencies",writer);
        var native=File.ReadAllText(Path.Combine(db,"SqlFinancialGraphCommand.CompanyQuantity.cs"));
        Assert.Contains("CompanyQuantityCommand(conn,tx,owner,null,lockedPositions:batch)",native);
        Assert.Contains("ReadExactIndependentCompanyRows(cmd,batch,default,budget)",native);
        var app=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"EstimateView.SummaryPriceExchange.cs"));
        Assert.Contains("MatchesCompanySaleSource(source,fresh)",app);
        Assert.Contains("CreateSummaryCompanySaleExchange(source,changes,Guid.NewGuid(),session)",app);
    }
}
