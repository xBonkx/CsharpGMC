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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompanyComponentAndLeafWorkbookUsesExactProtectedFamiliesAndOneOwnInverse(bool secondFamily)
    {
        var (baseOriginal,baseData,cursor)=Sample();
        var cells=baseOriginal.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        void P(long id,string field,object? value)=>cells[new(SqlWriteEntity.Position,id,field)]=SqlWriteValue.From(value);
        P(14,"parent_id",10L);
        if(secondFamily)
        {
            foreach(var pair in cells.Where(pair=>pair.Key.Entity==SqlWriteEntity.Position && pair.Key.Id==14).ToArray())
                cells[new(SqlWriteEntity.Position,15,pair.Key.Field)]=pair.Value;
            P(15,"parent_id",12L);
        }
        var original=baseOriginal with {Graph=new(1,cells),
            IndependentCompanyQuantities=new HashSet<long>(secondFamily?new[]{11L,13L}:new[]{11L,12L,13L})};
        var rows=baseData.Rows.Where(row=>row.Id!=14).Select(row=>row.Id==10 || secondFamily&&row.Id==12?
            row with {Kids=true,ComponentCost=5m}:row).ToArray();
        var components=new List<CostSummaryData.Component>{new(14,10,2,null,false)};
        if(secondFamily)components.Add(new(15,12,2,null,false));
        var data=baseData with {Rows=rows,PlanComponents=components};
        var roots=SqlSummaryPriceExchange.CompanyFamilySaleRoots(original,data);
        Assert.Equal(new[]{10L,11L,12L},roots);
        var childIds=SqlFinancialGraphCommand.CompanyFamilySaleChildren(original,roots!);
        Assert.Equal(secondFamily?new[]{14L,15L}:new[]{14L},childIds);
        var native=childIds!.Select(id=>new SqlEstimateIdentityOriginal.Row(id,2,id==14?10:12,null,false,
            cells[new(SqlWriteEntity.Position,id,"name")],cells[new(SqlWriteEntity.Position,id,"unit")],SqlWriteValue.From(null),
            SqlWriteValue.From(2d),SqlWriteValue.From(null),SqlWriteValue.From(null),SqlWriteValue.From(null))).ToArray();
        var family=new SqlFinancialGraphCommand.CompanyFamilySaleBasis(original.Identity,roots!,native,"complete-native-child-rows");
        var basis=new SqlFinancialGraphCommand.LinkedSaleBasis(original,original.Identity,null,[new(2,1,null,0)],"native-peers",
            new Dictionary<long,(SqlWriteValue,SqlWriteValue)>()){CompanyFamily=family};
        Assert.True(SqlSummaryPriceExchange.SupportsLinkedSaleWorkbook(original,data));
        Assert.Null(SqlSummaryPriceExchange.CaptureLinkedSale(basis with{CompanyFamily=null},data,cursor,"server","db"));
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(SqlSummaryPriceExchange.CaptureLinkedSale(basis,data,cursor,"server","db"));
        Assert.Equal(roots,source.Rows.Select(row=>row.Id));
        var session=Guid.NewGuid();
        SqlFinancialGraphCommand Prepare(SqlSummaryPriceExchange.Source s)=>SqlFinancialGraphCommand.CreateLinkedSummarySaleExchange(s,
            new Dictionary<long,string>{{10,"31.5"},{11,"0"},{12,"40"}},Guid.NewGuid(),session);
        var command=Prepare(source);
        Assert.All(command.Intent.Changes,c=>Assert.True(c.Target.Entity==SqlWriteEntity.Position &&
            c.Target.Id is 10 or 11 or 12 && c.Target.Field is "price" or "formulas"));
        Assert.All(native,row=>Assert.Equal(original.Graph.Cells[new(SqlWriteEntity.Position,row.Id,"price")],
            command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,row.Id,"price")]));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="linked_sale_legal");
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var inverse=command.CreateInverse(session,ack,Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,inverse.ExpectedGraph));
        var reversed=new SqlWriteReceipt(inverse.Intent,inverse.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        Assert.True(SqlLinkedFinancialGraph.Same(command.ExpectedGraph,inverse.CreateInverse(session,
            new(SqlWriteExecutionState.ConfirmedApplied,reversed),Guid.NewGuid()).ExpectedGraph));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(source with{LinkedSale=basis with{CompanyFamily=family with{Owner=original.Identity with{CompanyId=99}}}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(source with{LinkedSale=basis with{CompanyFamily=family with{Children=[]}}}));
        Assert.Null(SqlSummaryPriceExchange.CaptureLinkedSale(basis,data with{PlanComponents=[]},cursor,"server","db"));
        Assert.Null(SqlSummaryPriceExchange.CaptureLinkedSale(basis,data with{PlanComponents=components.Select(c=>c with{Fact=true,Procurement=20}).ToArray()},cursor,"server","db"));
        P(14,"formulas","{\"qty\":\"=2+2\"}");
        Assert.Null(SqlFinancialGraphCommand.CompanyFamilySaleChildren(original with{Graph=new(1,cells)},roots!));
        P(14,"formulas",null);P(14,"stage_src",10L);
        Assert.Null(SqlFinancialGraphCommand.CompanyFamilySaleChildren(original with{Graph=new(1,cells)},roots!));

        // Old independent multi-root admission has no family exclusion; the
        // new opt-in still pins both indexed incoming ranges and raw root area.
        var sql=SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,lockedPositionsCount:3,knownChildrenCount:2,companyFamilyWorkbook:true);
        Assert.Contains("child.parent_id=p.id AND child.id NOT IN (@child0,@child1)",sql);
        Assert.Contains("child.stage_src=p.id",sql);
        Assert.Contains("AND p.area_manual IS NULL",sql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.procurement",sql);
        Assert.Contains("c.company_id=@company",sql);
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,lockedPositionsCount:3,knownChildrenCount:2));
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
        var writer=File.ReadAllText(Path.Combine(db,"SqlFinancialGraphCommand.cs")).Replace("\r\n","\n",StringComparison.Ordinal);
        Assert.Contains("externalGuard:companySaleRows is not null ? (conn,tx) => RequireCompanySaleExchangeRows",writer);
        Assert.Contains("if (estimateRootQuantity is not null || catalogPurchase || independentWorkbookGuard) externalGuard?.Invoke(conn,tx);",writer);
        Assert.Contains("SqlWriteReceiptStore.Record(conn,tx,intent,receipt);\n        externalGuard?.Invoke(conn,tx);",writer);
        // Historical KP has its own advancing proof. Ordinary/company Summary
        // workbook inverses still carry exactly the guard and original dependencies.
        Assert.Contains("externalGuard:externalGuard,extraDependencies:historical is null?extraDependencies:null",writer);
        Assert.Contains("historical:historical?.Advance(expected)",writer);
        Assert.Contains("independentWorkbookGuard:independentWorkbookGuard",writer);
        var native=File.ReadAllText(Path.Combine(db,"SqlFinancialGraphCommand.CompanyQuantity.cs"));
        Assert.Contains("CompanyQuantityCommand(conn,tx,owner,null,lockedPositions:batch,standaloneWorkbook:standalone,workbookPlanFacts:proof is not null)",native);
        Assert.Contains("ReadExactIndependentCompanyRows(cmd,batch,token,budget,proof)",native);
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

    [Theory]
    [InlineData(false,null)]
    [InlineData(true,null)]
    [InlineData(false,0d)]
    [InlineData(true,0d)]
    [InlineData(false,4.25000001d)]
    [InlineData(true,4.25000001d)]
    public void MixedBookRetainsExactExistingProcurementFactAndSupplierInOneInverse(bool companyOwner,double? fact)
    {
        var (company,data,cursor)=Sample();
        var original=companyOwner ? company with {IndependentCompanyQuantities=new HashSet<long>{11,12,13}} :
            company with {Identity=company.Identity with {CompanyId=null},IndependentCompanyQuantities=null};
        var cells=company.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        foreach(var row in data.Rows)
        {
            cells[new(SqlWriteEntity.Position,row.Id,"purchase_price")]=SqlWriteValue.From(row.Id==10?1.25d:null);
            cells[new(SqlWriteEntity.Position,row.Id,"formulas")]=SqlWriteValue.From(row.Id==10?" { \"qty\": \"=2\" } ":null);
        }
        original=original with {Graph=new(1,cells)};
        decimal? displayedFact=fact is double nativeFact ? Money.FromDouble(nativeFact) : null;
        data=data with {Rows=data.Rows.Select(row=>row with {Plan=row.Id==10?1.25m:null,
            UCost=row.Id==10?displayedFact??1.25m:null,
            MCost=row.Id==10?decimal.Round(2m*(displayedFact??1.25m),2,MidpointRounding.ToEven):0m,
            Fact=row.Id==10 && fact.HasValue,FactPrice=row.Id==10?displayedFact:null,
            NativeProcurementId=row.Id==10?92L:row.NativeProcurementId,
            Supplier=row.Id is 10 or 14?"Поставщик":""}).ToArray()};
        var witnesses=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>();
        foreach(var row in data.Rows.Where(r=>r.NativeProcurementId.HasValue))
            witnesses[row.Id]=new(row.NativeProcurementId!.Value,17L,"manual",row.Supplier,row.SystemId,9,
                row.Name,row.Unit,"",row.Id==14?29L:null) {NativeInvoiceFact=row.Id==10?fact:null};
        SqlSummaryPriceExchange.MixedSource? Offer()=>SqlSummaryPriceExchange.CapturePriceOffers(
            original,data,cursor,"server","db",null,witnesses).Mixed;
        var source=Assert.IsType<SqlSummaryPriceExchange.MixedSource>(Offer());
        Assert.Equal(companyOwner?new long[]{10,11,12,13,14}:new long[]{10,14},source.Plan.Rows.Select(r=>r.Id));
        var offers=SqlSummaryPriceExchange.CapturePriceOffers(original,data,cursor,"server","db",null,witnesses);
        Assert.Equal(displayedFact,source.Plan.Rows.Single(r=>r.Id==10).DisplayedFact);
        if (fact.HasValue && !companyOwner)
            Assert.DoesNotContain(offers.Plan!.Rows,r=>r.Id==10); // old standalone plan-v1 stays no-fact
        var withoutWitness=SqlSummaryPriceExchange.CapturePriceOffers(original,data,cursor,"server","db",null);
        if (companyOwner)
        {
            Assert.Null(offers.Plan);
            Assert.Equal(new long[]{11,12,13},offers.Sale!.Rows.Select(r=>r.Id));
            Assert.Equal(new long[]{11,12,13},withoutWitness.Mixed!.Plan.Rows.Select(r=>r.Id));
            Assert.True(SqlSummaryPriceExchange.MatchesMixedCompanySource(source,original));
            Assert.False(SqlSummaryPriceExchange.MatchesMixedCompanySource(source,original with
                {IndependentCompanyQuantities=new HashSet<long>{10,11,12,13}}));
            Assert.False(SqlSummaryPriceExchange.MatchesMixedCompanySource(source,original with
                {Identity=original.Identity with {CompanyId=99}}));
            var purchasedOnly=SqlSummaryPriceExchange.CapturePriceOffers(original with {IndependentCompanyQuantities=new HashSet<long>()},
                data with {Rows=data.Rows.Where(r=>r.NativeProcurementId.HasValue).ToArray()},cursor,"server","db",null,witnesses);
            Assert.Null(purchasedOnly.Plan); Assert.Null(purchasedOnly.Sale);
            Assert.Equal(new long[]{10,14},purchasedOnly.Mixed!.Plan.Rows.Select(r=>r.Id));
        }
        else Assert.Null(withoutWitness.Mixed);
        var witness=witnesses[10];
        witnesses[10]=witness with {NativeInvoiceFact=fact.HasValue?null:0d};
        Assert.DoesNotContain(Offer()!.Plan.Rows,r=>r.Id==10);
        if (fact.HasValue)
        {
            witnesses[10]=witness with {NativeInvoiceFact=Math.BitIncrement(fact.Value)};
            Assert.NotEqual(source.Plan.Owner,Offer()!.Plan.Owner); // exact native bits, same display
        }
        witnesses[10]=witness with {Source="changed"};
        Assert.NotEqual(source.Plan.Owner,Offer()!.Plan.Owner);
        witnesses[10]=witness;

        var session=Guid.NewGuid();
        var sales=new Dictionary<long,string>{{10,"15.75"}};
        var plans=new Dictionary<long,string>{{10,""}};
        SqlFinancialGraphCommand Create(SqlSummaryPriceExchange.MixedSource value)=>SqlFinancialGraphCommand.CreateSummaryMixedExchange(
            value,sales,plans,Guid.NewGuid(),session);
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with
            {Plan=source.Plan with {Rows=source.Plan.Rows.Select(r=>r.Id==10?r with {SupplierProof=null}:r).ToArray()}}));
        var command=Create(source);
        var intent=SqlWriteExecutor.Prepare(command.Intent,command).Intent;
        Assert.All(intent.Changes,c=>Assert.True(c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==10));
        Assert.Equal(3,intent.Changes.Count);
        Assert.Contains(intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,92,"cost_price") && e.Expected.MatchesNative(fact));
        Assert.Contains(intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,91,"supplier_id") && e.Expected.MatchesNative(17L));
        Assert.Contains(intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,92,"source") && e.Expected.MatchesNative("manual"));
        Assert.Single(intent.Expectations.Where(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Supplier,17,"name")));
        var paint=SqlServerCostSummary.PreparedMoneyRows(data,[10],intent.Changes)[10];
        Assert.Equal("Поставщик",paint.Supplier); Assert.Equal(92L,paint.NativeProcurementId);
        Assert.Equal(31.5m,paint.MSell); Assert.Null(paint.Plan);
        Assert.Equal(displayedFact,paint.FactPrice); Assert.Equal(displayedFact,paint.UCost);
        Assert.Equal(decimal.Round(2m*(displayedFact??0m),2,MidpointRounding.ToEven),paint.MCost);
        Assert.Equal(fact.HasValue,paint.Fact);
        Assert.True(command.MatchesSummaryPlanClearProjection(data));
        Assert.False(command.MatchesSummaryPlanClearProjection(data with {Rows=data.Rows.Select(r=>r.Id==10?
            r with {Fact=!fact.HasValue,FactPrice=fact.HasValue?null:0m}:r).ToArray()}));
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
        foreach(var e in intent.Expectations.Where(e=>e.Target.Entity is SqlWriteEntity.Procurement or SqlWriteEntity.Supplier))
            Assert.Contains(e,undo.Intent.Expectations);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.CreateSummaryPlanExchange(
            source.Plan,plans,Guid.NewGuid(),session));
        if (companyOwner)
            Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.CreateSummaryCompanySaleExchange(
                source.Sale,sales,Guid.NewGuid(),session));

        var targets=source.Plan.Rows.ToDictionary(r=>r.Id,r=>r.PlanProof);
        var sql=SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,lockedPositionsCount:2,
            standaloneWorkbook:!companyOwner,workbookPlanFacts:true);
        Assert.Contains("OUTER APPLY (SELECT TOP(2) native.id,native.cost_price",sql);
        Assert.Contains("native.position_id=p.id",sql);
        Assert.Contains("WITH (HOLDLOCK,FORCESEEK)",sql);
        Assert.Contains(companyOwner?"c.company_id=@company":"c.company_id IS NULL",sql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.act_lines al",sql);
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,workbookPlanFacts:true));
        List<object?[]> native=[[14L,"{}",29L,91L,null,17L,"manual","Поставщик"],[10L,null,null,92L,fact,17L,"manual","Поставщик"]];
        bool Exact()
        {
            using var reader=ScriptedReader.Of((["id","extra","catalog","proc","fact","supplier","source","name"],native.ToArray()));
            return SqlFinancialGraphCommand.DecodeExactIndependentCompanyRows(reader,[10,14],planFacts:targets);
        }
        Assert.True(Exact());
        native[0][4]=0d; Assert.False(Exact()); native[0][4]=null;
        native[1][4]=fact.HasValue?null:0d; Assert.False(Exact()); native[1][4]=fact;
        if (fact.HasValue)
        {
            native[1][4]=Math.BitIncrement(fact.Value); Assert.False(Exact()); native[1][4]=fact;
        }
        native[0][3]=93L; Assert.False(Exact()); native[0][3]=91L;
        native[0][5]=18L; Assert.False(Exact()); native[0][5]=17L;
        native[0][6]="other"; Assert.False(Exact()); native[0][6]="manual";
        native[0][7]="Другой"; Assert.False(Exact()); native[0][7]="Поставщик";
        native[0][2]=30L; Assert.False(Exact()); native[0][2]=29L;
        native.Add(native[0]); Assert.False(Exact());
    }

    [Fact]
    public void WideWorkbookKeepsEveryNativeRootAndAllTwoSheetChangesInOneReceipt()
    {
        var (original,data,cursor)=Sample();
        var count=SqlSummaryPriceExchange.MaxRows;
        Assert.Equal(GmcSmeta.Core.Domain.EstimateDragPlan.MaxPositions,count);
        Assert.Equal(10000,count);
        Assert.True(count>2048);
        var cells=original.Graph.Cells.Where(c=>c.Key.Entity!=SqlWriteEntity.Position).ToDictionary();
        var rows=Enumerable.Range(10,count).Select(id=>
        {
            void P(string field,object? value)=>cells[new(SqlWriteEntity.Position,id,field)]=SqlWriteValue.From(value);
            P("system_id",2L); P("name","Материал"); P("unit","м");
            P("qty",2d); P("price",10d); P("purchase_price",null);
            P("parent_id",null); P("stage_src",null); P("out_of_kp",false); P("formulas",null);
            P("work_price",null); P("work_sell",null); P("work_cost",null);
            return new CostSummaryRow(id,2,"Материал","м",2m,"Поставщик",0m,20m,0m,0m,true,false,false,false,
                null,10m,null,null,false,null,false,false) {ProcurementIdentityKnown=true,NativeProcurementId=100000L+id};
        }).ToArray();
        original=original with {Graph=new(1,cells),IndependentCompanyQuantities=new HashSet<long>()};
        data=data with {Rows=rows};
        var suppliers=rows.ToDictionary(r=>r.Id,r=>new SqlServerCostSummary.SummarySupplierWitness(r.NativeProcurementId!.Value,
            17L,"manual","Поставщик",r.SystemId,9L,r.Name,r.Unit,"",null));
        var source=Assert.IsType<SqlSummaryPriceExchange.MixedSource>(SqlSummaryPriceExchange.CapturePriceOffers(
            original,data,cursor,"server","db",null,suppliers).Mixed);
        var missing=suppliers[rows[^1].Id];suppliers.Remove(rows[^1].Id);
        Assert.Null(SqlSummaryPriceExchange.CapturePriceOffers(original,data,cursor,"server","db",null,suppliers).Mixed);
        suppliers[rows[^1].Id]=missing;
        Assert.Equal(count,source.Sale.Rows.Length);
        Assert.Equal(count,source.Plan.Rows.Length);
        Assert.Equal(count,source.Plan.ChangeLimit);
        Assert.Equal(2*count,source.ChangeLimit);
        Assert.False(source.Plan.ProtectWholePlan); // mixed already owns the complete native guard
        var last=rows[^1].Id;
        var sales=source.Sale.Rows.ToDictionary(r=>r.Id,r=>"15");
        var plans=source.Plan.Rows.ToDictionary(r=>r.Id,r=>"5");
        var session=Guid.NewGuid();
        SqlFinancialGraphCommand Create(IReadOnlyDictionary<long,string> sell)=>
            SqlFinancialGraphCommand.CreateSummaryMixedExchange(source,sell,plans,Guid.NewGuid(),session);
        Assert.Throws<SqlWriteDependencyException>(()=>Create(sales.Append(new KeyValuePair<long,string>(last+1,"20")).ToDictionary()));
        Assert.Null(SqlSummaryPriceExchange.CapturePriceOffers(original,data with {Rows=[..rows,rows[^1] with {Id=last+1}]},
            cursor,"server","db",null,suppliers).Mixed);
        var command=Create(sales);
        var intent=SqlWriteExecutor.Prepare(command.Intent,command).Intent;
        Assert.Equal(count,intent.Expectations.Count(e=>e.Target.Field=="material_plan_procurement_id"));
        Assert.Equal(source.ChangeLimit,intent.Changes.Count(c=>c.Target.Field is "price" or "purchase_price"));
        Assert.Contains(intent.Changes,c=>c.Target.Id==last && c.Target.Field=="purchase_price" && c.Desired.MatchesNative(5d));
        var lastUntouched=rows[^2].Id;
        Assert.Contains(intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,100000+lastUntouched,"cost_price") && e.Expected.MatchesNative(null));
        var scope=command.PrepareScope(intent);
        Assert.InRange(scope.Requests.Count,100000,SqlWriteScopeLocks.MaxFinancialRequests-SqlWriteScopeLocks.ReservedExecutorRequests);
        Assert.InRange(intent.EncodedPayloadBytes,1,SqlWriteBinaryCodec.MaxPayloadBytes);
        Assert.Contains(scope.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Position,lastUntouched,SqlWriteScopeRole.Field,"qty") &&
            r.Mode==SqlWriteLockMode.Shared);
        Assert.False(SqlSummaryPriceExchange.MatchesMixedCompanySource(source,original with
            {IndependentCompanyQuantities=new HashSet<long>{lastUntouched}}));
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        Assert.InRange(SqlWriteReceiptCodec.Encode(receipt).Length,1,SqlWriteBinaryCodec.MaxPayloadBytes);
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        _=SqlWriteExecutor.Prepare(undo.Intent,undo);
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
        Assert.Equal(count,undo.Intent.Expectations.Count(e=>e.Target.Field=="material_plan_procurement_id"));
        // Pure plan-v1 can export the same wider source and still pin all
        // original procurement ranges when the user changes only one field.
        var ordinary=original with {Identity=original.Identity with {CompanyId=null},IndependentCompanyQuantities=null};
        var plan=Assert.IsType<SqlSummaryPriceExchange.Source>(SqlSummaryPriceExchange.CapturePrices(
            ordinary,data,cursor,"server","db").Plan);
        Assert.Equal(count,plan.Rows.Length);
        Assert.True(plan.ProtectWholePlan);
        Assert.Equal(count,plan.ChangeLimit);
        var sparsePlan=SqlFinancialGraphCommand.CreateSummaryPlanExchange(plan,new Dictionary<long,string>{{last,"5"}},Guid.NewGuid(),session);
        var sparseIntent=SqlWriteExecutor.Prepare(sparsePlan.Intent,sparsePlan).Intent;
        Assert.Contains(sparseIntent.Changes,c=>c.Target.Id==last && c.Target.Field=="purchase_price" && c.Desired.MatchesNative(5d));
        Assert.Equal(count,sparseIntent.Expectations.Count(e=>e.Target.Field=="material_plan_procurement_id"));
        Assert.Equal(count,sparseIntent.Expectations.Count(e=>e.Target.Field=="summary_plan_independent_root_owner"));
        Assert.DoesNotContain(sparseIntent.Changes,c=>c.Target.Id==lastUntouched);
        Assert.Contains(sparseIntent.Expectations,e=>e.Target.Id==lastUntouched && e.Target.Field=="material_plan_procurement_id" && e.Expected.MatchesNative(100000+lastUntouched));
        var planReceipt=new SqlWriteReceipt(sparseIntent,sparseIntent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var planUndo=sparsePlan.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,planReceipt),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(ordinary.Graph,planUndo.ExpectedGraph));
        Assert.Equal(count,planUndo.Intent.Expectations.Count(e=>e.Target.Field=="material_plan_procurement_id"));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.CreateSummaryPlanExchange(
            plan,plan.Rows.ToDictionary(r=>r.Id,r=>"5").Append(new KeyValuePair<long,string>(last+1,"5")).ToDictionary(),Guid.NewGuid(),session));
        var sql=SqlFinancialGraphCommand.SummaryPlanClearFactsSql(snapshot:false,independentRoot:true,ordinaryKp:true);
        Assert.Contains("c.id=@owner AND c.kind=N'kp' AND c.locked=0",sql);
        Assert.Contains("c.agreement_id IS NULL AND c.company_id IS NULL",sql);
        Assert.Contains("dbo.contracts d WITH(HOLDLOCK) WHERE d.stage_of=c.id OR d.base_contract_id=c.id",sql);
        Assert.Contains("WITH (HOLDLOCK,FORCESEEK)",sql);
        var targets=plan.Rows.Select(r=>r.PlanProof with {IndependentRootOwner=1,OrdinaryKpIndependentRoot=true}).ToArray();
        var native=plan.Rows.Select(r=>new object?[]{r.Id,r.ProcurementId,null,"{}"}).ToArray();
        bool Exact()
        {
            using var reader=ScriptedReader.Of((["id","proc","fact","extra"],native));
            return SqlFinancialGraphCommand.IsExactSummaryPlanClearFacts(reader,targets);
        }
        Assert.True(Exact());
        // Unedited row's new procurement, zero actual fact or area is never
        // allowed to sneak through the sparse book's whole source proof.
        native[^2][1]=71L; Assert.False(Exact()); native[^2][1]=100000+lastUntouched;
        native[^2][2]=0d; Assert.False(Exact()); native[^2][2]=null;
        native[^2][3]="{\"m2\":{}}"; Assert.False(Exact());
    }

    [Fact]
    public void ExistingSupplierWitnessCaptureRetainsTheFullTenThousandNativeRowsOrNoneOnOverflow()
    {
        var names=Enumerable.Range(0,23).Select(i=>"f"+i).ToArray();
        object?[] Native(long id,string name)
        {
            var row=new object?[23];row[2]=name;row[3]="м";row[11]=id%2==0?0d:null;
            row[12]="Поставщик";row[16]=100000+id;row[17]=17L;row[18]="manual";
            row[19]=9L;row[20]="";row[22]=1;return row;
        }
        CostSummaryRow Shown(long id)=>new CostSummaryRow(id,2,"Материал","м",1m,"Поставщик",0m,10m,0m,0m,true,false,false,false,
            null,10m,null,null,false,null,false,false) {ProcurementIdentityKnown=true,NativeProcurementId=100000+id};
        var witnesses=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>();
        var budget=new SqlFeedProjectionBudget();
        var count=SqlSummaryPriceExchange.MaxRows;
        using(var reader=ScriptedReader.Of((names,Enumerable.Range(1,count+1).Select(i=>Native(i,"Материал")).ToArray())))
        {
            for(var id=1;id<=count;id++)
            {
                Assert.True(reader.Read());
                Assert.True(SqlServerCostSummary.CaptureExistingSupplierWitness(reader,Shown(id),witnesses,budget));
            }
            Assert.Equal(count,witnesses.Count);
            Assert.Equal(0d,witnesses[count].NativeInvoiceFact);
            Assert.Null(witnesses[count-1].NativeInvoiceFact);
            Assert.True(reader.Read());
            Assert.False(SqlServerCostSummary.CaptureExistingSupplierWitness(reader,Shown(count+1),witnesses,budget));
            Assert.Empty(witnesses);
        }
        var huge=new string('x',900000);budget=new();
        using(var reader=ScriptedReader.Of((names,Enumerable.Range(1,10).Select(i=>Native(i,huge)).ToArray())))
        {
            for(var id=1;id<=9;id++)
            {
                Assert.True(reader.Read());
                Assert.True(SqlServerCostSummary.CaptureExistingSupplierWitness(reader,Shown(id),witnesses,budget));
            }
            Assert.True(reader.Read());
            Assert.False(SqlServerCostSummary.CaptureExistingSupplierWitness(reader,Shown(10),witnesses,budget));
            Assert.Empty(witnesses);
        }
    }

    [Fact]
    public void WorkbookRejectsAnOversizedInverseBeforeAnyWriteEvenIfTheForwardIntentFits()
    {
        var large=SqlWriteValue.From(new string('x',SqlWriteBinaryCodec.MaxTextLength));
        var original=SqlWriteValue.From(null);
        var changes=Enumerable.Range(1,5).Select(id=>new SqlWriteChange(new(SqlWriteEntity.Position,id,"formulas"),original,large)).ToArray();
        var intent=new SqlWriteIntent(Guid.NewGuid(),Guid.NewGuid(),SqlPurchasePriceKeyCommand.FixtureKind,changes,
            protocolEpoch:Guid.NewGuid());
        Assert.InRange(intent.EncodedPayloadBytes,1,SqlWriteBinaryCodec.MaxPayloadBytes);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.RequireWorkbookUndoBudget(intent));
    }

    private static (SqlFinancialGraphOriginal Original,CostSummaryData Data,SqlWriteFeedCursor Cursor) AddendumSample(bool multipleSystems)
    {
        var (original,data,cursor)=Sample();
        var owner=original.Identity with {Kind="dop",AgreementId=24L,AgreementVersion="00000000000000AA",
            BaseContractId=20L,BaseNumber="Д-20",Number="ДС-1"};
        var cells=original.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        cells[new(SqlWriteEntity.Contract,1,"kind")]=SqlWriteValue.From("dop");
        cells[new(SqlWriteEntity.Contract,1,"stage_rest")]=SqlWriteValue.From(false);
        foreach(var row in data.Rows)
        {
            cells[new(SqlWriteEntity.Position,row.Id,"purchase_price")]=SqlWriteValue.From(row.Id==10?1.25d:null);
            cells[new(SqlWriteEntity.Position,row.Id,"formulas")]=SqlWriteValue.From(row.Id==10?" { \"qty\": \"=2\" } ":null);
        }
        if (multipleSystems)
        {
            cells[new(SqlWriteEntity.System,3,"contract_id")]=SqlWriteValue.From(1L);
            cells[new(SqlWriteEntity.System,3,"name")]=SqlWriteValue.From("Вторая система");
            // Deliberately interleave the system's IDs, including the last
            // untouched row. Native procurement range order stays by ID.
            foreach(var id in new long[]{11,14})
                cells[new(SqlWriteEntity.Position,id,"system_id")]=SqlWriteValue.From(3L);
            data=data with {Systems=[..data.Systems,(3L,"Вторая система",false)],
                Rows=data.Rows.Select(row=>row.Id is 11 or 14?row with {SystemId=3}:row).ToArray()};
        }
        original=original with {Identity=owner,Graph=new(1,cells),EstimateCells=true,
            IndependentCompanyQuantities=null,SummaryLink=new("ДС-1","","")};
        data=data with {Rows=data.Rows.Select(row=>row with {Plan=row.Id==10?1.25m:null,UCost=row.Id==10?1.25m:null,
            MCost=row.Id==10?2.5m:0m}).ToArray()};
        return (original,data,cursor);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddendumPlanWorkbookPinsCompleteSystemsAndItsBaseWithExactLiteralUndo(bool multipleSystems)
    {
        var (original,data,cursor)=AddendumSample(multipleSystems);
        var owner=original.Identity;
        var cells=original.Graph.Cells.ToDictionary();
        var offers=SqlSummaryPriceExchange.CapturePriceOffers(original,data,cursor,"server","db",null);
        Assert.Null(offers.Sale); Assert.Null(offers.Mixed);
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(offers.Plan);
        Assert.Equal(data.Rows.Select(r=>r.Id),source.Rows.Select(r=>r.Id));
        SqlSummaryPriceExchange.Source? Offer(SqlFinancialGraphOriginal basis,CostSummaryData displayed)=>
            SqlSummaryPriceExchange.CapturePriceOffers(basis,displayed,cursor,"server","db",null).Plan;
        Assert.Null(Offer(original with {SummaryLink=null},data));
        Assert.Null(Offer(original with {SummaryLink=new("ДС-1","","A")},data));
        Assert.Null(Offer(original with {Identity=owner with {Locked=true}},data));
        Assert.Null(Offer(original,data with {Rows=data.Rows.SkipLast(1).ToArray()}));
        Assert.Null(Offer(original,data with {Rows=data.Rows.Select(r=>r.Id==14?
            r with {Fact=true,FactPrice=0m}:r).ToArray()}));
        var linked=cells.ToDictionary();
        linked[new(SqlWriteEntity.Contract,40,"stage_of")]=SqlWriteValue.From(1L);
        Assert.Null(Offer(original with {Graph=new(1,linked)},data));
        linked=cells.ToDictionary();
        linked[new(SqlWriteEntity.Act,40,"signed")]=SqlWriteValue.From(true);
        Assert.Null(Offer(original with {Graph=new(1,linked)},data));

        var members=source.Rows.Select(r=>r.PlanProof).ToArray();
        Assert.True(SqlFinancialGraphCommand.MatchesLinkedSummaryPlanSystems(original,members));
        Assert.Equal(!multipleSystems,SqlFinancialGraphCommand.MatchesLinkedSummaryPlanSystem(original,2,members));
        if (multipleSystems)
        {
            Assert.Equal("Вторая система",source.Rows.Single(row=>row.Id==11).Section);
            Assert.True(SqlFinancialGraphCommand.MatchesLinkedSummaryPlanSystem(original,3,members.Where(m=>m.Row.System==3).ToArray()));
            var foreign=cells.ToDictionary();
            foreign[new(SqlWriteEntity.System,3,"contract_id")]=SqlWriteValue.From(81L);
            Assert.Null(Offer(original with {Graph=new(1,foreign)},data));
            foreign=cells.ToDictionary();
            foreign[new(SqlWriteEntity.Position,15,"system_id")]=SqlWriteValue.From(3L);
            Assert.Null(Offer(original with {Graph=new(1,foreign)},data));
            foreign=cells.ToDictionary();
            foreign[new(SqlWriteEntity.Position,15,"parent_id")]=SqlWriteValue.From(11L);
            Assert.Null(Offer(original with {Graph=new(1,foreign)},data));
            Assert.Null(Offer(original,data with {Rows=data.Rows.Select(r=>r.Id==10?
                r with {NativeProcurementId=91}:r).ToArray()}));
        }

        var session=Guid.NewGuid();
        var edits=new Dictionary<long,string>{{10,"5"},{11,"0"}};
        SqlFinancialGraphCommand Create(SqlSummaryPriceExchange.Source s)=>SqlFinancialGraphCommand.CreateSummaryPlanExchange(
            s,edits,Guid.NewGuid(),session);
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Rows=source.Rows.SkipLast(1).ToArray()}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Graph="stale"}));
        var command=Create(source);
        var intent=SqlWriteExecutor.Prepare(command.Intent,command).Intent;
        Assert.True(command.IsSummaryAddendumPlanClear);
        Assert.True(command.RequiresSummaryClearFactProof);
        Assert.Same(original,command.Original);
        Assert.Equal(data.Rows.Count,intent.Expectations.Count(e=>e.Target.Field=="summary_plan_independent_root_owner"));
        Assert.Equal(data.Rows.Count,intent.Expectations.Count(e=>e.Target.Field=="material_plan_procurement_id"));
        var baseProof=new SqlWriteExpectation(new(SqlWriteEntity.Contract,20,"annex_number"),SqlWriteValue.From(""));
        var factProof=new SqlWriteExpectation(new(SqlWriteEntity.Procurement,91,"cost_price"),SqlWriteValue.From(null));
        Assert.Contains(baseProof,intent.Expectations); Assert.Contains(factProof,intent.Expectations);
        Assert.All(intent.Changes,c=>Assert.True(c.Target.Entity==SqlWriteEntity.Position && c.Target.Id is 10 or 11));
        Assert.Equal(multipleSystems?2:1,source.Rows.Where(row=>edits.ContainsKey(row.Id)).Select(row=>row.System).Distinct().Count());
        Assert.Equal(cells[new(SqlWriteEntity.Position,14,"purchase_price")],command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,14,"purchase_price")]);
        Assert.Equal(cells[new(SqlWriteEntity.Position,10,"formulas")],command.ExpectedGraph.Cells[new(SqlWriteEntity.Position,10,"formulas")]);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var undo=command.CreateInverse(session,ack,Guid.NewGuid());
        Assert.Contains(baseProof,undo.Intent.Expectations); Assert.Contains(factProof,undo.Intent.Expectations);
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));

        var sql=SqlFinancialGraphCommand.SummaryPlanClearFactsSql(snapshot:false,independentRoot:true);
        Assert.Contains("c.id=@owner AND c.kind=N'dop' AND c.locked=0",sql);
        Assert.Contains("dbo.positions ch WITH(HOLDLOCK) WHERE ch.parent_id=p.id OR ch.stage_src=p.id",sql);
        Assert.Contains("dbo.act_lines al WITH(HOLDLOCK) WHERE al.position_id=p.id",sql);
        Assert.Contains("WITH (HOLDLOCK,FORCESEEK)",sql);
        Assert.DoesNotContain("HOLDLOCK",SqlFinancialGraphCommand.SummaryPlanClearFactsSql(snapshot:true,independentRoot:true));
        var targets=source.Rows.Select(r=>r.PlanProof with {IndependentRootOwner=1}).ToArray();
        var native=source.Rows.Select(r=>new object?[]{r.Id,r.ProcurementId,null,"{}"}).ToArray();
        bool Exact()
        {
            using var reader=ScriptedReader.Of((["id","proc","fact","extra"],native));
            return SqlFinancialGraphCommand.IsExactSummaryPlanClearFacts(reader,targets);
        }
        Assert.True(Exact());
        native[^1][2]=0d; Assert.False(Exact()); native[^1][2]=null;
        native[^1][1]=92L; Assert.False(Exact()); native[^1][1]=91L;
        native[^1][3]="{\"m2\":{}}"; Assert.False(Exact());
    }

    private static SqlFinancialGraphOriginal MainSample(SqlFinancialGraphOriginal original,string annex)
    {
        var owner=original.Identity with {Kind="main",BaseContractId=null,BaseNumber=null,Number="Д-20",AnnexNumber=annex};
        var cells=original.Graph.Cells.ToDictionary();
        cells[new(SqlWriteEntity.Contract,1,"kind")]=SqlWriteValue.From("main");
        return original with {Identity=owner,Graph=new(1,cells),SummaryLink=new("Д-20",annex,null)};
    }

    [Theory]
    [InlineData(null,0d)]
    [InlineData(null,4.25000001d)]
    [InlineData("7",0d)]
    [InlineData("7",4.25000001d)]
    [InlineData("",0d)]
    [InlineData("",4.25000001d)]
    public void LegalPlanWorkbookChangesHiddenPlanAndKeepsEveryNativeInvoiceAndSupplier(string? mainAnnex,double fact)
    {
        var (original,data,cursor)=AddendumSample(true);
        if (mainAnnex is not null) original=MainSample(original,mainAnnex);
        var shown=Money.FromDouble(fact);
        var witnesses=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>
        {
            [10]=new(92L,17L,"manual","Поставщик",2L,9L,"Материал 10","м","",32L){NativeInvoiceFact=fact},
            [14]=new(91L,17L,"manual","Поставщик",3L,9L,"Материал 14","м","",29L)
        };
        data=data with {Rows=data.Rows.Select(row=>row.Id==10?row with {NativeProcurementId=92,
            Supplier="Поставщик",Fact=true,FactPrice=shown,UCost=shown,MCost=decimal.Round(2m*shown,2,MidpointRounding.ToEven)}:
            row.Id==14?row with {Supplier="Поставщик"}:row).ToArray()};
        SqlSummaryPriceExchange.Source? Offer()=>SqlSummaryPriceExchange.CapturePriceOffers(original,data,cursor,"server","db",null,witnesses).Plan;
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(Offer());
        Assert.StartsWith(mainAnnex is not null?"main-fact-plan:":"dop-fact-plan:",source.Owner);
        Assert.Equal(data.Rows.Count,source.Rows.Length);
        Assert.Equal(shown,source.Rows[0].DisplayedFact);
        Assert.Equal(fact,source.Rows[0].SupplierProof!.NativeInvoiceFact);
        Assert.Null(SqlSummaryPriceExchange.CapturePriceOffers(original,data,cursor,"server","db",null).Plan);
        var first=witnesses[10];var last=witnesses[14];
        witnesses.Remove(14); Assert.Null(Offer()); witnesses[14]=last;
        witnesses[10]=first with {NativeInvoiceFact=null}; Assert.Null(Offer());
        witnesses[10]=first with {NativeInvoiceFact=Math.BitIncrement(fact)};
        Assert.NotEqual(source.Owner,Offer()!.Owner); // same displayed fact, different native value
        witnesses[10]=first with {Source="changed"}; Assert.NotEqual(source.Owner,Offer()!.Owner);
        witnesses[10]=first;

        var session=Guid.NewGuid();var edits=new Dictionary<long,string>{{10,""},{11,"0"}};
        SqlFinancialGraphCommand Create(SqlSummaryPriceExchange.Source s)=>SqlFinancialGraphCommand.CreateSummaryPlanExchange(s,edits,Guid.NewGuid(),session);
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Owner="old-plan"}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Rows=source.Rows.Select(r=>r.Id==14?r with {SupplierProof=null}:r).ToArray()}));
        var command=Create(source);
        Assert.Equal(mainAnnex is {Length:>0},command.Original.IsNumberedMain);
        Assert.True(command.IsSummaryPlanClear);
        var intent=SqlWriteExecutor.Prepare(command.Intent,command).Intent;
        var factProof=new SqlWriteExpectation(new(SqlWriteEntity.Procurement,92,"cost_price"),SqlWriteValue.From(fact));
        var cleanProof=new SqlWriteExpectation(new(SqlWriteEntity.Procurement,91,"cost_price"),SqlWriteValue.From(null));
        var sourceProof=new SqlWriteExpectation(new(SqlWriteEntity.Procurement,92,"source"),SqlWriteValue.From("manual"));
        var catalogProof=new SqlWriteExpectation(new(SqlWriteEntity.Position,10,"catalog_item_id"),SqlWriteValue.From(32L));
        Assert.Contains(factProof,intent.Expectations); Assert.Contains(cleanProof,intent.Expectations);
        Assert.Contains(sourceProof,intent.Expectations); Assert.Contains(catalogProof,intent.Expectations);
        if (mainAnnex is not null)
            Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract,1,"annex_number"),SqlWriteValue.From(mainAnnex)),intent.Expectations);
        Assert.Single(intent.Expectations.Where(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Supplier,17,"name")));
        Assert.All(intent.Changes,c=>Assert.True(c.Target.Entity==SqlWriteEntity.Position && c.Target.Id is 10 or 11 &&
            c.Target.Field is "purchase_price" or "formulas"));
        var paint=SqlServerCostSummary.PreparedMoneyRows(data,[10,11],intent.Changes)[10];
        Assert.Null(paint.Plan); Assert.Equal(shown,paint.FactPrice); Assert.Equal(shown,paint.UCost);
        Assert.Equal(data.Rows[0].MCost,paint.MCost); Assert.True(paint.Fact);
        Assert.True(command.MatchesSummaryPlanClearProjection(data));
        Assert.False(command.MatchesSummaryPlanClearProjection(data with {Rows=data.Rows.Select(r=>r.Id==10?
            r with {Fact=false,FactPrice=null}:r).ToArray()}));
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
        foreach(var proof in new[]{factProof,cleanProof,sourceProof,catalogProof}) Assert.Contains(proof,undo.Intent.Expectations);

        var sql=SqlFinancialGraphCommand.SummaryPlanClearFactsSql(snapshot:false,includeSupplier:true,independentRoot:true,mainAnnex:mainAnnex);
        Assert.Contains("p.extra_json,p.catalog_item_id",sql);
        Assert.Contains("LEFT JOIN dbo.suppliers AS sup WITH(HOLDLOCK)",sql);
        Assert.Contains(mainAnnex is not null?"c.id=@owner AND c.kind=N'main' AND c.locked=0":"c.id=@owner AND c.kind=N'dop' AND c.locked=0",sql);
        if (mainAnnex is not null)
            Assert.Contains("dbo.contracts d WITH(HOLDLOCK) WHERE d.stage_of=c.id OR d.base_contract_id=c.id",sql);
        Assert.DoesNotContain("HOLDLOCK",SqlFinancialGraphCommand.SummaryPlanClearFactsSql(snapshot:true,includeSupplier:true,independentRoot:true,mainAnnex:mainAnnex));
        var targets=source.Rows.Select(r=>r.PlanProof with {IndependentRootOwner=1,IndependentMainAnnex=mainAnnex}).ToArray();
        var native=source.Rows.Select(r=>new object?[]{r.Id,r.ProcurementId,r.SupplierProof?.NativeInvoiceFact,
            r.SupplierProof?.SupplierId,r.SupplierProof?.Source,r.SupplierProof?.SupplierName,"{}",r.SupplierProof?.CatalogId}).ToArray();
        bool Exact()
        {
            using var reader=ScriptedReader.Of((["id","proc","fact","supplier","source","name","extra","catalog"],native));
            return SqlFinancialGraphCommand.IsExactSummaryPlanClearFacts(reader,targets);
        }
        Assert.True(Exact());
        native[0][2]=null; Assert.False(Exact()); native[0][2]=Math.BitIncrement(fact); Assert.False(Exact()); native[0][2]=fact;
        native[0][3]=18L; Assert.False(Exact()); native[0][3]=17L;
        native[0][4]="history"; Assert.False(Exact()); native[0][4]="manual";
        native[0][5]="Другой"; Assert.False(Exact()); native[0][5]="Поставщик";
        native[0][7]=33L; Assert.False(Exact()); native[0][7]=32L;
        native[^1][2]=0d; Assert.False(Exact()); native[^1][2]=null;
        native[^1][6]="{\"m2\":{}}"; Assert.False(Exact());
    }

    [Theory]
    [InlineData("7")]
    [InlineData("")]
    public void MainPlanWorkbookPinsItsNativeAnnexAndEveryOrdinaryRootInOneReceipt(string mainAnnex)
    {
        var (original,data,cursor)=AddendumSample(true);
        original=MainSample(original,mainAnnex);
        var owner=original.Identity;
        var cells=original.Graph.Cells.ToDictionary();
        var offered=SqlSummaryPriceExchange.CapturePriceOffers(original,data,cursor,"server","db",null);
        Assert.Null(offered.Sale); Assert.Null(offered.Mixed);
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(offered.Plan);
        Assert.Equal(data.Rows.Count,source.Rows.Length);
        SqlSummaryPriceExchange.Source? Offer(SqlFinancialGraphOriginal basis,CostSummaryData shown)=>
            SqlSummaryPriceExchange.CapturePriceOffers(basis,shown,cursor,"server","db",null).Plan;
        Assert.Null(Offer(original with {SummaryLink=null},data));
        Assert.Null(Offer(original with {SummaryLink=new("Д-20","8",null)},data));
        Assert.Null(Offer(original with {SummaryLink=new("Д-21",mainAnnex,null)},data));
        Assert.Null(Offer(original with {SummaryLink=new("Д-20",mainAnnex,"")},data));
        Assert.Null(Offer(original with {EstimateCells=false},data));
        Assert.Null(Offer(original with {Identity=owner with {Locked=true}},data));
        Assert.Null(Offer(original,data with {Rows=data.Rows.SkipLast(1).ToArray()}));
        Assert.Null(Offer(original,data with {Rows=data.Rows.Select(r=>r.Id==14?r with {Fact=true,FactPrice=0m}:r).ToArray()}));
        var linked=cells.ToDictionary(); linked[new(SqlWriteEntity.Contract,31,"stage_of")]=SqlWriteValue.From(1L);
        Assert.Null(Offer(original with {Graph=new(1,linked)},data));
        linked=cells.ToDictionary(); linked[new(SqlWriteEntity.Act,31,"signed")]=SqlWriteValue.From(true);
        Assert.Null(Offer(original with {Graph=new(1,linked)},data));
        // Number and new annex have their own distinct workbook ownership stamp.
        var renumbered=Offer(original with {Identity=owner with {AnnexNumber="8"},SummaryLink=new("Д-20","8",null)},data);
        Assert.NotEqual(source.Owner,renumbered!.Owner);
        var session=Guid.NewGuid();var edits=new Dictionary<long,string>{{10,""},{11,"0"}};
        SqlFinancialGraphCommand Create(SqlSummaryPriceExchange.Source s)=>SqlFinancialGraphCommand.CreateSummaryPlanExchange(s,edits,Guid.NewGuid(),session);
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Rows=source.Rows.SkipLast(1).ToArray()}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Graph="stale"}));
        var cmd=Create(source);
        Assert.Equal(mainAnnex.Length>0,cmd.Original.IsNumberedMain); Assert.True(cmd.IsSummaryPlanClear); Assert.False(cmd.IsSummaryAddendumPlanClear);
        var intent=SqlWriteExecutor.Prepare(cmd.Intent,cmd).Intent;
        var number=new SqlWriteExpectation(new(SqlWriteEntity.Contract,1,"number"),SqlWriteValue.From("Д-20"));
        var annex=new SqlWriteExpectation(new(SqlWriteEntity.Contract,1,"annex_number"),SqlWriteValue.From(mainAnnex));
        var fact=new SqlWriteExpectation(new(SqlWriteEntity.Procurement,91,"cost_price"),SqlWriteValue.From(null));
        Assert.Contains(number,intent.Expectations); Assert.Contains(annex,intent.Expectations); Assert.Contains(fact,intent.Expectations);
        Assert.Equal(source.Rows.Length,intent.Expectations.Count(e=>e.Target.Field=="summary_plan_independent_root_owner"));
        Assert.All(intent.Changes,c=>Assert.True(c.Target.Entity==SqlWriteEntity.Position && c.Target.Id is 10 or 11 &&
            c.Target.Field is "purchase_price" or "formulas"));
        Assert.Equal(cells[new(SqlWriteEntity.Position,10,"formulas")],cmd.ExpectedGraph.Cells[new(SqlWriteEntity.Position,10,"formulas")]);
        Assert.True(cmd.MatchesSummaryPlanClearProjection(data));
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undo=cmd.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.Contains(number,undo.Intent.Expectations); Assert.Contains(annex,undo.Intent.Expectations); Assert.Contains(fact,undo.Intent.Expectations);
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
        var sql=SqlFinancialGraphCommand.SummaryPlanClearFactsSql(snapshot:false,independentRoot:true,mainAnnex:mainAnnex);
        Assert.Contains("c.id=@owner AND c.kind=N'main' AND c.locked=0",sql);
        Assert.Contains(mainAnnex.Length==0?"c.base_contract_id IS NULL AND DATALENGTH(c.annex_number) =0":
            "c.base_contract_id IS NULL AND DATALENGTH(c.annex_number) BETWEEN 2 AND 400",sql);
        Assert.Contains("CONVERT(varbinary(400),c.annex_number)=CONVERT(varbinary(400),@annex)",sql);
        Assert.Contains("dbo.contracts d WITH(HOLDLOCK) WHERE d.stage_of=c.id OR d.base_contract_id=c.id",sql);
        Assert.Contains("dbo.act_lines al WITH(HOLDLOCK) WHERE al.position_id=p.id",sql);
        Assert.DoesNotContain("HOLDLOCK",SqlFinancialGraphCommand.SummaryPlanClearFactsSql(snapshot:true,independentRoot:true,mainAnnex:mainAnnex));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("7")]
    [InlineData("")]
    public void LegalPlanWorkbookReplacesOnlyTheEditedLocalPlanFormulaAndOwnUndoRestoresItsExactMap(string? mainAnnex)
    {
        var (original,data,cursor)=AddendumSample(true);
        if (mainAnnex is not null) original=MainSample(original,mainAnnex);
        var cells=original.Graph.Cells.ToDictionary();
        var target=new SqlWriteTarget(SqlWriteEntity.Position,10,"formulas");
        var neighbor=new SqlWriteTarget(SqlWriteEntity.Position,11,"formulas");
        var untouched=new SqlWriteTarget(SqlWriteEntity.Position,14,"formulas");
        cells[target]=SqlWriteValue.From(" { \"qty\": \"=1+1\", \"purchase_price\": \"=1+0.25\", \"price\": \"=10+2.5\" } ");
        cells[neighbor]=SqlWriteValue.From(" { \"qty\": \"=1+1\" } ");
        cells[untouched]=SqlWriteValue.From(" { \"purchase_price\": \"=1+2\" } ");
        cells[new(SqlWriteEntity.Position,14,"purchase_price")]=SqlWriteValue.From(3d);
        original=original with {Graph=new(1,cells)};
        data=data with {Rows=data.Rows.Select(row=>row.Id==14?row with {Plan=3m,UCost=3m,MCost=6m}:row).ToArray()};
        SqlSummaryPriceExchange.Source? Offer(SqlFinancialGraphOriginal basis)=>
            SqlSummaryPriceExchange.CapturePriceOffers(basis,data,cursor,"server","db",null).Plan;
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(Offer(original));
        Assert.Equal(SqlFormulaKeyEvidence.FromInput("purchase_price","=1+0.25").Value,source.Rows[0].PlanFormulaToken);
        Assert.Null(source.Rows[1].PlanFormulaToken);
        Assert.NotNull(source.Rows[^1].PlanFormulaToken);
        foreach(var map in new[]{"{\"purchase_price\":\"=2+2\"}","{\"purchase_price\":\"=A1\"}",
            "{\"purchase_price\":null}","{\"purchase_price\":\"=1+0.25\",\"qty\":\"=3+3\"}",
            "{\"purchase_price\":\"=1+0.25\",\"external\":\"=1+1\"}"})
        {
            var broken=cells.ToDictionary();broken[target]=SqlWriteValue.From(map);
            Assert.Null(Offer(original with {Graph=new(1,broken)}));
        }
        var session=Guid.NewGuid();var edits=new Dictionary<long,string>{{10,"5"},{11,"0"}};
        SqlFinancialGraphCommand Create(SqlSummaryPriceExchange.Source s)=>SqlFinancialGraphCommand.CreateSummaryPlanExchange(s,edits,Guid.NewGuid(),session);
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Rows=source.Rows.Select(r=>r.Id==10?r with {PlanFormulaToken=null}:r).ToArray()}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(source with {Graph="stale"}));
        var command=Create(source);
        var intent=SqlWriteExecutor.Prepare(command.Intent,command).Intent;
        Assert.Equal(cells[target],intent.Changes.Single(c=>c.Target==target).Expected);
        var after=command.ExpectedGraph.Cells[target];
        Assert.Null(SqlFormulaKeyEvidence.Read(after,"purchase_price").Value);
        Assert.Equal(SqlFormulaKeyEvidence.Read(cells[target],"qty"),SqlFormulaKeyEvidence.Read(after,"qty"));
        Assert.Equal(SqlFormulaKeyEvidence.Read(cells[target],"price"),SqlFormulaKeyEvidence.Read(after,"price"));
        Assert.Equal(cells[neighbor],command.ExpectedGraph.Cells[neighbor]);
        Assert.Equal(cells[untouched],command.ExpectedGraph.Cells[untouched]);
        Assert.DoesNotContain(intent.Changes,c=>c.Target.Id==14);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
        Assert.Equal(cells[target],undo.ExpectedGraph.Cells[target]);
        Assert.Equal(cells[neighbor],undo.ExpectedGraph.Cells[neighbor]);
    }

}
