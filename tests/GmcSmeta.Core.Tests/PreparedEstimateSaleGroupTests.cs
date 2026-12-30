using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Tests;

public sealed class PreparedEstimateSaleGroupTests
{
    private readonly string nonce = Guid.NewGuid().ToString("N");
    private readonly Guid epoch = Guid.NewGuid(), session = Guid.NewGuid();
    private const SqlPositionNumericField Qty = SqlPositionNumericField.Quantity,
        Sale = SqlPositionNumericField.SalePrice, Work = SqlPositionNumericField.WorkPrice;
    private static readonly string key = EstimateGroups.Key("Группа","шт");
    private static SqlWriteValue V(object? v) => SqlWriteValue.From(v);
    private static string Name(long id) => id < 100 ? "Группа" : "Другая строка";
    private Row Root(long id) => new(id,3,null,null,false,V(Name(id)),V("шт"),V(null),V(0.5d),V(null),V(null),V(null));
    private SqlSectionIdentity Owner => new(5,2,epoch,"","kp",null,null,null,"",null,null,null,false,true);
    private SqlEstimateIdentityOriginal Snapshot(IEnumerable<Row> roots, SqlSectionIdentity? owner = null) =>
        new(nonce,owner ?? Owner,roots);
    private SqlScopedNumericCell Cell(long id, SqlPositionNumericField field, double? value, string? formula = null,string form="")
    {
        using var table = new DataTable();
        Type[] schema = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string)];
        for (var i = 0; i < schema.Length; i++) table.Columns.Add($"c{i}",schema[i]);
        table.Rows.Add(epoch,3L,2L,Name(id),"шт",DBNull.Value,"","КП","Раздел",form);
        using var reader = table.CreateDataReader(); reader.Read();
        return new(new(reader,5,id,schema32Fixture: true),field,V(value),V(formula));
    }
    private SqlPurchasePriceKeyCommand Group(int count, string? lastInput = null, string? lastFormula = null)
    {
        var cells = Enumerable.Range(1,count).Select(i => Cell(i,Sale,2,i == count ? lastFormula : null)).ToArray();
        return SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,cells,Guid.NewGuid(),session,
            cells.ToDictionary(c => c.PositionId,c => c.PositionId == count && lastInput is not null ? lastInput : "2.00999951"),
            Guid.NewGuid(),SqlCostGroupOriginal.FromOwnedEstimate(cells,key),requireInEstimate: true,formulaCreationFromEstimateEditor: true);
    }
    private static SqlWriteExecutionResult Confirm(SqlWriteIntent i) => new(SqlWriteExecutionState.ConfirmedApplied,
        new(i,i.Changes.Select(w => new SqlWriteAppliedChange(w.Target,w.Expected,w.Desired))));

    private EstimateDocument Document(int count, bool roundRows)
    {
        var section = new EstimateRow(RowKind.System,0,0,0,false,"1","Раздел","",0m,0m,0m,null,false,"") { SystemId = 3 };
        var rows = Enumerable.Range(1,count).Append(100).Select(i => new EstimateRow(RowKind.Position,1,i,i,false,"",
            Name(i),"шт",0.5m,2m,1m,null,false,"") { SystemId = 3, WorkPrice = 4m }).ToArray();
        var doc = new EstimateDocument(5,"","","","","",0m,false,false,"",1,rows.Length,[section,..rows],rows,
            new ContractTotals(5,"kp","",0m,0m,0m,0m,0m,0m,rows.Length)) { RoundRows = roundRows, SmrMode = "pos" };
        return EstimateDeletePreview.Calculate(doc,doc.Rows,roundRows);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StandaloneAdmittedGroupWorkUsesNativeRatesAndCanonicalContractMoney(bool roundRows)
    {
        var cells = new[] { Cell(1, Work, 4), Cell(2, Work, 4) };
        var ids = cells.Select(c => c.PositionId).ToArray();
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, cells, Guid.NewGuid(), session,
            ids.ToDictionary(id => id, id => id == 1 ? "3.01" : "0"), Guid.NewGuid(),
            SqlCostGroupOriginal.FromOwnedEstimate(cells, key), requireInEstimate: true, formulaCreationFromEstimateEditor: true);
        var rates = Assert.IsType<EstimateGroups.PreparedRateFrame>(EstimateGroups.PreparedRates(ids, "work_price", command.Intent.Changes));
        Assert.False(rates.IsUniform);
        Assert.Null(rates.Uniform);
        Assert.Equal(3.01m, rates.Rates[1]);
        Assert.Equal(0m, rates.Rates[2]);
        var doc = Document(2, roundRows);
        var edits = rates.Rates.Select(rate => new EstimateEditPreview.Edit((int)rate.Key, "work_price",
            (rate.Value ?? 0m).ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        var projected = Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(doc, edits));
        var image = Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(doc, projected, [command.Intent.Changes], default));
        Assert.Equal(doc.Totals.Materials, image.Document.Totals.Materials);
        Assert.Equal(2, image.Positions.Count);
        Assert.Equal(3.01m, image.Positions[1].After.WorkPrice);
        Assert.Equal(0m, image.Positions[2].After.WorkPrice);
        Assert.Equal(doc.PositionsInOrder.Last(), image.Document.PositionsInOrder.Last());
        Assert.Equal(3.51m, image.Document.Totals.Smr);
        Assert.Null(EstimateGroups.PreparedRates([1L], "work_price", command.Intent.Changes));
        Assert.Null(EstimateGroups.PreparedRates(ids, "work_price", command.Intent.Changes.Where(c => c.Target.Id == 1).ToArray()));
        Assert.Null(EstimateGroups.PreparedRates(ids, "work_cost", command.Intent.Changes));
    }

    [Theory]
    [InlineData("work_price")]
    [InlineData("work_cost")]
    [InlineData("work_sell")]
    public void ExactRateFrameDoesNotConflateNativeNullWithZero(string field)
    {
        SqlWriteChange Change(long id, double? value) => new(new(SqlWriteEntity.Position, id, field), V(2d), V(value));
        var changes = new[] { Change(1, null), Change(2, 0) };
        var frame = Assert.IsType<EstimateGroups.PreparedRateFrame>(EstimateGroups.PreparedRates([1L, 2L], field, changes));
        Assert.False(frame.IsUniform);
        Assert.Null(frame.Rates[1]);
        Assert.Equal(0m, frame.Rates[2]);
        var zero = Assert.IsType<EstimateGroups.PreparedRateFrame>(EstimateGroups.PreparedRates([1L, 2L], field, [Change(1, 0), Change(2, 0)]));
        Assert.True(zero.IsUniform);
        Assert.Equal(0m, zero.Uniform);
        Assert.Null(EstimateGroups.PreparedRates([1L, 2L], field, [Change(1, 0), Change(1, 0)]));
        Assert.Null(EstimateGroups.PreparedRates([1L, 2L], field, [Change(1, 0), Change(2, 0), Change(3, 0)]));
        var graph = Assert.IsType<EstimateGroups.PreparedRateFrame>(EstimateGroups.PreparedRates([1L, 2L], field,
            [Change(1, null), Change(2, 0), Change(3, 9)], financialGraph: true));
        Assert.Equal(2, graph.Rates.Count);
        Assert.Null(graph.Rates[1]);
        var negative = EstimateGroups.PreparedRates([1L, 2L], field, [Change(1, -3), Change(2, -3)]);
        if (field == "work_price") Assert.Null(negative);
        else Assert.Equal(-3m, negative?.Uniform);
    }

    [Theory]
    [InlineData(9,true,Qty)]
    [InlineData(17,false,Sale)]
    [InlineData(SqlPurchasePriceWriteCommand.MaxPositions,false,Work)]
    public void WorkerFreezesAllHiddenQuantitiesAndRealAmountsBeforeIndependentInput(int count, bool roundRows, SqlPositionNumericField field)
    {
        var group = Group(count); _ = SqlWriteExecutor.Prepare(group.Intent,group);
        var ids = group.PositionIds.ToArray();
        var snapshot = Snapshot(ids.Append(100L).Select(Root));
        var doc = Document(count,roundRows);
        var cells = ids.ToDictionary(id => (id,"qty"),id => Cell(id,Qty,0.5));
        foreach(var id in ids)cells[(id,"price")]=Cell(id,Sale,2);
        foreach (var cell in new[] { Cell(100,Qty,0.5),Cell(100,Sale,2),Cell(100,Work,4),Cell(100,SqlPositionNumericField.ManualArea,null) })
            cells[(100,SqlPositionNumericPolicy.Column(cell.Field))] = cell;
        var proof = Assert.IsType<SqlPurchasePriceKeyCommand.PreparedEstimateGroup>(
            SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromMoney(group,snapshot,key,doc,count,cells));
        Assert.False(group.RequiresOwnedFormulaCreationJournalProof); // normal group writer unchanged
        Assert.Same(group.Intent,proof.Command.Intent);
        group = proof.Command;
        Assert.True(group.RequiresOwnedFormulaCreationJournalProof);
        Assert.Throws<InvalidOperationException>(() => group.Apply(null!,null!,group.Intent));
        Assert.False(group.TryGetInteractiveEstimatePrice(Sale,out _));
        Assert.Equal(2.01m,proof.Price);
        Assert.Equal(1.01m*count,proof.Amount);
        Assert.Equal((roundRows ? 1.01m : 1.005m)*count+1m,proof.MoneyPreview!.Rows[0].Amount);
        Assert.True(proof.MatchesOwner(snapshot,key));
        var column = SqlPositionNumericPolicy.Column(field);
        var next = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cells[(100,column)],Guid.NewGuid(),session,"8.00999951",
            requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        Assert.True(group.TryComposeIndependentEstimateNumber(next,[],cells,out var leaf,out var value,proof));
        Assert.Equal(8.01m,value);
        Assert.True(leaf.Matches(cells));
        var saved = Confirm(group.Intent);
        var edited = Confirm(next.Intent);
        foreach (var change in saved.Receipt!.Changes.Where(c => c.Target.Field == "price"))
            cells[(change.Target.Id,"price")] = Cell(change.Target.Id,Sale,(double)change.After.Value!);
        cells[(100,column)] = Cell(100,field,(double)edited.Receipt!.Changes.Single(c => c.Target.Field == column).After.Value!);
        Assert.True(group.MatchesOwnedReadback(saved.Receipt!,cells));
        Assert.True(next.MatchesOwnedReadback(edited.Receipt!,cells));
        Assert.True(proof.Matches(cells));
        var inverse = group.CreateInverse(session,saved,Guid.NewGuid());
        Assert.NotNull(inverse.Intent.AtomicGroupId);
        Assert.True(inverse.RequiresOwnedFormulaCreationJournalProof);
        Assert.Equal(count,inverse.Intent.Changes.Count(c => c.Target.Field == "price"));
        Assert.All(next.CreateInverse(session,edited,Guid.NewGuid()).Intent.Changes,c => Assert.Equal(100L,c.Target.Id));
        Assert.Throws<InvalidOperationException>(() => group.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        cells[(count,"price")] = Cell(count,Sale,2.01);
        Assert.False(group.MatchesOwnedReadback(saved.Receipt!,cells)); // same visible decimal, different SQL value
        cells[(count,"qty")] = Cell(count,Qty,0.50000001);
        Assert.False(proof.Matches(cells)); // last, offscreen quantity still matters
    }

    [Theory]
    [InlineData(2,false)]
    [InlineData(9,true)]
    [InlineData(SqlPurchasePriceWriteCommand.MaxPositions,false)]
    public void WorkChangesLabourNotMaterialsAndRetainsTerminalModeAndEveryPeerForUndo(int count,bool unchanged)
    {
        var originals = Enumerable.Range(1,count).Select(i => Cell(i,Work,4)).ToArray();
        var group = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,originals,Guid.NewGuid(),session,
            originals.ToDictionary(c => c.PositionId,_ => unchanged ? "4" : "2.00999951"),Guid.NewGuid(),
            SqlCostGroupOriginal.FromOwnedEstimate(originals,key),requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        var ids = group.PositionIds.ToArray();
        var snapshot = Snapshot(ids.Append(100L).Select(Root));
        var doc = Document(count,false);
        var cells = ids.ToDictionary(id => (id,"qty"),id => Cell(id,Qty,0.5));
        foreach (var id in ids) { cells[(id,"price")] = Cell(id,Sale,2); cells[(id,"work_price")]=Cell(id,Work,4); }
        Assert.Null(SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromMoney(group,snapshot,key,doc with { SmrMode = "systems" },count,cells));
        var proof = Assert.IsType<SqlPurchasePriceKeyCommand.PreparedEstimateGroup>(
            SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromMoney(group,snapshot,key,doc,count,cells));
        Assert.False(group.RequiresOwnedFormulaCreationJournalProof);
        var command = proof.Command;
        Assert.Same(group.Intent,command.Intent);
        _ = SqlWriteExecutor.Prepare(command.Intent,command);
        Assert.True(command.RequiresOwnedFormulaCreationJournalProof);
        Assert.Throws<InvalidOperationException>(() => command.Apply(null!,null!,command.Intent));
        Assert.Equal((decimal)count,proof.Amount);
        Assert.Equal(doc.Totals.Materials,proof.MoneyPreview!.Totals.Materials);
        Assert.Equal(Money.Round2((unchanged ? 2m : 1.005m)*count+2m),proof.MoneyPreview.Totals.Smr);
        Assert.All(proof.MoneyPreview.PositionsInOrder.Where(r => r.Id != 100),r => Assert.Equal(unchanged ? 4m : 2.01m,r.WorkPrice));
        cells[(100,"price")] = Cell(100,Sale,2); cells[(100,"qty")] = Cell(100,Qty,0.5);
        var next = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cells[(100,"price")],Guid.NewGuid(),session,"8",
            requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        Assert.True(command.TryComposeIndependentEstimateNumber(next,[],cells,out _,out _,proof));
        var saved = Confirm(command.Intent);
        foreach (var c in saved.Receipt!.Changes.Where(c => c.Target.Field == "work_price"))
            cells[(c.Target.Id,"work_price")] = Cell(c.Target.Id,Work,(double)c.After.Value!);
        Assert.True(command.MatchesOwnedReadback(saved.Receipt!,cells));
        Assert.True(proof.Matches(cells));
        if (unchanged) Assert.Throws<InvalidOperationException>(() => command.CreateInverse(session,saved,Guid.NewGuid()));
        else
        {
            var undo = command.CreateInverse(session,saved,Guid.NewGuid());
            Assert.True(undo.RequiresOwnedFormulaCreationJournalProof);
            Assert.All(undo.Intent.Changes.Where(c => c.Target.Field == "work_price"),c => Assert.Equal(4d,c.Desired.Value));
            Assert.DoesNotContain(undo.Intent.Changes,c => c.Target.Id == 100);
        }
        cells[(count,"price")] = Cell(count,Sale,2.00000001);
        Assert.False(proof.Matches(cells));
        cells.Remove((count,"qty"));
        Assert.Null(SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromMoney(group,snapshot,key,doc,count,cells));
    }

    public static IEnumerable<object[]> GroupOrders()=>PartialGroupContractMoneyTests.Terms()
        .SelectMany(t=>new[]{true,false}.Select(q=>t.Append(q).ToArray()));

    [Theory]
    [MemberData(nameof(GroupOrders))]
    public void ReadBackOwnMemberQuantityAndGroupPriceRetainExactCommonMoneyInEitherOrder(string mode,bool roundRows,bool vatTop,bool quantityFirst)
    {
        const int count=9, member=1;
        using var settings=new DataTable();settings.Columns.Add("key");settings.Columns.Add("rules");
        settings.Rows.Add("kp",System.Text.Json.JsonSerializer.Serialize(new{round_rows=roundRows,vat_top=vatTop}));
        using var reader=settings.CreateDataReader();var rules=TagRules.Read(reader);
        var terms=new TotalsContract(5,"kp","kp",22m,mode,19.125m,7.5m,8.5m,9.25m,12.5m);
        ContractTotals Total(IEnumerable<EstimateRow> physical)=>Totals.CalculateOne(rules,terms,[new(3,7.125m)],
            physical.Select(r=>new TotalsPosition(3,r.Qty,r.Price,r.WorkPrice!.Value,false,false)).ToArray(),count+1);
        var document=Document(count,roundRows);
        var totals=Total(document.PositionsInOrder);
        document=document with{Form="kp",VatRate=22m,VatTop=vatTop,SmrMode=mode,SmrPercent=terms.SmrPercent,
            Totals=totals,Statistics=EstimateReader.Statistics(totals),RowRounding=rules.RowRounding("kp")};
        document=EstimateDeletePreview.Calculate(document,document.Rows,roundRows);
        var initial=document;
        var ids=Enumerable.Range(1,count).Select(i=>(long)i).ToArray();
        var owner=Owner with{Form="kp"};
        var identity=new SqlEstimateIdentityOriginal(nonce,owner,ids.Append(100L).Select(Root)){EstimateCells=true};
        var cells=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var id in ids.Append(100L))
        foreach(var (f,v) in new[]{(Qty,.5d),(Sale,2d),(Work,4d)})cells[(id,SqlPositionNumericPolicy.Column(f))]=Cell(id,f,v,form:"kp");
        CostMaterialsPosition Material(EstimateRow row)=>new(row.Id,3,null,row.Name,row.Unit,row.Qty,row.Price,null,null,"","","",false);
        CostSummaryRow Summary(EstimateRow row)=>SqlServerCostSummary.FinalizeRow(
            SqlServerCostSummary.MapNativeSummaryPosition(row.Id,3,row.Name,row.Unit,(double)row.Qty,(double)row.Price,null,null,null,null,
                "","","",true,null),roundClientRows:roundRows);
        var materials=new CostMaterialsData([],document.PositionsInOrder.Select(Material).ToArray(),terms.Transport,null,false);
        var summary=new CostSummaryData([],document.PositionsInOrder.Select(Summary).ToArray(),[],[],totals.Smr)
            {DocumentTotals=totals,RoundClientRows=roundRows,RowRounding=document.RowRounding};
        var receipts=new List<SqlWriteReceipt>();
        var inverses=new List<SqlPurchasePriceKeyCommand>();
        EstimateGroups.Group Header()=>EstimateGroups.Prepare(document.Rows).Groups.Single(g=>g.Key==key);
        void Apply(SqlPurchasePriceKeyCommand command, EstimateDocument? prepared=null)
        {
            var ack=Confirm(command.Intent);var receipt=ack.Receipt!;
            var before=document;
            EstimateDocument? next=null;
            Assert.NotNull(SqlServerCostSummary.PreviewMaterialsContract(before,materials,[command.Intent.Changes],default,share:image=>next=image));
            var image=Assert.IsType<EstimateDocument>(next);
            Assert.Equal(Total(image.PositionsInOrder),image.Totals);
            Assert.Equal(image.Totals,SqlServerCostSummary.PreviewContract(before,summary,[command.Intent.Changes],default));
            if(prepared is not null)Assert.Equal(prepared.Totals,image.Totals);
            var delta=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(before,image,[command.Intent.Changes],default));
            materials=Assert.IsType<CostMaterialsData>(delta.Materials(materials,default));
            summary=Assert.IsType<CostSummaryData>(delta.Summary(summary,default));
            Assert.Equal(image.Totals,summary.DocumentTotals);
            // Same physical member and exact raw receipt, not a reconstructed aggregate.
            if(command.Field==Qty)
            {
                var saved=command.AdvanceOwnedLogical(session,ack);
                var raw=new SqlPurchasePriceOriginal(saved.Identity,saved.Value,V(null),Qty);
                var equalDisplay=new SqlPurchasePriceOriginal(saved.Identity,V(4d),V(null),Qty);
                Assert.Null(identity.AfterOwnLiteral(nonce,owner,equalDisplay,receipt));
                identity=Assert.IsType<SqlEstimateIdentityOriginal>(identity.AfterOwnLiteral(nonce,owner,raw,receipt));
                cells[(member,"qty")]=saved;
            }
            else
            {
                // The existing group path requires authoritative terminal readback,
                // not an advancement based solely on the ACK.
                Assert.Throws<InvalidOperationException>(()=>command.AdvanceOwnedLogicalCells(session,ack));
                foreach(var c in receipt.Changes.Where(c=>c.Target.Field=="price"))
                    cells[(c.Target.Id,"price")]=Cell(c.Target.Id,Sale,(double)c.After.Value!,form:"kp");
                var actual=cells[(member,"price")];
                cells[(member,"price")]=Cell(member,Sale,2.01d,form:"kp");
                Assert.False(command.MatchesOwnedReadback(receipt,cells));
                cells[(member,"price")]=actual;
            }
            Assert.True(command.MatchesOwnedReadback(receipt,cells));
            Assert.True(command.MatchesOwnedGroupComposition(command.PositionIds));
            var inverse=command.CreateInverse(session,ack,Guid.NewGuid());
            Assert.All(inverse.Intent.Changes,c=>Assert.Equal(command.Intent.Changes.Single(x=>x.Target==c.Target).Expected,c.Desired));
            Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));
            receipts.Add(receipt);inverses.Add(inverse);document=image;
        }
        void Quantity()=>Apply(SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cells[(member,"qty")],Guid.NewGuid(),session,
            "4.00000049",requireInEstimate:true,formulaCreationFromEstimateEditor:true));
        void GroupPrice()
        {
            var originals=ids.Select(i=>cells[(i,"price")]).ToArray();
            var command=SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,originals,Guid.NewGuid(),session,
                ids.ToDictionary(i=>i,_=>"2.00999951"),Guid.NewGuid(),SqlCostGroupOriginal.FromOwnedEstimate(originals,key),
                requireInEstimate:true,formulaCreationFromEstimateEditor:true);
            var header=Header();Assert.Equal(ids,header.PositionIds.Select(i=>(long)i));
            var stale=cells[(member,"qty")];
            if(quantityFirst)
            {
                cells[(member,"qty")]=Cell(member,Qty,4d,form:"kp");
                Assert.Null(SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromMoney(command,identity,key,document,header.Amount,cells));
                cells[(member,"qty")]=stale;
            }
            var proof=Assert.IsType<SqlPurchasePriceKeyCommand.PreparedEstimateGroup>(
                SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromMoney(command,identity,key,document,header.Amount,cells));
            Apply(proof.Command,proof.MoneyPreview);
        }
        if(quantityFirst){Quantity();GroupPrice();}else{GroupPrice();Quantity();}
        var final=Header();Assert.Equal(8m,final.Quantity);Assert.Equal(16.12m,final.Amount);
        Assert.Equal(initial.PositionsInOrder.Last(),document.PositionsInOrder.Last());
        Assert.Equal(Total(document.PositionsInOrder),document.Totals);
        var page=new SqlWriteFeedPage(new(epoch,22,1,7),receipts.Select((r,i)=>SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,session,epoch,r.RequestFingerprint,21+i)));
        Assert.True(page.ProvesCellWrites(new(epoch,20,1,7),receipts));
        Assert.False(page.ProvesCellWrites(new(epoch,20,1,7),receipts.Take(1).ToArray()));
        Assert.Single(inverses.Single(c=>c.Field==Qty).Intent.Changes.Where(c=>c.Target.Field=="qty"));
        Assert.DoesNotContain(inverses.Single(c=>c.Field==Sale).Intent.Changes,c=>c.Target.Field=="qty");
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void ConfirmedPreparedPriceAdmitsOnlyExactOrdinaryMemberQuantityBeforeFullRead(bool roundRows)
    {
        const int count=9, member=1;
        var ids=Enumerable.Range(1,count).Select(i=>(long)i).ToArray();
        var identity=new SqlEstimateIdentityOriginal(nonce,Owner,ids.Append(100L).Select(Root)){EstimateCells=true};
        var doc=Document(count,roundRows);
        var cells=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var id in ids.Append(100L))
        {
            cells[(id,"qty")]=Cell(id,Qty,.5d);cells[(id,"price")]=Cell(id,Sale,2d);
            cells[(id,"work_price")]=Cell(id,Work,4d);cells[(id,"area_manual")]=Cell(id,SqlPositionNumericField.ManualArea,null);
        }
        var group=Group(count);
        var proof=Assert.IsType<SqlPurchasePriceKeyCommand.PreparedEstimateGroup>(
            SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromMoney(group,identity,key,doc,count,cells));
        group=proof.Command;
        var next=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cells[(member,"qty")],Guid.NewGuid(),session,
            "4.00000049",requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        var own=Confirm(group.Intent);
        Assert.Null(proof.ComposeConfirmedMemberQuantity(identity,key,cells,null,next));
        Assert.Null(proof.ComposeConfirmedMemberQuantity(identity,key,cells,new(SqlWriteExecutionState.Unconfirmed),next));
        Assert.Null(proof.ComposeConfirmedMemberQuantity(identity,key,cells,new(SqlWriteExecutionState.Rejected),next));
        Assert.Null(proof.ComposeConfirmedMemberQuantity(identity,key,cells,Confirm(next.Intent),next));
        Assert.Null(proof.ComposeConfirmedMemberQuantity(Snapshot(ids.Append(10L).Select(Root)),key,cells,own,next));
        Assert.Null(proof.ComposeConfirmedMemberQuantity(identity,key,cells,own,
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cells[(100L,"qty")],Guid.NewGuid(),session,"4",
                requireInEstimate:true,formulaCreationFromEstimateEditor:true)));
        var bad=new Dictionary<(long,string),SqlScopedNumericCell>(cells){[(2L,"qty")]=Cell(2,Qty,Math.BitIncrement(.5d))};
        Assert.Null(proof.ComposeConfirmedMemberQuantity(identity,key,bad,own,next));
        var tail=Assert.IsType<SqlPurchasePriceKeyCommand.PreparedEstimateGroup.ConfirmedMemberQuantity>(
            proof.ComposeConfirmedMemberQuantity(identity,key,cells,own,next));
        Assert.Equal(8m,tail.Quantity);Assert.Equal(16.12m,tail.Amount);
        var edits=group.PreparedEstimatePreviewEdits("price","2.00999951")!;
        var quantity=Assert.IsType<EstimateEditPreview.Edit>(next.PreparedEstimatePreviewEdit(member,"qty","4.00000049"));
        var image=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(doc,[..edits,quantity]));
        var header=EstimateGroups.Prepare(image.Rows).Groups.Single(g=>g.Key==key);
        Assert.Equal(header.Quantity,tail.Quantity);Assert.Equal(header.Amount,tail.Amount);
        var native=new Dictionary<(long,string),SqlScopedNumericCell>(cells);
        foreach(var c in own.Receipt!.Changes.Where(c=>c.Target.Field=="price"))native[(c.Target.Id,"price")]=Cell(c.Target.Id,Sale,(double)c.After.Value!);
        native[(member,"qty")]=tail.After;
        var qtyOwn=Confirm(next.Intent);
        Assert.True(group.MatchesOwnedReadback(own.Receipt!,native));Assert.True(next.MatchesOwnedReadback(qtyOwn.Receipt!,native));
        Assert.True(tail.Matches(native));
        native[(2L,"qty")]=Cell(2,Qty,Math.BitIncrement(.5d));Assert.False(tail.Matches(native));native[(2L,"qty")]=cells[(2L,"qty")];
        native[(member,"work_price")]=Cell(member,Work,Math.BitIncrement(4d));Assert.False(tail.Matches(native));native[(member,"work_price")]=cells[(member,"work_price")];
        native[(member,"price")]=Cell(member,Sale,2.01d);Assert.False(tail.Matches(native));
        Assert.Single(next.CreateInverse(session,qtyOwn,Guid.NewGuid()).Intent.Changes.Where(c=>c.Target.Field=="qty"));
        Assert.DoesNotContain(group.CreateInverse(session,own,Guid.NewGuid()).Intent.Changes,c=>c.Target.Field=="qty");
    }

    [Theory]
    [InlineData(SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlWriteExecutionState.Rejected)]
    [InlineData(SqlWriteExecutionState.Unconfirmed)]
    public async Task PreparedGroupMemberQuantityRequiresConfirmedQueueReceiptAndSeparatelyOwnedInverse(SqlWriteExecutionState state)
    {
        const int count=9, member=1;
        var ids=Enumerable.Range(1,count).Select(i=>(long)i).ToArray();
        var identity=new SqlEstimateIdentityOriginal(nonce,Owner,ids.Append(100L).Select(Root)){EstimateCells=true};
        var document=Document(count,false);
        var cells=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var id in ids.Append(100L))
        {
            cells[(id,"qty")]=Cell(id,Qty,.5d);
            cells[(id,"price")]=Cell(id,Sale,2d);
            cells[(id,"work_price")]=Cell(id,Work,4d);
            cells[(id,"area_manual")]=Cell(id,SqlPositionNumericField.ManualArea,null);
        }
        var proof=Assert.IsType<SqlPurchasePriceKeyCommand.PreparedEstimateGroup>(
            SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromMoney(Group(count),identity,key,document,count,cells));
        var group=proof.Command;
        var quantity=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cells[(member,"qty")],Guid.NewGuid(),session,
            "4.00000049",requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        var third=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cells[(100L,"qty")],Guid.NewGuid(),session,
            "7",requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        var gate=new OrderedWriteGate();
        var groupEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var quantityEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var groupResult=new TaskCompletionSource<SqlWriteExecutionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var quantityResult=new TaskCompletionSource<SqlWriteExecutionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls=new System.Collections.Concurrent.ConcurrentQueue<Guid>();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,prepared=>
        {
            calls.Enqueue(prepared.Intent.OperationId);
            if(prepared.Intent.OperationId==group.Intent.OperationId)
            {
                groupEntered.TrySetResult();
                return groupResult.Task;
            }
            if(prepared.Intent.OperationId==quantity.Intent.OperationId)
            {
                quantityEntered.TrySetResult();
                return quantityResult.Task;
            }
            return Task.FromResult(Confirm(prepared.Intent));
        }));
        Task<ContractCellSaveQueue.Receipt> Enqueue(SqlPurchasePriceKeyCommand command)=>
            queue.EnqueueScoped(SqlWriteExecutor.Prepare(command.Intent,command),gate.Reserve());
        var first=Enqueue(group);
        try
        {
            await groupEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(first.IsCompleted);
            Assert.False(proof.CanFollowConfirmedMemberQuantity(identity,key,cells,null,member));
            Assert.Null(proof.ComposeConfirmedMemberQuantity(identity,key,cells,null,quantity));
            Assert.Equal(new[]{group.Intent.OperationId},calls);
            groupResult.SetResult(state==SqlWriteExecutionState.ConfirmedApplied?Confirm(group.Intent):new(state));
            var acknowledged=await first.WaitAsync(TimeSpan.FromSeconds(5));
            var tail=proof.ComposeConfirmedMemberQuantity(identity,key,cells,acknowledged.ScopedResult,quantity);
            if(state!=SqlWriteExecutionState.ConfirmedApplied)
            {
                Assert.False(acknowledged.Saved);
                Assert.Equal(state==SqlWriteExecutionState.Unconfirmed,acknowledged.UnknownCommit);
                Assert.False(proof.CanFollowConfirmedMemberQuantity(identity,key,cells,acknowledged.ScopedResult,member));
                Assert.Null(tail);
                Assert.Equal(new[]{group.Intent.OperationId},calls);
                return;
            }

            Assert.True(acknowledged.Saved);
            Assert.NotNull(tail);
            Assert.True(proof.CanFollowConfirmedMemberQuantity(identity,key,cells,acknowledged.ScopedResult,member));
            Assert.Equal(group.Intent.OperationId,acknowledged.ScopedResult!.Receipt!.OperationId);
            var second=Enqueue(quantity);
            await quantityEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // No subsequent reservation can dispatch while the exact member quantity is held.
            var later=Enqueue(third);
            Assert.False(second.IsCompleted);
            Assert.False(later.IsCompleted);
            Assert.Equal(new[]{group.Intent.OperationId,quantity.Intent.OperationId},calls);
            quantityResult.SetResult(Confirm(quantity.Intent));
            var secondAck=await second.WaitAsync(TimeSpan.FromSeconds(5));
            var thirdAck=await later.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(secondAck.Saved);
            Assert.True(thirdAck.Saved);
            Assert.Equal(new[]{group.Intent.OperationId,quantity.Intent.OperationId,third.Intent.OperationId},calls);

            var after=new Dictionary<(long,string),SqlScopedNumericCell>(cells);
            foreach(var change in acknowledged.ScopedResult.Receipt.Changes.Where(c=>c.Target.Field=="price"))
                after[(change.Target.Id,"price")]=Cell(change.Target.Id,Sale,(double)change.After.Value!);
            after[(member,"qty")]=tail!.After;
            Assert.True(group.MatchesOwnedReadback(acknowledged.ScopedResult.Receipt,after));
            Assert.True(quantity.MatchesOwnedReadback(secondAck.ScopedResult!.Receipt!,after));
            Assert.True(tail.Matches(after));
            Assert.Equal(8m,tail.Quantity);Assert.Equal(16.12m,tail.Amount);
            var inverse=quantity.CreateInverse(session,secondAck.ScopedResult!,Guid.NewGuid());
            Assert.Single(inverse.Intent.Changes.Where(c=>c.Target.Field=="qty"));
            Assert.DoesNotContain(group.CreateInverse(session,acknowledged.ScopedResult,Guid.NewGuid()).Intent.Changes,c=>c.Target.Field=="qty");
            Assert.Throws<InvalidOperationException>(()=>quantity.CreateInverse(Guid.NewGuid(),secondAck.ScopedResult!,Guid.NewGuid()));
        }
        finally
        {
            groupResult.TrySetResult(new(SqlWriteExecutionState.Unconfirmed));
            quantityResult.TrySetResult(new(SqlWriteExecutionState.Unconfirmed));
            await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void TerminalVerificationAndViewportAreTheExistingOwnedPaths()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(dir.FullName,"src","GmcSmeta.Core","Db")))
            dir = dir.Parent ?? throw new DirectoryNotFoundException();
        var physical = File.ReadAllText(Path.Combine(dir.FullName,"src","GmcSmeta.Core","Db","SqlPurchasePriceWriteSql.cs"));
        Assert.Contains("!terminalGroup.PositionIds.SequenceEqual(edits.Select(e => e.Original.PositionId))",physical);
        // Prepared SALE remains on the plain-root postimage; the physical
        // read now shares this branch with other independently admitted routes.
        Assert.Contains("var preparedSaleGroup = preparedGroupMoney && field == SqlPositionNumericField.SalePrice;",physical);
        var postimage = physical[physical.IndexOf("var finalReadStart = sql.Length;",StringComparison.Ordinal)..
            physical.IndexOf("var verifyTerminalGroup =",StringComparison.Ordinal)];
        Assert.Contains("else if (preparedPurchaseGroup || preparedSaleGroup || summarySaleGroup || directEstimateRoot || clipboardPrice || materialsPriceClear && terminalGroup is null)",postimage);
        Assert.Contains("sql.Append(\" WHERE 1=1 \").Append(SqlPlainPositionRead.PlainOwnedRootReceiptEligibility)",postimage);
        Assert.Contains("var requireUnsigned = SqlPositionNumericPolicy.RequiresUnsigned(field)",postimage);
        Assert.Contains("requireUnsigned, edits[0].Original.Identity.Schema32Fixture",postimage);
        Assert.Contains("!intent.Expectations.Contains(terminalGroup.Evidence)",physical);
        Assert.Contains("terminalGroup is not { Mode: SqlCostGroupMode.EstimateSame, IsOwnedEstimateColor: false }",physical);
        Assert.Contains("edits.Any(e => e.Original.Identity is not { Schema32Fixture: true, ParentId: null, ComponentNumeric: false })",physical);
        Assert.Contains("if (preparedGroupMoney && (!directFormulaJournalProof || !recordTerminalGroup",physical);
        var terminal = physical[physical.IndexOf("SqlWriteReceiptStore.Record(",StringComparison.Ordinal)..];
        Assert.Contains("replay + finalRead + terminalGroup!.BindCurrent(cmd)",terminal);
        Assert.Contains("Actual(reader, verifyGroup: true)",terminal);
        var app = Path.Combine(dir.FullName,"src","GmcSmeta.App");
        var paint = File.ReadAllText(Path.Combine(app,"EstimateView.PricePreview.cs"));
        paint = paint[paint.IndexOf("private Action<PendingCellOutcome> BeginPreparedGroupPricePreview",StringComparison.Ordinal)..
            paint.IndexOf("private Task SubmitScopedGroupedPriceAsync",StringComparison.Ordinal)];
        Assert.Contains("GridViewportOffsets.RealizedRows(EstimateGrid)",paint);
        Assert.Contains("EstimateGrid.UnloadingRow -= Unloading",paint);
        Assert.Contains("ReferenceEquals(own,item)",paint);
        Assert.DoesNotContain("EstimateGrid.Items.OfType",paint);
        Assert.DoesNotContain("foreach (var row in _rows)",paint);
    }

    [Fact]
    public void WrongHeaderQuantityOwnerHiddenFormulaChildAndOversizeStayOnTheExclusiveRoute()
    {
        var group = Group(9); var ids = group.PositionIds.ToArray(); var roots = ids.Select(Root).ToArray();
        var cells = ids.ToDictionary(id => (id,"qty"),id => Cell(id,Qty,0.5));
        foreach(var id in ids)cells[(id,"price")]=Cell(id,Sale,2);
        var doc = Document(9,false);
        bool Allowed(SqlPurchasePriceKeyCommand command, IEnumerable<Row> members, decimal header = 9, EstimateDocument? view = null) =>
            SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromMoney(command,Snapshot(members),key,view ?? doc,header,cells) is not null;
        Assert.False(Allowed(group,roots,header:8.99m));
        Assert.False(Allowed(group,roots,view:doc with { Locked = true }));
        Assert.False(Allowed(group,roots,view:doc with { MoneyFromStages = true }));
        Assert.False(Allowed(group,roots,view:doc with { ContractId = 8 }));
        Assert.False(Allowed(group,roots.Append(Root(10))));
        Assert.False(Allowed(group,roots.Append(Root(100) with { Parent = 9 })));
        Assert.False(Allowed(group,roots[..^1].Append(roots[^1] with { Quantity = V(0.50000001) })));
        Assert.False(Allowed(group,roots[..^1].Append(roots[^1] with { Formulas = V("{\"qty\":\"=1/2\"}") })));
        cells[(9,"price")]=Cell(9,Sale,2.00000001d); // same displayed price, not the command's native original
        Assert.False(Allowed(group,roots));
        cells[(9,"price")]=Cell(9,Sale,2d);
        Assert.False(Allowed(Group(9,lastFormula:"\"=2+5\""),roots));
        Assert.False(Allowed(Group(9,lastInput:"2.01"),roots));
        var over = Group(SqlPurchasePriceWriteCommand.MaxPositions+1);
        Assert.False(Allowed(over,over.PositionIds.Select(Root)));
        cells[(9,"qty")] = Cell(9,Qty,0.5,"\"=1/2\"");
        Assert.False(Allowed(group,roots));
        cells.Remove((9,"qty"));
        Assert.False(Allowed(group,roots));
    }
}
