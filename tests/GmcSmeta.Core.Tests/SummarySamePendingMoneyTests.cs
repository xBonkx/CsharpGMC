using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummarySamePendingMoneyTests
{
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);

    private static (SqlFinancialGraphOriginal Basis,SqlMaterialMarkupOriginal Qty) Opening(string? formulas="{}",bool retained=false)
    {
        var epoch=Guid.NewGuid();
        var identity=new SqlSectionIdentity(10,19,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void C(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=V(value);
        C(SqlWriteEntity.Object,19,"archived",false);C(SqlWriteEntity.Contract,10,"name","KP");
        C(SqlWriteEntity.Contract,10,"kind","kp");C(SqlWriteEntity.Contract,10,"stage_of",null);
        C(SqlWriteEntity.System,22,"contract_id",10L);C(SqlWriteEntity.System,22,"stage_sys_src",null);
        C(SqlWriteEntity.System,22,"name","system");
        foreach(long id in new[]{3L,4L,5L})
        {
            void Put(string f,object? value)=>C(SqlWriteEntity.Position,id,f,value);
            Put("system_id",22L);Put("parent_id",null);Put("stage_src",null);Put("out_of_kp",false);
            Put("name",id==5?"valve":"panel");Put("unit","m");Put("price",12d);Put("purchase_price",4d);
            Put("qty",8d);Put("formulas",id==5?formulas:"{}");
        }
        // The same native typed root constructor used by the financial series tests.
        using var table=new DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(double),typeof(string),typeof(string),typeof(string),typeof(double),typeof(string),
            typeof(long),typeof(double),typeof(long)];
        for(int i=0;i<types.Length;i++)table.Columns.Add("c"+i,types[i]);
        table.Rows.Add(epoch,22L,19L,"valve","m",DBNull.Value,12d,"KP","system","",4d,
            (object?)formulas??DBNull.Value,505L,DBNull.Value,5L);
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        var root=new SqlNoteWriteBaseline(reader,10,5,schema32Fixture:true);
        var operand=new SqlMaterialMarkupOriginal(
            new SqlPurchasePriceOriginal(root,V(12d),V(formulas),SqlPositionNumericField.SalePrice),
            new SqlPurchasePriceOriginal(root,V(4d),V(formulas),SqlPositionNumericField.PurchasePrice),
            505L,V(null)) with {Quantity=V(8d),ProcurementId=retained?505L:null};
        return (new(Guid.NewGuid().ToString("N"),identity,new(10,cells)){EstimateCells=false,
            IndependentCompanyQuantities=retained?new HashSet<long>{3,4}:new HashSet<long>{3,4,5}},operand);
    }

    [Fact]
    public void CompleteGroupLiteralAndSealedQuantityExcludeStaleOrChangedNativeFormulas()
    {
        var (basis,operand)=Opening();
        SqlWriteChange Price(long id,double before=12,double after=13)=>new(P(id,"price"),V(before),V(after));
        SqlWriteChange Formula(long id,object? before=null,object? after=null)=>new(P(id,"formula_price"),V(before),V(after));
        SqlWriteChange[] changes=[Formula(3),Price(3),Formula(4),Price(4)];
        Assert.Equal(new[]{Price(3),Price(4)},SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,4],changes));
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,3],changes));
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,4],[Formula(3),Price(3),Formula(4),Price(5)]));
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,4],[Price(3),Price(3),Formula(4),Price(4)]));
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,4],[Formula(3),Price(3,11),Formula(4),Price(4)]));
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,4],[Formula(3,"=2*6",null),Price(3),Formula(4),Price(4)]));
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis,[3,4],[Formula(3),Price(3,12,12),Formula(4),Price(4,12,12)]));
        var cells=basis.Graph.Cells.ToDictionary();
        cells[P(3,"formulas")]=V("{\"price\":\"=2*6\"}");
        Assert.Null(SqlSummarySamePendingMoney.SaleGroupLiterals(basis with {Graph=new(10,cells)},[3,4],changes));

        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,operand}})!;
        Assert.True(series.TryProject(basis,5,"qty","9",null,out var ticket));
        Assert.Equal(new SqlWriteChange(P(5,"qty"),V(8d),V(9d)),SqlSummarySamePendingMoney.QuantityLiteral(basis,series,ticket));
        Assert.Null(SqlSummarySamePendingMoney.QuantityLiteral(basis with {},series,ticket));
        Assert.True(series.TryProject(basis,5,"qty","10",ticket,out var repeated));
        Assert.Null(SqlSummarySamePendingMoney.QuantityLiteral(basis,series,repeated));
        Assert.True(series.TryProject(basis,5,"price","17",null,out var otherField));
        Assert.Null(SqlSummarySamePendingMoney.QuantityLiteral(basis,series,otherField));
        var (formulaBasis,formulaOperand)=Opening("{\"qty\":\"=2*4\"}");
        var formulaSeries=SqlFinancialGraphCommand.FinancialRootSeries.Capture(formulaBasis,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,formulaOperand}})!;
        Assert.True(formulaSeries.TryProject(formulaBasis,5,"qty","9",null,out var removesFormula));
        Assert.Null(SqlSummarySamePendingMoney.QuantityLiteral(formulaBasis,formulaSeries,removesFormula));
    }

    [Theory]
    [InlineData("{\"src\":\"legacy\"}",true)]
    [InlineData(" { \"src\" : \"legacy\" } ",true)]
    [InlineData("{\"src\":\"l\\u0065gacy\"}",true)]
    [InlineData(null,false)]
    [InlineData("",false)]
    [InlineData("{}",false)]
    [InlineData("{\"src\":\"\"}",false)]
    [InlineData("{\"src\":\"  \"}",false)]
    [InlineData("{\"src\":null}",false)]
    [InlineData("{\"src\":1}",false)]
    [InlineData("{\"src\":true}",false)]
    [InlineData("{\"src\":[]}",false)]
    [InlineData("{\"src\":{\"a\":\"b\"}}",false)]
    [InlineData("{\"src\":\"a\",\"src\":\"b\"}",false)]
    [InlineData("{\"src\":\"a\",\"SRC\":\"b\"}",false)]
    [InlineData("{\"SRC\":\"legacy\"}",false)]
    [InlineData("{\"src\":\"a\",\"m2\":null}",false)]
    [InlineData("{\"src\":\"a\",\"m2_sys\":1}",false)]
    [InlineData("{\"src\":\"a\",\"m2_order\":1}",false)]
    [InlineData("{\"src\":\"a\",\"m2_source\":\"b\"}",false)]
    [InlineData("{\"src\":\"a\",\"kind\":\"material\"}",false)]
    [InlineData("{\"src\":\"a\",\"excel_imported_qty\":\"1\"}",false)]
    [InlineData("{\"src\":\"a\",\"other\":\"b\"}",false)]
    [InlineData("[{\"src\":\"a\"}]",false)]
    [InlineData("{\"src\":\"a\"",false)]
    public void SourceOnlyQuantityMetadataAdmitsOnlyExactSingleNonblankSourceKey(string? raw,bool expected)=>
        Assert.Equal(expected,SqlSummarySameNumericSelection.SourceOnlyQuantityExtra(V(raw)));

    [Fact]
    public void SameSourceQuantitySealsExactRawMetadataThroughScopeAndOwnInverseRedo()
    {
        const string raw=" { \"src\" : \"legacy\" } ";
        const string equivalent="{\"src\":\"l\\u0065gacy\"}";
        var (basis,operand)=Opening(retained:true);
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,operand}})!;
        var row=new SqlEstimateIdentityOriginal.Row(5,22,null,null,false,V("valve"),V("m"),V(null),V(8d),V(null),V(raw),V("{}"));
        SqlEstimateIdentityOriginal Source(params SqlEstimateIdentityOriginal.Row[] rows)=>
            new(basis.FixtureNonce,basis.Identity,rows){EstimateCells=true};
        var source=Source(row);
        var witness=new SqlServerCostSummary.SummarySupplierWitness(505,91,"buy","A",22,19,"valve","m","",null){NativeInvoiceFact=null};
        var native=SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(5,22,"valve","m",8d,12d,4d,
            null,null,null,"A","","",true,505L,true,91L)).CaptureNativeComponents(NativeSummaryComponents.Empty);
        bool Project(SqlEstimateIdentityOriginal input,string amount="9")=>
            series.TryProjectSummarySourceQuantity(basis,input,5,amount,native,witness,out _);
        Assert.True(series.TryProjectSummarySourceQuantity(basis,source,5,"9",native,witness,out var ticket));
        Assert.Same(row,ticket!.SameSourceQuantity!.Row);
        Assert.Same(row.Extra,ticket.SameSourceQuantity.Row.Extra);
        Assert.True(series.OwnsSummarySourceQuantityMetadata(basis,ticket,source));
        Assert.False(series.OwnsSummarySourceQuantityMetadata(basis,ticket,Source(row))); // same row, different owner object
        Assert.False(series.OwnsSummarySourceQuantityMetadata(basis,ticket,Source(row with {})));
        Assert.False(series.OwnsSummarySourceQuantityMetadata(basis,ticket,Source(row with {Extra=V(equivalent)})));
        Assert.False(series.OwnsSummarySourceQuantityMetadata(basis with {},ticket,source));
        Assert.False(Project(new(basis.FixtureNonce,basis.Identity with {ObjectId=20},[row]){EstimateCells=true}));
        Assert.False(Project(new(Guid.NewGuid().ToString("N"),basis.Identity,[row]){EstimateCells=true}));
        Assert.False(Project(Source(row with {Manual=V(0d)})));
        Assert.False(Project(Source(row with {Outside=null})));
        Assert.False(Project(Source(row with {Catalog=V(6L)})));
        Assert.False(Project(Source(row with {Quantity=V(9d)})));
        Assert.False(Project(Source(row with {Formulas=V("{\"qty\":\"=2*4\"}")})));
        Assert.False(Project(Source(row with {Extra=V("{\"src\":\"a\",\"m2\":null}")})));
        Assert.False(Project(Source(row with {Extra=V("{\"src\":\""+new string('x',4096)+"\"}")})));
        Assert.False(Project(Source(row,row with {Id=6}))); // no complete singleton
        Assert.False(Project(source,"=2/0"));
        Assert.False(series.TryProject(basis,5,"qty","10",ticket,out _));
        Assert.False(series.TryProject(basis,5,"price","17",ticket,out _));
        Assert.True(series.TryProject(basis,5,"qty","9",null,out var oldTicket));
        Assert.Null(oldTicket!.SameSourceQuantity); // old empty/native route has no new witness

        // Standalone admission and reverse promotion retain the same issued
        // source token; the literal/display proof does not grant another
        // reservation or inherit metadata from an equal-looking source.
        Assert.Equal(ticket.Change,SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,ticket,native,witness));
        Assert.Null(SqlSummarySamePendingMoney.QuantityLiteral(basis,series,ticket));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,ticket,native,witness with {NativeInvoiceFact=0d}));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,ticket,native with {},witness));
        Assert.False(series.OwnsReservation(basis,ticket,oldTicket));
        Assert.False(series.OwnsSummarySourceQuantityMetadata(basis,oldTicket,source));

        var session=Guid.NewGuid();
        var op=Guid.NewGuid();
        var write=series.Prepare(basis,ticket,op,session);
        Assert.True(series.OwnsCommand(write,basis,5,"qty",ticket));
        var prepared=SqlWriteExecutor.Prepare(write.Intent,write);
        Assert.True(series.ReservationScope(basis,ticket)!.Requests.SequenceEqual(prepared.DomainScope.Requests));
        static SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand command)=>
            new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,
                command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));
        void ExpectScope(SqlFinancialGraphCommand command)
        {
            Assert.Equal(V(raw),Assert.Single(command.Intent.Expectations.Where(e=>e.Target==P(5,"extra_json"))).Expected);
            Assert.Null(Assert.Single(command.Intent.Expectations.Where(e=>e.Target==P(5,"area_manual"))).Expected.Value);
            Assert.Equal(new[]{P(5,"formulas"),P(5,"qty")},command.Intent.Changes.Select(c=>c.Target).OrderBy(t=>t.Field));
            var scope=SqlWriteExecutor.Prepare(command.Intent,command).DomainScope;
            Assert.Contains(SqlPlainPositionRead.FieldScope(P(5,"extra_json"),SqlWriteLockMode.Shared),scope.Requests);
            Assert.Contains(SqlPlainPositionRead.FieldScope(P(5,"area_manual"),SqlWriteLockMode.Shared),scope.Requests);
            Assert.DoesNotContain(SqlPlainPositionRead.FieldScope(P(5,"extra_json"),SqlWriteLockMode.Exclusive),scope.Requests);
        }
        ExpectScope(write);
        foreach(var expression in new[]{"=2*5","=1+2","4+4"})
        {
            Assert.True(series.TryProjectSummarySourceQuantity(basis,source,5,expression,native,witness,out var formula));
            Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,formula,native,witness));
            var changed=series.Prepare(basis,formula,Guid.NewGuid(),session);
            ExpectScope(changed);
            Assert.Equal((double)NumberText.Parse(expression)!,changed.ExpectedGraph.Cells[P(5,"qty")].Value);
            Assert.Equal(SqlFormulaKeyEvidence.FromInput("qty",expression),SqlFormulaKeyEvidence.Read(changed.ExpectedGraph.Cells[P(5,"formulas")],"qty"));
            var restore=changed.CreateInverse(session,Confirm(changed),Guid.NewGuid());
            ExpectScope(restore);
            Assert.True(SqlLinkedFinancialGraph.Same(basis.Graph,restore.ExpectedGraph));
            var again=restore.CreateInverse(session,Confirm(restore),Guid.NewGuid());
            ExpectScope(again);
            Assert.True(SqlLinkedFinancialGraph.Same(changed.ExpectedGraph,again.ExpectedGraph));
        }
        var undo=write.CreateInverse(session,Confirm(write),Guid.NewGuid());
        ExpectScope(undo);
        Assert.True(SqlLinkedFinancialGraph.Same(basis.Graph,undo.ExpectedGraph));
        var redo=undo.CreateInverse(session,Confirm(undo),Guid.NewGuid());
        ExpectScope(redo);
        Assert.True(SqlLinkedFinancialGraph.Same(write.ExpectedGraph,redo.ExpectedGraph));
        Assert.True(series.TryProjectSummarySourceQuantity(basis,Source(row with {Extra=V(equivalent)}),5,"9",native,witness,out var different));
        Assert.NotEqual(write.Intent.RequestFingerprint,series.Prepare(basis,different,op,session).Intent.RequestFingerprint);
        Assert.DoesNotContain(series.Prepare(basis,oldTicket,op,session).Intent.Expectations,e=>e.Target==P(5,"extra_json"));

        // The optional guard adds no command/result or unrelated SQL.
        var oldGuard=SqlFinancialGraphCommand.DirectCompanyQuantitySql(lockAbsence:true,exactPosition:true,retainedRootPlan:true);
        var guard=SqlFinancialGraphCommand.DirectCompanyQuantitySql(lockAbsence:true,exactPosition:true,retainedRootPlan:true,sameSourceOnlyExtra:true);
        const string exact="AND p.area_manual IS NULL AND DATALENGTH(p.extra_json)=DATALENGTH(@sameQtyExtra) AND CONVERT(varbinary(max),p.extra_json)=CONVERT(varbinary(max),@sameQtyExtra)";
        Assert.Contains(exact,guard);
        Assert.Equal(oldGuard,guard.Replace(exact,"",StringComparison.Ordinal));
        var packet=SqlFinancialGraphCommand.AddressedFinancialRootProofSql(guard,estimateCells:false,includeQuantity:true);
        Assert.Contains(guard,packet);
        Assert.Contains("WITH(UPDLOCK,HOLDLOCK)",guard);
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(lockAbsence:false,exactPosition:true,retainedRootPlan:true,sameSourceOnlyExtra:true));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(lockAbsence:true,exactPosition:true,sameSourceOnlyExtra:true));
        Assert.True(SqlFinancialGraphCommand.SameSourceQuantityRawEquals(raw,raw));
        Assert.False(SqlFinancialGraphCommand.SameSourceQuantityRawEquals(raw,equivalent));
        Assert.False(SqlFinancialGraphCommand.SameSourceQuantityRawEquals(raw,raw.Trim()));
        Assert.False(SqlFinancialGraphCommand.SameSourceQuantityRawEquals(raw,null));
    }

    [Fact]
    public void RetainedReverseQuantityRequiresActualExactLiteralTokenAndSupplierWitness()
    {
        var (basis,operand)=Opening(retained:true);
        var series=SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,operand}})!;
        Assert.True(series.TryProject(basis,5,"qty","9",null,out var ticket));
        var witness=new SqlServerCostSummary.SummarySupplierWitness(505,91,"buy","A",22,19,"valve","m","",null){NativeInvoiceFact=null};
        CostSummaryRow Native(long proc=505,long supplier=91,double? fact=null,double qty=8d)=>
            SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(5,22,"valve","m",qty,12d,4d,null,null,
                fact,"A","","",true,proc,true,supplier)).CaptureNativeComponents(NativeSummaryComponents.Empty);
        var native=Native();
        Assert.Equal(new SqlWriteChange(P(5,"qty"),V(8d),V(9d)),SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,ticket,native,witness));
        // Retained authority must not leak into the vacant display-only tail.
        Assert.Null(SqlSummarySamePendingMoney.QuantityLiteral(basis,series,ticket));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis with {},series,ticket,native,witness));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,ticket,native with {},witness));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,ticket,Native(proc:506),witness));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,ticket,Native(supplier:92),witness));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,ticket,Native(fact:0d),witness with {NativeInvoiceFact=0d}));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,ticket,Native(qty:9d),witness));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,ticket,native,witness with {CatalogId=1}));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,ticket,native,witness with {Source=""}));
        Assert.True(series.TryProject(basis,5,"qty","10",ticket,out var repeated));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,repeated,native,witness));
        Assert.True(series.TryProject(basis,5,"price","17",null,out var otherField));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis,series,otherField,native,witness));

        var (formulaBasis,formulaOperand)=Opening("{\"qty\":\"=2*4\"}",retained:true);
        var formulaSeries=SqlFinancialGraphCommand.FinancialRootSeries.Capture(formulaBasis,new Dictionary<long,SqlMaterialMarkupOriginal>{{5,formulaOperand}})!;
        Assert.True(formulaSeries.TryProject(formulaBasis,5,"qty","9",null,out var removesFormula));
        Assert.Null(SqlSummarySamePendingMoney.RetainedQuantityLiteral(formulaBasis,formulaSeries,removesFormula,native,witness));
    }
}