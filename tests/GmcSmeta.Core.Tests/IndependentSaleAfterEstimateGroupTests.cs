using System.Data;
using System.Globalization;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class IndependentSaleAfterEstimateGroupTests
{
    private readonly Guid session = Guid.NewGuid(), epoch = Guid.NewGuid();
    private readonly string nonce = Guid.NewGuid().ToString("N");
    private const SqlPositionNumericField Sale = SqlPositionNumericField.SalePrice, Qty = SqlPositionNumericField.Quantity;

    private SqlScopedNumericCell Cell(long id, SqlPositionNumericField field, double value,
        string? formula = null, string? name = null)
    {
        using var rows = new DataTable();
        Type[] schema = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string)];
        for (var i = 0; i < schema.Length; i++) rows.Columns.Add($"c{i}",schema[i]);
        rows.Rows.Add(epoch,3L,2L,name ?? (id <= 3 ? "Труба" : "Кран"),"шт",DBNull.Value,"","КП","Раздел","");
        using var reader = rows.CreateDataReader();
        reader.Read();
        return new(new(reader,5,id,schema32Fixture: true),field,SqlWriteValue.From(value),SqlWriteValue.From(formula));
    }

    private SqlPurchasePriceKeyCommand Group()
    {
        var originals = new[] { Cell(1,Sale,2),Cell(2,Sale,2),Cell(3,Sale,2) };
        var membership = SqlCostGroupOriginal.FromOwnedEstimate(originals,EstimateGroups.Key("Труба","шт"));
        return SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,originals,Guid.NewGuid(),session,
            originals.ToDictionary(x => x.PositionId,_ => "2.00999951"),Guid.NewGuid(),membership,
            requireInEstimate: true,formulaCreationFromEstimateEditor: true);
    }

    private SqlPurchasePriceKeyCommand Leaf(SqlScopedNumericCell cell, string input = "4.00999951",Guid? owner = null) =>
        SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,cell,Guid.NewGuid(),owner ?? session,input,
            requireInEstimate: true,formulaCreationFromEstimateEditor: true);

    private static SqlWriteExecutionResult Confirm(SqlWriteIntent intent) => new(SqlWriteExecutionState.ConfirmedApplied,
        new(intent,intent.Changes.Select(w => new SqlWriteAppliedChange(w.Target,w.Expected,w.Desired))));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FullGroupAndSeparateLeafComposeTheirDecimalsAndRetainSeparateExactReceipts(bool roundRows)
    {
        var group = Group();
        var original = Cell(40,Sale,3);
        var leaf = Leaf(original);
        var frozen = group.PositionIds.Select(id => Cell(id,Qty,0.5)).ToArray();
        var qty = Cell(40,Qty,0.5);
        var cells = frozen.Append(qty).ToDictionary(q => (q.PositionId,"qty"));
        cells[(40,"price")] = original;
        Assert.True(group.TryComposeIndependentEstimateSale(leaf,frozen,qty,cells,out var price));
        Assert.Equal(4.01m,price);
        Assert.True(group.TryGetInteractiveEstimatePrice(Sale,out var groupPrice));
        var section = new EstimateRow(RowKind.System,0,0,0,false,"1","Раздел","",0m,0m,0m,null,false,"") { SystemId = 3 };
        var positions = group.PositionIds.Append(40L).Select(id =>
            new EstimateRow(RowKind.Position,1,(int)id,(int)id,false,"",id == 40 ? "Кран" : "Труба","шт",
                0.5m,id == 40 ? 3m : 2m,id == 40 ? 1.5m : 1m,null,false,"") { SystemId = 3 }).ToArray();
        var doc = new EstimateDocument(5,"","","","","",0m,false,false,"",1,4,[section,..positions],positions,
            new ContractTotals(5,"kp","",0m,4.5m,0m,4.5m,4.5m,0m,4)) { RoundRows = roundRows, SmrMode = "sum" };
        var source = EstimateDeletePreview.Calculate(doc,doc.Rows,roundRows);
        var edits = group.PositionIds.Select(id => new EstimateEditPreview.Edit((int)id,"price",groupPrice.ToString(CultureInfo.InvariantCulture)))
            .Append(new(40,"price",price.ToString(CultureInfo.InvariantCulture))).ToArray();
        var preview = Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,edits));
        Assert.Equal(3.03m,preview.PositionsInOrder.Where(p => p.Id != 40).Sum(p => p.Amount));
        Assert.Equal(2.01m,preview.PositionsInOrder.Single(p => p.Id == 40).Amount);
        Assert.Equal(roundRows ? 5.04m : 5.02m,preview.Rows[0].Amount);

        var first = Confirm(group.Intent);
        var second = Confirm(leaf.Intent);
        SqlWriteNotification Event(SqlWriteReceipt r, int v) => SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,session,epoch,r.RequestFingerprint,v);
        var page = new SqlWriteFeedPage(new(epoch,22,1,7),[Event(first.Receipt!,21),Event(second.Receipt!,22)]);
        Assert.True(page.ProvesCellWrites(new(epoch,20,1,7),[first.Receipt!,second.Receipt!]));
        Assert.False(page.ProvesCellWrites(new(epoch,20,1,7),[first.Receipt!]));
        foreach (var w in first.Receipt!.Changes.Concat(second.Receipt!.Changes).Where(c => c.Target.Field == "price"))
            cells[(w.Target.Id,"price")] = Cell(w.Target.Id,Sale,(double)w.After.Value!);
        Assert.True(group.MatchesOwnedReadback(first.Receipt,cells));
        Assert.True(leaf.MatchesOwnedReadback(second.Receipt,cells));
        Assert.True(leaf.MatchesDirectSaleQuantity(qty,cells));
        cells[(40,"qty")] = Cell(40,Qty,0.50000001);
        Assert.True(group.MatchesSaleGroupQuantities(frozen,cells));
        Assert.False(leaf.MatchesDirectSaleQuantity(qty,cells)); // same visible amount is not exact readback
        cells[(40,"price")] = Cell(40,Sale,4.01);
        Assert.False(leaf.MatchesOwnedReadback(second.Receipt,cells));
        var undo = leaf.CreateInverse(session,second,Guid.NewGuid());
        Assert.Null(undo.Intent.AtomicGroupId);
        Assert.All(undo.Intent.Changes,c => Assert.Equal(40L,c.Target.Id));
        Assert.Equal(3d,undo.Intent.Changes.Single(c => c.Target.Field == "price").Desired.Value);
        Assert.DoesNotContain(group.CreateInverse(session,first,Guid.NewGuid()).Intent.Changes,c => c.Target.Id == 40);
        Assert.Throws<InvalidOperationException>(() => leaf.CreateInverse(session,first,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => leaf.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }

    [Fact]
    public void RejectsSharedMembershipHiddenMatchFormulaWrongBasisOwnerOrIncompleteQuantities()
    {
        var group = Group();
        var frozen = group.PositionIds.Select(id => Cell(id,Qty,0.5)).ToArray();
        var qty = Cell(40,Qty,0.5);
        var cells = frozen.Append(qty).ToDictionary(q => (q.PositionId,"qty"));
        var original = Cell(40,Sale,3);
        cells[(40,"price")] = original;
        bool Allows(SqlPurchasePriceKeyCommand leaf, SqlScopedNumericCell? q = null) =>
            group.TryComposeIndependentEstimateSale(leaf,frozen,q ?? qty,cells,out _);
        Assert.False(Allows(Leaf(Cell(3,Sale,2)),frozen[2]));
        Assert.False(Allows(Leaf(original,"=2+2")));
        Assert.False(Allows(Leaf(Cell(40,Sale,3,"\"=1+2\""))));
        Assert.False(Allows(Leaf(original,owner:Guid.NewGuid())));
        Assert.False(Allows(Leaf(Cell(40,Qty,0.5))));
        Assert.False(Allows(Leaf(Cell(40,Sale,3.00000001))));
        var hidden = Cell(50,Sale,3,name:"Труба");
        var hiddenQty = Cell(50,Qty,0.5,name:"Труба");
        cells[(50,"price")] = hidden; cells[(50,"qty")] = hiddenQty;
        Assert.False(Allows(Leaf(hidden),hiddenQty)); // different ID but part of the same normalized selector
        cells.Remove((2,"qty"));
        Assert.False(Allows(Leaf(original)));
    }
}
