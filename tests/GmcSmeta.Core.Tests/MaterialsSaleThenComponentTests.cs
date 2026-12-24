using GmcSmeta.App;
using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSaleThenComponentTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private readonly Guid _epoch = Guid.NewGuid(), _session = Guid.NewGuid();

    // Real native baseline constructor, including parent/role; no SQL or reflection.
    private SqlWritePreparedCommand Prepare(long id, long? parent, SqlPositionNumericField field, double? previous, string input)
    {
        using var native = new DataTable();
        Type[] types = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string),typeof(long)];
        foreach (var t in types) native.Columns.Add("c" + native.Columns.Count,t);
        native.Rows.Add(_epoch,14L,13L,"Строка " + id,"шт",DBNull.Value,"","КП","Система","",(object?)parent ?? DBNull.Value);
        using var reader = native.CreateDataReader(); Assert.True(reader.Read());
        var basis = new SqlNoteWriteBaseline(reader,12,id,true,parentOrdinal:10,componentNumeric:parent.HasValue);
        var cell = new SqlScopedNumericCell(basis,field,SqlWriteValue.From(previous),SqlWriteValue.From(null));
        var n = parent.HasValue || field == SqlPositionNumericField.Quantity
            ? SqlPurchasePriceKeyCommand.CreateOwnedLogical(Nonce,cell,Guid.NewGuid(),_session,input,requireInEstimate:true)
            : SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(Nonce,cell,Guid.NewGuid(),_session,input);
        return SqlWriteExecutor.Prepare(n.Intent,n);
    }

    private static SqlWriteExecutionResult Confirm(SqlWritePreparedCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));

    [Fact]
    public void SaleFirstRequiresItsOwnReceiptBeforeReadingBackTheChildAndYieldsTwoSeparateUndoSteps()
    {
        var sale = Prepare(1,null,SqlPositionNumericField.SalePrice,5.25,"7.35");
        var qty = Prepare(3,2,SqlPositionNumericField.Quantity,2,"3.5");
        var p = (SqlPurchasePriceKeyCommand)sale.Adapter; var q = (SqlPurchasePriceKeyCommand)qty.Adapter;
        var ps = Confirm(sale); var qs = Confirm(qty);
        Assert.True(SqlServerCostSummary.IndependentMaterialComponentSale(qty,sale));
        long[]? Read(params (ISqlWriteAdapter,SqlWriteReceipt)[] receipts) =>
            SqlServerCostSummary.MaterialComponentReceiptIds(receipts,[sale,qty]);
        Assert.Null(Read((p,ps.Receipt!))); // root alone uses the ordinary Snapshot
        Assert.Null(Read((q,qs.Receipt!))); // no root receipt for this FIFO prefix
        Assert.Equal(new long[]{3},Read((p,ps.Receipt!),(q,qs.Receipt!)));
        Assert.Equal(new long[]{3},Read((q,qs.Receipt!),(p,ps.Receipt!))); // unordered readback map
        Assert.Null(Read((p,qs.Receipt!),(q,ps.Receipt!)));
        Assert.Null(Read((p,ps.Receipt!),(p,ps.Receipt!),(q,qs.Receipt!)));
        var cells = new Dictionary<(long,string),SqlScopedNumericCell> {
            [(1,"price")]=p.AdvanceOwnedLogical(_session,ps), [(3,"qty")]=q.AdvanceOwnedLogical(_session,qs) };
        Assert.True(p.MatchesOwnedReadback(ps.Receipt!,cells)); Assert.True(q.MatchesOwnedReadback(qs.Receipt!,cells));
        cells.Remove((3,"qty")); Assert.False(q.MatchesOwnedReadback(qs.Receipt!,cells));
        var u = q.CreateInverse(_session,qs,Guid.NewGuid()); var v = p.CreateInverse(_session,ps,Guid.NewGuid());
        Assert.Equal(2d,u.Intent.Changes.Single(c=>c.Target.Field=="qty").Desired.Value);
        Assert.Equal(5.25d,v.Intent.Changes.Single(c=>c.Target.Field=="price").Desired.Value);
        Assert.Throws<InvalidOperationException>(()=>q.CreateInverse(_session,ps,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>q.CreateInverse(_session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var parent = Prepare(2,null,SqlPositionNumericField.SalePrice,6,"7");
        var formula = Prepare(1,null,SqlPositionNumericField.SalePrice,5.25,"5+2");
        var plan = Prepare(1,null,SqlPositionNumericField.PurchasePrice,5.25,"7");
        foreach (var rejected in new[] { parent,formula,plan })
            Assert.Null(SqlServerCostSummary.MaterialComponentReceiptIds(
                [(rejected.Adapter,Confirm(rejected).Receipt!),(q,qs.Receipt!)],[rejected,qty]));
    }


    private SqlWritePreparedCommand GraphMoney(bool child = false, bool act = false, bool quantity = false, string input = "=1/8")
    {
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Set(SqlWriteEntity entity, long id, string field, object? value) =>
            cells.Add(new(entity, id, field), SqlWriteValue.From(value));
        Set(SqlWriteEntity.System,14,"contract_id",12L); Set(SqlWriteEntity.Object,13,"archived",false);
        Set(SqlWriteEntity.Contract,12,"object_id",13L); Set(SqlWriteEntity.Contract,12,"kind","kp");
        Set(SqlWriteEntity.Contract,12,"locked",false); Set(SqlWriteEntity.Contract,12,"stage_of",null);
        void Row(long id,long? parent)
        {
            void P(string field,object? value) => Set(SqlWriteEntity.Position,id,field,value);
            P("parent_id",parent); P("stage_src",null); P("out_of_kp",false); P("system_id",14L);
            P("name","Строка "+id); P("unit","шт"); P("qty",2d); P("price",2d); P("formulas",null);
        }
        Row(1,null); if (child) Row(2,1);
        if (act)
        {
            Set(SqlWriteEntity.Act,5,"signed",false); Set(SqlWriteEntity.Act,5,"contract_id",12L);
            Set(SqlWriteEntity.ActLine,6,"act_id",5L); Set(SqlWriteEntity.ActLine,6,"position_id",1L);
            Set(SqlWriteEntity.ActLine,6,"price",2d);
        }
        var original = new SqlFinancialGraphOriginal(Nonce,
            new(12,13,_epoch,"","kp",quantity ? 7L : null,null,null,"",null,null,null,false,true),new(12,cells))
            { IndependentCompanyQuantities = quantity ? new HashSet<long>{1} : null };
        var graph = quantity ? SqlFinancialGraphCommand.CreateDirectCompanyQuantity(original,1,input,Guid.NewGuid(),_session) :
            SqlFinancialGraphCommand.CreateCells(original,"price",new Dictionary<long,string>{ [1]=input },Guid.NewGuid(),_session);
        return SqlWriteExecutor.Prepare(graph.Intent,graph);
    }

    [Theory]
    [InlineData(null, "{}", true)]
    [InlineData("""{ "price": "2+3" }""", """{"price":"2+3","qty":"1/8"}""", true)]
    [InlineData("""{"price":null}""", "{}", false)]
    [InlineData("""{"price":"2+3"}""", """{"price":"2+4","qty":"1/8"}""", false)]
    [InlineData("""{"qty":"1","qty":"2"}""", """{"qty":"1/8"}""", false)]
    [InlineData("{}", """{"qty":"1","Qty":"1/8"}""", false)]
    public void CompanyQuantityMapChangesOnlyItsOwnKey(string? before,string after,bool exact)
    {
        var map = new SqlWriteChange(new(SqlWriteEntity.Position,1,"formulas"),SqlWriteValue.From(before),SqlWriteValue.From(after));
        Assert.Equal(exact,SqlServerCostSummary.ProjectGraphFormula(map,"qty") is not null);
        Assert.Equal(before,map.Expected.Value); Assert.Equal(after,map.Desired.Value);
    }

    [Theory]
    [InlineData(SqlPositionNumericField.SalePrice, true)]
    [InlineData(SqlPositionNumericField.SalePrice, false)]
    [InlineData(SqlPositionNumericField.Quantity, false)]
    [InlineData(SqlPositionNumericField.Quantity, true)]
    public void StandaloneRootFormulaUsesExactPreparedScalarNotFormulaText(SqlPositionNumericField field, bool graph)
    {
        var cmd = graph ? GraphMoney(quantity: field == SqlPositionNumericField.Quantity) : Prepare(1,null,field,2,"=1/8");
        var native = cmd.Intent.Changes;
        var row = new EstimateRow(RowKind.Position,1,1,1,false,"1","Строка 1","шт",2,2,4,0,false,""){ SystemId=14 };
        var section = new EstimateRow(RowKind.System,0,0,0,false,"","Система","",0,0,0,null,false,""){SystemId=14};
        var confirmed = new ContractTotals(12,"kp","test",22,0,0,0,0,0,4,0,0,3);
        var basis = new EstimateDocument(12,"","","","","test",22,true,false,"",1,1,[section,row],[row],confirmed) {
            RoundRows=true,SmrMode="percent",SmrPercent=4 };
        var e = EstimateDeletePreview.Calculate(basis,basis.Rows,true);
        var position = new CostMaterialsPosition(1,14,null,row.Name,row.Unit,2,2,0,null,"","","",false);
        var m = new CostMaterialsData([], [position],0,null,false);
        ContractTotals? Project(EstimateDocument doc, CostMaterialsData mat, SqlWritePreparedCommand? writer,
            params IReadOnlyList<SqlWriteChange>[] changes) =>
            SqlServerCostSummary.PreviewMaterialsContract(doc,mat,changes,default,rootWriter:writer);
        var after = field == SqlPositionNumericField.Quantity ? row with {Qty=.125m} : row with {Price=.125m};
        var expected = EstimateDeletePreview.Calculate(e,[section, after],true).Totals;
        Assert.NotEqual(e.Totals,expected);
        Assert.Equal(expected, Project(e,m,cmd,native));
        Assert.Null(Project(e,m,null,native));
        Assert.Null(Project(e,m,Prepare(1,null,field,2,"=1/8"),native));
        Assert.Null(Project(e,m,cmd,native.ToArray()));
        Assert.Null(Project(e,m,cmd,native,[]));
        Assert.Null(Project(e,m with { Locked=true },cmd,native));
        Assert.Null(Project(e,m with { Positions=[position with {Name="другое"}] },cmd,native));
        Assert.Null(Project(e,m with { Positions=[position,position with {Id=2,ParentId=1}] },cmd,native));
        string key = SqlPositionNumericPolicy.Column(field);
        Assert.Null(Project(e with {Rows=[section,row with {Formulas="{\""+key+"\":null}"}]},m,cmd,native));
        Assert.Null(Project(e with {Rows=[section,row with {Formulas="{"}]},m,cmd,native));
        var rec = new CostSummaryRow(row.Id,row.SystemId,row.Name,row.Unit,row.Qty,"",0,4,0,0,false,false,true,true,
            0,row.Price,null,null,false,0,false,false);
        var summary = new CostSummaryData([], [rec], [], [], e.Totals.Smr) {DocumentTotals=e.Totals};
        ContractTotals? Summary(EstimateDocument doc, CostSummaryData data, SqlWritePreparedCommand? writer,
            params IReadOnlyList<SqlWriteChange>[] changes) => SqlServerCostSummary.PreviewContract(doc,data,changes,default,writer);
        Assert.True(SqlServerCostSummary.CompleteSummaryMoneyScope(native,
            SqlServerCostSummary.PreparedMoneyRows(summary,[row.Id],native),out var fixedDoc));
        Assert.False(fixedDoc);
        Assert.Equal(expected, Summary(e,summary,cmd,native)); // same canonical money and native formula as Materials
        Assert.Null(Summary(e,summary,null,native));
        Assert.Null(Summary(e,summary,Prepare(1,null,field,2,"=1/8"),native));
        Assert.Null(Summary(e,summary,cmd,native,[]));
        Assert.Null(Summary(e,summary with {Rows=[rec,rec]},cmd,native));
        foreach (var other in new[] {rec with {Kids=true},rec with {Work=true},rec with {UPrice=0},
            rec with {Qty=0},rec with {Unit="м"},rec with {SystemId=15}})
            Assert.Null(Summary(e,summary with {Rows=[other]},cmd,native));
        Assert.Null(Summary(e with {Locked=true},summary,cmd,native));
        Assert.Null(Summary(e with {Rows=[section,row with {Formulas="{\""+key+"\":null}"}]},summary,cmd,native));
        if (graph && field == SqlPositionNumericField.Quantity)
        {

            var literal = GraphMoney(quantity:true,input:"0.125");
            Assert.Null(literal.Intent.Changes.Single(c => c.Target.Field=="formulas").Expected.Value);
            Assert.Equal("{}",literal.Intent.Changes.Single(c => c.Target.Field=="formulas").Desired.Value);
            Assert.Equal(expected,Project(e,m,literal,literal.Intent.Changes));
            Assert.Equal(expected,Summary(e,summary,literal,literal.Intent.Changes));
            Assert.Null(Project(e,m with {Positions=[position with {Fact=1}]},cmd,native));
            Assert.Null(Summary(e,summary with {Rows=[rec with {Fact=true}]},cmd,native));
            Assert.Throws<SqlWriteDependencyException>(() => GraphMoney(child:true, quantity:true));
            Assert.Throws<SqlWriteDependencyException>(() => GraphMoney(act:true, quantity:true));
        }
        if (graph && field == SqlPositionNumericField.SalePrice)
        {
            var parent = GraphMoney(child:true);
            var child = row with {Id=2,SortKey=2,Name="Строка 2",IsSub=true,Level=2,ParentPositionId=1};
            var family = EstimateDeletePreview.Calculate(e,[section,row,child],true);
            var leaf = position with {Id=2,Name=child.Name,ParentId=1};
            var all = m with {Positions=[position,leaf]};
            var recalculated = EstimateDeletePreview.Calculate(family,[section,after,child],true).Totals;
            Assert.Equal(recalculated,Project(family,all,parent,parent.Intent.Changes)); // even when the child is folded
            Assert.Null(Project(family,m,parent,parent.Intent.Changes));
            Assert.Null(Project(e,all,parent,parent.Intent.Changes));
            Assert.Null(Project(family,all with {Positions=[position,leaf with {Price=3}]},parent,parent.Intent.Changes));
            Assert.Null(Project(family,all with {Positions=[position,leaf,leaf with {Id=3,ParentId=2}]},parent,parent.Intent.Changes));
            var withAct = GraphMoney(act:true);
            Assert.Null(Project(e,m,withAct,withAct.Intent.Changes));
            Assert.Null(Summary(e,summary,withAct,withAct.Intent.Changes));
            Assert.Null(Summary(e,summary,parent,parent.Intent.Changes));

        }

    }

    [Theory]
    [InlineData(2, false, false,false)]
    [InlineData(2, false, true,false)]
    [InlineData(3, true, false,false)]
    [InlineData(4, true, true,false)]
    [InlineData(4, true, true,true)]
    [InlineData(SqlWriteQueueMode.MaxPendingCommands, true, false,false)]
    public void IndependentRootFormulasUseOneDocumentCalculationAndKeepEachNativeOwner(int count, bool allFormulas, bool withPlan,bool formulaPlan)
    {
        bool Plan(int id) => withPlan && id == 2;
        decimal? OriginalPlan(int id) => Plan(id) && count == 2 ? null : 0m;
        var section = new EstimateRow(RowKind.System,0,0,0,false,"","Система","",0,0,0,null,false,""){ SystemId=14 };
        var rows = Enumerable.Range(1,count).Select(id =>
            new EstimateRow(RowKind.Position,1,id,id,false,id.ToString(),"Строка "+id,"шт",2,3,6,OriginalPlan(id),false,""){ SystemId=14 }).ToArray();
        var basis = new EstimateDocument(12,"","","","","test",22,true,false,"",1,count,[section,..rows],rows,
            new(12,"kp","test",22,0,0,0,0,0,4,0,0,3)) { RoundRows=true,SmrMode="percent",SmrPercent=4 };
        var estimate = EstimateDeletePreview.Calculate(basis,basis.Rows,true);
        var all = rows.Select(r => new CostMaterialsPosition(r.Id,14,null,r.Name,r.Unit,2,3,OriginalPlan(r.Id),null,"","","",false)).ToArray();
        var mat = new CostMaterialsData([],all,0,null,false);
        var records = rows.Select(r => new CostSummaryRow(r.Id,14,r.Name,r.Unit,2,"",0,6,0,0,false,false,true,true,
            0,3,null,null,false,OriginalPlan(r.Id),false,false) { ProcurementIdentityKnown=true }).ToArray();
        var summary = new CostSummaryData([],records,[],[],estimate.Totals.Smr) { DocumentTotals=estimate.Totals };
        bool IsQty(int id) => id % 2 == 1;
        var writers = rows.Select(r => Plan(r.Id) ?
            Prepare(r.Id,null,SqlPositionNumericField.PurchasePrice,(double?)OriginalPlan(r.Id),formulaPlan?"=4+0.125":"4.125") :
            IsQty(r.Id) ? Prepare(r.Id,null,SqlPositionNumericField.Quantity,2,formulaPlan&&r.Id==1?"=1+1":"=1/8") :
            Prepare(r.Id,null,SqlPositionNumericField.SalePrice,3,allFormulas ? "=2/3" : "4.125")).ToArray();
        var inputs = writers.Select(w => w.Intent.Changes).Reverse().ToArray(); // independent of visible/draft enumeration
        var next = rows.Select(r => Plan(r.Id) ? r with {PurchasePrice=4.125m} : IsQty(r.Id) ? r with {Qty=formulaPlan&&r.Id==1?2m:.125m} :
            r with {Price=allFormulas ? Money.FromDouble((double)writers[r.Id-1].Intent.Changes.Single(c=>c.Target.Field=="price").Desired.Value!) : 4.125m});
        var expected = EstimateDeletePreview.Calculate(estimate,[section,..next],true).Totals;
        Assert.NotEqual(estimate.Totals,expected);
        Assert.Equal(expected,SqlServerCostSummary.PreviewMaterialsContract(estimate,mat,inputs,default,fifo:writers));
        Assert.Equal(expected,SqlServerCostSummary.PreviewContract(estimate,summary,inputs,default,fifo:writers));
        if (withPlan)
        {
            ContractTotals? Materials(CostMaterialsPosition plan) => SqlServerCostSummary.PreviewMaterialsContract(
                estimate,mat with {Positions=[all[0],plan,..all.Skip(2)]},inputs,default,fifo:writers);
            Assert.Null(Materials(all[1] with {Plan=count == 2 ? 0m : null})); // SQL NULL and zero are different
            Assert.Null(Materials(all[1] with {Fact=1m}));
            Assert.Null(Materials(all[1] with {ParentId=1}));
            Assert.Null(SqlServerCostSummary.PreviewContract(estimate,summary with {
                Rows=[records[0],records[1] with {ProcurementIdentityKnown=false},..records.Skip(2)]},inputs,default,fifo:writers));
            Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate with {
                Rows=[section,rows[0],rows[1] with {Formulas="""{"purchase_price":"old"}"""},..rows.Skip(2)]},mat,inputs,default,fifo:writers));
        }
        if (count != 2) return;
        ContractTotals? Result(SqlWritePreparedCommand[] fifo,IReadOnlyList<SqlWriteChange>[] ops,EstimateDocument? doc=null) =>
            SqlServerCostSummary.PreviewContract(doc??estimate,summary,ops,default,fifo:fifo);
        Assert.Null(Result([],inputs)); Assert.Null(Result(writers,[inputs[0]]));
        Assert.Null(Result(writers,[inputs[0],inputs[0]])); Assert.Null(Result(writers,[inputs[0],inputs[1].ToArray()]));
        var impostor = Prepare(1,null,SqlPositionNumericField.Quantity,2,"=1/8");
        Assert.Null(Result([impostor,writers[1]],inputs));
        var same = Prepare(1,null,SqlPositionNumericField.SalePrice,3,"=2/3");
        Assert.Null(Result([writers[0],same],[writers[0].Intent.Changes,same.Intent.Changes]));
        var foreign = new MaterialsSaleThenComponentTests().Prepare(2,null,SqlPositionNumericField.SalePrice,3,"4.125");
        Assert.Null(Result([writers[0],foreign],[writers[0].Intent.Changes,foreign.Intent.Changes]));
        Assert.Null(Result(writers,inputs,estimate with {Rows=[section,rows[0] with {Formulas="""{"qty":null}"""},rows[1]]}));
        Assert.Null(SqlServerCostSummary.PreviewContract(estimate,summary with {Rows=[..records,records[0]]},inputs,default,fifo:writers));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(estimate,mat with {Positions=[all[0]]},inputs,default,fifo:writers));
    }

    [Fact]
    public async Task SecondPaintKeepsTheWholeFirstSaleAndAddsOnlyTheIndependentChildCost()
    {
        var sale = Prepare(1,null,SqlPositionNumericField.SalePrice,5.25,"7.35");
        var qty = Prepare(3,2,SqlPositionNumericField.Quantity,2,"3.5");
        SqlServerCostSummary.MaterialsComponentInput child = new(3,2,qty.Intent.Changes,qty);
        EstimateRow Row(int id,int? parent,decimal q,decimal p) => new(RowKind.Position,parent.HasValue?2:1,id,id,
            parent.HasValue,id.ToString(),"Строка "+id,"шт",q,p,Money.Round2(q*p),2m,false,""){ SystemId=14,ParentPositionId=parent };
        EstimateRow[] rows = [Row(1,null,5,5.25m),Row(2,null,4,10m),Row(3,2,2,14m),Row(4,2,1,7m)];
        var header = new EstimateRow(RowKind.System,0,0,0,false,"","Система","",0,0,0,null,false,""){SystemId=14};
        var confirmed = new ContractTotals(12,"kp","test",22,0,0,0,0,0,4,0,0,3);
        var basis = new EstimateDocument(12,"","","","","test",22,true,false,"",1,4,[header,..rows],rows,confirmed) {
            RoundRows=true,SmrMode="percent",SmrPercent=4 };
        var e = EstimateDeletePreview.Calculate(basis,basis.Rows,true);
        var positions = rows.Select(r=>new CostMaterialsPosition(r.Id,14,r.ParentPositionId,r.Name,r.Unit,
            r.Qty,r.Price,r.PurchasePrice,r.Id==3?1.25m:null,"","","",false)).ToArray();
        var m = new CostMaterialsData([],positions,0,null,false);
        var salePaint = positions[0] with { Price=7.35m };
        Assert.True(SqlServerCostSummary.MatchesRootSaleSnapshot(sale,positions[0],salePaint));
        Assert.False(SqlServerCostSummary.MatchesRootSaleSnapshot(sale,positions[0],salePaint with { Qty=4 }));
        SharedSaleFrame? frame = null;
        var first = SqlServerCostSummary.PreviewMaterialsContract(e,m,[sale.Intent.Changes],default,
            share: image => frame = SharedSaleFrame.Capture(e, image, e.Rows[1], e.Rows[0]));
        Assert.NotNull(frame);
        var original = positions[0];
        var rec = new CostSummaryRow(1,14,original.Name,original.Unit,5,"",10,26.25m,0,0,false,false,true,true,
            2,5.25m,null,null,false,2,false,false) { ProcurementIdentityKnown = true };
        var summary = new CostSummaryData([], [rec], [], [], e.Totals.Smr) { DocumentTotals=e.Totals };
        var prepared = SqlServerCostSummary.PreparedMoneyRows(summary,[1],sale.Intent.Changes);
        Assert.True(SqlServerCostSummary.CompleteSummaryMoneyScope(sale.Intent.Changes,prepared,out var fixedDocument));
        Assert.False(fixedDocument);
        var shared = new SaleCalculation(e,e.Rows[1],e.Rows[0]);
        var waiting = shared.Result;
        var summaryTotal = SqlServerCostSummary.PreviewContract(e,summary,[sale.Intent.Changes],default,sale,share:shared.Capture);
        Assert.False(waiting.IsCompleted);
        shared.Complete(true);
        shared.Complete(false);
        Assert.True(waiting.IsCompletedSuccessfully);
        var fromSummary = await waiting;
        Assert.NotNull(fromSummary);
        Assert.Same(e,fromSummary.Basis);
        Assert.Equal(frame.After,fromSummary.After);
        Assert.Equal(frame.SectionAfter,fromSummary.SectionAfter);
        Assert.Equal(frame.Header.Totals,fromSummary.Header.Totals);
        Assert.Equal(first,summaryTotal);
        Assert.Equal(prepared[1].MSell,frame.After.Amount);
        var stale = new SaleCalculation(e,e.Rows[1],e.Rows[0]);
        stale.Complete(false);
        SqlServerCostSummary.PreviewContract(e,summary,[sale.Intent.Changes],default,sale,share:stale.Capture);
        stale.Complete(true);
        Assert.Null(await stale.Result);
        Assert.Null(SqlServerCostSummary.PreviewContract(e,summary with {DocumentTotals=null},[sale.Intent.Changes],
            default,sale,share:_ => Assert.Fail("Unmatched totals must not publish a frame.")));
        Assert.Equal(36.75m, frame.After.Amount);
        Assert.Equal(first, frame.Header.Totals);
        Assert.Equal(frame.SectionBefore.Amount + 10.50m, frame.SectionAfter.Amount);
        Assert.Same(e.Rows, frame.Header.Rows); // only financial header data is borrowed
        var token = new PendingCellDisplay().Begin(Money.Format(frame.After.Price));
        bool current = true;
        var editable = new EditableEstimateRow(frame.Before);
        var retire = editable.ShareCostPrice(token, () => current, frame.After);
        Assert.Equal(token.Text, editable.PreviewPriceText);
        Assert.Equal(36.75m, editable.DisplayAmount);
        Assert.Same(frame.Before, editable.Source); Assert.Equal(5.25m, editable.Source.Price);
        current = false; // refusal, replacement or a different feed floor
        Assert.Equal(editable.DisplayPriceText, editable.PreviewPriceText);
        Assert.Equal(frame.Before.Amount, editable.DisplayAmount);
        retire();
        Assert.Null(SharedSaleFrame.Capture(e,e, e.Rows[1], e.Rows[0]));
        Assert.Null(SharedSaleFrame.Capture(e,frame.Header, frame.After, frame.SectionAfter));
        Assert.Null(SharedSaleFrame.Capture(e,e,e.Rows[1] with { SortKey = 99 },e.Rows[0]));
        Assert.Null(SharedSaleFrame.Capture(e,e,e.Rows[1],e.Rows[0] with { ParentSystemId = 7 }));
        var called = false;
        Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(e, m with { Locked = true }, [sale.Intent.Changes], default,
            share: _ => called = true));
        Assert.False(called);
        var joined = SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[child],default,sale);
        var after = rows.Select(r=>r.Id switch { 1=>r with { Price=7.35m },3=>r with { Qty=3.5m },_=>r }).ToArray();
        var canonical = EstimateDeletePreview.Calculate(e,[header,..after],true);
        Assert.NotEqual(e.Totals.Total,canonical.Totals.Total); Assert.Equal(canonical.Totals,joined); Assert.Equal(first,joined);
        var final = m with { Positions=positions.Select((r,i)=>r with { Qty=after[i].Qty,Price=after[i].Price }).ToArray() };
        var old = MaterialsTileTotals.CountSnapshot(positions);
        var tiles = MaterialsTileTotals.TryApplyExactTotalDelta(old,MaterialsKpPatchPlan.TryCreate(m,final,2,"kp")!);
        Assert.Equal(MaterialsTileTotals.Count(final.Positions),tiles!.Total);
        Assert.Equal(old.Total.Rev+10.5m,tiles.Total.Rev); Assert.Equal(old.Total.Cost+1.875m,tiles.Total.Cost);
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m with { Positions=positions[..3] },[child],default,sale));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m with { Locked=true },[child],default,sale));
    }
}
