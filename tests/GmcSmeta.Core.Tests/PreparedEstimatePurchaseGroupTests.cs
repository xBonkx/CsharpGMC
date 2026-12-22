using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Tests;

public sealed class PreparedEstimatePurchaseGroupTests
{
    private readonly string nonce = Guid.NewGuid().ToString("N");
    private readonly Guid epoch = Guid.NewGuid(), session = Guid.NewGuid();
    private const SqlPositionNumericField Purchase = SqlPositionNumericField.PurchasePrice, Qty = SqlPositionNumericField.Quantity,
        Sale = SqlPositionNumericField.SalePrice, Work = SqlPositionNumericField.WorkPrice;
    private static readonly string key = EstimateGroups.Key("Группа","шт");
    private static SqlWriteValue V(object? v) => SqlWriteValue.From(v);
    private static string Name(long id) => id < 100 ? "Группа" : "Другая строка";
    private Row Root(long id) => new(id,3,null,null,false,V(Name(id)),V("шт"),V(null),V(2d),V(null),V(null),V(null));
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
        var cells = Enumerable.Range(1,count).Select(i => Cell(i,Purchase,i,i == count ? lastFormula : null)).ToArray();
        return SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,cells,Guid.NewGuid(),session,
            cells.ToDictionary(c => c.PositionId,c => c.PositionId == count && lastInput is not null ? lastInput : "24.9949998"),
            Guid.NewGuid(),SqlCostGroupOriginal.FromOwnedEstimate(cells,key),requireInEstimate: true,formulaCreationFromEstimateEditor: true);
    }
    private static SqlWriteExecutionResult Confirm(SqlWriteIntent i) => new(SqlWriteExecutionState.ConfirmedApplied,
        new(i,i.Changes.Select(w => new SqlWriteAppliedChange(w.Target,w.Expected,w.Desired))));

    [Theory]
    [InlineData(9,Qty)]
    [InlineData(17,Sale)]
    [InlineData(SqlPurchasePriceWriteCommand.MaxPositions,Work)]
    public void WholePreparedPurchaseAndNextIndependentLeafKeepTheirOwnNativeProofAndUndo(int count, SqlPositionNumericField field)
    {
        var group = Group(count);
        _ = SqlWriteExecutor.Prepare(group.Intent,group);
        var roots = group.PositionIds.Select(Root).Append(Root(100)).ToArray();
        var witness = Assert.IsType<SqlPurchasePriceKeyCommand.PreparedEstimateGroup>(
            SqlPurchasePriceKeyCommand.PreparedEstimateGroup.From(group,Snapshot(roots),key));
        Assert.False(group.TryGetInteractiveEstimatePurchase(out _)); // not constructed synchronously
        Assert.Equal(24.995m,witness.Price);
        var after = group.PositionIds.Select(i => Cell(i,Purchase,24.9949998)).ToDictionary(c => (c.PositionId,"purchase_price"));
        foreach (var cell in new[] { Cell(100,Qty,2),Cell(100,Sale,3),Cell(100,Work,4),Cell(100,SqlPositionNumericField.ManualArea,null) })
            after[(100,SqlPositionNumericPolicy.Column(cell.Field))] = cell;
        var column = SqlPositionNumericPolicy.Column(field);
        var other = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,after[(100,column)],Guid.NewGuid(),session,"8.00999951",
            requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        Assert.True(group.TryComposeIndependentEstimateNumber(other,[],after,out var proof,out var displayed,witness));
        Assert.Equal(8.01m,displayed);
        var bought = Confirm(group.Intent);
        var edited = Confirm(other.Intent);
        SqlWriteNotification Event(SqlWriteReceipt r,int v) => SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,session,epoch,r.RequestFingerprint,v);
        var cursor = new SqlWriteFeedCursor(epoch,10,1,7);
        var page = new SqlWriteFeedPage(new(epoch,12,1,7),[Event(bought.Receipt!,11),Event(edited.Receipt!,12)]);
        Assert.True(page.ProvesCellWrites(cursor,[bought.Receipt!,edited.Receipt!]));
        Assert.False(page.ProvesCellWrites(cursor,[bought.Receipt!]));
        after[(100,column)] = Cell(100,field,(double)edited.Receipt!.Changes.Single(c => c.Target.Field == column).After.Value!);
        Assert.True(proof.Matches(after));
        Assert.True(other.MatchesOwnedReadback(edited.Receipt!,after));
        Assert.True(group.MatchesOwnedReadback(bought.Receipt!,after));
        var inverse = group.CreateInverse(session,bought,Guid.NewGuid());
        Assert.NotNull(inverse.Intent.AtomicGroupId);
        Assert.Equal(count,inverse.Intent.Changes.Count(c => c.Target.Field == "purchase_price"));
        Assert.All(inverse.Intent.Changes.Where(c => c.Target.Field == "purchase_price"),
            c => Assert.Equal((double)c.Target.Id,c.Desired.Value));
        Assert.All(other.CreateInverse(session,edited,Guid.NewGuid()).Intent.Changes,c => Assert.Equal(100L,c.Target.Id));
        after[(count,"purchase_price")] = Cell(count,Purchase,24.995); // same display; not the SQL postimage
        Assert.False(group.MatchesOwnedReadback(bought.Receipt!,after));
        Assert.Throws<InvalidOperationException>(() => group.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var dependency = field == Qty ? Sale : Qty;
        after[(100,SqlPositionNumericPolicy.Column(dependency))] = Cell(100,dependency,8);
        Assert.False(proof.Matches(after));
    }

    [Fact]
    public void MissingHiddenMemberChangedIdentityFormulaNestedRootOrOversizeNeverGetTheWitness()
    {
        var group = Group(9);
        var roots = group.PositionIds.Select(Root).ToArray();
        bool Allowed(SqlPurchasePriceKeyCommand command,IEnumerable<Row> members,SqlSectionIdentity? owner = null) =>
            SqlPurchasePriceKeyCommand.PreparedEstimateGroup.From(command,Snapshot(members,owner),key) is not null;
        Assert.False(Allowed(group,roots[..^1]));
        Assert.False(Allowed(group,roots.Append(Root(10))));
        Assert.False(Allowed(group,roots.Append(Root(100) with { Parent = 9 })));
        Assert.False(Allowed(group,roots[..^1].Append(roots[^1] with { StageSource = 400 })));
        Assert.False(Allowed(group,roots[..^1].Append(roots[^1] with { Extra = V("{\"m2\":true}") })));
        Assert.False(Allowed(group,roots[..^1].Append(roots[^1] with { System = 4 })));
        Assert.False(Allowed(group,roots,Owner with { Locked = true }));
        Assert.False(Allowed(group,roots,Owner with { ProtocolEpoch = Guid.NewGuid() }));
        Assert.False(Allowed(Group(9,lastFormula:"\"=2+5\""),roots));
        Assert.False(Allowed(Group(9,lastInput:"24.995"),roots));
        var over = Group(SqlPurchasePriceWriteCommand.MaxPositions + 1);
        Assert.False(Allowed(over,over.PositionIds.Select(Root)));
    }
}
