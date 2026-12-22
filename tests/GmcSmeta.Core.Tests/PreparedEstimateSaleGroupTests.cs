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
    private SqlScopedNumericCell Cell(long id, SqlPositionNumericField field, double? value, string? formula = null)
    {
        using var table = new DataTable();
        Type[] schema = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string)];
        for (var i = 0; i < schema.Length; i++) table.Columns.Add($"c{i}",schema[i]);
        table.Rows.Add(epoch,3L,2L,Name(id),"шт",DBNull.Value,"","КП","Раздел","");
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
        foreach (var id in ids) cells[(id,"price")] = Cell(id,Sale,2);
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

    [Fact]
    public void TerminalVerificationAndViewportAreTheExistingOwnedPaths()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(dir.FullName,"src","GmcSmeta.Core","Db")))
            dir = dir.Parent ?? throw new DirectoryNotFoundException();
        var physical = File.ReadAllText(Path.Combine(dir.FullName,"src","GmcSmeta.Core","Db","SqlPurchasePriceWriteSql.cs"));
        Assert.Contains("!terminalGroup.PositionIds.SequenceEqual(edits.Select(e => e.Original.PositionId))",physical);
        Assert.Contains("preparedGroupMoney ? SqlPlainPositionRead.PlainOwnedRootReceiptEligibility",physical);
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
