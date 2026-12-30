using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLinkedFinancialGraphTests
{
    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 3)]
    [InlineData(false, 10002)]
    public void SummaryFamilyClearGuardsHiddenMembersAndRestoresExactPostimage(bool stage, int count)
    {
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        var rows = new List<CostSummaryRow>();
        void Row(long id, long system, long? parent)
        {
            cells[new(SqlWriteEntity.System, system, "contract_id")] = SqlWriteValue.From(10L);
            void Put(string field, object? value) => cells[new(SqlWriteEntity.Position, id, field)] = SqlWriteValue.From(value);
            Put("name", "Кран"); Put("unit", "шт"); Put("system_id", system);
            Put("purchase_price", 5d); Put("price", 99d);
            Put("formulas", id == 1 ? """{"purchase_price":"=5","price":"=99"}""" : null);
            Put("parent_id", parent); Put("out_of_kp", false); Put("stage_src", stage ? id + 30000L : null);
            if (parent is null)
                rows.Add(new CostSummaryRow(id, system, "Кран", "шт", 2m, "", 10m, 198m, 4m, 6m,
                    false, false, false, false, 5m, 99m, 2m, 3m, false, 5m, id == 1, false)
                    { ProcurementIdentityKnown = true, ComponentCost = id == 1 ? 5m : 0m });
        }
        for (int i = 1; i <= count; i++) Row(i, i <= 2 ? 11 : 12, null);
        Row(20000, 11, 1);
        var child = new CostSummaryData.Component(20000, 1, 11, 88, false);
        var data = new CostSummaryData([], rows, [], [], 0m) { PlanComponents = [child] };
        var identity = new SqlSectionIdentity(10, 19, Guid.NewGuid(), "", "dop",
            8L, 24L, 20L, "", "00000000000000AA", "ДС-1", "Д-20", false, true);
        if (stage) identity = identity with { Kind = "kp", BaseContractId = null, StageOf = 21,
            ParentKind = "dop", ParentBaseId = 20 };
        var basis = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"), identity, new(10, cells))
            { EstimateCells = true, SummaryLink = new("ДС-1", "", "П-2") };
        var session = Guid.NewGuid();
        var ids = rows.Where(r => r.Id != 2).Select(r => r.Id).ToArray();
        SqlFinancialGraphCommand Clear(CostSummaryData snapshot, long? complete = null) =>
            SqlFinancialGraphCommand.CreateSummaryFamilyClear(basis, snapshot, ids, complete, Guid.NewGuid(), session);
        var command = Clear(data);
        var intent = SqlWriteExecutor.Prepare(command.Intent, command).Intent;
        Assert.Equal(count * 2, intent.Changes.Count);
        Assert.DoesNotContain(intent.Changes, c => c.Target.Id == 2);
        Assert.Contains(intent.Expectations, e => e.Target == new SqlWriteTarget(SqlWriteEntity.Contract, 20, "annex_number")
            && e.Expected.MatchesNative("П-2"));
        Assert.Null(command.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 20000, "purchase_price")].Value);
        Assert.Equal("""{"price":"=99"}""", command.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 1, "formulas")].Value);
        Assert.True(command.MatchesSummaryPlanClearProjection(data));
        var preview = SqlServerCostSummary.PreparedMoneyRows(data, ids, intent.Changes, clearFamilies: true);
        Assert.Equal(0m, preview[1].MCost);
        Assert.False(preview[1].Kids);
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        var undo = command.CreateInverse(session, ack, Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(basis.Graph, undo.ExpectedGraph));
        if (count > 3) return;
        Assert.Throws<SqlWriteDependencyException>(() => Clear(data, 11));
        Assert.Throws<SqlWriteDependencyException>(() => Clear(data with { PlanComponents = [] }));
        Assert.Throws<SqlWriteDependencyException>(() => Clear(data with { Rows = [rows[0], rows[2]] }));
        var fact = data with { PlanComponents = [child with { Fact = true }] };
        Assert.False(undo.MatchesSummaryPlanClearProjection(fact));
        Assert.Throws<SqlWriteDependencyException>(() => Clear(fact));
        Assert.False(undo.MatchesSummaryPlanClearProjection(data with { PlanComponents = [child with { Procurement = 89 }] }));
        Assert.Contains("r.number,r.annex_number,b.annex_number", SqlSectionOrderOriginal.SummaryPlanIdentitySql);
    }

    [Theory]
    [InlineData("main", "", "qty")]
    [InlineData("main", "1", "qty")]
    [InlineData("main", "1", "purchase_price")]
    [InlineData("main", "1", "work_price")]
    [InlineData("dop", "2", "qty")]
    [InlineData("dop", "2", "price")]
    public void ContractCellsReuseGraphAndOwnInverse(string kind, string annex, string field)
    {
        var baseline = LinkedRootQuantity();
        var cells = baseline.Graph.Cells.Where(p => p.Key.Entity switch
        {
            SqlWriteEntity.Contract => p.Key.Id == 1,
            SqlWriteEntity.Position => p.Key.Id == 3,
            _ => true
        }).ToDictionary(p => p.Key, p => p.Value);
        cells[new(SqlWriteEntity.Contract, 1, "smr_mode")] = SqlWriteValue.From("sum");
        cells[new(SqlWriteEntity.Contract, 1, "object_id")] = SqlWriteValue.From(9L);
        cells[new(SqlWriteEntity.Contract, 1, "kind")] = SqlWriteValue.From(kind);
        cells[P("purchase_price")] = SqlWriteValue.From(4d);
        cells[P("work_price")] = SqlWriteValue.From(2d);
        var original = baseline with { EstimateCells = true,
            Identity = baseline.Identity with { Kind = kind, AnnexNumber = annex, AgreementId = 12L }, Graph = new(1, cells) };
        Assert.Contains("DATALENGTH(b.annex_number) BETWEEN 0 AND 400", SqlSectionOrderOriginal.EstimateCellIdentitySql);
        Assert.True(SqlFinancialGraphCommand.SupportsCell(original, 3, field));
        Assert.False(SqlFinancialGraphCommand.SupportsCell(original with { Identity = original.Identity with { Locked = true } }, 3, field == "purchase_price" ? "qty" : field));
        var session = Guid.NewGuid();
        var command = field == "qty"
            ? SqlFinancialGraphCommand.CreateEstimateRootQuantity(original, 3, "3*1.25", Guid.NewGuid(), session)
            : SqlFinancialGraphCommand.CreateCells(original, field, new Dictionary<long,string> { [3] = "3*1.25" }, Guid.NewGuid(), session);
        Assert.Equal(SqlWriteValue.From(3.75d), command.ExpectedGraph.Cells[P(field)]);
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.True(undo.Original.EstimateCells);
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, undo.ExpectedGraph));
        Assert.Contains(command.Intent.Expectations, e => e.Target.Field == "annex_number" && Equals(e.Expected.Value, annex));
        Assert.Equal(original.Graph.Cells[L("price")], command.ExpectedGraph.Cells[L("price")]);
    }

    [Theory]
    [InlineData("work_cost", "-3*1.25", -3.75)]
    [InlineData("work_sell", "0", 0d)]
    [InlineData("work_sell", "", null)]
    public void CompanySummaryWorkKeepsOtherCellsAndOwnInverse(string field, string input, double? desired)
    {
        var original = CompanyRootQuantity();
        var cells = original.Graph.Cells.ToDictionary(p => p.Key, p => p.Value);
        cells[P("work_cost")] = SqlWriteValue.From(7d);
        cells[P("work_sell")] = SqlWriteValue.From(9d);
        original = original with { Graph = new(1, cells) };
        Assert.True(SqlFinancialGraphCommand.SupportsSummaryWork(original, 3, field));
        var session = Guid.NewGuid();
        var command = SqlFinancialGraphCommand.CreateSummaryWork(original, 3, field, input, Guid.NewGuid(), session);
        Assert.Equal(SqlWriteValue.From(desired), command.ExpectedGraph.Cells[P(field)]);
        Assert.All(cells.Where(p => p.Key != P(field)), p => Assert.Equal(p.Value, command.ExpectedGraph.Cells[p.Key]));
        SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent, cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, undo.ExpectedGraph));
        Assert.True(SqlLinkedFinancialGraph.Same(command.ExpectedGraph, redo.ExpectedGraph));
        Assert.False(SqlFinancialGraphCommand.SupportsSummaryWork(original with { Identity = original.Identity with { Locked = true } }, 3, field));
        Assert.False(SqlFinancialGraphCommand.SupportsSummaryWork(original, 3, "work_price"));
        Assert.Throws<ArgumentException>(() => SqlFinancialGraphCommand.CreateSummaryWork(original, 3, field, "invalid", Guid.NewGuid(), session));
    }
    private static SqlWriteTarget P(string field) => new(SqlWriteEntity.Position, 3, field);
    private static SqlWriteTarget L(string field) => new(SqlWriteEntity.ActLine, 5, field);
    private static SqlLinkedFinancialGraph.Snapshot Original(object? linePrice = null, long actOwner = 1) => new(1,
        new Dictionary<SqlWriteTarget, SqlWriteValue>
        {
            [P("price")] = SqlWriteValue.From(7d),
            [L("position_id")] = SqlWriteValue.From(3L),
            [L("act_id")] = SqlWriteValue.From(4L),
            [L("price")] = SqlWriteValue.From(linePrice),
            [new(SqlWriteEntity.Act, 4, "contract_id")] = SqlWriteValue.From(actOwner),
            [new(SqlWriteEntity.Act, 4, "signed")] = SqlWriteValue.From(false)
        });

    private static SqlFinancialGraphOriginal LinkedRootQuantity(double? native = 6d,
        string? formulas = " { \"purchase_price\":\"=2*4\" } ", bool locked = false,
        long? parent = null, long? source = null, bool excluded = false, long? stageOf = null,
        long? agreement = null, long? stageOwner = 1L)
    {
        var cells = Original().Cells.ToDictionary(p => p.Key, p => p.Value);
        cells[P("qty")] = SqlWriteValue.From(native);
        cells[P("formulas")] = SqlWriteValue.From(formulas);
        cells[P("parent_id")] = SqlWriteValue.From(parent);
        cells[P("stage_src")] = SqlWriteValue.From(source);
        cells[P("out_of_kp")] = SqlWriteValue.From(excluded);
        cells[P("system_id")] = SqlWriteValue.From(2L);
        cells[new(SqlWriteEntity.System,2,"contract_id")] = SqlWriteValue.From(1L);
        cells[new(SqlWriteEntity.Contract,8,"stage_of")] = SqlWriteValue.From(stageOwner);
        cells[new(SqlWriteEntity.Contract,8,"smr_amount")] = SqlWriteValue.From(1.25d);
        cells[new(SqlWriteEntity.Position,9,"stage_src")] = SqlWriteValue.From(3L);
        cells[new(SqlWriteEntity.Position,9,"qty")] = SqlWriteValue.From(0.5d);
        cells[L("qty")] = SqlWriteValue.From(0.25d);
        cells[new(SqlWriteEntity.Act,4,"signed")] = SqlWriteValue.From(true);
        var identity = new SqlSectionIdentity(1,9,Guid.NewGuid(),"","kp",null,agreement,null,
            "",null,null,null,locked,true,stageOf);
        return new(Guid.NewGuid().ToString("N"),identity,new(1,cells));
    }

    [Theory]
    [InlineData("price",false)]
    [InlineData("price",true)]
    [InlineData("work_price",false)]
    [InlineData("work_price",true)]
    [InlineData("purchase_price",false)]
    [InlineData("purchase_price",true)]
    public void StandalonePreparedGraphGroupUsesExactNativeRatesAndSameOwnReceipt(string field,bool linked)
    {
        var baseline=CompanyRootQuantity();var cells=baseline.Graph.Cells.ToDictionary();
        void Put(SqlWriteEntity entity,long id,string f,object? v)=>cells[new(entity,id,f)]=SqlWriteValue.From(v);
        Put(SqlWriteEntity.Contract,1,"kind","kp");Put(SqlWriteEntity.Contract,1,"object_id",9L);
        Put(SqlWriteEntity.Contract,1,"locked",false);Put(SqlWriteEntity.Contract,1,"smr_mode","pos");
        Put(SqlWriteEntity.Object,9,"archived",false);
        const string oldMap="""{"qty":"=6"}""";
        foreach(long id in new[]{3L,4L})
        {
            Put(SqlWriteEntity.Position,id,"system_id",2L);Put(SqlWriteEntity.Position,id,"name","Кран");
            Put(SqlWriteEntity.Position,id,"unit","шт");Put(SqlWriteEntity.Position,id,"parent_id",null);
            Put(SqlWriteEntity.Position,id,"stage_src",null);Put(SqlWriteEntity.Position,id,"out_of_kp",false);
            Put(SqlWriteEntity.Position,id,"qty",6d);Put(SqlWriteEntity.Position,id,"price",7d);
            Put(SqlWriteEntity.Position,id,"purchase_price",4d);Put(SqlWriteEntity.Position,id,"work_price",2d);
            Put(SqlWriteEntity.Position,id,"formulas",oldMap);
        }
        if(linked)
        {
            Put(SqlWriteEntity.Act,14,"contract_id",1L);Put(SqlWriteEntity.Act,14,"signed",false);Put(SqlWriteEntity.Act,14,"smr_amount",2d);
            Put(SqlWriteEntity.ActLine,15,"act_id",14L);Put(SqlWriteEntity.ActLine,15,"position_id",3L);
            Put(SqlWriteEntity.ActLine,15,"price",7d);Put(SqlWriteEntity.ActLine,15,"qty",1d);Put(SqlWriteEntity.ActLine,15,"work_price",2d);
        }
        var owner=baseline with {Graph=new(1,cells),EstimateCells=true};
        var section=new EstimateRow(RowKind.System,0,0,0,false,"1","Раздел","",0m,0m,0m,null,false,""){SystemId=2};
        EstimateRow Row(int id,int sort,double qty=6d,double price=7d,double work=2d)
        {
            var row=new EstimateRow(RowKind.Position,1,sort,id,false,"","Кран","шт",Money.FromDouble(qty),Money.FromDouble(price),
                Money.Amount(Money.FromDouble(qty),Money.FromDouble(price)),4m,false,"")
                {SystemId=2,WorkPrice=Money.FromDouble(work),Formulas=oldMap};
            row.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(qty,price,null));
            Assert.True(Totals.NativeClientValues.Bits(work,out var workBits));row.CaptureNativeWorkBits(workBits);
            return row;
        }
        EstimateDocument Document(EstimateRow one)
        {
            EstimateRow[] rows=[one,Row(4,2)];
            var doc=new EstimateDocument(1,"","","","","",0m,false,false,"",1,2,[section,..rows],rows,
                new ContractTotals(1,"kp","",0m,0m,0m,0m,0m,0m,2)){RoundRows=true,SmrMode="pos"};
            return EstimateDeletePreview.Calculate(doc,doc.Rows,true);
        }
        var displayed=Document(Row(3,1));var session=Guid.NewGuid();long[] ids=[3,4];
        var command=SqlFinancialGraphCommand.CreateCells(owner,field,ids.ToDictionary(id=>id,_=>"=2*4.25"),Guid.NewGuid(),session);
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);var fingerprint=prepared.Intent.RequestFingerprint;
        Assert.All(ids,id=>Assert.Contains(command.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas")));
        var image=Assert.IsType<SqlFinancialGraphCommand.EstimateGroupPreview>(command.PreparedEstimateGroupPreview(owner,displayed,ids,field,"NOT A NUMBER"));
        Assert.True(image.Rates.IsUniform);Assert.Equal(8.5m,image.Rates.Uniform);
        Assert.Null(command.PreparedEstimateGroupPreview(owner with {},displayed,ids,field,"bad"));
        Assert.Null(command.PreparedEstimateGroupPreview(owner,displayed,[3,3],field,"bad"));
        if(field=="price")Assert.Null(command.PreparedEstimateGroupPreview(owner,Document(Row(3,1,price:Math.BitIncrement(7d))),ids,field,"bad"));
        if(field=="work_price")Assert.Null(command.PreparedEstimateGroupPreview(owner,Document(Row(3,1,work:Math.BitIncrement(2d))),ids,field,"bad"));
        if(linked && field!="purchase_price") {Assert.Null(image.Edits);Assert.Null(image.ProjectionChanges);}
        else if(field!="purchase_price")
        {
            var edits=Assert.IsType<EstimateEditPreview.Edit[]>(image.Edits);
            Assert.All(edits,edit=>Assert.Same(owner,edit.PreparedNumber!.Graph));
            Assert.All(edits,edit=>Assert.Equal(8.5d,edit.PreparedNumber!.Change.Desired.Value));
            var projected=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(displayed,edits));
            Assert.NotNull(AcceptedMoneyImage.Create(displayed,projected,[image.ProjectionChanges!],default));
            Assert.Null(EstimateEditPreview.TryCreate(Document(Row(3,1,qty:Math.BitIncrement(6d))),edits));
        }
        Assert.Equal(fingerprint,prepared.Intent.RequestFingerprint);
        Assert.Same(command.Intent,prepared.Intent);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(owner.Graph,undo.ExpectedGraph));
        Assert.Null(undo.PreparedEstimateGroupPreview(owner,displayed,ids,field,"bad"));
    }

    [Fact]
    public void CompanyQuantityHasItsOwnScopeAndPreservesNativeValuesAndInverse()
    {
        var original=CompanyRootQuantity(native:null);
        Assert.False(SqlFinancialGraphCommand.SupportsCell(original,3,"qty"));
        Assert.True(SqlFinancialGraphCommand.SupportsDirectCompanyQuantity(original,3));
        var session=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateDirectCompanyQuantity(original,3,"3*1.25",Guid.NewGuid(),session);
        Assert.Equal(17L,command.Intent.Expectations.Single(x=>x.Target.Field=="company_id").Expected.Value);
        Assert.All(command.Intent.Changes,change=>Assert.True(
            change.Target==P("qty") || change.Target==P("formulas")));
        Assert.Equal(SqlWriteValue.From(3.75d),command.ExpectedGraph.Cells[P("qty")]);
        Assert.Equal("=2*4",GmcSmeta.Core.Domain.EstimateCellFormula.Read(
            (string)command.ExpectedGraph.Cells[P("formulas")].Value!,"purchase_price"));
        Assert.True(command.MatchesReadback(original with { Graph=command.ExpectedGraph }));
        Assert.False(command.MatchesReadback(original with { Graph=command.ExpectedGraph, IndependentCompanyQuantities=null }));
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));
        var undo=command.CreateInverse(session,result,Guid.NewGuid());
        Assert.Null(undo.ExpectedGraph.Cells[P("qty")].Value);
        Assert.Equal(original.Graph.Cells[P("formulas")],undo.ExpectedGraph.Cells[P("formulas")]);
    }

    [Fact]
    public void CompanyQuantityFifoRequiresBothOwnReceiptsAndTheCompleteTerminalGraph()
    {
        var source = CompanyRootQuantity();
        var cells = source.Graph.Cells.ToDictionary();
        foreach (var (key,value) in source.Graph.Cells.Where(p => p.Key.Entity == SqlWriteEntity.Position))
            cells[new(SqlWriteEntity.Position,4,key.Field)] = value;
        source = source with { Graph=new(1,cells), IndependentCompanyQuantities=new HashSet<long>{3,4} };
        var session = Guid.NewGuid();
        SqlFinancialGraphCommand Edit(SqlFinancialGraphOriginal basis,long id) =>
            SqlFinancialGraphCommand.CreateDirectCompanyQuantity(basis,id,"7",Guid.NewGuid(),session);
        static SqlWriteReceipt Receipt(SqlFinancialGraphCommand command) =>
            new(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var first = Edit(source,3);
        var a = Receipt(first);
        var middle = first.Advance(session,new(SqlWriteExecutionState.ConfirmedApplied,a));
        var second = Edit(middle,4);
        var b = Receipt(second);
        var final = middle with {Graph=second.ExpectedGraph};
        Assert.True(SqlFinancialGraphCommand.MatchesCompanyQuantities([(first,a),(second,b)],final));
        Assert.False(SqlFinancialGraphCommand.MatchesCompanyQuantities([(first,a),(second,a)],final));
        Assert.False(SqlFinancialGraphCommand.MatchesCompanyQuantities([(second,b),(first,a)],final));
        Assert.False(SqlFinancialGraphCommand.MatchesCompanyQuantities([(first,a),(second,b)],middle));
        Assert.False(SqlFinancialGraphCommand.MatchesCompanyQuantities([(first,a),(second,b)],
            WithCompanyQuantityCell(final,P("qty"),8d)));
        Assert.False(SqlFinancialGraphCommand.MatchesCompanyQuantities([(first,a),(second,b)],
            final with {IndependentCompanyQuantities=new HashSet<long>{4}}));
    }

    [Theory]
    [InlineData("ok",1,2)]
    [InlineData("foreign",0,0)]
    [InlineData("silent",0,0)]
    [InlineData("order",0,0)]
    [InlineData("broken-chain",0,0)]
    [InlineData("previous",0,0)]
    [InlineData("membership",0,0)]
    [InlineData("same-id",0,0)]
    [InlineData("session",0,0)]
    [InlineData("formula",0,0)]
    [InlineData("native-float",0,0)]
    [InlineData("map",0,0)]
    [InlineData("terms",1,0)]
    [InlineData("range",1,2)]
    public void CompanyCostTabQuantityPairRetainsItsActualChainedTerminalGraph(string mode,int termReads,int rootReads)
    {
        var source=CompanyRootQuantity();var cells=source.Graph.Cells.ToDictionary();
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        cells[P("formulas")]=V("{}");cells[P("name")]=V("Кран");cells[P("unit")]=V("шт");
        cells[new(SqlWriteEntity.Object,source.Identity.ObjectId,"archived")]=V(false);
        foreach(var entry in cells.Where(p=>p.Key.Entity==SqlWriteEntity.Position && p.Key.Id==3).ToArray())
            cells[new(SqlWriteEntity.Position,4,entry.Key.Field)]=entry.Value;
        var q4=new SqlWriteTarget(SqlWriteEntity.Position,4,"qty");
        cells[q4]=V(7d);
        source=source with { Graph=new(1,cells),IndependentCompanyQuantities=new HashSet<long>{3L,4L} };
        var session=Guid.NewGuid();
        var first=SqlFinancialGraphCommand.CreateDirectCompanyQuantity(source,3,"12",Guid.NewGuid(),session);
        static SqlWriteReceipt Receipt(SqlFinancialGraphCommand command)=>
            new(command.Intent,command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
        var a=Receipt(first);
        var middle=first.Advance(session,new(SqlWriteExecutionState.ConfirmedApplied,a));
        if(mode=="membership") middle=middle with {IndependentCompanyQuantities=new HashSet<long>{4}};
        var secondId=mode=="same-id" ? 3L : 4L;
        var second=SqlFinancialGraphCommand.CreateDirectCompanyQuantity(mode=="broken-chain" ? source : middle,secondId,
            mode=="formula" ? "10+9" : "19",Guid.NewGuid(),mode=="session" ? Guid.NewGuid() : session);
        var b=Receipt(second);
        var parent=source with {EstimateCells=true};
        if(mode=="previous") parent=WithCompanyQuantityCell(parent,P("qty"),5d);
        var beforeRow=new SqlEstimateIdentityOriginal.Row(3,2,null,null,false,V("Кран"),V("шт"),V(71L),V(6d),V(null),V("{}"),V("{}"));
        var row4=beforeRow with {Id=4,Catalog=V(72L),Quantity=V(7d)};
        var before=new SqlEstimateIdentityOriginal(source.FixtureNonce,source.Identity,[beforeRow,row4]){EstimateCells=true};
        var native=new SqlEstimateIdentityOriginal(before.Nonce,before.Owner,[
            beforeRow with { Quantity=V(12d) },
            row4 with { Quantity=mode=="native-float" ? V(Math.BitIncrement(19d)) : V(19d),
                Formulas=mode=="map" ? V("{} ") : row4.Formulas }]){EstimateCells=true};
        var epoch=source.Identity.ProtocolEpoch;var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        SqlWriteNotification Notice(SqlWriteReceipt r,int version,bool foreign=false)=>new(foreign?Guid.NewGuid():r.OperationId,
            r.ClientSessionId,epoch,r.RequestFingerprint,version,r.Changes.Where(d=>!d.Before.Equals(d.After)).Select(d=>d.Target).ToArray());
        var notices=new[]{Notice(a,11),Notice(b,12,mode=="foreign")};
        if(mode=="order") Array.Reverse(notices);
        var page=new SqlWriteFeedPage(new(epoch,12,1,7),notices,silentJournalEntries:mode=="silent");
        int terms=0,roots=0,batches=0;
        var read=SqlFinancialGraphCommand.AfterOwnCompanyGraphQuantities(parent,native,floor,page,[(first,a),(second,b)],session,
            ids=>{batches++;roots+=ids.Count;return mode!="range" || !ids.Contains(4);},()=>{terms++;return mode!="terms";});
        Assert.Equal(termReads,terms);Assert.Equal(rootReads,roots);Assert.Equal(rootReads==0?0:1,batches);
        if(mode!="ok"){Assert.Null(read);return;}
        Assert.NotNull(read);Assert.Same(second.ExpectedGraph,read.Graph);
        Assert.Same(parent.IndependentCompanyQuantities,read.IndependentCompanyQuantities);
        Assert.True(read.EstimateCells);Assert.True(SqlFinancialGraphCommand.MatchesCompanyQuantities([(first,a),(second,b)],read));
        Assert.Equal(V(12d),read.Graph.Cells[P("qty")]);Assert.Equal(V(19d),read.Graph.Cells[q4]);
        Assert.Equal(V(6d),parent.Graph.Cells[P("qty")]);Assert.Equal(V(7d),parent.Graph.Cells[q4]);
    }

    [Theory]
    [InlineData(3,false)]
    [InlineData(SqlWriteQueueMode.MaxPendingCommands,false)]
    [InlineData(3,true)]
    [InlineData(SqlWriteQueueMode.MaxPendingCommands,true)]
    public void CompanyQuantityFifoUsesOneNativeRangeAndOneTermsFenceForTheWholeAdmittedQueue(int count,bool estimate)
    {
        var source=CompanyRootQuantity();var cells=source.Graph.Cells.ToDictionary();
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        cells[P("formulas")]=V("{}");cells[P("name")]=V("Кран");cells[P("unit")]=V("шт");
        cells[new(SqlWriteEntity.Object,source.Identity.ObjectId,"archived")]=V(false);
        var ids=Enumerable.Range(3,count).Select(i=>(long)i).ToArray();
        var template=cells.Where(p=>p.Key.Entity==SqlWriteEntity.Position && p.Key.Id==3).ToArray();
        foreach(var id in ids.Skip(1))
            foreach(var entry in template) cells[new(SqlWriteEntity.Position,id,entry.Key.Field)]=entry.Value;
        source=source with {Graph=new(1,cells),IndependentCompanyQuantities=ids.ToHashSet()};
        var parent=source with {EstimateCells=true};
        Assert.True(SqlFinancialGraphCommand.SupportsDirectCompanyQuantities(parent,ids));
        Assert.False(SqlFinancialGraphCommand.SupportsDirectCompanyQuantities(parent,ids.Append(10000L)));
        var rows=ids.Select(id=>new SqlEstimateIdentityOriginal.Row(id,2,null,null,false,V("Кран"),V("шт"),V(1000L+id),
            V(6d),V(null),V("{}"),V("{}"))).ToArray();
        var before=new SqlEstimateIdentityOriginal(source.FixtureNonce,source.Identity,rows){EstimateCells=true};
        var session=Guid.NewGuid();var epoch=source.Identity.ProtocolEpoch;var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var graphWrites=new List<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>();
        var identityWrites=new List<(SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> Verified)>();
        var changed=new List<(SqlEstimateIdentityOriginal.Row Native,SqlWriteAppliedChange Quantity)>();
        var notifications=new List<SqlWriteNotification>();
        var next=source;
        foreach(var row in rows)
        {
            SqlWriteReceipt receipt;
            if(estimate)
            {
                var command=SqlEstimateIdentityCommand.Create(before,"qty",[row.Id],"12",Guid.NewGuid(),session);
                receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)))
                    {GeneratedIdentity=command.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[row.Id]=new(1000+row.Id,1000+row.Id)})};
                identityWrites.Add((command,receipt,receipt.Changes.ToDictionary(d=>d.Target,d=>d.After)));
            }
            else
            {
                var command=SqlFinancialGraphCommand.CreateDirectCompanyQuantity(next,row.Id,"12",Guid.NewGuid(),session);
                receipt=new(command.Intent,command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
                graphWrites.Add((command,receipt));
                next=command.Advance(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
            }
            var qty=receipt.Changes.Single(d=>d.Target.Field=="qty");
            changed.Add((row with {Quantity=qty.After},qty));
            notifications.Add(new(receipt.OperationId,session,epoch,receipt.RequestFingerprint,10+notifications.Count+1,[qty.Target]));
        }
        var native=before.AfterOwnCompanyQuantities(before.Nonce,before.Owner,changed);
        Assert.NotNull(native);
        foreach(var (command,receipt,_) in identityWrites)
        {
            var id=receipt.Changes.Single(d=>d.Target.Field=="qty").Target.Id;
            var proof=new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[id]=new(1000L+id,1000L+id)};
            Assert.True(command.MatchesCompanyQuantityNativeReceipt(receipt,before,native,before.Owner,proof));
            // Every durable artifact must still match its own selected identity.
            proof[id]=new(1000L+id,1001L+id);
            Assert.False(command.MatchesCompanyQuantityNativeReceipt(receipt,before,native,before.Owner,proof));
        }
        if(estimate)
        {
            var writes=identityWrites.Select(w=>(w.Command,w.Receipt)).ToArray();
            (byte[] Payload,bool HasReferences)?[]? ReadProofs(string defect)
            {
                using var table=new System.Data.DataTable();
                table.Columns.Add("n",typeof(int));table.Columns.Add("client_session_id",typeof(Guid));
                table.Columns.Add("request_hash",typeof(byte[]));table.Columns.Add("generated_identity",typeof(byte[]));
                table.Columns.Add("has_references",typeof(int));
                var order=defect=="reversed" ? Enumerable.Range(0,count).Reverse() : Enumerable.Range(0,count);
                foreach(var i in order)
                {
                    var (command,receipt)=writes[i];var intent=command.Intent;
                    if(i==count-1 && defect=="missing") continue;
                    var ordinal=i==count-1 && defect=="duplicate" ? 0 : i;
                    var hash=Convert.FromHexString(intent.RequestFingerprint);
                    if(i==0 && defect=="hash") hash[0]^=1;
                    object payload=receipt.GeneratedIdentity!;
                    if(i==0 && defect=="null") payload=DBNull.Value;
                    if(i==0 && defect=="size") payload=receipt.GeneratedIdentity![..^1];
                    if(i==0 && defect=="swapped") payload=writes[1].Receipt.GeneratedIdentity!;
                    if(i==0 && defect=="catalog") payload=command.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[ids[i]]=new(1000L+ids[i],2000L+ids[i])});
                    table.Rows.Add(ordinal,i==0 && defect=="session" ? Guid.NewGuid() : intent.ClientSessionId,
                        hash,payload,i==0 && defect=="links" ? 1 : 0);
                }
                using var reader=table.CreateDataReader();
                return SqlEstimateIdentityCommand.DecodeSingleRowProofBatch(reader,writes,CancellationToken.None);
            }
            var proofs=ReadProofs("ok");Assert.NotNull(proofs);Assert.Equal(count,proofs.Length);
            var verified=SqlEstimateIdentityCommand.VerifyCompanyQuantityProofs(before,native,before.Owner,writes,session,proofs);
            Assert.NotNull(verified);Assert.Equal(count,verified.Count);
            Assert.True(verified.Select(w=>w.Receipt.OperationId).SequenceEqual(writes.Select(w=>w.Receipt.OperationId)));
            Assert.All(verified,w=>Assert.All(w.Receipt.Changes,c=>Assert.Equal(c.After,w.Verified[c.Target])));
            // Every artifact is mandatory for the sparse graph; text readback
            // can still keep independently verified ordinals from this reader.
            var missing=ReadProofs("missing");Assert.NotNull(missing);Assert.Null(missing[^1]);Assert.NotNull(missing[0]);
            foreach(var defect in new[]{"missing","duplicate","reversed","hash","session","null","swapped","catalog","links","size"})
                Assert.Null(SqlEstimateIdentityCommand.VerifyCompanyQuantityProofs(before,native,before.Owner,writes,session,ReadProofs(defect)));
            Assert.Null(SqlEstimateIdentityCommand.VerifyCompanyQuantityProofs(before,native,before.Owner,writes.Reverse().ToArray(),session,proofs));
        }
        var page=new SqlWriteFeedPage(new(epoch,10+count,1,7),notifications);
        int ranges=0,terms=0;
        bool Roots(IReadOnlyList<long> actual){ranges++;Assert.Equal(ids,actual);return true;}
        bool Terms(){terms++;return true;}
        var projected=estimate
            ? SqlFinancialGraphCommand.AfterOwnIdentityCompanyQuantities(before,parent,native,floor,page,identityWrites,session,Roots,Terms)
            : SqlFinancialGraphCommand.AfterOwnCompanyGraphQuantities(parent,native,floor,page,graphWrites.ToArray(),session,Roots,Terms);
        Assert.NotNull(projected);Assert.Equal(1,ranges);Assert.Equal(1,terms);
        if(!estimate) Assert.Same(next.Graph,projected.Graph);
        Assert.All(ids,id=>Assert.Equal(V(12d),projected.Graph.Cells[new(SqlWriteEntity.Position,id,"qty")]));
        Assert.All(before.Rows.Values,row=>Assert.Equal(V(6d),row.Quantity));
        Assert.Same(parent.IndependentCompanyQuantities,projected.IndependentCompanyQuantities);
    }

    [Theory]
    [InlineData("ok",1,1)]
    [InlineData("terms",1,0)]
    [InlineData("range",1,1)]
    [InlineData("foreign",0,0)]
    [InlineData("partial",0,0)]
    [InlineData("session",0,0)]
    [InlineData("owner",0,0)]
    [InlineData("membership",0,0)]
    [InlineData("previous",0,0)]
    [InlineData("qty",0,0)]
    [InlineData("map",0,0)]
    [InlineData("formula",0,0)]
    [InlineData("link",0,0)]
    [InlineData("act",0,0)]
    public void SingleOwnLiteralCompanyQuantityReusesExactTerminalGraphAndRetainsParentMembership(string mode,int termReads,int rootReads)
    {
        var source = CompanyRootQuantity();
        var cells = source.Graph.Cells.ToDictionary();
        SqlWriteValue V(object? value) => SqlWriteValue.From(value);
        cells[P("formulas")]=V("{}");
        cells[P("name")]=V("Кран"); cells[P("unit")]=V("шт");
        cells[new(SqlWriteEntity.Object,source.Identity.ObjectId,"archived")]=V(false);
        if(mode=="link") cells[new(SqlWriteEntity.Contract,8,"stage_of")]=V(18L);
        if(mode=="act") cells[new(SqlWriteEntity.Act,8,"signed")]=V(true);
        source = source with { Graph=new(1,cells) };
        var parent = source with { EstimateCells=true };
        if(mode=="membership") parent=parent with { IndependentCompanyQuantities=new HashSet<long>{3L,4L} };
        if(mode=="previous") parent=WithCompanyQuantityCell(parent,P("qty"),5d);
        var session=Guid.NewGuid();var command=SqlFinancialGraphCommand.CreateDirectCompanyQuantity(source,3,
            mode=="formula" ? "3*4" : "12",Guid.NewGuid(),session);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
        var epoch=source.Identity.ProtocolEpoch;var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var page=new SqlWriteFeedPage(new(epoch,11,1,7),[new(mode=="foreign" ? Guid.NewGuid() : receipt.OperationId,
            receipt.ClientSessionId,epoch,receipt.RequestFingerprint,11,receipt.Changes.Where(d=>!d.Before.Equals(d.After)).Select(d=>d.Target).ToArray())],
            more:mode=="partial");
        var row=new SqlEstimateIdentityOriginal.Row(3,2,null,null,false,V("Кран"),V("шт"),V(null),
            V(mode=="qty" ? Math.BitIncrement(12d) : 12d),V(null),V("{}"),mode=="map" ? V("{} ") : command.ExpectedGraph.Cells[P("formulas")]);
        var native=new SqlEstimateIdentityOriginal(source.FixtureNonce,mode=="owner" ? source.Identity with { CompanyId=29L } : source.Identity,[row]) { EstimateCells=true };
        int terms=0,roots=0;
        var projected=command.AfterOwnCompanyQuantity(parent,native,floor,page,receipt,mode=="session" ? Guid.NewGuid() : session,
            id=>{Assert.Equal(3L,id);roots++;return mode!="range";},()=>{terms++;return mode!="terms";});
        Assert.Equal(termReads,terms);Assert.Equal(rootReads,roots);
        if(mode!="ok"){Assert.Null(projected);return;}
        Assert.NotNull(projected);Assert.Same(command.ExpectedGraph,projected.Graph);
        Assert.True(projected.EstimateCells);Assert.Same(parent.IndependentCompanyQuantities,projected.IndependentCompanyQuantities);
        Assert.True(SqlFinancialGraphCommand.MatchesCompanyQuantities([(command,receipt)],projected));
        Assert.Equal(V(6d),parent.Graph.Cells[P("qty")]); // all retained and own Undo bases remain immutable
    }

    [Theory]
    [InlineData("ok",1,1)]
    [InlineData("terms",1,0)]
    [InlineData("range",1,1)]
    [InlineData("missing-artifact",0,0)]
    [InlineData("changed-artifact",0,0)]
    [InlineData("persisted-artifact",0,0)]
    [InlineData("missing-values",0,0)]
    [InlineData("wrong-values",0,0)]
    [InlineData("foreign",0,0)]
    [InlineData("partial",0,0)]
    [InlineData("catalog",0,0)]
    [InlineData("map",0,0)]
    [InlineData("formula",0,0)]
    [InlineData("old-identity",0,0)]
    public void CompanyKpIdentityLiteralQuantityKeepsItsOwnArtifactAndProjectsOneNativeGraphDelta(string mode,int termReads,int rootReads)
    {
        var displayed=CompanyRootQuantity();var cells=displayed.Graph.Cells.ToDictionary();
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        cells[P("formulas")]=V("{}");cells[P("name")]=V("Кран");cells[P("unit")]=V("шт");
        cells[new(SqlWriteEntity.Object,displayed.Identity.ObjectId,"archived")]=V(false);
        displayed=displayed with {Graph=new(1,cells),EstimateCells=true};
        var row=new SqlEstimateIdentityOriginal.Row(3,2,null,null,false,V("Кран"),V("шт"),V(71L),V(6d),V(null),V("{}"),V("{}"));
        var before=new SqlEstimateIdentityOriginal(displayed.FixtureNonce,displayed.Identity,[row]) {EstimateCells=true};
        var session=Guid.NewGuid();var command=SqlEstimateIdentityCommand.Create(before,"qty",[3],mode=="formula" ? "3*4" : "12",Guid.NewGuid(),session);
        var artifact=new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[3]=new(71,mode=="changed-artifact" ? 72 : 71)};
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)))
            { GeneratedIdentity=mode=="missing-artifact" ? null : command.EncodeProof(artifact) };
        var persisted=new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[3]=new(71,mode=="persisted-artifact" ? 72 : 71)};
        var match=command.MatchesCompanyQuantityArtifact(receipt,persisted);
        Assert.Equal(mode is not ("missing-artifact" or "changed-artifact" or "persisted-artifact"),match);
        var retained=mode=="old-identity" ? new SqlEstimateIdentityOriginal(before.Nonce,before.Owner,before.Rows.Values){EstimateCells=true} : before;
        var quantity=command.OwnLiteralCompanyQuantity(receipt,session,retained);
        Assert.Equal(mode is not ("missing-artifact" or "changed-artifact" or "formula" or "old-identity"),quantity is not null);
        if(mode=="ok") Assert.Equal(P("qty"),quantity!.Target);
        var current=new SqlEstimateIdentityOriginal(before.Nonce,before.Owner,[row with { Quantity=V(12d),
            Catalog=mode=="catalog" ? V(72L) : row.Catalog, Formulas=mode=="map" ? V("{} ") : row.Formulas }]){EstimateCells=true};
        var exactNative=mode is not ("missing-artifact" or "changed-artifact" or "persisted-artifact" or "formula" or "old-identity" or "catalog" or "map");
        Assert.Equal(exactNative,command.MatchesCompanyQuantityNativeReceipt(receipt,retained,current,before.Owner,persisted));
        Assert.False(command.MatchesCompanyQuantityNativeReceipt(receipt,retained,current,before.Owner with { CompanyId=99 },persisted));
        var wrongRow=new SqlEstimateIdentityOriginal(before.Nonce,before.Owner,[current.Rows[3] with {Name=V("Другой") }]){EstimateCells=true};
        Assert.False(command.MatchesCompanyQuantityNativeReceipt(receipt,retained,wrongRow,before.Owner,persisted));
        var verified=receipt.Changes.ToDictionary(c=>c.Target,c=>c.After);
        if(mode is "missing-values" or "persisted-artifact") verified.Clear();
        if(mode=="wrong-values") verified[P("qty")]=V(Math.BitIncrement(12d));
        var epoch=displayed.Identity.ProtocolEpoch;var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var page=new SqlWriteFeedPage(new(epoch,11,1,7),[new(mode=="foreign" ? Guid.NewGuid() : receipt.OperationId,receipt.ClientSessionId,
            epoch,receipt.RequestFingerprint,11,receipt.Changes.Where(d=>!d.Before.Equals(d.After)).Select(d=>d.Target).ToArray())],more:mode=="partial");
        int terms=0,roots=0;
        var result=SqlFinancialGraphCommand.AfterOwnIdentityCompanyQuantity(command,retained,displayed,current,floor,page,receipt,session,verified,
            id=>{Assert.Equal(3L,id);roots++;return mode!="range";},()=>{terms++;return mode!="terms";});
        Assert.Equal(termReads,terms);Assert.Equal(rootReads,roots);
        if(mode!="ok"){Assert.Null(result);return;}
        Assert.NotNull(result);Assert.Equal(V(12d),result.Graph.Cells[P("qty")]);
        Assert.All(cells.Where(p=>p.Key!=P("qty")),p=>Assert.Equal(p.Value,result.Graph.Cells[p.Key]));
        Assert.Same(displayed.IndependentCompanyQuantities,result.IndependentCompanyQuantities);
        Assert.Equal(V(6d),displayed.Graph.Cells[P("qty")]);Assert.Equal(V(6d),before.Rows[3].Quantity);
    }

    [Theory]
    [InlineData("ok",1,1)]
    [InlineData("terms",1,0)]
    [InlineData("range",1,1)]
    [InlineData("foreign",0,0)]
    [InlineData("partial",0,0)]
    [InlineData("price",0,0)]
    [InlineData("missing-price",0,0)]
    [InlineData("qty",0,0)]
    [InlineData("map",0,0)]
    [InlineData("formula",0,0)]
    [InlineData("membership",0,0)]
    [InlineData("inverse",0,0)]
    public void DirectCompanySaleReusesActualWriterTerminalOnlyWithTheSameSparseNativePrice(string mode,int termReads,int rootReads)
    {
        var source=CompanyRootQuantity();var cells=source.Graph.Cells.ToDictionary();
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        cells[P("formulas")]=V("{}");cells[P("name")]=V("Кран");cells[P("unit")]=V("шт");
        cells[new(SqlWriteEntity.Object,source.Identity.ObjectId,"archived")]=V(false);
        cells[new(SqlWriteEntity.Contract,1,"object_id")]=V(source.Identity.ObjectId);
        cells[new(SqlWriteEntity.Contract,1,"kind")]=V("kp");cells[new(SqlWriteEntity.Contract,1,"locked")]=V(false);
        source=source with { Graph=new(1,cells) };
        var displayed=source with { EstimateCells=true };
        if(mode=="membership") displayed=displayed with {IndependentCompanyQuantities=null};
        var session=Guid.NewGuid();var command=SqlFinancialGraphCommand.CreateCells(source,"price",new Dictionary<long,string>{[3]=mode=="formula" ? "3*4" : "12"},Guid.NewGuid(),session);
        SqlWriteReceipt Receipt(SqlFinancialGraphCommand c)=>new(c.Intent,c.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
        var receipt=Receipt(command);
        if(mode=="inverse") { command=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());receipt=Receipt(command); }
        var sale=command.OwnLiteralCompanySale(receipt,session);
        Assert.Equal(mode!="formula",sale is not null); // inverse still needs the actual active graph below
        Assert.Null(command.OwnLiteralCompanyQuantity(receipt,session));
        var epoch=source.Identity.ProtocolEpoch;var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var page=new SqlWriteFeedPage(new(epoch,11,1,7),[new(mode=="foreign" ? Guid.NewGuid() : receipt.OperationId,receipt.ClientSessionId,
            epoch,receipt.RequestFingerprint,11,receipt.Changes.Where(d=>!d.Before.Equals(d.After)).Select(d=>d.Target).ToArray())],more:mode=="partial");
        var row=new SqlEstimateIdentityOriginal.Row(3,2,null,null,false,V("Кран"),V("шт"),V(null),V(mode=="qty" ? 8d : 6d),V(null),V("{}"),V(mode=="map" ? "{} " : "{}"));
        var native=new SqlEstimateIdentityOriginal(source.FixtureNonce,source.Identity,[row]) { EstimateCells=true };
        int terms=0,roots=0;
        var result=command.AfterOwnCompanyQuantity(displayed,native,floor,page,receipt,session,
            id=>{Assert.Equal(3L,id);roots++;return mode!="range";},()=>{terms++;return mode!="terms";},
            mode=="missing-price" ? null : V(mode=="price" ? Math.BitIncrement(12d) : 12d));
        Assert.Equal(termReads,terms);Assert.Equal(rootReads,roots);
        if(mode!="ok"){Assert.Null(result);return;}
        Assert.NotNull(result);Assert.Same(command.ExpectedGraph,result.Graph);Assert.True(command.MatchesReadback(result));
        Assert.Equal(V(12d),result.Graph.Cells[P("price")]);Assert.Equal(V(7d),displayed.Graph.Cells[P("price")]);
        Assert.All(cells.Where(p=>p.Key!=P("price")),p=>Assert.Equal(p.Value,result.Graph.Cells[p.Key]));
    }

    [Theory]
    [InlineData("price",null)]
    [InlineData("price",7d)]
    [InlineData("qty",null)]
    [InlineData("qty",6d)]
    public void CompanyGraphLiteralOwnUndoAndRedoReuseTheActualActiveGraphAndNativeNull(string field,double? initial)
    {
        var source=CompanyRootQuantity();var cells=source.Graph.Cells.ToDictionary();
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        cells[P(field)]=V(initial);cells[P("formulas")]=V("{}");cells[P("name")]=V("Кран");cells[P("unit")]=V("шт");
        cells[new(SqlWriteEntity.Object,source.Identity.ObjectId,"archived")]=V(false);
        cells[new(SqlWriteEntity.Contract,1,"object_id")]=V(source.Identity.ObjectId);
        cells[new(SqlWriteEntity.Contract,1,"kind")]=V("kp");cells[new(SqlWriteEntity.Contract,1,"locked")]=V(false);
        source=source with { Graph=new(1,cells),EstimateCells=true };
        var session=Guid.NewGuid();var forward=field=="qty" ? SqlFinancialGraphCommand.CreateDirectCompanyQuantity(source,3,"12",Guid.NewGuid(),session) :
            SqlFinancialGraphCommand.CreateCells(source,"price",new Dictionary<long,string>{[3]="12"},Guid.NewGuid(),session);
        SqlWriteReceipt Receipt(SqlFinancialGraphCommand c)=>new(c.Intent,c.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)));
        var undo=forward.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(forward)),Guid.NewGuid());
        var epoch=source.Identity.ProtocolEpoch;
        SqlFinancialGraphOriginal Read(SqlFinancialGraphCommand command,SqlFinancialGraphOriginal parent,int version)
        {
            var receipt=Receipt(command);
            var value=field=="qty" ? command.OwnLiteralCompanyQuantity(receipt,session) : command.OwnLiteralCompanySale(receipt,session);
            Assert.NotNull(value);
            var page=new SqlWriteFeedPage(new(epoch,version,1,7),[new(receipt.OperationId,session,epoch,receipt.RequestFingerprint,version,
                receipt.Changes.Where(d=>!d.Before.Equals(d.After)).Select(d=>d.Target).ToArray())]);
            var floor=new SqlWriteFeedCursor(epoch,version-1,1,7);
            var row=new SqlEstimateIdentityOriginal.Row(3,2,null,null,false,V("Кран"),V("шт"),V(null),command.ExpectedGraph.Cells[P("qty")],V(null),V("{}"),V("{}"));
            var native=new SqlEstimateIdentityOriginal(source.FixtureNonce,source.Identity,[row]){EstimateCells=true};
            int roots=0,terms=0;
            var result=command.AfterOwnCompanyQuantity(parent,native,floor,page,receipt,session,
                id=>{Assert.Equal(3L,id);roots++;return true;},()=>{terms++;return true;},command.ExpectedGraph.Cells[P("price")]);
            Assert.NotNull(result);Assert.Equal(1,roots);Assert.Equal(1,terms);Assert.Same(command.ExpectedGraph,result.Graph);
            Assert.True(command.MatchesReadback(result));return result;
        }
        var restored=Read(undo,source with { Graph=forward.ExpectedGraph },12);
        Assert.True(SqlLinkedFinancialGraph.Same(source.Graph,restored.Graph));Assert.Equal(V(initial),restored.Graph.Cells[P(field)]);
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid());
        var reapplied=Read(redo,restored,13);
        Assert.True(SqlLinkedFinancialGraph.Same(forward.ExpectedGraph,reapplied.Graph));Assert.Equal(V(12d),reapplied.Graph.Cells[P(field)]);
        Assert.Equal(V(initial),source.Graph.Cells[P(field)]);
    }

    [Theory]
    [InlineData("ok",1,2)]
    [InlineData("foreign",0,0)]
    [InlineData("silent",0,0)]
    [InlineData("order",0,0)]
    [InlineData("same-commit",0,0)]
    [InlineData("duplicate",0,0)]
    [InlineData("map",0,0)]
    [InlineData("artifact",0,0)]
    [InlineData("native-float",0,0)]
    [InlineData("terms",1,0)]
    [InlineData("range",1,2)]
    public void TwoIndependentCompanyKpQuantitiesShareOneExactGraphAndTermsFence(string mode,int termReads,int rootReads)
    {
        var graph=CompanyRootQuantity();var cells=graph.Graph.Cells.ToDictionary();
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        cells[P("formulas")]=V("{}");cells[P("name")]=V("Кран");cells[P("unit")]=V("шт");
        cells[new(SqlWriteEntity.Object,graph.Identity.ObjectId,"archived")]=V(false);
        foreach(var entry in cells.Where(p=>p.Key.Entity==SqlWriteEntity.Position && p.Key.Id==3).ToArray())
            cells[new(SqlWriteEntity.Position,4,entry.Key.Field)]=entry.Value;
        var q4=new SqlWriteTarget(SqlWriteEntity.Position,4,"qty");
        cells[q4]=V(7d);
        graph=graph with {Graph=new(1,cells),EstimateCells=true,IndependentCompanyQuantities=new HashSet<long>{3,4}};
        var row=new SqlEstimateIdentityOriginal.Row(3,2,null,null,false,V("Кран"),V("шт"),V(71L),V(6d),V(null),V("{}"),V("{}"));
        var row4=row with {Id=4,Catalog=V(72L),Quantity=V(7d)};
        var before=new SqlEstimateIdentityOriginal(graph.FixtureNonce,graph.Identity,[row,row4]){EstimateCells=true};
        var session=Guid.NewGuid();
        var first=SqlEstimateIdentityCommand.Create(before,"qty",[3],"12",Guid.NewGuid(),session);
        var secondId=mode=="duplicate" ? 3L : 4L;
        var second=SqlEstimateIdentityCommand.Create(before,"qty",[secondId],"19",Guid.NewGuid(),session);
        SqlWriteReceipt Receipt(SqlEstimateIdentityCommand command,long id,bool corrupt=false)=>new(command.Intent,
            command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)))
            {GeneratedIdentity=command.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[id]=new(68+id,68+id+(corrupt?1:0))})};
        var receipt1=Receipt(first,3);var receipt2=Receipt(second,secondId,mode=="artifact");
        var delta1=receipt1.Changes[1];var delta2=receipt2.Changes[1];
        var native1=row with {Quantity=delta1.After};var native2=row4 with {Quantity=mode=="native-float" ? V(Math.BitIncrement(19d)) : V(19d),
            Formulas=mode=="map" ? V("{} ") : row4.Formulas};
        var advanced=before.AfterOwnCompanyQuantities(before.Nonce,before.Owner,[(native1,delta1),(native2,delta2)]);
        if(mode is "duplicate" or "map" or "native-float") Assert.Null(advanced);
        else Assert.NotNull(advanced);
        var detached=new SqlEstimateIdentityOriginal(before.Nonce,before.Owner,[native1,native2]){EstimateCells=true};
        var epoch=graph.Identity.ProtocolEpoch;var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        var notices=new[] {
            new SqlWriteNotification(receipt1.OperationId,session,epoch,receipt1.RequestFingerprint,11,[delta1.Target]),
            new SqlWriteNotification(mode=="foreign"?Guid.NewGuid():receipt2.OperationId,session,epoch,receipt2.RequestFingerprint,mode=="same-commit"?11:12,[delta2.Target]) };
        if(mode=="order") Array.Reverse(notices);
        var page=new SqlWriteFeedPage(new(epoch,12,1,7),notices,silentJournalEntries:mode=="silent");
        var writes=new (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> Verified)[] {
            (first,receipt1,receipt1.Changes.ToDictionary(d=>d.Target,d=>d.After)),
            (second,receipt2,receipt2.Changes.ToDictionary(d=>d.Target,d=>d.After)) };
        int roots=0,terms=0,batches=0;
        var read=SqlFinancialGraphCommand.AfterOwnIdentityCompanyQuantities(before,graph,advanced??detached,floor,page,writes,session,
            ids=>{batches++;roots+=ids.Count;return mode!="range" || !ids.Contains(4);},()=>{terms++;return mode!="terms";});
        Assert.Equal(termReads,terms);Assert.Equal(rootReads,roots);Assert.Equal(rootReads==0?0:1,batches);
        if(mode!="ok"){Assert.Null(read);return;}
        Assert.NotNull(read);Assert.NotNull(advanced);
        Assert.Equal(V(12d),read.Graph.Cells[P("qty")]);Assert.Equal(V(19d),read.Graph.Cells[q4]);
        Assert.Equal(V(12d),advanced.Rows[3].Quantity);Assert.Equal(V(19d),advanced.Rows[4].Quantity);
        Assert.Same(graph.IndependentCompanyQuantities,read.IndependentCompanyQuantities);
        Assert.All(cells.Where(p=>p.Key!=P("qty") && p.Key!=q4),p=>Assert.Equal(p.Value,read.Graph.Cells[p.Key]));
        Assert.Equal(V(6d),before.Rows[3].Quantity);Assert.Equal(V(7d),before.Rows[4].Quantity);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(6d)]
    public void CompanyKpIdentityOwnUndoAndRedoRequireTheActualDisplayedPreimageAndTheirOwnCatalogArtifact(double? initial)
    {
        var graph=CompanyRootQuantity(initial);var cells=graph.Graph.Cells.ToDictionary();SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        cells[P("formulas")]=V("{}");cells[P("name")]=V("Кран");cells[P("unit")]=V("шт");
        cells[new(SqlWriteEntity.Object,graph.Identity.ObjectId,"archived")]=V(false);
        graph=graph with {Graph=new(1,cells),EstimateCells=true};
        var row=new SqlEstimateIdentityOriginal.Row(3,2,null,null,false,V("Кран"),V("шт"),V(71L),V(initial),V(null),V("{}"),V("{}"));
        var original=new SqlEstimateIdentityOriginal(graph.FixtureNonce,graph.Identity,[row]){EstimateCells=true};
        var edited=new SqlEstimateIdentityOriginal(original.Nonce,original.Owner,[row with {Quantity=V(12d)}]){EstimateCells=true};
        var session=Guid.NewGuid();var forward=SqlEstimateIdentityCommand.Create(original,"qty",[3],"12",Guid.NewGuid(),session);
        SqlWriteReceipt Receipt(SqlEstimateIdentityCommand command)=>new(command.Intent,command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)))
            {GeneratedIdentity=command.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[3]=new(71,71)})};
        var undo=forward.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(forward)),Guid.NewGuid());
        Assert.Null(undo.OwnLiteralCompanyQuantity(Receipt(undo),session,original)); // wrong active preimage, even though it was the original command's source
        var editedGraph=WithCompanyQuantityCell(graph,P("qty"),12d);
        SqlFinancialGraphOriginal Read(SqlEstimateIdentityCommand command,SqlEstimateIdentityOriginal parent,SqlEstimateIdentityOriginal after,
            SqlFinancialGraphOriginal financial,int version)
        {
            var receipt=Receipt(command);var quantity=command.OwnLiteralCompanyQuantity(receipt,session,parent);Assert.NotNull(quantity);
            Assert.True(command.MatchesCompanyQuantityArtifact(receipt,new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[3]=new(71,71)}));
            Assert.False(command.MatchesCompanyQuantityArtifact(receipt,new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[3]=new(71,72)}));
            var advanced=parent.AfterOwnCompanyQuantity(parent.Nonce,parent.Owner,after.Rows[3],quantity);Assert.NotNull(advanced);
            Assert.True(command.MatchesCompanyQuantityNativeReceipt(receipt,parent,advanced,parent.Owner,
                new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[3]=new(71,71)}));
            Assert.NotNull(SqlEstimateIdentityCommand.VerifyCompanyQuantityProofs(parent,advanced,parent.Owner,[(command,receipt)],session,
                [(receipt.GeneratedIdentity!,false)]));
            Assert.False(command.MatchesCompanyQuantityNativeReceipt(receipt,parent,parent,parent.Owner,
                new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{[3]=new(71,71)}));
            var epoch=financial.Identity.ProtocolEpoch;var floor=new SqlWriteFeedCursor(epoch,version-1,1,7);
            var page=new SqlWriteFeedPage(new(epoch,version,1,7),[new(receipt.OperationId,session,epoch,receipt.RequestFingerprint,version,[quantity.Target])]);
            var verified=receipt.Changes.ToDictionary(d=>d.Target,d=>d.After);
            var read=SqlFinancialGraphCommand.AfterOwnIdentityCompanyQuantity(command,parent,financial,advanced,floor,page,receipt,session,verified,_=>true,()=>true);
            Assert.NotNull(read);return read;
        }
        var restored=Read(undo,edited,original,editedGraph,12);
        Assert.True(SqlLinkedFinancialGraph.Same(graph.Graph,restored.Graph));Assert.Equal(V(initial),restored.Graph.Cells[P("qty")]);
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid());
        var reapplied=Read(redo,original,edited,restored,13);
        Assert.True(SqlLinkedFinancialGraph.Same(editedGraph.Graph,reapplied.Graph));Assert.Equal(V(12d),reapplied.Graph.Cells[P("qty")]);
        Assert.Equal(V(initial),original.Rows[3].Quantity);
    }

    [Fact]
    public void CompanyQuantityRefusesMissingWitnessOrProtectedOrDependentRow()
    {
        var original=CompanyRootQuantity();
        foreach(var refused in new[]{
            original with { IndependentCompanyQuantities=null },
            original with { Identity=original.Identity with { Locked=true } },
            original with { Identity=original.Identity with { StageOf=8L } },
            original with { Identity=original.Identity with { AgreementId=23L } },
            original with { Identity=original.Identity with { BaseContractId=23L } },
            original with { Identity=original.Identity with { CompanyId=null } },
            original with { Graph=LinkedRootQuantity().Graph },
            WithCompanyQuantityCell(original,P("parent_id"),12L),
            WithCompanyQuantityCell(original,P("stage_src"),13L),
            WithCompanyQuantityCell(original,P("out_of_kp"),true),
            WithCompanyQuantityCell(original,new(SqlWriteEntity.Position,4,"parent_id"),3L),
            WithCompanyQuantityCell(original,new(SqlWriteEntity.Position,4,"stage_src"),3L),
            WithCompanyQuantityCell(original,L("position_id"),3L)
        })
        {
            Assert.False(SqlFinancialGraphCommand.SupportsDirectCompanyQuantity(refused,3));
            Assert.Throws<SqlWriteDependencyException>(()=>
                SqlFinancialGraphCommand.CreateDirectCompanyQuantity(refused,3,"9",Guid.NewGuid(),Guid.NewGuid()));
        }
        Assert.False(SqlFinancialGraphCommand.SupportsDirectCompanyQuantity(original,4));
        Assert.Throws<ArgumentException>(()=>
            SqlFinancialGraphCommand.CreateDirectCompanyQuantity(original,3,"",Guid.NewGuid(),Guid.NewGuid()));
    }

    [Fact]
    public void CompanyQuantityRechecksTheSameExactAbsencesUnderTheWriteTransaction()
    {
        var snapshot=SqlFinancialGraphCommand.DirectCompanyQuantitySql(lockAbsence:false);
        var writer=SqlFinancialGraphCommand.DirectCompanyQuantitySql(lockAbsence:true);
        Assert.DoesNotContain("HOLDLOCK",snapshot);
        var point=SqlFinancialGraphCommand.DirectCompanyQuantitySql(lockAbsence:false,exactPosition:true);
        Assert.Contains("AND p.id=@position",point);
        Assert.DoesNotContain("HOLDLOCK",point);
        Assert.Equal(snapshot,point.Replace("AND p.id=@position","",StringComparison.Ordinal));
        Assert.Contains("p WITH(UPDLOCK,HOLDLOCK)",writer);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id)"+
            " AND NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.stage_src=p.id)",snapshot);
        Assert.DoesNotContain("child.parent_id=p.id OR child.stage_src=p.id",snapshot);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.positions child WITH(HOLDLOCK) WHERE child.parent_id=p.id)"+
            " AND NOT EXISTS(SELECT 1 FROM dbo.positions child WITH(HOLDLOCK) WHERE child.stage_src=p.id)",writer);
        Assert.DoesNotContain("child.parent_id=p.id OR child.stage_src=p.id",writer);
        foreach(var link in new[]{"stage_of","base_contract_id"})
            Assert.Contains($"NOT EXISTS(SELECT 1 FROM dbo.contracts linked WITH(HOLDLOCK) WHERE linked.{link}=c.id)",writer);
        foreach(var table in new[]{"contracts linked", "positions child", "act_lines al", "procurement pr",
            "shipment_lines sl", "movements mv", "agreement_migration_links ml"})
        {
            Assert.Contains(table,snapshot);
            Assert.Contains(table+" WITH(HOLDLOCK)",writer);
        }
        Assert.Contains("c.company_id=@company",writer);
        Assert.Contains("p.id=@position",writer);
        Assert.Contains("DATALENGTH(c.annex_number)=0",writer);
        Assert.DoesNotContain("N'rev'",writer);
    }

    [Fact]
    public void CompanySeriesRangeBindsOnlyRequestedNativeRowsWithoutChangingPointOrWriterPredicates()
    {
        var point=SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,exactPosition:true);
        var batch=SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,snapshotPositionsCount:3);
        Assert.Equal(point.Replace("AND p.id=@position","AND p.id IN (@root0,@root1,@root2)",StringComparison.Ordinal),batch);
        var maximum=SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,snapshotPositionsCount:SqlWriteQueueMode.MaxPendingCommands);
        Assert.Contains("@root"+(SqlWriteQueueMode.MaxPendingCommands-1)+")",maximum);
        Assert.DoesNotContain("HOLDLOCK",maximum);
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(true,snapshotPositionsCount:2));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,exactPosition:true,snapshotPositionsCount:2));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,summaryOperands:true,snapshotPositionsCount:2));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(false,snapshotPositionsCount:SqlWriteQueueMode.MaxPendingCommands+1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompanyFamilyRootReusesAllNativeGuardsExceptTheExactProvenChildRange(bool writing)
    {
        var leaf=SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,exactPosition:true);
        var family=SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,exactPosition:true,knownChildrenCount:2);
        const string known="(child.parent_id=p.id AND child.id NOT IN (@child0,@child1))";
        Assert.Contains(known,family);
        // Every other predicate, including stage incoming links, ownership,
        // legal/group and archival fences, procurement/act/movement/issue absence,
        // and the lock policy, is identical to the already admitted leaf writer.
        Assert.Equal(leaf,family.Replace(known,"child.parent_id=p.id",StringComparison.Ordinal));
        var vacant=SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,exactPosition:true,knownChildrenCount:2,companyFreeFamily:true);
        Assert.Contains("c.company_id IS NULL",vacant);
        Assert.Equal(family,vacant.Replace("c.company_id IS NULL","c.company_id=@company",StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,exactPosition:true,companyFreeFamily:true));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,knownChildrenCount:2,companyFreeFamily:true));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,knownChildrenCount:2));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,summaryOperands:true,exactPosition:true,knownChildrenCount:2));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,exactPosition:true,knownChildrenCount:SqlEstimateIdentityCommand.MaxProvenFamilyComponents+1));
        var familyRoute=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.CostTabFamily.cs");
        Assert.Contains("knownChildren:excelReplacementFamily!.Children.Select(child=>child.Id).ToArray()",familyRoute);
        Assert.Contains("ReadExcelReplacementFamily(conn,tx,original.Owner,children,ct,pin:false,unlinked:true,retainedPlans:retainedPlans,",familyRoute);
        Assert.Contains("retainedFacts:retainedFacts,retainedRootFact:rootFact),retainedPlans,retainedFacts,rootFact)",familyRoute);
        Assert.Contains("SqlFinancialGraphCommand.RequireIndependentCompanyRow(conn,tx,original.Owner,root,token,",familyRoute);
        var familyProof=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.ExcelReplace.cs");
        Assert.Contains("ReadExcelReplacementFamily(conn,tx,original.Owner,family.Children,ct,pin,unlinked:IsCostTabFamilyText,retainedPlans:family.RetainedPlans,",familyProof);
        Assert.Contains("retainedFacts:family.RetainedFacts,retainedRootFact:family.RetainedRootFact)!=family.Digest",familyProof);
        var guard=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.Sql.cs");
        Assert.Contains("RequireCostTabFamilyRoot(conn,tx,token,pin:writing);",guard);
        Assert.Contains("RequireExcelReplacementFamily(conn,tx,token,pin:writing);",guard);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExactRootPlanExceptionRetainsEveryOrdinaryOwnerAndOtherLinkGuard(bool writing)
    {
        var leaf=SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,exactPosition:true);
        var retained=SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,exactPosition:true,retainedRootPlan:true);
        const string exception=" AND pr.id<>@retainedRootPlan";
        Assert.Contains(exception,retained);
        Assert.Equal(leaf,retained.Replace(exception,"",StringComparison.Ordinal));
        var vacant=SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,exactPosition:true,retainedRootPlan:true,companyFreeFamily:true);
        Assert.Equal(retained,vacant.Replace("c.company_id IS NULL","c.company_id=@company",StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,retainedRootPlan:true));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,summaryOperands:true,exactPosition:true,retainedRootPlan:true));
        var guard=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.Sql.cs");
        Assert.Contains("IsIndependentRootText => !IsLinkedRetainedCatalogText && !IsLinkedExistingKeyText && !IsCostTabFamilyText && !IsLinkedNewKeyText",guard);
        var app=AppResourceSource.ReadSource("EstimateView.CostTabIdentity.cs");
        Assert.Contains("RequiresCostTabFamilyProof(original,data,id,field,input)",app);
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("!SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(identity,_costSummaryData,row.PositionId,edit.Field,text)",summary);
        Assert.Contains("!SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(original,_costSummaryData,id,field)",app);
    }

    private static SqlFinancialGraphOriginal CompanyRootQuantity(double? native=6d)
    {
        var baseline=LinkedRootQuantity(native);
        var cells=baseline.Graph.Cells.Where(x=> x.Key.Entity switch
        {
            SqlWriteEntity.Position=>x.Key.Id==3,
            SqlWriteEntity.System=>true,
            _=>false
        }).ToDictionary(x=>x.Key,x=>x.Value);
        cells[new(SqlWriteEntity.Contract,1,"stage_of")]=SqlWriteValue.From(null);
        return new(baseline.FixtureNonce,baseline.Identity with { CompanyId=17L },new(1,cells))
        { IndependentCompanyQuantities=new HashSet<long>{3L} };
    }

    private static SqlFinancialGraphOriginal WithCompanyQuantityCell(SqlFinancialGraphOriginal original, SqlWriteTarget target, object? value)
    {
        var cells=original.Graph.Cells.ToDictionary();
        cells[target]=SqlWriteValue.From(value);
        return original with { Graph=new(1,cells) };
    }

    [Fact]
    public void NumberedMainAdmitsOnlyDirectPriceAndKeepsExactAnnexInReceiptAndInverse()
    {
        var original=LinkedRootQuantity();
        var identity=original.Identity with { Kind="main", AgreementId=12, AnnexNumber="1" };
        // A numbered MAIN here has no child stages. The linked-KP fixture's
        // standalone placeholders are not complete stage rows.
        var cells=original.Graph.Cells.Where(pair => pair.Key.Entity switch
        {
            SqlWriteEntity.Contract => pair.Key.Id == 1,
            SqlWriteEntity.Position => pair.Key.Id == 3,
            _ => true
        }).ToDictionary(pair=>pair.Key,pair=>pair.Value);
        cells[new(SqlWriteEntity.Contract,1,"object_id")]=SqlWriteValue.From(9L);
        cells[new(SqlWriteEntity.Contract,1,"kind")]=SqlWriteValue.From("main");
        original=original with { Identity=identity, Graph=new(1,cells) };
        var session=Guid.NewGuid();
        var input=new Dictionary<long,string>{{3,"8"}};
        Assert.True(SqlFinancialGraphCommand.SupportsCell(original,3,"price"));
        Assert.False(SqlFinancialGraphCommand.SupportsCell(original,3,"purchase_price"));
        Assert.False(SqlFinancialGraphCommand.SupportsCell(original,3,"qty"));
        Assert.False(SqlFinancialGraphCommand.SupportsCell(original with { Identity=identity with { Locked=true } },3,"price"));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.CreateCells(original,"purchase_price",input,Guid.NewGuid(),session));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.CreateCells(original,"price",
            new Dictionary<long,string>{{3,"7"},{9,"7"}},Guid.NewGuid(),session));
        var command=SqlFinancialGraphCommand.CreateCells(original,"price",input,Guid.NewGuid(),session);
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="annex_number" && Equals(e.Expected.Value,"1"));
        Assert.Equal(8d,command.ExpectedGraph.Cells[P("price")].Value);
        Assert.Equal(original.Graph.Cells[L("price")],command.ExpectedGraph.Cells[L("price")]);
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));
        var undo=command.CreateInverse(session,result,Guid.NewGuid());
        Assert.Equal("1",undo.Original.Identity.AnnexNumber);
        Assert.Equal(7d,undo.ExpectedGraph.Cells[P("price")].Value);
        Assert.DoesNotContain("BETWEEN 2 AND 400",SqlFinancialGraphOriginal.IdentitySql);
        Assert.Contains("AND c.locked=0 AND DATALENGTH(r.annex_number) BETWEEN 2 AND 400",
            SqlFinancialGraphOriginal.NumberedMainPriceIdentitySql);
        Assert.Contains("AND b.stage_rest=0 AND DATALENGTH(b.number)>0 AND DATALENGTH(b.annex_number)=0",
            SqlFinancialGraphOriginal.NumberedMainPriceIdentitySql);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(6d)]
    public void LinkedRootQuantityProjectsOnlyOwnQuantityAndFormulaAndRestoresNativeEvidence(double? native)
    {
        var original=LinkedRootQuantity(native);
        var session=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateEstimateRootQuantity(original,3,"2*9",Guid.NewGuid(),session);
        Assert.True(SqlFinancialGraphCommand.TryGetEditorEvidence(original,3,"qty",out var before,out var formula));
        Assert.Equal(SqlWriteValue.From(native),before);
        Assert.Null(formula.Value);
        Assert.Equal(new[]{P("formulas"),P("qty")},command.Intent.Changes.Select(c=>c.Target));
        Assert.Equal(SqlWriteValue.From(18d),command.ExpectedGraph.Cells[P("qty")]);
        var map=command.ExpectedGraph.Cells[P("formulas")];
        Assert.Equal("=2*4",EstimateCellFormulaValue(map,"purchase_price"));
        Assert.Equal("=2*9",EstimateCellFormulaValue(map,"qty"));
        Assert.All(original.Graph.Cells.Where(p=>p.Key!=P("qty") && p.Key!=P("formulas")),
            pair=>Assert.Equal(pair.Value,command.ExpectedGraph.Cells[pair.Key]));
        Assert.Contains(command.Intent.Expectations,e=>e.Target==P("area_summary") && Equals(e.Expected.Value,false));

        SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand c)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),Confirm(command),Guid.NewGuid()));
        var undo=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.Equal(original.Graph.Cells[P("formulas")],undo.ExpectedGraph.Cells[P("formulas")]);
        Assert.Equal(SqlWriteValue.From(native),undo.ExpectedGraph.Cells[P("qty")]);
        var redo=undo.CreateInverse(session,Confirm(undo),Guid.NewGuid());
        Assert.Equal(command.Intent.Changes.ToArray(),redo.Intent.Changes.ToArray());

        static string? EstimateCellFormulaValue(SqlWriteValue evidence,string field) =>
            GmcSmeta.Core.Domain.EstimateCellFormula.Read((string)evidence.Value!,field);
    }

    [Fact]
    public void LinkedRootQuantityHasExactNoopAndRefusesStagesChildrenAndProtectedDocuments()
    {
        var original=LinkedRootQuantity();
        var owner=Guid.NewGuid();
        var noOp=SqlFinancialGraphCommand.CreateEstimateRootQuantity(original,3,"6",Guid.NewGuid(),owner);
        Assert.All(noOp.Intent.Changes,c=>Assert.Equal(c.Expected,c.Desired));
        Assert.Same(original.Graph,noOp.ExpectedGraph);
        Assert.Throws<InvalidOperationException>(()=>noOp.CreateInverse(owner,new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(noOp.Intent,noOp.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))),
            Guid.NewGuid()));
        foreach (var refused in new[]{LinkedRootQuantity(locked:true),LinkedRootQuantity(parent:99),
            LinkedRootQuantity(source:91),LinkedRootQuantity(excluded:true),LinkedRootQuantity(stageOf:8),
            LinkedRootQuantity(agreement:97),LinkedRootQuantity(stageOwner:null)})
        {
            Assert.False(SqlFinancialGraphCommand.SupportsCell(refused,3,"qty"));
            Assert.Throws<SqlWriteDependencyException>(()=>
                SqlFinancialGraphCommand.CreateEstimateRootQuantity(refused,3,"9",Guid.NewGuid(),owner));
        }
        Assert.False(SqlFinancialGraphCommand.TryGetEditorEvidence(original,9,"qty",out _,out _));
        Assert.Throws<ArgumentOutOfRangeException>(()=>
            SqlFinancialGraphCommand.CreateCells(original,"qty",new Dictionary<long,string>{{3,"9"}},Guid.NewGuid(),owner));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NullLinePriceRetainsLegacyCallerSemantics(bool single)
    {
        var before = Original();
        var after = SqlLinkedFinancialGraph.Project(before,
            [new(P("price"), SqlWriteValue.From(7d), SqlWriteValue.From(null))], single, false, []);
        Assert.Equal(SqlWriteValue.From(single ? (object)0d : null), after.Cells[L("price")]);
        Assert.Null(before.Cells[L("price")].Value);
    }

    [Fact]
    public void UnchangedPositionStillUpdatesHistoricalUnsignedLine()
    {
        var before = Original(2d);
        var after = SqlLinkedFinancialGraph.Project(before,
            [new(P("price"), SqlWriteValue.From(7d), SqlWriteValue.From(7d))], true, false, []);
        var change = Assert.Single(SqlLinkedFinancialGraph.Changes(before, after));
        Assert.Equal(L("price"), change.Target);
        Assert.Equal(SqlWriteValue.From(2d), change.Expected);
        Assert.Equal(SqlWriteValue.From(7d), change.Desired);
    }

    [Fact]
    public void ForeignActIsRejectedInsteadOfExcluded()
    {
        Assert.Throws<SqlWriteDependencyException>(() => SqlLinkedFinancialGraph.Project(Original(2d, 9),
            [new(P("price"), SqlWriteValue.From(7d), SqlWriteValue.From(8d))], true, false, []));
    }

    [Fact]
    public void NativeEvidenceDistinguishesNullAndBothZeroBits()
    {
        Assert.False(SqlLinkedFinancialGraph.Same(Original(), Original(0d)));
        Assert.False(SqlLinkedFinancialGraph.Same(Original(0d), Original(-0d)));
    }

    [Fact]
    public void SnapshotFreezesCallerDictionary()
    {
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue> { [P("price")] = SqlWriteValue.From(null) };
        var snapshot = new SqlLinkedFinancialGraph.Snapshot(1, cells);
        cells[P("price")] = SqlWriteValue.From(0d);
        Assert.Null(snapshot.Cells[P("price")].Value);
    }

    [Fact]
    public void WorkPriceUsesExistingActWorkCalculationAndPreservesNativeOriginals()
    {
        var cells=Original().Cells.ToDictionary(p=>p.Key,p=>p.Value);
        cells[P("work_price")]=SqlWriteValue.From(null);
        cells[new(SqlWriteEntity.Contract,1,"smr_mode")]=SqlWriteValue.From("pos");
        cells[L("work_price")]=SqlWriteValue.From(1.25d);
        cells[L("qty")]=SqlWriteValue.From(2d);
        cells[new(SqlWriteEntity.Act,4,"smr_amount")]=SqlWriteValue.From(null);
        var before=new SqlLinkedFinancialGraph.Snapshot(1,cells);
        var after=SqlLinkedFinancialGraph.Project(before,
            [new(P("work_price"),SqlWriteValue.From(null),SqlWriteValue.From(3d))],true,false,[]);
        Assert.Equal(SqlWriteValue.From(SqlServerDatabase.CalculateActWork([(2d,3d)])),after.Cells[new(SqlWriteEntity.Act,4,"smr_amount")]);
        Assert.Equal(SqlWriteValue.From(3d),after.Cells[L("work_price")]);
        Assert.Null(before.Cells[new(SqlWriteEntity.Act,4,"smr_amount")].Value);
    }

    [Theory]
    [InlineData("pos",true)]
    [InlineData("sum",false)]
    public void SummaryMarkupOwnsEvenAnEqualPhysicallyUpdatedDraftAmountWithoutInventingAnInverse(string mode,bool positional)
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=SqlWriteValue.From(value);
        Set(SqlWriteEntity.Contract,1,"smr_mode",mode);
        Set(SqlWriteEntity.System,2,"contract_id",1L);
        foreach(var (id,cost,sell,material) in new (long,double?,double?,double?)[] {
            (3,10d,7.25d,4d),(6,null,null,52d),(7,0d,0d,null),(8,double.Epsilon,9d,0d),(9,10d,15d,null)})
        {
            Set(SqlWriteEntity.Position,id,"system_id",2L);
            Set(SqlWriteEntity.Position,id,"parent_id",null);
            Set(SqlWriteEntity.Position,id,"out_of_kp",false);
            Set(SqlWriteEntity.Position,id,"purchase_price",material);
            Set(SqlWriteEntity.Position,id,"work_cost",cost);
            Set(SqlWriteEntity.Position,id,"work_sell",sell);
        }
        void Act(long id,long owner,bool signed,double? current,params (long Line,long Position,double? Qty,double? WorkPrice)[] lines)
        {
            Set(SqlWriteEntity.Act,id,"contract_id",owner);
            Set(SqlWriteEntity.Act,id,"signed",signed);
            Set(SqlWriteEntity.Act,id,"smr_amount",current);
            foreach(var l in lines)
            {
                Set(SqlWriteEntity.ActLine,l.Line,"act_id",id);
                Set(SqlWriteEntity.ActLine,l.Line,"position_id",l.Position);
                Set(SqlWriteEntity.ActLine,l.Line,"qty",l.Qty);
                Set(SqlWriteEntity.ActLine,l.Line,"work_price",l.WorkPrice);
            }
        }
        Act(11,1,false,5.25d,(21,3,2d,2.5d),(22,18,1d,.25d)); // unchanged total, physical UPDATE
        Act(12,1,false,null,(23,3,2d,null)); // changed SQL NULL -> numeric 0
        Act(13,1,false,37d,(24,6,1d,2d),(25,7,1d,3d),(26,8,1d,4d),(27,9,1d,5d));
        Act(14,1,true,49d,(28,3,1d,6d));
        Act(15,77,false,81d,(29,3,1d,7d));
        var identity=new SqlSectionIdentity(1,99,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),identity,new(1,cells));
        var owner=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateSummaryMarkup(original,[3,6,7,8,9],50m,Guid.NewGuid(),owner);
        var scope=command.PrepareScope(command.Intent);
        SqlWriteTarget Target(long id)=>new(SqlWriteEntity.Act,id,"smr_amount");
        SqlWriteLockMode ModeFor(SqlWriteScopePlan plan,long id)=>Assert.Single(plan.Requests,r=>
            r.Key==new SqlWriteScopeKey(SqlWriteEntity.Act,id,SqlWriteScopeRole.Field,"smr_amount")).Mode;
        Assert.Equal(positional ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared,ModeFor(scope,11));
        Assert.Equal(positional ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared,ModeFor(scope,12));
        Assert.All(new long[]{13,14,15},id=>Assert.Equal(SqlWriteLockMode.Shared,ModeFor(scope,id)));
        Assert.DoesNotContain(command.Intent.Changes,c=>c.Target==Target(11));
        Assert.Equal(positional ? SqlWriteValue.From(0d) : SqlWriteValue.From(null),command.ExpectedGraph.Cells[Target(12)]);
        Assert.Equal(SqlWriteValue.From(15d),command.ExpectedGraph.Cells[P("work_sell")]);
        Assert.All(cells.Where(p=>p.Key!=P("work_sell") && p.Key!=Target(12)),
            pair=>Assert.Equal(pair.Value,command.ExpectedGraph.Cells[pair.Key]));
        SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand cmd)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo=command.CreateInverse(owner,Confirm(command),Guid.NewGuid());
        var redo=undo.CreateInverse(owner,Confirm(undo),Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph,undo.ExpectedGraph));
        Assert.True(SqlLinkedFinancialGraph.Same(command.ExpectedGraph,redo.ExpectedGraph));
        Assert.Equal(SqlWriteLockMode.Shared,ModeFor(undo.PrepareScope(undo.Intent),11));
        Assert.Equal(positional ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared,ModeFor(undo.PrepareScope(undo.Intent),12));
        Assert.Throws<ArgumentException>(()=>SqlFinancialGraphCommand.CreateSummaryMarkup(original,[3,3],50m,Guid.NewGuid(),owner));
        var noOp=SqlFinancialGraphCommand.CreateSummaryMarkup(original,[6,7,8,9],50m,Guid.NewGuid(),owner);
        Assert.All(noOp.Intent.Changes,c=>Assert.Equal(c.Expected,c.Desired));
        Assert.All(new long[]{11,12,13,14,15},id=>Assert.Equal(SqlWriteLockMode.Shared,ModeFor(noOp.PrepareScope(noOp.Intent),id)));
    }

    [Theory]
    [InlineData(12.5)]
    [InlineData(-100)]
    public void ExistingSummaryMarkupGraphCanFillOnlyTouchedNativeBlanksAndReverseToNull(double percent)
    {
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Set(SqlWriteEntity entity, long id, string field, object? value) => cells[new(entity, id, field)] = SqlWriteValue.From(value);
        Set(SqlWriteEntity.Contract, 1, "smr_mode", "sum");
        Set(SqlWriteEntity.System, 2, "contract_id", 1L);
        SqlWriteTarget Sell(long id) => new(SqlWriteEntity.Position, id, "work_sell");
        foreach (var (id, cost, sell) in new (long, double?, double?)[]
        {
            (3, 10.016d, null), (4, 10d, 0d), (5, 10d, 11d), (6, null, null), (7, 0d, null), (8, 20d, null)
        })
        {
            Set(SqlWriteEntity.Position, id, "system_id", 2L);
            Set(SqlWriteEntity.Position, id, "parent_id", null);
            Set(SqlWriteEntity.Position, id, "stage_src", null);
            Set(SqlWriteEntity.Position, id, "out_of_kp", false);
            Set(SqlWriteEntity.Position, id, "purchase_price", 99d);
            Set(SqlWriteEntity.Position, id, "work_cost", cost);
            Set(SqlWriteEntity.Position, id, "work_sell", sell);
        }
        var identity = new SqlSectionIdentity(1, 99, Guid.NewGuid(), "", "kp", null, null, null, "", null, null, null, false, true);
        var original = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"), identity, new(1, cells));
        long[] selection = [3, 4, 5, 6, 7];
        var target = selection.Where(id => original.Graph.Cells[Sell(id)].Value is null).ToArray();
        Assert.Equal(new long[] { 3, 6, 7 }, target);
        Assert.All(target, id => Assert.True(SqlFinancialGraphCommand.SupportsSummaryWork(original, id, "work_sell")));
        var session = Guid.NewGuid();
        var command = SqlFinancialGraphCommand.CreateSummaryMarkup(original, target, (decimal)percent, Guid.NewGuid(), session);
        // Both actual prices already set (including 0) and the unselected
        // empty position remain exact, not silently rewritten by a group selector.
        Assert.Equal(SqlWriteValue.From(percent == -100d ? 0d : 11.27d), command.ExpectedGraph.Cells[Sell(3)]);
        Assert.All(cells.Where(row => row.Key != Sell(3)), row => Assert.Equal(row.Value, command.ExpectedGraph.Cells[row.Key]));
        Assert.DoesNotContain(command.Intent.Changes, change => change.Target.Id is 4 or 5 or 8);
        SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent, cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, undo.ExpectedGraph));
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(command.ExpectedGraph, redo.ExpectedGraph));
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), Confirm(command), Guid.NewGuid()));
    }

    [Fact]
    public void SummaryMarkupChecksLiveDraftMembershipBeforeRunningAnyActDml()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db"))) root=root.Parent;
        Assert.NotNull(root);
        var src=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlFinancialGraphCommand.cs"));
        var factory=src[src.IndexOf("internal static SqlFinancialGraphCommand CreateSummaryMarkup",StringComparison.Ordinal)..
            src.IndexOf("public SqlWriteScopePlan PrepareScope",StringComparison.Ordinal)];
        var actual=factory.IndexOf("SqlServerDatabase.TouchedUnsignedActs",StringComparison.Ordinal);
        var verify=factory.IndexOf("if(!acts.SetEquals(actIds))",StringComparison.Ordinal);
        var update=factory.IndexOf("SqlServerDatabase.SyncActWork(conn,tx,acts)",StringComparison.Ordinal);
        Assert.True(actual>=0 && verify>actual && update>verify);
        Assert.Contains("summaryMarkupActWrites:actIds",factory);
        Assert.Contains("if(positional)",factory);
        Assert.DoesNotContain("MarkUpMaterials",factory);
    }

    [Fact]
    public void MoneyIsPlannedFromProjectedNativeMaterialsBeforeDml()
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=SqlWriteValue.From(value);
        foreach(var id in new[]{1L,2L})
        {
            Set(SqlWriteEntity.Contract,id,"object_id",9L);Set(SqlWriteEntity.Contract,id,"kind","kp");
            Set(SqlWriteEntity.Contract,id,"stage_of",id==1?null:1L);Set(SqlWriteEntity.Contract,id,"stage_rest",false);
            Set(SqlWriteEntity.Contract,id,"stage_sum",null);Set(SqlWriteEntity.Contract,id,"locked",false);
            Set(SqlWriteEntity.Contract,id,"form",null);Set(SqlWriteEntity.Contract,id,"material_tag_id",null);
            Set(SqlWriteEntity.Contract,id,"smr_mode","sum");Set(SqlWriteEntity.Contract,id,"smr_percent",null);
            Set(SqlWriteEntity.Contract,id,"smr_amount",id==1?100d:null);
            Set(SqlWriteEntity.Contract,id,"transport_amount",id==1?20d:null);Set(SqlWriteEntity.Contract,id,"pnr_amount",id==1?10d:null);
            Set(SqlWriteEntity.System,id,"contract_id",id);Set(SqlWriteEntity.System,id,"stage_sys_src",id==1?null:1L);
            Set(SqlWriteEntity.System,id,"smr_amount",null);
            Set(SqlWriteEntity.Position,id,"system_id",id);Set(SqlWriteEntity.Position,id,"parent_id",null);
            Set(SqlWriteEntity.Position,id,"out_of_kp",false);Set(SqlWriteEntity.Position,id,"qty",id==1?10d:5d);
            Set(SqlWriteEntity.Position,id,"price",2d);Set(SqlWriteEntity.Position,id,"stage_src",id==1?null:1L);
        }
        Set(SqlWriteEntity.Object,9,"archived",false);
        var graph=new SqlLinkedFinancialGraph.Snapshot(1,cells);
        var plan=Assert.Single(SqlLinkedFinancialGraph.PlanMoney(graph));
        Assert.Equal(50d,plan.Smr);Assert.Equal(10d,plan.Transport);Assert.Equal(5d,plan.Pnr);
        Assert.Null(graph.Cells[new(SqlWriteEntity.Contract,2,"smr_amount")].Value);
    }

    [Fact]
    public void SummaryCustomerGroupClearKeepsPurchasePricesAndOwnExactInverse()
    {
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Put(SqlWriteEntity entity, long id, string field, object? value) => cells[new(entity, id, field)] = SqlWriteValue.From(value);
        void Row(long id, long system, string name, double? price, double? purchase, string? formulas)
        {
            Put(SqlWriteEntity.Position, id, "system_id", system);
            Put(SqlWriteEntity.Position, id, "name", name);
            Put(SqlWriteEntity.Position, id, "unit", "шт");
            Put(SqlWriteEntity.Position, id, "price", price);
            Put(SqlWriteEntity.Position, id, "purchase_price", purchase);
            Put(SqlWriteEntity.Position, id, "formulas", formulas);
            Put(SqlWriteEntity.Position, id, "parent_id", null);
            Put(SqlWriteEntity.Position, id, "stage_src", null);
            Put(SqlWriteEntity.Position, id, "out_of_kp", false);
        }
        Put(SqlWriteEntity.Contract, 1, "object_id", 9L);
        Put(SqlWriteEntity.Contract, 1, "kind", "kp");
        Put(SqlWriteEntity.Contract, 1, "stage_of", null);
        Put(SqlWriteEntity.Contract, 1, "locked", false);
        Put(SqlWriteEntity.Object, 9, "archived", false);
        Put(SqlWriteEntity.System, 10, "contract_id", 1L);
        Put(SqlWriteEntity.System, 20, "contract_id", 1L);
        Row(3, 10, "Фланец", 13.25, 4d, """{"price":"=13+0.25","qty":"=1+1"}""");
        Row(4, 20, "Отвод", null, 0d, null);
        Row(5, 20, "Остальная строка", 17d, null, null);
        var identity = new SqlSectionIdentity(1, 9, Guid.NewGuid(), "", "kp", null, null, null, "", null, null, null, false, true);
        var original = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"), identity, new(1, cells));
        var selection = new SqlFinancialGraphCommand.SummarySaleTarget[] { new(3, 10, "Фланец", "шт"), new(4, 20, "Отвод", "шт") };
        var session = Guid.NewGuid();
        var clear = SqlFinancialGraphCommand.CreateSummarySaleClear(original, selection, Guid.NewGuid(), session);
        Assert.Equal(0d, clear.ExpectedGraph.Cells[P("price")].Value);
        Assert.Equal(0d, clear.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 4, "price")].Value);
        Assert.Equal("""{"qty":"=1+1"}""", clear.ExpectedGraph.Cells[P("formulas")].Value);
        Assert.All(cells.Where(row => row.Key.Id == 5 || row.Key.Field == "purchase_price"),
            row => Assert.Equal(row.Value, clear.ExpectedGraph.Cells[row.Key]));
        Assert.All(clear.Intent.Changes, change => Assert.Contains(change.Target.Id, new long[] { 3, 4 }));
        var receipt = new SqlWriteReceipt(clear.Intent, clear.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var undo = clear.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, undo.ExpectedGraph));
        Assert.False(SqlFinancialGraphCommand.TryGetSummarySaleClearEvidence(original,
            selection[1] with { System = 10 }, out _, out _));
        Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateSummarySaleClear(
            original, [selection[0], selection[1] with { Name = "Изменено" }], Guid.NewGuid(), session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateSummarySaleClear(
            original, [selection[0], selection[0]], Guid.NewGuid(), session));
    }

    [Fact]
    public void SummaryMixedPlanClearRestoresNativeZeroAndFormulasWithoutChangingClientPrice()
    {
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Put(SqlWriteEntity entity, long id, string field, object? value) => cells[new(entity, id, field)] = SqlWriteValue.From(value);
        void Row(long id, long system, string name, double purchase, string? formulas)
        {
            Put(SqlWriteEntity.Position, id, "system_id", system);
            Put(SqlWriteEntity.Position, id, "name", name);
            Put(SqlWriteEntity.Position, id, "unit", "шт");
            Put(SqlWriteEntity.Position, id, "price", 99d);
            Put(SqlWriteEntity.Position, id, "purchase_price", purchase);
            Put(SqlWriteEntity.Position, id, "formulas", formulas);
            Put(SqlWriteEntity.Position, id, "parent_id", null);
            Put(SqlWriteEntity.Position, id, "stage_src", null);
            Put(SqlWriteEntity.Position, id, "out_of_kp", false);
        }
        Put(SqlWriteEntity.System, 10, "contract_id", 1L);
        Put(SqlWriteEntity.System, 20, "contract_id", 1L);
        Row(3, 10, "Фланец", 13.25, """{"purchase_price":"=13+0.25","qty":"=1+1"}""");
        Row(4, 20, "Отвод", 0d, null);
        Row(5, 20, "Другая строка", 17d, null);
        var identity = new SqlSectionIdentity(1, 9, Guid.NewGuid(), "", "kp", null, null, null, "", null, null, null, false, true);
        var original = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"), identity, new(1, cells));
        var selection = new SqlFinancialGraphCommand.SummaryPlanClearTarget[]
            { new(new(3, 10, "Фланец", "шт"), 21), new(new(4, 20, "Отвод", "шт"), null) };
        var session = Guid.NewGuid();
        var clear = SqlFinancialGraphCommand.CreateSummaryPlanClear(original, selection, Guid.NewGuid(), session);
        Assert.True(clear.IsSummaryPlanClear);
        Assert.Null(clear.ExpectedGraph.Cells[P("purchase_price")].Value);
        Assert.Null(clear.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 4, "purchase_price")].Value);
        Assert.Equal("""{"qty":"=1+1"}""", clear.ExpectedGraph.Cells[P("formulas")].Value);
        Assert.All(cells.Where(row => row.Key.Id == 5 || row.Key.Field == "price"),
            row => Assert.Equal(row.Value, clear.ExpectedGraph.Cells[row.Key]));
        Assert.Contains(clear.Intent.Expectations,
            e => e.Target == new SqlWriteTarget(SqlWriteEntity.Procurement, 21, "cost_price") && e.Expected.Value is null);
        Assert.Contains(clear.Intent.Expectations,
            e => e.Target == new SqlWriteTarget(SqlWriteEntity.Position, 4, "material_plan_procurement_id") && e.Expected.Value is null);
        var receipt = new SqlWriteReceipt(clear.Intent, clear.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var undo = clear.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.True(undo.IsSummaryPlanClear);
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, undo.ExpectedGraph));
        Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateSummaryPlanClear(
            original, [selection[0], selection[1] with { Row = selection[1].Row with { System = 10 } }], Guid.NewGuid(), session));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(64)]
    public void SummaryMainCustomerClearChangesOnlySelectedPricesAndOwnDraftActValues(int count)
    {
        const long contract = 10;
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Put(SqlWriteEntity entity, long id, string field, object? value) => cells[new(entity, id, field)] = SqlWriteValue.From(value);
        void Row(long id, long system, double? price, string? formulas)
        {
            Put(SqlWriteEntity.Position, id, "system_id", system);
            Put(SqlWriteEntity.Position, id, "name", $"Позиция {id}");
            Put(SqlWriteEntity.Position, id, "unit", "шт");
            Put(SqlWriteEntity.Position, id, "price", price);
            Put(SqlWriteEntity.Position, id, "purchase_price", 27d);
            Put(SqlWriteEntity.Position, id, "work_cost", 20d);
            Put(SqlWriteEntity.Position, id, "formulas", formulas);
            Put(SqlWriteEntity.Position, id, "parent_id", null);
            Put(SqlWriteEntity.Position, id, "stage_src", null);
            Put(SqlWriteEntity.Position, id, "out_of_kp", false);
        }
        void Act(long id, long actOwner, bool signed, long line, long position, double price)
        {
            Put(SqlWriteEntity.Act, id, "contract_id", actOwner);
            Put(SqlWriteEntity.Act, id, "signed", signed);
            Put(SqlWriteEntity.Act, id, "smr_amount", 21d);
            Put(SqlWriteEntity.ActLine, line, "act_id", id);
            Put(SqlWriteEntity.ActLine, line, "position_id", position);
            Put(SqlWriteEntity.ActLine, line, "price", price);
            Put(SqlWriteEntity.ActLine, line, "qty", 3d);
        }

        Put(SqlWriteEntity.System, 100, "contract_id", contract);
        Put(SqlWriteEntity.System, 200, "contract_id", contract);
        Put(SqlWriteEntity.System, 300, "contract_id", 11L);
        for (long id = 1; id <= count + 1; id++)
            Row(id, id % 2 == 0 ? 100L : 200L, id == 2 ? null : id == 3 ? 0d : 10d,
                id == 1 ? """{ "price":"=3+7", "purchase_price":"=20+7" }""" : null);
        const long childStagePosition = 999;
        Row(childStagePosition, 300, 76d, null);
        Put(SqlWriteEntity.Position, childStagePosition, "stage_src", 1L);
        Act(101, contract, false, 201, 1, 10d);
        Act(102, contract, true, 202, 1, 11d);
        Act(103, 11L, false, 203, childStagePosition, 76d);
        Act(104, contract, false, 204, count + 1, 17d);
        Act(105, contract, false, 205, 1, 0d); // already has the desired price, not a logical write

        var identity = new SqlSectionIdentity(contract, 19, Guid.NewGuid(), "", "main",
            8L, 20L, null, "", "00000000000000AA", "Д-20", null, false, true);
        var original = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"), identity, new(contract, cells));
        var selection = Enumerable.Range(1, count).Select(id =>
            new SqlFinancialGraphCommand.SummarySaleTarget(id, id % 2 == 0 ? 100L : 200L, $"Позиция {id}", "шт")).Reverse().ToArray();
        var session = Guid.NewGuid();
        var clear = SqlFinancialGraphCommand.CreateSummarySaleClear(original, selection, Guid.NewGuid(), session);
        var prepared = SqlWriteExecutor.Prepare(clear.Intent, clear);
        Assert.True(clear.IsSummaryMainSaleClear);
        Assert.True(clear.Original.EstimateCells);
        Assert.False(clear.RequiresSummaryClearFactProof);
        Assert.DoesNotContain(clear.Intent.Expectations, evidence => evidence.Target.Entity == SqlWriteEntity.Procurement);
        Assert.All(selection, target =>
            Assert.Equal(0d, clear.ExpectedGraph.Cells[new(SqlWriteEntity.Position, target.Position, "price")].Value));
        Assert.Equal("""{"purchase_price":"=20+7"}""", clear.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 1, "formulas")].Value);
        Assert.Equal(0d, clear.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine, 201, "price")].Value);
        Assert.DoesNotContain(prepared.Intent.Changes, change => change.Target is { Entity: SqlWriteEntity.ActLine, Id: 205 });
        Assert.All(cells.Where(row => !(row.Key.Entity == SqlWriteEntity.Position && row.Key.Id <= count &&
            row.Key.Field is "price" or "formulas") && row.Key is not { Entity: SqlWriteEntity.ActLine, Id: 201, Field: "price" }),
            row => Assert.Equal(row.Value, clear.ExpectedGraph.Cells[row.Key]));

        var receipt = new SqlWriteReceipt(clear.Intent, clear.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var undo = clear.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.True(undo.IsSummaryMainSaleClear);
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, undo.ExpectedGraph));
        foreach (var invalid in new[]
        {
            identity with { AgreementVersion = null },
            identity with { AnnexNumber = "1" },
            identity with { Locked = true },
            identity with { StageOf = 12L },
            identity with { Kind = "dop", BaseContractId = 12L }
        })
            Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateSummarySaleClear(
                original with { Identity = invalid }, selection, Guid.NewGuid(), session));
        Act(106, 11L, false, 206, 1, 18d);
        Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateSummarySaleClear(
            original with { Graph = new(contract, cells) }, selection, Guid.NewGuid(), session));
    }

    [Theory]
    [InlineData("main", 1)]
    [InlineData("main", 64)]
    [InlineData("kp", 64)]
    public void SummaryPlanClearUsesOneExactPackageInOrdinaryLegalMainAndLargeKp(string kind, int count)
    {
        const long contract = 10;
        var main = kind == "main";
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Put(SqlWriteEntity entity, long id, string field, object? value) => cells[new(entity, id, field)] = SqlWriteValue.From(value);
        void Row(long id, long system)
        {
            Put(SqlWriteEntity.Position, id, "system_id", system);
            Put(SqlWriteEntity.Position, id, "name", $"Позиция {id}");
            Put(SqlWriteEntity.Position, id, "unit", "шт");
            Put(SqlWriteEntity.Position, id, "purchase_price", id == 1 ? 0d : id == 2 ? null : (object)12.75d);
            Put(SqlWriteEntity.Position, id, "price", 99d);
            Put(SqlWriteEntity.Position, id, "work_cost", 20d);
            Put(SqlWriteEntity.Position, id, "formulas", id == 2
                ? """{"price":"=99"}""" : """{ "purchase_price":"=17-17", "price":"=99" }""");
            Put(SqlWriteEntity.Position, id, "parent_id", null);
            Put(SqlWriteEntity.Position, id, "stage_src", null);
            Put(SqlWriteEntity.Position, id, "out_of_kp", false);
        }
        Put(SqlWriteEntity.System, 100, "contract_id", contract);
        Put(SqlWriteEntity.System, 200, "contract_id", contract);
        for (long id = 1; id <= count + 1; id++) Row(id, id % 2 == 0 ? 100L : 200L);
        Put(SqlWriteEntity.Act, 14, "smr_amount", 123d);
        Put(SqlWriteEntity.ActLine, 15, "position_id", 1L);
        Put(SqlWriteEntity.ActLine, 15, "price", 249d);
        var identity = new SqlSectionIdentity(contract, 19, Guid.NewGuid(), "", kind,
            main ? 8L : null, main ? 20L : null, null, "", main ? "00000000000000AA" : null,
            main ? "Д-20" : null, null, false, true);
        var original = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"), identity, new(contract, cells));
        var selection = Enumerable.Range(1, count).Select(id =>
            new SqlFinancialGraphCommand.SummaryPlanClearTarget(new(id, id % 2 == 0 ? 100L : 200L, $"Позиция {id}", "шт"),
                id % 3 == 2 ? null : 3000L + id)).Reverse().ToArray();
        var session = Guid.NewGuid();
        var command = SqlFinancialGraphCommand.CreateSummaryPlanClear(original, selection, Guid.NewGuid(), session);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.True(command.IsSummaryPlanClear);
        Assert.Equal(main, command.Original.EstimateCells);
        Assert.Equal(2 * count, prepared.Intent.Changes.Count);
        Assert.All(selection, target =>
        {
            Assert.Null(command.ExpectedGraph.Cells[new(SqlWriteEntity.Position, target.Row.Position, "purchase_price")].Value);
            Assert.Equal("""{"price":"=99"}""", command.ExpectedGraph.Cells[new(SqlWriteEntity.Position, target.Row.Position, "formulas")].Value);
        });
        Assert.All(cells.Where(row => row.Key.Entity != SqlWriteEntity.Position || row.Key.Id > count ||
            row.Key.Field is not ("purchase_price" or "formulas")),
            row => Assert.Equal(row.Value, command.ExpectedGraph.Cells[row.Key]));
        Assert.Contains(command.Intent.Expectations,
            e => e.Target == new SqlWriteTarget(SqlWriteEntity.Procurement, 3001, "cost_price") && e.Expected.Value is null);

        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var inverse = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, inverse.ExpectedGraph));
        Assert.Equal(main, inverse.Original.EstimateCells);
        if (!main) return;

        Assert.Contains(command.Intent.Expectations, e => e.Target is { Entity: SqlWriteEntity.Agreement, Id: 20, Field: "row_version" });
        Assert.True(SqlFinancialGraphCommand.TryGetSummarySaleClearEvidence(original, selection[0].Row, out _, out _));
        foreach (var inadmissible in new[]
        {
            identity with { AgreementId = null },
            identity with { AgreementVersion = null },
            identity with { AnnexNumber = "1" },
            identity with { StageOf = 21L },
            identity with { Locked = true },
            identity with { Kind = "dop", BaseContractId = 21L }
        })
            Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateSummaryPlanClear(
                original with { Identity = inadmissible }, selection, Guid.NewGuid(), session));

        Put(SqlWriteEntity.Position, count + 1, "parent_id", 1L);
        Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateSummaryPlanClear(
            original with { Graph = new(contract, cells) }, selection, Guid.NewGuid(), session));
    }

    [Fact]
    public void SummaryNumberedMainClearsOnlyOneOrdinaryPlannedPurchaseAndItsOwnFormula()
    {
        const long owner = 10, system = 11;
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Put(SqlWriteEntity entity, long id, string field, object? value) => cells[new(entity, id, field)] = SqlWriteValue.From(value);
        void Row(long id)
        {
            Put(SqlWriteEntity.Position, id, "system_id", system);
            Put(SqlWriteEntity.Position, id, "name", $"Позиция {id}");
            Put(SqlWriteEntity.Position, id, "unit", "шт");
            Put(SqlWriteEntity.Position, id, "purchase_price", 0d);
            Put(SqlWriteEntity.Position, id, "price", 99d);
            Put(SqlWriteEntity.Position, id, "formulas", """{"purchase_price":"=17-17","price":"=99"}""");
            Put(SqlWriteEntity.Position, id, "parent_id", null);
            Put(SqlWriteEntity.Position, id, "stage_src", null);
            Put(SqlWriteEntity.Position, id, "out_of_kp", false);
        }
        Put(SqlWriteEntity.System, system, "contract_id", owner);
        Row(1);
        Row(2);
        Put(SqlWriteEntity.Act, 14, "signed", true);
        Put(SqlWriteEntity.ActLine, 15, "position_id", 1L);
        Put(SqlWriteEntity.ActLine, 15, "price", 249d);
        var identity = new SqlSectionIdentity(owner, 19, Guid.NewGuid(), "", "main",
            8L, 20L, null, "7.1", "00000000000000AA", "Д-20", null, false, true);
        var original = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"), identity, new(owner, cells)) { EstimateCells = true };
        var first = new SqlFinancialGraphCommand.SummaryPlanClearTarget(new(1, system, "Позиция 1", "шт"), 3001);
        var second = new SqlFinancialGraphCommand.SummaryPlanClearTarget(new(2, system, "Позиция 2", "шт"), null);
        var session = Guid.NewGuid();
        SqlFinancialGraphCommand Clear(SqlFinancialGraphOriginal graph, params SqlFinancialGraphCommand.SummaryPlanClearTarget[] selected) =>
            SqlFinancialGraphCommand.CreateSummaryPlanClear(graph, selected, Guid.NewGuid(), session);
        var command = Clear(original, first);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.True(command.IsSummaryPlanClear);
        Assert.False(SqlFinancialGraphCommand.TryGetSummarySaleClearEvidence(original, first.Row, out _, out _));
        Assert.False(SqlFinancialGraphCommand.TryGetSummaryWorkClearEvidence(original, first.Row, "work_cost", out _));
        Assert.Equal(2, prepared.Intent.Changes.Count);
        Assert.All(prepared.Intent.Changes, change => Assert.Equal(1L, change.Target.Id));
        Assert.Null(command.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 1, "purchase_price")].Value);
        Assert.Equal("""{"price":"=99"}""", command.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 1, "formulas")].Value);
        Assert.All(cells.Where(row => row.Key is not { Entity: SqlWriteEntity.Position, Id: 1, Field: "purchase_price" or "formulas" }),
            row => Assert.Equal(row.Value, command.ExpectedGraph.Cells[row.Key]));
        Assert.Contains(command.Intent.Expectations,
            e => e.Target == new SqlWriteTarget(SqlWriteEntity.Position, 1, "material_plan_procurement_id") && e.Expected.MatchesNative(3001L));
        Assert.Contains(command.Intent.Expectations,
            e => e.Target == new SqlWriteTarget(SqlWriteEntity.Procurement, 3001, "cost_price") && e.Expected.Value is null);
        Assert.Contains(command.Intent.Expectations, e => e.Target.Field == "annex_number" && e.Expected.MatchesNative("7.1"));
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var undo = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, undo.ExpectedGraph));
        Assert.True(undo.RequiresSummaryClearFactProof);
        Assert.Throws<SqlWriteDependencyException>(() => Clear(original, first, second));
        Assert.Throws<SqlWriteDependencyException>(() => Clear(original with { EstimateCells = false }, first));

        SqlFinancialGraphCommand ClearSystem(SqlFinancialGraphOriginal graph, long heading,
            params SqlFinancialGraphCommand.SummaryPlanClearTarget[] selected) =>
            SqlFinancialGraphCommand.CreateSummaryPlanClear(graph, selected, Guid.NewGuid(), session, linkedSystem: heading);
        var group = ClearSystem(original, system, second, first);
        var groupPrepared = SqlWriteExecutor.Prepare(group.Intent, group);
        Assert.Equal(4, groupPrepared.Intent.Changes.Count);
        Assert.Equal(new long[] { 1, 2 }, groupPrepared.Intent.Changes.Where(change => change.Target.Field == "purchase_price")
            .Select(change => change.Target.Id));
        Assert.All(groupPrepared.Intent.Changes, change => Assert.Equal(SqlWriteEntity.Position, change.Target.Entity));
        Assert.Equal(cells[new(SqlWriteEntity.ActLine, 15, "price")], group.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine, 15, "price")]);
        Assert.Contains(group.Intent.Expectations,
            e => e.Target == new SqlWriteTarget(SqlWriteEntity.Position, 2, "material_plan_procurement_id") && e.Expected.Value is null);
        var groupReceipt = new SqlWriteReceipt(group.Intent, group.Intent.Changes
            .Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var groupUndo = group.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, groupReceipt), Guid.NewGuid());
        Assert.True(groupUndo.RequiresSummaryClearFactProof);
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, groupUndo.ExpectedGraph));
        Assert.Throws<SqlWriteDependencyException>(() => ClearSystem(original, system, first)); // no witness for the hidden row
        var hidden = second with { ProcurementId = 3002 };
        SqlFinancialGraphCommand Filtered(SqlFinancialGraphOriginal graph, SqlFinancialGraphCommand.SummaryPlanClearTarget shown,
            params SqlFinancialGraphCommand.SummaryPlanClearTarget[] all) =>
            SqlFinancialGraphCommand.CreateSummaryPlanClear(graph, [shown], Guid.NewGuid(), session,
                linkedSystem: system, linkedMembers: all);
        var filtered = Filtered(original, first, hidden, first);
        var filteredIntent = SqlWriteExecutor.Prepare(filtered.Intent, filtered).Intent;
        Assert.Equal(2, filteredIntent.Changes.Count);
        Assert.All(filteredIntent.Changes, change => Assert.True(change.Target is { Entity: SqlWriteEntity.Position, Id: 1 }));
        Assert.All(cells.Where(row => row.Key is { Entity: SqlWriteEntity.Position, Id: 2 }),
            row => Assert.Equal(row.Value, filtered.ExpectedGraph.Cells[row.Key]));
        Assert.Contains(filteredIntent.Expectations,
            e => e.Target == new SqlWriteTarget(SqlWriteEntity.Position, 2, "material_plan_procurement_id") && e.Expected.MatchesNative(3002L));
        var hiddenFact = new SqlWriteExpectation(new(SqlWriteEntity.Procurement, 3002, "cost_price"), SqlWriteValue.From(null));
        Assert.Contains(hiddenFact, filteredIntent.Expectations);
        var filteredReceipt = new SqlWriteReceipt(filtered.Intent, filtered.Intent.Changes
            .Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var filteredUndo = filtered.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, filteredReceipt), Guid.NewGuid());
        Assert.Contains(hiddenFact, filteredUndo.Intent.Expectations);
        Assert.All(filteredUndo.Intent.Changes, change => Assert.Equal(1L, change.Target.Id));
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, filteredUndo.ExpectedGraph));
        Assert.Throws<SqlWriteDependencyException>(() => Filtered(original, first, first));
        Assert.Throws<SqlWriteDependencyException>(() => Filtered(original, first with { ProcurementId = null }, first, hidden));
        Assert.Throws<SqlWriteDependencyException>(() => Filtered(original, first, first, hidden with { ProcurementId = 3001 }));
        Assert.Throws<SqlWriteDependencyException>(() => ClearSystem(original, system + 1, first, second));
        Assert.Throws<SqlWriteDependencyException>(() => ClearSystem(original with { EstimateCells = false }, system, first, second));
        foreach (var inadmissible in new[] { identity with { Locked = true }, identity with { AgreementVersion = null },
            identity with { StageOf = 21L }, identity with { Kind = "dop", BaseContractId = 21L } })
            Assert.Throws<SqlWriteDependencyException>(() => Clear(original with { Identity = inadmissible }, first));
        Put(SqlWriteEntity.Position, 2, "parent_id", 1L);
        var withChild = original with { Graph = new(owner, cells) };
        Assert.Throws<SqlWriteDependencyException>(() => Clear(withChild, first));
        Assert.Throws<SqlWriteDependencyException>(() => ClearSystem(withChild, system, first, second));
        Assert.Throws<SqlWriteDependencyException>(() => Filtered(withChild, first, first, hidden));
    }

    [Fact]
    public void SummaryAddendumPlanClearRequiresTheExactBaseAndRestoresOnlyTheOwnRow()
    {
        const long contract = 10, system = 11, parent = 20;
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Put(SqlWriteEntity entity, long id, string field, object? value) => cells[new(entity, id, field)] = SqlWriteValue.From(value);
        void Row(long id)
        {
            Put(SqlWriteEntity.Position, id, "system_id", system);
            Put(SqlWriteEntity.Position, id, "name", $"Позиция {id}");
            Put(SqlWriteEntity.Position, id, "unit", "шт");
            Put(SqlWriteEntity.Position, id, "purchase_price", 0d);
            Put(SqlWriteEntity.Position, id, "price", 99d);
            Put(SqlWriteEntity.Position, id, "formulas", """{"purchase_price":"=17-17","price":"=99"}""");
            Put(SqlWriteEntity.Position, id, "parent_id", null);
            Put(SqlWriteEntity.Position, id, "stage_src", null);
            Put(SqlWriteEntity.Position, id, "out_of_kp", false);
        }
        Put(SqlWriteEntity.System, system, "contract_id", contract);
        Put(SqlWriteEntity.Act, 14, "signed", true);
        Put(SqlWriteEntity.ActLine, 15, "position_id", 1L);
        Put(SqlWriteEntity.ActLine, 15, "price", 249d);
        Row(1);
        Row(2);
        var identity = new SqlSectionIdentity(contract, 19, Guid.NewGuid(), "", "dop",
            8L, 24L, parent, "", "00000000000000AA", "ДС-1", "Д-20", false, true);
        var original = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"), identity, new(contract, cells)) { EstimateCells = true };
        var first = new SqlFinancialGraphCommand.SummaryPlanClearTarget(new(1, system, "Позиция 1", "шт"), 3001);
        var second = new SqlFinancialGraphCommand.SummaryPlanClearTarget(new(2, system, "Позиция 2", "шт"), null);
        var session = Guid.NewGuid();
        SqlFinancialGraphCommand Clear(SqlFinancialGraphOriginal graph, params SqlFinancialGraphCommand.SummaryPlanClearTarget[] selected) =>
            SqlFinancialGraphCommand.CreateSummaryPlanClear(graph, selected, Guid.NewGuid(), session);
        var command = Clear(original, first);
        Assert.True(command.IsSummaryAddendumPlanClear);
        Assert.False(SqlFinancialGraphCommand.TryGetSummarySaleClearEvidence(original, first.Row, out _, out _));
        Assert.False(SqlFinancialGraphCommand.TryGetSummaryWorkClearEvidence(original, first.Row, "work_cost", out _));
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Equal(2, prepared.Intent.Changes.Count);
        Assert.All(prepared.Intent.Changes, change => Assert.True(change.Target is { Entity: SqlWriteEntity.Position, Id: 1 }));
        Assert.Null(command.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 1, "purchase_price")].Value);
        Assert.Equal("""{"price":"=99"}""", command.ExpectedGraph.Cells[new(SqlWriteEntity.Position, 1, "formulas")].Value);
        Assert.All(cells.Where(row => row.Key is not { Entity: SqlWriteEntity.Position, Id: 1, Field: "purchase_price" or "formulas" }),
            row => Assert.Equal(row.Value, command.ExpectedGraph.Cells[row.Key]));
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract, parent, "number"), SqlWriteValue.From("Д-20")), command.Intent.Expectations);
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract, parent, "annex_number"), SqlWriteValue.From("")), command.Intent.Expectations);
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Procurement, 3001, "cost_price"), SqlWriteValue.From(null)), command.Intent.Expectations);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var undo = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.True(undo.IsSummaryAddendumPlanClear);
        Assert.True(undo.RequiresSummaryClearFactProof);
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, undo.ExpectedGraph));
        Assert.Throws<SqlWriteDependencyException>(() => Clear(original, first, second));
        Assert.Throws<SqlWriteDependencyException>(() => Clear(original with { EstimateCells = false }, first));

        SqlFinancialGraphCommand ClearSystem(SqlFinancialGraphOriginal graph, long heading,
            SqlFinancialGraphCommand.SummaryPlanClearTarget[] selected,
            SqlFinancialGraphCommand.SummaryPlanClearTarget[]? members = null) =>
            SqlFinancialGraphCommand.CreateSummaryPlanClear(graph, selected, Guid.NewGuid(), session,
                linkedSystem: heading, linkedMembers: members);
        var group = ClearSystem(original, system, [second, first], [first, second]);
        Assert.True(group.IsSummaryAddendumPlanClear);
        var groupIntent = SqlWriteExecutor.Prepare(group.Intent, group).Intent;
        Assert.Equal(4, groupIntent.Changes.Count);
        Assert.Equal(new long[] { 1, 2 }, groupIntent.Changes.Where(change => change.Target.Field == "purchase_price")
            .Select(change => change.Target.Id).Order());
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Position, 2, "material_plan_procurement_id"), SqlWriteValue.From(null)),
            groupIntent.Expectations);
        Assert.Equal(cells[new(SqlWriteEntity.ActLine, 15, "price")], group.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine, 15, "price")]);
        var groupReceipt = new SqlWriteReceipt(group.Intent, group.Intent.Changes
            .Select(change => new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)));
        var groupUndo = group.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, groupReceipt), Guid.NewGuid());
        Assert.True(groupUndo.IsSummaryAddendumPlanClear && groupUndo.RequiresSummaryClearFactProof);
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, groupUndo.ExpectedGraph));
        // A filtered heading selects only row 2; row 1 and its invoice remain guarded,
        // never written or restored. The base annex guard also survives the own inverse.
        var filtered = ClearSystem(original, system, [second], [second, first]);
        var filteredIntent = SqlWriteExecutor.Prepare(filtered.Intent, filtered).Intent;
        var hiddenFact = new SqlWriteExpectation(new(SqlWriteEntity.Procurement, 3001, "cost_price"), SqlWriteValue.From(null));
        var baseAnnex = new SqlWriteExpectation(new(SqlWriteEntity.Contract, parent, "annex_number"), SqlWriteValue.From(""));
        Assert.Contains(hiddenFact, filteredIntent.Expectations);
        Assert.Contains(baseAnnex, filteredIntent.Expectations);
        Assert.Equal(2, filteredIntent.Changes.Count);
        Assert.All(filteredIntent.Changes, change =>
            Assert.True(change.Target is { Entity: SqlWriteEntity.Position, Id: 2, Field: "purchase_price" or "formulas" }));
        Assert.All(cells.Where(row => row.Key is not { Entity: SqlWriteEntity.Position, Id: 2 }),
            row => Assert.Equal(row.Value, filtered.ExpectedGraph.Cells[row.Key]));
        var filteredReceipt = new SqlWriteReceipt(filtered.Intent, filtered.Intent.Changes
            .Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var filteredUndo = filtered.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, filteredReceipt), Guid.NewGuid());
        Assert.Contains(hiddenFact, filteredUndo.Intent.Expectations);
        Assert.Contains(baseAnnex, filteredUndo.Intent.Expectations);
        Assert.All(filteredUndo.Intent.Changes, change => Assert.Equal(2L, change.Target.Id));
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, filteredUndo.ExpectedGraph));
        Assert.Throws<SqlWriteDependencyException>(() => ClearSystem(original, system, [second], [second]));
        Assert.Throws<SqlWriteDependencyException>(() => ClearSystem(original, system, [first, second], [first]));
        Assert.Throws<SqlWriteDependencyException>(() => ClearSystem(original, system + 1, [first, second]));
        Assert.Throws<SqlWriteDependencyException>(() => ClearSystem(original with { EstimateCells = false }, system, [first, second]));
        foreach (var inadmissible in new[] { identity with { Locked = true }, identity with { AgreementVersion = null },
            identity with { StageOf = 21L }, identity with { BaseContractId = null }, identity with { BaseNumber = null } })
            Assert.Throws<SqlWriteDependencyException>(() => Clear(original with { Identity = inadmissible }, first));
        Put(SqlWriteEntity.Position, 2, "parent_id", 1L);
        var withChild = original with { Graph = new(contract, cells) };
        Assert.Throws<SqlWriteDependencyException>(() => Clear(withChild, first));
        Assert.Throws<SqlWriteDependencyException>(() => ClearSystem(withChild, system, [first, second]));
    }

    [Theory]
    [InlineData("work_cost", false)]
    [InlineData("work_cost", true)]
    [InlineData("work_sell", false)]
    [InlineData("work_sell", true)]
    public void SummaryMixedWorkClearKeepsExactScalarsAndOneInverse(string field, bool main)
    {
        const int count = 64; // not bounded by the previous 32-row supplier group
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Put(SqlWriteEntity entity, long id, string column, object? value) => cells[new(entity, id, column)] = SqlWriteValue.From(value);
        void Row(long id, long system)
        {
            Put(SqlWriteEntity.Position, id, "system_id", system);
            Put(SqlWriteEntity.Position, id, "name", $"Строка {id}");
            Put(SqlWriteEntity.Position, id, "unit", "шт");
            Put(SqlWriteEntity.Position, id, "work_cost", id == 1 ? 0d : id == 2 ? null : (object)12.5d);
            Put(SqlWriteEntity.Position, id, "work_sell", id == 1 ? 0d : id == 2 ? null : (object)24.75d);
            Put(SqlWriteEntity.Position, id, "price", 99d);
            Put(SqlWriteEntity.Position, id, "purchase_price", 11.25d);
            Put(SqlWriteEntity.Position, id, "formulas", """{"price":"=99","qty":"=1+1"}""");
            Put(SqlWriteEntity.Position, id, "parent_id", null);
            Put(SqlWriteEntity.Position, id, "stage_src", null);
            Put(SqlWriteEntity.Position, id, "out_of_kp", false);
        }
        Put(SqlWriteEntity.System, 100, "contract_id", 9L);
        Put(SqlWriteEntity.System, 200, "contract_id", 9L);
        for (long id = 1; id <= count + 1; id++) Row(id, id % 2 == 0 ? 100L : 200L);
        var identity = new SqlSectionIdentity(9, 19, Guid.NewGuid(), "", "kp", null, null, null, "", null, null, null, false, true);
        if (main)
        {
            identity = identity with { Kind = "main", AgreementId = 20, AgreementVersion = "00000000000000AA", Number = "Д-20" };
            Put(SqlWriteEntity.Act, 701, "signed", true);
            Put(SqlWriteEntity.Act, 701, "smr_amount", 21d);
            Put(SqlWriteEntity.ActLine, 702, "position_id", 1L);
            Put(SqlWriteEntity.ActLine, 702, "work_price", 21d);
        }
        var original = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"), identity, new(9, cells));
        var selection = Enumerable.Range(1, count).Select(id =>
            new SqlFinancialGraphCommand.SummaryPlanClearTarget(new(id, id % 2 == 0 ? 100L : 200L, $"Строка {id}", "шт"),
                id % 3 == 0 ? null : 2000L + id)).Reverse().ToArray();
        var session = Guid.NewGuid();
        var command = SqlFinancialGraphCommand.CreateSummaryWorkClear(original, selection, field, Guid.NewGuid(), session);
        Assert.True(command.IsSummaryWorkClear);
        Assert.Equal(main, command.Original.EstimateCells);
        var single = SqlFinancialGraphCommand.CreateSummaryWorkClear(original, [selection[0]], field, Guid.NewGuid(), session);
        var only = Assert.Single(single.Intent.Changes);
        Assert.Equal(selection[0].Row.Position, only.Target.Id);
        Assert.Null(only.Desired.Value);
        Assert.Equal(field == "work_cost", single.RequiresSummaryClearFactProof);
        if (main)
        {
            Assert.False(SqlFinancialGraphCommand.SupportsSummaryWork(original, selection[0].Row.Position, field)); // inline is independent
            foreach (var invalid in new[] { identity with { AgreementVersion = null }, identity with { AgreementId = null },
                identity with { Locked = true }, identity with { Kind = "dop" }, identity with { AnnexNumber = "1" },
                identity with { StageOf = 12L }, identity with { BaseContractId = 12L } })
                Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateSummaryWorkClear(
                    original with { Identity = invalid }, selection, field, Guid.NewGuid(), session));
        }
        Assert.False(command.IsSummaryPlanClear);
        Assert.Equal(field == "work_cost", command.RequiresSummaryClearFactProof);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Equal(count, prepared.Intent.Changes.Count);
        Assert.Equal(0d, prepared.Intent.Changes.Single(c => c.Target.Id == 1).Expected.Value);
        Assert.Null(prepared.Intent.Changes.Single(c => c.Target.Id == 2).Expected.Value);
        Assert.All(prepared.Intent.Changes, change =>
        {
            Assert.Equal(field, change.Target.Field);
            Assert.Null(change.Desired.Value);
            Assert.InRange(change.Target.Id, 1L, (long)count);
        });
        Assert.All(cells.Where(row => row.Key.Field != field || row.Key.Id > count),
            row => Assert.Equal(row.Value, command.ExpectedGraph.Cells[row.Key]));
        Assert.Equal(field == "work_cost", command.Intent.Expectations.Any(expectation =>
            expectation.Target is { Entity: SqlWriteEntity.Procurement, Id: 2001, Field: "cost_price" } &&
            expectation.Expected.Value is null));

        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        var inverse = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.True(inverse.IsSummaryWorkClear);
        Assert.Equal(main, inverse.Original.EstimateCells);
        Assert.Equal(command.RequiresSummaryClearFactProof, inverse.RequiresSummaryClearFactProof);
        Assert.True(SqlLinkedFinancialGraph.Same(original.Graph, inverse.ExpectedGraph));
        Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateSummaryWorkClear(
            original, [selection[0], selection[0]], field, Guid.NewGuid(), session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateSummaryWorkClear(
            original, [selection[0], selection[1] with { Row = selection[1].Row with { Unit = "м" } }],
            field, Guid.NewGuid(), session));

        Put(SqlWriteEntity.Position, count + 1, "parent_id", 1L);
        var withChild = original with { Graph = new(9, cells) };
        Assert.Throws<SqlWriteDependencyException>(() => SqlFinancialGraphCommand.CreateSummaryWorkClear(
            withChild, selection, field, Guid.NewGuid(), session));
    }

    [Fact]
    public void SummaryPlanFactProbeRejectsNativeZeroDuplicateReplacementAndUnexpectedProcurement()
    {
        var targets = new SqlFinancialGraphCommand.SummaryPlanClearTarget[]
            { new(new(3, 10, "Фланец", "шт"), 21), new(new(4, 20, "Отвод", "шт"), null) };
        bool Matches(params (long Position, long? Procurement, double? Fact)[] records)
        {
            using var table = new System.Data.DataTable();
            table.Columns.Add("pos", typeof(long));
            table.Columns.Add("procurement", typeof(long));
            table.Columns.Add("fact", typeof(double));
            foreach (var row in records)
                table.Rows.Add(row.Position, (object?)row.Procurement ?? DBNull.Value, (object?)row.Fact ?? DBNull.Value);
            using var reader = table.CreateDataReader();
            return SqlFinancialGraphCommand.IsExactSummaryPlanClearFacts(reader, targets);
        }
        Assert.True(Matches((3, 21, null), (4, null, null)));
        Assert.False(Matches((3, 21, 0), (4, null, null)));
        Assert.False(Matches((3, 21, null), (3, 21, null), (4, null, null)));
        Assert.False(Matches((3, 22, null), (4, null, null)));
        Assert.False(Matches((3, 21, null), (4, 23, null)));
        Assert.False(Matches((3, 21, null)));
        Assert.Contains("WITH (HOLDLOCK,FORCESEEK)", SqlFinancialGraphCommand.SummaryPlanClearFactsSql(snapshot: false));
        Assert.DoesNotContain("HOLDLOCK", SqlFinancialGraphCommand.SummaryPlanClearFactsSql(snapshot: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InlinePurchaseFactoryRetainsSignedLegacyAdmissionAndFreezesNativeBefore(bool locked)
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Position,3,"purchase_price")]=SqlWriteValue.From(null),
            [new(SqlWriteEntity.Position,3,"formulas")]=SqlWriteValue.From(null),
            [new(SqlWriteEntity.Position,3,"system_id")]=SqlWriteValue.From(2L),
            [new(SqlWriteEntity.System,2,"contract_id")]=SqlWriteValue.From(1L)
        };
        var identity=new SqlSectionIdentity(1,9,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,locked,true);
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),identity,new(1,cells));
        var command=SqlFinancialGraphCommand.CreateInline(original,3,"purchase_price","8",Guid.NewGuid(),Guid.NewGuid());
        Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="purchase_price" && c.Expected.Value is null && Equals(c.Desired.Value,8d));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="financial_graph" && Equals(e.Expected.Value,SqlLinkedFinancialGraph.Digest(original.Graph)));
        Assert.Null(original.Graph.Cells[new(SqlWriteEntity.Position,3,"purchase_price")].Value);
    }

    [Fact]
    public void FullTenThousandAndOneCellBatchHasBoundedScopeAndExactNullInverse()
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var inputs=new Dictionary<long,string>();
        for(var id=1L;id<=10001;id++)
        {
            cells[new(SqlWriteEntity.Position,id,"purchase_price")]=SqlWriteValue.From(null);
            cells[new(SqlWriteEntity.Position,id,"formulas")]=SqlWriteValue.From(null);
            cells[new(SqlWriteEntity.Position,id,"system_id")]=SqlWriteValue.From(2L);
            inputs[id]="8";
        }
        cells[new(SqlWriteEntity.System,2,"contract_id")]=SqlWriteValue.From(1L);
        var identity=new SqlSectionIdentity(1,9,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),identity,new(1,cells));
        var session=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateCells(original,"purchase_price",inputs,Guid.NewGuid(),session);
        Assert.Equal(20002,command.Intent.Changes.Count);
        var scope=command.PrepareScope(command.Intent);
        Assert.True(scope.Requests.Count+2<=scope.RequestLimit);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.All(inverse.Intent.Changes,c=>Assert.Null(c.Desired.Value));
        Assert.Equal(SqlLinkedFinancialGraph.Digest(command.ExpectedGraph),inverse.Intent.Expectations.Single(e=>e.Target.Field=="financial_graph").Expected.Value);
    }

    [Fact]
    public void FinancialCaptureUsesLegalAuthorityWithoutStructuralActExclusions()
    {
        Assert.Contains(SqlSectionOrderOriginal.OwnedIdentityFrom,SqlFinancialGraphOriginal.IdentitySql);
        Assert.DoesNotContain("a.signed<>0 OR c.kind=N'kp'",SqlFinancialGraphOriginal.IdentitySql);
        Assert.DoesNotContain("AND c.locked=0",SqlFinancialGraphOriginal.IdentitySql);
        Assert.DoesNotContain("AND (c.stage_of IS NULL OR c.stage_sum IS NULL)",SqlFinancialGraphOriginal.IdentitySql);
    }

    [Fact]
    public void FinancialScopeIncludesAgreementParentAndEveryKnownChildState()
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Position,3,"purchase_price")]=SqlWriteValue.From(null),
            [new(SqlWriteEntity.Position,3,"formulas")]=SqlWriteValue.From(null),
            [new(SqlWriteEntity.Position,3,"system_id")]=SqlWriteValue.From(2L),
            [new(SqlWriteEntity.System,2,"contract_id")]=SqlWriteValue.From(1L),
            [new(SqlWriteEntity.Contract,5,"locked")]=SqlWriteValue.From(false),
            [new(SqlWriteEntity.Object,9,"archived")]=SqlWriteValue.From(false),
            [new(SqlWriteEntity.Act,6,"signed")]=SqlWriteValue.From(false)
        };
        var identity=new SqlSectionIdentity(1,9,Guid.NewGuid(),"","dop",7,8,10,"1",null,"2","1",false,true);
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),identity,new(1,cells));
        var command=SqlFinancialGraphCommand.CreateInline(original,3,"purchase_price","8",Guid.NewGuid(),Guid.NewGuid());
        var scope=command.PrepareScope(command.Intent);
        foreach(var required in identity.IdentityScopes(false))
            Assert.Contains(scope.Requests,r=>r.Key.Resource==required.Key.Resource && r.Mode==required.Mode);
        foreach(var target in new[]{(SqlWriteEntity.Contract,5L),(SqlWriteEntity.Object,9L),(SqlWriteEntity.Act,6L)})
            Assert.Contains(scope.Requests,r=>r.Key.Resource==new SqlWriteScopeKey(target.Item1,target.Item2,SqlWriteScopeRole.State).Resource && r.Mode==SqlWriteLockMode.Shared);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WorkLineNullFollowsCallerPolicyAndActSumUsesZero(bool nullAsZero)
    {
        var cells=Original().Cells.ToDictionary(p=>p.Key,p=>p.Value);
        cells[P("work_price")]=SqlWriteValue.From(1.25d);
        cells[new(SqlWriteEntity.Contract,1,"smr_mode")]=SqlWriteValue.From("pos");
        cells[L("work_price")]=SqlWriteValue.From(1.25d);cells[L("qty")]=SqlWriteValue.From(2d);
        cells[new(SqlWriteEntity.Act,4,"smr_amount")]=SqlWriteValue.From(null);
        var before=new SqlLinkedFinancialGraph.Snapshot(1,cells);
        var after=SqlLinkedFinancialGraph.Project(before,[new(P("work_price"),SqlWriteValue.From(1.25d),SqlWriteValue.From(null))],nullAsZero,false,[]);
        Assert.Equal(SqlWriteValue.From(nullAsZero?(object)0d:null),after.Cells[L("work_price")]);
        Assert.Equal(SqlWriteValue.From(0d),after.Cells[new(SqlWriteEntity.Act,4,"smr_amount")]);
    }
}
