using System.Data;
using System.Globalization;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class BoundedEstimateSaleGroupTests
{
    private readonly Guid session = Guid.NewGuid(), epoch = Guid.NewGuid();
    private readonly string nonce = Guid.NewGuid().ToString("N");
    private const SqlPositionNumericField Sale = SqlPositionNumericField.SalePrice, Qty = SqlPositionNumericField.Quantity;

    private SqlScopedNumericCell Cell(long id, SqlPositionNumericField field, double value, string? formula = null)
    {
        using var rows = new DataTable();
        Type[] schema = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string)];
        for (var i = 0; i < schema.Length; i++) rows.Columns.Add($"c{i}",schema[i]);
        rows.Rows.Add(epoch, 3L, 2L, id < 100 ? "Труба" : "Кран", "шт", DBNull.Value, "", "КП", "Раздел", "");
        using var reader = rows.CreateDataReader();
        reader.Read();
        return new(new(reader,5,id,schema32Fixture: true),field,SqlWriteValue.From(value),SqlWriteValue.From(formula));
    }

    private SqlPurchasePriceKeyCommand Group(int count, string input = "2.00999951", string? lastFormula = null)
    {
        var originals = Enumerable.Range(1,count).Select(id => Cell(id,Sale,2,id == count ? lastFormula : null)).ToArray();
        var group = SqlCostGroupOriginal.FromOwnedEstimate(originals,EstimateGroups.Key("Труба","шт"));
        return SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,originals,Guid.NewGuid(),session,
            originals.ToDictionary(x => x.PositionId, _ => input),Guid.NewGuid(),group,
            requireInEstimate: true,formulaCreationFromEstimateEditor: true);
    }

    private static SqlWriteReceipt Receipt(SqlWriteIntent intent) => new(intent,
        intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));

    private static EstimateRow Row(int id) => new(RowKind.Position,1,id,id,false,"","Труба","шт",
        0.5m,2m,1m,null,false,"") { SystemId = 3 };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FullMemberAmountsAndSectionTotalsUseTheSameReadDecimalsButDifferentRoundingRules(bool roundRows)
    {
        var group = Group(2);
        Assert.True(group.TryGetInteractiveEstimatePrice(Sale,out var price));
        Assert.False(group.TryGetInteractiveEstimatePurchase(out _));
        Assert.Equal(2.01m,price);
        long[] ids = [1,2];
        EstimateRow[] members = [Row(1),Row(2)];
        Assert.Equal(2.02m,EstimateGroups.PreviewPreparedPriceAmount(members,ids,2m,group.Intent.Changes));
        Assert.Null(EstimateGroups.PreviewPreparedPriceAmount([members[0],members[0]],ids,2m,group.Intent.Changes));
        Assert.Null(EstimateGroups.PreviewPreparedPriceAmount(members,ids,2.01m,group.Intent.Changes));
        var section = new EstimateRow(RowKind.System,0,0,0,false,"1","Раздел","",0m,0m,2m,null,false,"") { SystemId = 3 };
        var doc = new EstimateDocument(5,"","","","","",0m,false,false,"",1,2,[section,..members],members,
            new ContractTotals(5,"kp","",0m,2m,0m,2m,2m,0m,2)) { RoundRows = roundRows, SmrMode = "sum" };
        var source = EstimateDeletePreview.Calculate(doc,doc.Rows,roundRows);
        var edits = ids.Select(id => new EstimateEditPreview.Edit((int)id,"price",price.ToString(CultureInfo.InvariantCulture))).ToArray();
        var after = Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,edits));
        Assert.Equal(2.02m,after.PositionsInOrder.Sum(x => x.Amount));
        Assert.Equal(roundRows ? 2.02m : 2.01m,after.Rows[0].Amount);
        Assert.Equal(2m,source.Rows[0].Amount);
    }

    [Fact]
    public void ReconcileEveryNativeQuantityAndPriceThenUndoOnlyTheGroupNotTheFollowingNote()
    {
        var group = Group(8);
        var quantities = group.PositionIds.Select(id => Cell(id,Qty,0.5)).ToArray();
        var read = quantities.ToDictionary(q => (q.PositionId,"qty"));
        Assert.True(group.MatchesSaleGroupQuantities(quantities,read));
        read[(8,"qty")] = Cell(8,Qty,0.50000001); // does not change the displayed decimal
        Assert.False(group.MatchesSaleGroupQuantities(quantities,read));
        read[(8,"qty")] = Cell(8,Qty,0.5,"\"=1/2\"");
        Assert.False(group.MatchesSaleGroupQuantities(quantities,read));
        read.Remove((8,"qty"));
        Assert.False(group.MatchesSaleGroupQuantities(quantities,read));
        Assert.False(group.MatchesSaleGroupQuantities(quantities[..^1],read));

        var sold = Receipt(group.Intent);
        var note = SqlSchema32NoteCommand.Create(nonce,Cell(101,Qty,1).Identity,Guid.NewGuid(),session,"Проверено");
        var annotated = Receipt(note.Intent);
        SqlWriteNotification Event(SqlWriteReceipt r, int v) => SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,session,epoch,r.RequestFingerprint,v);
        var page = new SqlWriteFeedPage(new(epoch,12,1,7),[Event(sold,11),Event(annotated,12)]);
        Assert.True(page.ProvesCellWrites(new(epoch,10,1,7),[sold,annotated]));
        Assert.False(page.ProvesCellWrites(new(epoch,10,1,7),[sold]));
        var priceRows = sold.Changes.Where(c => c.Target.Field == "price")
            .ToDictionary(c => (c.Target.Id,c.Target.Field), c => Cell(c.Target.Id,Sale,(double)c.After.Value!));
        Assert.True(group.MatchesOwnedReadback(sold,priceRows));
        priceRows[(8,"price")] = Cell(8,Sale,2.01);
        Assert.False(group.MatchesOwnedReadback(sold,priceRows));
        var inverse = group.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,sold),Guid.NewGuid());
        Assert.Equal(group.Intent.AtomicGroupId,inverse.Intent.AtomicGroupId);
        Assert.All(inverse.Intent.Changes,c => Assert.True(c.Target.Id is >= 1 and <= 8 && c.Target.Field is "price" or "formula_price"));
        Assert.All(inverse.Intent.Changes.Where(c => c.Target.Field == "price"),c => Assert.Equal(2d,c.Desired.Value));
        Assert.Throws<InvalidOperationException>(() => group.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Assert.False(group.MatchesOwnedGroupComposition(group.PositionIds.Append(90)));
    }

    [Fact]
    public void LargerAndFormulaGroupsNeverAcquireTheBoundedSaleRoute()
    {
        Assert.False(Group(9).TryGetInteractiveEstimatePrice(Sale,out _));
        Assert.False(Group(8,"=2+5").TryGetInteractiveEstimatePrice(Sale,out _));
        Assert.False(Group(8,lastFormula:"\"=1+1\"").TryGetInteractiveEstimatePrice(Sale,out _));
        var other = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,Cell(101,Qty,1),Guid.NewGuid(),session,
            "3",requireInEstimate: true,formulaCreationFromEstimateEditor: true);
        Assert.False(Group(2).AllowsIndependentEstimateNumber(other)); // sale group admits only an outside note
    }
}
