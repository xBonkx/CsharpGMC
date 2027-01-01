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
        var repeated = Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,[
            new(10,"price","100000"),new(10,"qty","4.000000499"),new(10,"qty","4.000000501")]));
        var final = repeated.PositionsInOrder.Single(p => p.Id == 10);
        Assert.Equal(4.000001m,final.Qty);  // same six decimals as EstimateReader and Totals
        Assert.Equal(400000.10m, final.Amount);
        Assert.Equal(0.5m,source.PositionsInOrder.Single(p => p.Id == 10).Qty);
        var repeatedPrice = Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,[
            new(10,"qty","100000"), new(10,"price","2.000000499"), new(10,"price","2.000000501")]));
        var saleRow = repeatedPrice.PositionsInOrder.Single(p => p.Id == 10);
        Assert.Equal(2.000001m,saleRow.Price);
        Assert.Equal(200000.10m,saleRow.Amount);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreparedNativeCommandsDriveTheGroupAndDirectMoneyWithoutReparsing(bool roundRows)
    {
        var section=new EstimateRow(RowKind.System,0,0,0,false,"1","Раздел","",0m,0m,0m,null,false,""){SystemId=3};
        EstimateRow Row(int id,decimal q,decimal price,double nativePrice)=>
            new EstimateRow(RowKind.Position,1,id,id,false,"",id<=2?"Группа":"Позиция "+id,"шт",q,price,Money.Amount(q,price),null,false,"")
                {SystemId=3}.CaptureNativeSaleInputs(Totals.NativeClientValues.Read((double)q,nativePrice,null));
        EstimateDocument Source(double lastPrice=3.002,double groupPrice=2d)
        {
            EstimateRow[] rows=[Row(1,0.5m,2m,groupPrice),Row(2,0.5m,2m,2d),Row(10,0.5m,3.002m,lastPrice)];
            var doc=new EstimateDocument(5,"","","","","",0m,false,false,"",1,3,[section,..rows],rows,
                new ContractTotals(5,"kp","",0m,0m,0m,0m,0m,0m,3)){RoundRows=roundRows,SmrMode="pos"};
            return EstimateDeletePreview.Calculate(doc,doc.Rows,roundRows);
        }
        var source=Source(); var group=Group();
        var qty=Edit(Cell(10,Qty,0.5),"4.000000499");
        var first=Assert.IsType<EstimateEditPreview.Edit>(qty.PreparedEstimatePreviewEdit(10,"qty","NOT A NUMBER"));
        var native=Assert.IsType<double>(first.PreparedNumber!.Change.Desired.Value);
        var secondCommand=Edit(Cell(10,Qty,native),"4.000000501");
        var second=Assert.IsType<EstimateEditPreview.Edit>(secondCommand.PreparedEstimatePreviewEdit(10,"qty","NOT A NUMBER"));
        var sale=Edit(Cell(10,Sale,3.002),"100000");
        var price=Assert.IsType<EstimateEditPreview.Edit>(sale.PreparedEstimatePreviewEdit(10,"price","NOT A NUMBER"));
        var groupEdits=Assert.IsType<EstimateEditPreview.Edit[]>(group.PreparedEstimatePreviewEdits("price","NOT A NUMBER"));
        var projected=Assert.IsType<EstimateDocument>(EstimateEditPreview.TryCreate(source,[..groupEdits,first,price,second]));
        var row=projected.PositionsInOrder.Single(r=>r.Id==10);
        Assert.Equal(4.000001m,row.Qty); Assert.Equal(400000.10m,row.Amount);
        Assert.Null(row.NativeReadValues); // projection cannot become a SQL original
        Assert.Equal(2.02m,projected.PositionsInOrder.Where(r=>r.Id<=2).Sum(r=>r.Amount));
        Assert.Null(EstimateEditPreview.TryCreate(source,[second]));
        Assert.Null(EstimateEditPreview.TryCreate(Source(Math.BitIncrement(3.002)),[first,price]));
        Assert.Null(EstimateEditPreview.TryCreate(Source(groupPrice:Math.BitIncrement(2d)),groupEdits));
        var stale=Edit(Cell(10,Qty,Math.BitIncrement(native)),"5");
        Assert.Null(EstimateEditPreview.TryCreate(source,[first,stale.PreparedEstimatePreviewEdit(10,"qty","5")!]));
        var receipt=Confirm(qty.Intent);
        var undo=qty.CreateInverse(session,receipt,Guid.NewGuid());
        Assert.Equal(0.5d,undo.Intent.Changes.Single(c=>c.Target.Field=="qty").Desired.Value);
        Assert.Equal(first.PreparedNumber.Change.Desired,undo.Intent.Changes.Single(c=>c.Target.Field=="qty").Expected);
        Assert.Throws<InvalidOperationException>(()=>qty.CreateInverse(session,Confirm(sale.Intent),Guid.NewGuid()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SameOutsideRootUsesAllAndOnlyItsDistinctLiteralPostimages(bool quantityFirst)
    {
        var group = Group();
        var cells = Inputs();
        var amounts = group.PositionIds.Select(id => cells[(id,"qty")]).ToArray();
        var qty = Edit(cells[(10,"qty")],"4.00000049");
        var sale = Edit(cells[(10,"price")],"2.00999951");
        var work = Edit(cells[(10,"work_price")],"7.00999951");
        var ordered = quantityFirst ? new[] { qty,sale,work } : new[] { work,sale,qty };
        var series = new Dictionary<(long,SqlPositionNumericField),SqlPurchasePriceKeyCommand.EstimateLeafProof>();
        foreach (var next in ordered)
        {
            Assert.True(group.TryComposeIndependentEstimateNumber(next,amounts,cells,out var proof,out _));
            Assert.All(series.Values,prior => Assert.True(proof.CanShareRowWith(prior)));
            Assert.False(proof.CanShareRowWith(proof));
            series.Add((proof.Id,proof.Field),proof);
        }
        var repeat = Edit(cells[(10,"qty")],"5");
        Assert.True(group.TryComposeIndependentEstimateNumber(repeat,amounts,cells,out var repeatProof,out _));
        Assert.False(repeatProof.CanShareRowWith(series[(10,Qty)])); // distinct request, same CAS field
        var otherBasis = Inputs();
        otherBasis[(10,"price")] = Cell(10,Sale,3.00200001);
        var otherQty = Edit(otherBasis[(10,"qty")],"4");
        Assert.True(group.TryComposeIndependentEstimateNumber(otherQty,amounts,otherBasis,out var otherProof,out _));
        Assert.False(otherProof.CanShareRowWith(series[(10,Sale)])); // same rounded price, different preimage
        var receipts = new[] {group}.Concat(ordered).Select(x => Confirm(x.Intent).Receipt!).ToArray();
        var page = new SqlWriteFeedPage(new(epoch,24,1,7),receipts.Select((r,i) =>
            SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,session,epoch,r.RequestFingerprint,21+i)));
        Assert.True(page.ProvesCellWrites(new(epoch,20,1,7),receipts));
        Assert.False(page.ProvesCellWrites(new(epoch,20,1,7),receipts[..^1]));
        foreach (var (cmd,r) in ordered.Zip(receipts.Skip(1)))
        {
            var c = Assert.Single(r.Changes.Where(x => !x.Target.Field.StartsWith("formula_")));
            cells[(10,c.Target.Field)] = Cell(10,cmd.Field,(double)c.After.Value!);
            var inverse = cmd.CreateInverse(session,Confirm(cmd.Intent),Guid.NewGuid());
            Assert.Equal(c.Before,inverse.Intent.Changes.Single(x => x.Target == c.Target).Desired);
            Assert.Throws<InvalidOperationException>(() => cmd.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        }
        Assert.All(series.Values,p => Assert.True(p.Matches(cells,series)));
        Assert.All(ordered.Zip(receipts.Skip(1)),pair => Assert.True(pair.First.MatchesOwnedReadback(pair.Second,cells)));
        var ownPrice = cells[(10,"price")];
        cells[(10,"price")] = Cell(10,Sale,2.01); // rounds the same, but not the exact SQL FLOAT
        Assert.False(series[(10,Qty)].Matches(cells,series));
        cells[(10,"price")] = ownPrice;
        cells[(10,"area_manual")] = Cell(10,Manual,1);
        Assert.False(series[(10,Qty)].Matches(cells,series));
    }

    [Fact]
    public void MixedGroupPriceQuantityAndSmrReadbackCompletesTheRequiredManualAreaMask()
    {
        var group = Group();
        var cells = Inputs();
        cells[(30,"qty")] = Cell(30,Qty,1);
        cells[(30,"price")] = Cell(30,Sale,2);
        var ordered = new[] { Edit(cells[(30,"price")],"12"), Edit(cells[(10,"qty")],"4"),
            Edit(cells[(20,"work_price")],"4") };
        var amounts = group.PositionIds.Select(id => cells[(id,"qty")]).ToArray();
        foreach (var next in ordered)
            Assert.True(group.TryComposeIndependentEstimateNumber(next,amounts,cells,out _,out _));
        var receipts = new[] { group }.Concat(ordered).Select(x => Confirm(x.Intent).Receipt!).ToArray();
        Assert.Equal(4,receipts.Select(r => r.OperationId).Distinct().Count());
        var page = new SqlWriteFeedPage(new(epoch,24,1,7),receipts.Select((r,i) =>
            SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(r,epoch),
                r.OperationId,session,epoch,r.RequestFingerprint,21+i)));
        Assert.True(page.ProvesCellWrites(new(epoch,20,1,7),receipts));
        Assert.False(page.ProvesCellWrites(new(epoch,20,1,7),receipts[..^1]));
        var mask = new[] {group}.Concat(ordered).Aggregate((SqlPositionFeedFields)0,
            (fields,command) => fields | SqlPositionFeedProjection.GroupFor(SqlPositionNumericPolicy.Column(command.Field)));
        Assert.Equal((SqlPositionFeedFields)28,mask);
        Assert.Equal((SqlPositionFeedFields)30,SqlPositionFeedFields.FormulaNumeric);
        Assert.Equal((SqlPositionFeedFields)0,mask & ~SqlPositionFeedFields.FormulaNumeric);
        Assert.NotEqual((SqlPositionFeedFields)0,(mask | SqlPositionFeedFields.Note) & ~SqlPositionFeedFields.FormulaNumeric);

        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root = root.Parent;
        Assert.NotNull(root);
        var app = File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","EstimateView.ScopedCells.cs"));
        var read = app.Split("private ScopedCells? ReadCellOriginals(")[1].Split("private static bool IsScopedBurstField")[0];
        var aggregate = read.IndexOf("foreach (var (adapter, receipt) in basis.Writes)",StringComparison.Ordinal);
        var normalize = read.IndexOf("if (fields == 0 || (fields & ~SqlPositionFeedFields.FormulaNumeric) != 0) return null;",StringComparison.Ordinal);
        var full = read.IndexOf("fields = SqlPositionFeedFields.FormulaNumeric;",StringComparison.Ordinal);
        var native = read.IndexOf("var fresh = ReadScopedCellsForIds(",StringComparison.Ordinal);
        Assert.True(aggregate >= 0 && aggregate < normalize && normalize < full && full < native);
        Assert.Contains("if (plainAreaIds is { Count: > 0 })",read);
        Assert.Contains("manualAreaIds: plainAreaIds",read);
        Assert.Contains("sale.Matches(fresh)",read);
        Assert.Contains("basis.Writes.All(w => fresh.MatchesReceipt(w.Adapter, w.Receipt))",read);
        Assert.Contains("source.ContainsKey(key) || addVerifiedKeys?.Contains(key) == true",read);
        var nativeSource = File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlPlainPositionRead.cs"));
        Assert.Contains("targets.Any(t => t.Fields != SqlPositionFeedFields.FormulaNumeric)",nativeSource);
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
