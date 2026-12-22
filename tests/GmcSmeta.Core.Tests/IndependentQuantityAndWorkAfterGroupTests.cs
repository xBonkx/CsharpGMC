using System.Data;
using System.Globalization;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class IndependentQuantityAndWorkAfterGroupTests
{
    private readonly Guid session = Guid.NewGuid(),epoch = Guid.NewGuid();
    private readonly string nonce = Guid.NewGuid().ToString("N");
    private const SqlPositionNumericField Qty = SqlPositionNumericField.Quantity, Sale = SqlPositionNumericField.SalePrice,
        Work = SqlPositionNumericField.WorkPrice, Manual = SqlPositionNumericField.ManualArea;

    private SqlScopedNumericCell Cell(long id,SqlPositionNumericField field,double? value,string unit = "шт",string? formula = null)
    {
        using var rows = new DataTable();
        Type[] schema = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string)];
        for (var i = 0; i < schema.Length; i++) rows.Columns.Add($"c{i}",schema[i]);
        rows.Rows.Add(epoch,3L,2L,id <= 2 ? "Группа" : "Позиция " + id,unit,DBNull.Value,"","КП","Раздел","");
        using var reader = rows.CreateDataReader();
        reader.Read();
        return new(new(reader,5,id,schema32Fixture: true),field,SqlWriteValue.From(value),SqlWriteValue.From(formula));
    }

    private SqlPurchasePriceKeyCommand Group()
    {
        var originals = new[] { Cell(1,Sale,2),Cell(2,Sale,2) };
        return SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,originals,Guid.NewGuid(),session,
            originals.ToDictionary(x => x.PositionId,_ => "2.00999951"),Guid.NewGuid(),
            SqlCostGroupOriginal.FromOwnedEstimate(originals,EstimateGroups.Key("Группа","шт")),
            requireInEstimate: true,formulaCreationFromEstimateEditor: true);
    }

    private SqlPurchasePriceKeyCommand Edit(SqlScopedNumericCell original,string input) =>
        SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,original,Guid.NewGuid(),session,input,
            requireInEstimate: true,formulaCreationFromEstimateEditor: true);

    private Dictionary<(long,string),SqlScopedNumericCell> Inputs(string unit = "шт") =>
        new SqlScopedNumericCell[] { Cell(1,Qty,0.5),Cell(2,Qty,0.5),
            Cell(10,Qty,0.5,unit),Cell(10,Sale,3.002,unit),Cell(10,Work,2,unit),Cell(10,Manual,null,unit),
            Cell(20,Qty,0.25),Cell(20,Work,null) }.ToDictionary(c => (c.PositionId,SqlPositionNumericPolicy.Column(c.Field)));

    private static SqlWriteExecutionResult Confirm(SqlWriteIntent intent) => new(SqlWriteExecutionState.ConfirmedApplied,
        new(intent,intent.Changes.Select(w => new SqlWriteAppliedChange(w.Target,w.Expected,w.Desired))));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneOrderedSeriesProjectsAllRootsAndRetainsThreeSeparateHistories(bool roundRows)
    {
        var cells = Inputs();
        var group = Group();
        var amounts = group.PositionIds.Select(id => cells[(id,"qty")]).ToArray();
        var quantity = Edit(cells[(10,"qty")],"4.00000049");
        var work = Edit(cells[(20,"work_price")],"7.00999951");
        Assert.True(group.TryComposeIndependentEstimateNumber(quantity,amounts,cells,out var qtyProof,out var qtyValue));
        Assert.True(group.TryComposeIndependentEstimateNumber(work,amounts,cells,out var workProof,out var workValue));
        Assert.True(group.TryGetInteractiveEstimatePrice(Sale,out var price));
        Assert.Equal(4m,qtyValue);
        Assert.Equal(7.01m,workValue);
        var section = new EstimateRow(RowKind.System,0,0,0,false,"1","Раздел","",0m,0m,0m,null,false,"") { SystemId = 3 };
        EstimateRow Row(int id,decimal q,decimal p,decimal? w = null) =>
            new(RowKind.Position,1,id,id,false,"",id <= 2 ? "Группа" : "Позиция " + id,"шт",q,p,Money.Amount(q,p),null,false,"")
                { SystemId = 3, WorkPrice = w };
        EstimateRow[] rows = [Row(1,0.5m,2),Row(2,0.5m,2),Row(10,0.5m,3.002m,2),Row(20,0.25m,1)];
        var doc = new EstimateDocument(5,"","","","","",0m,false,false,"",1,4,[section,..rows],rows,
            new ContractTotals(5,"kp","",0m,0m,0m,0m,0m,0m,4)) { RoundRows = roundRows, SmrMode = "pos" };
        var source = EstimateDeletePreview.Calculate(doc,doc.Rows,roundRows);
        string Text(decimal v) => v.ToString(CultureInfo.InvariantCulture);
        var edits = group.PositionIds.Select(id => new EstimateEditPreview.Edit((int)id,"price",Text(price)))
            .Append(new(10,"qty",Text(qtyValue))).Append(new(20,"work_price",Text(workValue))).ToArray();
        var after = Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,edits));
        Assert.Equal(12.01m,after.PositionsInOrder.Single(p => p.Id == 10).Amount);
        Assert.Equal(roundRows ? 14.28m : 14.268m,after.Rows[0].Amount);
        Assert.Equal(9.75m,after.Totals.Smr);

        var results = new[] { group,quantity,work }.Select(c => Confirm(c.Intent)).ToArray();
        var receipts = results.Select(r => r.Receipt!).ToArray();
        var notifications = receipts.Select((r,index) => SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(r,epoch),
            r.OperationId,session,epoch,r.RequestFingerprint,21 + index));
        var page = new SqlWriteFeedPage(new(epoch,23,1,7),notifications);
        Assert.True(page.ProvesCellWrites(new(epoch,20,1,7),receipts));
        Assert.False(page.ProvesCellWrites(new(epoch,20,1,7),receipts[..2]));
        foreach (var c in receipts.SelectMany(r => r.Changes).Where(c => !c.Target.Field.StartsWith("formula_")))
        {
            var field = c.Target.Field switch { "price" => Sale, "qty" => Qty, _ => Work };
            cells[(c.Target.Id,c.Target.Field)] = Cell(c.Target.Id,field,(double)c.After.Value!);
        }
        Assert.True(group.MatchesOwnedReadback(receipts[0],cells));
        Assert.True(quantity.MatchesOwnedReadback(receipts[1],cells));
        Assert.True(work.MatchesOwnedReadback(receipts[2],cells));
        Assert.True(qtyProof.Matches(cells));
        Assert.True(workProof.Matches(cells));
        cells[(10,"price")] = Cell(10,Sale,3.00200001);
        cells[(20,"qty")] = Cell(20,Qty,0.25000001);
        Assert.False(qtyProof.Matches(cells)); // both still render identically
        Assert.False(workProof.Matches(cells));
        var undoQty = quantity.CreateInverse(session,results[1],Guid.NewGuid());
        var undoWork = work.CreateInverse(session,results[2],Guid.NewGuid());
        Assert.All(undoQty.Intent.Changes,c => Assert.Equal(10L,c.Target.Id));
        Assert.All(undoWork.Intent.Changes,c => Assert.Equal(20L,c.Target.Id));
        Assert.Equal(0.5d,undoQty.Intent.Changes.Single(c => c.Target.Field == "qty").Desired.Value);
        Assert.Null(undoWork.Intent.Changes.Single(c => c.Target.Field == "work_price").Desired.Value);
        Assert.Throws<InvalidOperationException>(() => quantity.CreateInverse(session,results[0],Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => work.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }

    [Fact]
    public void RejectsAutomaticManualOrMissingAreaFormulaAndStaleUnchangedWork()
    {
        var group = Group();
        bool Allowed(Dictionary<(long,string),SqlScopedNumericCell> current) => group.TryComposeIndependentEstimateNumber(
            Edit(current[(10,"qty")],"4"),group.PositionIds.Select(id => current[(id,"qty")]).ToArray(),current,out _,out _);
        Assert.False(Allowed(Inputs("м²")));
        var cells = Inputs();
        cells[(10,"area_manual")] = Cell(10,Manual,0);
        Assert.False(Allowed(cells));
        cells.Remove((10,"area_manual"));
        Assert.False(Allowed(cells));
        cells = Inputs(); cells[(10,"work_price")] = Cell(10,Work,2,formula:"\"=1+1\"");
        Assert.False(Allowed(cells));
        cells = Inputs();
        Assert.True(group.TryComposeIndependentEstimateNumber(Edit(cells[(10,"qty")],"0"),
            group.PositionIds.Select(id => cells[(id,"qty")]).ToArray(),cells,out var proof,out _));
        cells[(10,"area_manual")] = Cell(10,Manual,2.25);
        Assert.False(proof.Matches(cells));
    }
}
