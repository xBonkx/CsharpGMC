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
        Assert.Contains("if (estimateRootQuantity is not null || catalogPurchase || independentWorkbookGuard) externalGuard?.Invoke(conn,tx);",writer);
        Assert.Contains("SqlWriteReceiptStore.Record(conn,tx,intent,receipt);\n        externalGuard?.Invoke(conn,tx);",writer);
        Assert.Contains("externalGuard:externalGuard,extraDependencies:extraDependencies",writer);
        var native=File.ReadAllText(Path.Combine(db,"SqlFinancialGraphCommand.CompanyQuantity.cs"));
        Assert.Contains("CompanyQuantityCommand(conn,tx,owner,null,lockedPositions:batch,standaloneWorkbook:standalone)",native);
        Assert.Contains("ReadExactIndependentCompanyRows(cmd,batch,token,budget)",native);
        var app=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"EstimateView.SummaryPriceExchange.cs"));
        Assert.Contains("MatchesCompanySaleSource(source,fresh)",app);
        Assert.Contains("CreateSummaryCompanySaleExchange(source,changes,Guid.NewGuid(),session)",app);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MixedOrdinaryBookUsesBothNativePriceFieldsAndOneExactReceiptIncludingSameRow(bool companyOwner)
    {
        var (company,data,cursor)=Sample();
        var cells=company.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        var original=companyOwner ? company :
            company with {Identity=company.Identity with {CompanyId=null},IndependentCompanyQuantities=null};
        var nums=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var row in data.Rows)
        {
            var id=row.Id;
            var plan=id==10?1.25d:(double?)null;
            cells[new(SqlWriteEntity.Position,id,"purchase_price")]=SqlWriteValue.From(plan);
            var map=SqlWriteValue.From(id==10?" { \"qty\": \"=2\" } ":id==13?"{\"price\":\"=10+2.5\"}":null);
            cells[new(SqlWriteEntity.Position,id,"formulas")]=map;
            using var reader=ScriptedReader.Of((["epoch","system","object","name","unit","catalog","note","contract","section","form"],
                [[cursor.ProtocolEpoch,2L,9L,row.Name,row.Unit,null,null,"КП","Раздел",""]]));
            Assert.True(reader.Read());
            var identity=new SqlNoteWriteBaseline(reader,1,id,schema32Fixture:true);
            foreach(var (field,column) in new[]{(SqlPositionNumericField.SalePrice,"price"),(SqlPositionNumericField.PurchasePrice,"purchase_price")})
                nums[(id,column)]=new(identity,field,cells[new(SqlWriteEntity.Position,id,column)],SqlFormulaKeyEvidence.Read(map,column));
        }
        original=original with {Graph=new(1,cells)};
        data=data with {Rows=data.Rows.Select(row=>row with {Plan=row.Id==10?1.25m:null,UCost=row.Id==10?1.25m:null,
            MCost=row.Id==10?2.5m:0m}).ToArray()};
        var offers=SqlSummaryPriceExchange.CapturePriceOffers(original,data,cursor,"server","db",companyOwner?null:nums);
        var source=Assert.IsType<SqlSummaryPriceExchange.MixedSource>(offers.Mixed);
        Assert.Equal(new long[]{10,11,12},source.Sale.Rows.Select(r=>r.Id));
        Assert.Equal(source.Sale.Rows.Select(r=>r.Id),source.Plan.Rows.Select(r=>r.Id));
        Assert.NotEqual(offers.Sale!.Owner,source.Sale.Owner);
        if (companyOwner)
        {
            Assert.Null(offers.Plan); // no standalone company plan writer exposed
            Assert.Same(original,source.Sale.CompanySaleBasis);
            Assert.Same(original,source.Plan.PlanBasis);
            Assert.Null(SqlSummaryPriceExchange.CapturePriceOffers(original with {IndependentCompanyQuantities=null},
                data,cursor,"server","db",null).Mixed);
            Assert.DoesNotContain(SqlSummaryPriceExchange.CapturePriceOffers(original with
                {IndependentCompanyQuantities=new HashSet<long>{11,12,13}},data,cursor,"server","db",null).Mixed!.Plan.Rows,r=>r.Id==10);
            Assert.Null(SqlSummaryPriceExchange.CapturePriceOffers(original,data with {Origin=null},cursor,"server","db",null).Mixed);
            Assert.Null(SqlSummaryPriceExchange.CapturePriceOffers(original,data with
                {Rows=data.Rows.Select(r=>r.Id==10?r with {Fact=true,FactPrice=0m}:r).ToArray()},cursor,"server","db",null).Mixed);
            Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.CreateSummaryPlanExchange(
                source.Plan,new Dictionary<long,string>{{10,"5"}},Guid.NewGuid(),Guid.NewGuid()));
        }
        else
        {
            Assert.NotEqual(offers.Plan!.Owner,source.Plan.Owner);
            Assert.DoesNotContain(SqlSummaryPriceExchange.CaptureMixed(offers.Sale,offers.Plan,
                nums.Where(p=>p.Key!=(10L,"price")).ToDictionary())!.Sale.Rows,r=>r.Id==10);
        }
        var session=Guid.NewGuid();
        var sales=new Dictionary<long,string>{{10,"15.75"}};
        var plans=new Dictionary<long,string>{{10,""},{11,"0"}};
        SqlFinancialGraphCommand Create(SqlSummaryPriceExchange.MixedSource s,
            IReadOnlyDictionary<long,string>? sell=null,IReadOnlyDictionary<long,string>? buy=null)=>
            SqlFinancialGraphCommand.CreateSummaryMixedExchange(s,sell??sales,buy??plans,Guid.NewGuid(),session);
        var command=Create(source);
        var intent=SqlWriteExecutor.Prepare(command.Intent,command).Intent;
        Assert.Equal(5,intent.Changes.Count); // three numeric fields, two exact untouched formula witnesses
        Assert.All(intent.Changes,c=>Assert.True(c.Target.Entity==SqlWriteEntity.Position && c.Target.Id is 10 or 11));
        Assert.Equal(3,intent.Expectations.Count(e=>e.Target.Field=="material_plan_procurement_id"));
        Assert.All(intent.Expectations.Where(e=>e.Target.Field=="material_plan_procurement_id"),e=>Assert.Null(e.Expected.Value));
        Assert.True(command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,10,"price")].MatchesNative(15.75d));
        Assert.Null(command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,10,"purchase_price")].Value);
        Assert.True(command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,11,"purchase_price")].MatchesNative(0d));
        Assert.Equal(cells[new(SqlWriteEntity.Position,10,"formulas")],command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,10,"formulas")]);
        var painted=SqlServerCostSummary.PreparedMoneyRows(data,[10,11],intent.Changes);
        Assert.Equal(31.5m,painted[10].MSell); Assert.Equal(0m,painted[10].MCost); Assert.Null(painted[10].Plan);
        Assert.Equal(0m,painted[11].Plan); Assert.True(command.RequiresSummaryClearFactProof);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var undo=command.CreateInverse(session,ack,Guid.NewGuid());
        Assert.True(undo.RequiresSummaryClearFactProof);
        if (companyOwner)
        {
            var proof=Assert.Single(intent.Expectations.Where(e=>e.Target.Field=="company_sale_exchange_roots"));
            Assert.Contains(proof,undo.Intent.Expectations);
            Assert.Throws<SqlWriteDependencyException>(()=>Create(source with
                {Sale=source.Sale with {CompanySaleBasis=original with {Identity=original.Identity with {CompanyId=99}}}}));
        }
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
        var inverseReceipt=new SqlWriteReceipt(undo.Intent,undo.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        Assert.True(SqlLinkedFinancialGraph.Same(command.ExpectedGraph,
            undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,inverseReceipt),Guid.NewGuid()).ExpectedGraph));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Plan=source.Plan with {Rows=[source.Plan.Rows[0] with {ProcurementId=91},source.Plan.Rows[1],source.Plan.Rows[2]]}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Sale=source.Sale with {Owner=offers.Sale.Owner}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source,new Dictionary<long,string>{{13,"10"}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source,null,new Dictionary<long,string>{{10,"=2"}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source,null,new Dictionary<long,string>{{14,"7"}}));

        var companySql=SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,lockedPositionsCount:2);
        var mixedSql=SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,lockedPositionsCount:2,standaloneWorkbook:true);
        Assert.Equal(companySql.Replace("c.company_id=@company","c.company_id IS NULL",StringComparison.Ordinal),mixedSql);
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,standaloneWorkbook:true));
    }

}
