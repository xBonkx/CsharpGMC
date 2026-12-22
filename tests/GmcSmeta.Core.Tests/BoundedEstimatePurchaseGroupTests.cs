using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class BoundedEstimatePurchaseGroupTests
{
    private readonly Guid session = Guid.NewGuid(), epoch = Guid.NewGuid();
    private readonly string nonce = Guid.NewGuid().ToString("N");
    private const SqlPositionNumericField Purchase = SqlPositionNumericField.PurchasePrice;

    private SqlScopedNumericCell Cell(long id, SqlPositionNumericField field, double value, string? formula = null)
    {
        using var rows = new DataTable();
        Type[] schema = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string)];
        for (var i = 0; i < schema.Length; i++) rows.Columns.Add($"c{i}",schema[i]);
        rows.Rows.Add(epoch, 3L, 2L, id < 100 ? "Труба" : "Кран", "шт", DBNull.Value, "", "КП", "Раздел", "");
        using var reader = rows.CreateDataReader();
        reader.Read();
        return new(new(reader, 5, id, schema32Fixture: true), field, SqlWriteValue.From(value), SqlWriteValue.From(formula));
    }

    private SqlPurchasePriceKeyCommand Group(int count, string input = "24.9949998",
        string? lastInput = null, string? lastOriginalFormula = null)
    {
        var originals = Enumerable.Range(1, count).Select(i => Cell(i, Purchase, i, i == count ? lastOriginalFormula : null)).ToArray();
        var group = SqlCostGroupOriginal.FromOwnedEstimate(originals, EstimateGroups.Key("Труба","шт"));
        return SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, originals, Guid.NewGuid(), session,
            originals.ToDictionary(x => x.PositionId, x => x.PositionId == count ? lastInput ?? input : input), Guid.NewGuid(),
            group, requireInEstimate: true, formulaCreationFromEstimateEditor: true);
    }

    private SqlPurchasePriceKeyCommand Number(long id, SqlPositionNumericField field) =>
        SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce, Cell(id, field, 2), Guid.NewGuid(), session, "7",
            requireInEstimate: true, formulaCreationFromEstimateEditor: true);

    private static SqlWriteReceipt Receipt(SqlWriteIntent intent) => new(intent,
        intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));

    [Theory]
    [InlineData(3, SqlPositionNumericField.Quantity)]
    [InlineData(5, SqlPositionNumericField.SalePrice)]
    [InlineData(8, SqlPositionNumericField.WorkPrice)]
    public void WholeGroupHasOneNativePreviewAndUndoDisjointFromTheNextLeaf(int count, SqlPositionNumericField field)
    {
        var purchase = Group(count);
        var next = Number(100,field);
        Assert.True(purchase.TryGetInteractiveEstimatePurchase(out var shown));
        Assert.Equal(24.995m,shown); // the reader rounds a native double to six decimals
        Assert.True(purchase.AllowsIndependentEstimateNumber(next));
        Assert.False(purchase.AllowsIndependentEstimateNumber(Number(count,field)));

        var purchased = Receipt(purchase.Intent);
        var scalar = Receipt(next.Intent);
        var note = SqlSchema32NoteCommand.Create(nonce, Cell(101,field,2).Identity, Guid.NewGuid(), session, "Проверено");
        var annotated = Receipt(note.Intent);
        SqlWriteNotification Event(SqlWriteReceipt r, int version) => SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r, epoch), r.OperationId, session, epoch, r.RequestFingerprint, version);
        var basis = new SqlWriteFeedCursor(epoch, 10, 1, 7);
        var page = new SqlWriteFeedPage(new(epoch,13,1,7), [Event(purchased,11), Event(scalar,12), Event(annotated,13)]);
        Assert.True(page.ProvesCellWrites(basis,[purchased,scalar,annotated]));
        Assert.False(page.ProvesCellWrites(basis,[purchased,scalar]));

        var after = purchased.Changes.Where(c => c.Target.Field == "purchase_price")
            .ToDictionary(c => (c.Target.Id,c.Target.Field), c => Cell(c.Target.Id,Purchase,(double)c.After.Value!));
        Assert.True(purchase.MatchesOwnedReadback(purchased,after));
        after.Remove((count,"purchase_price"));
        Assert.False(purchase.MatchesOwnedReadback(purchased,after));
        after[(count,"purchase_price")] = Cell(count, Purchase, 24.995); // same display, different native postimage
        Assert.False(purchase.MatchesOwnedReadback(purchased,after));
        var inverse = purchase.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,purchased),Guid.NewGuid());
        Assert.NotNull(inverse.Intent.AtomicGroupId);
        Assert.All(inverse.Intent.Changes.Where(c => c.Target.Field == "purchase_price"),
            c => Assert.Equal((double)c.Target.Id, c.Desired.Value));
        Assert.Equal(purchase.PositionIds.ToArray(), inverse.PositionIds.ToArray());
        var nextUndo = next.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,scalar),Guid.NewGuid());
        Assert.All(nextUndo.Intent.Changes,c => Assert.Equal(100L,c.Target.Id));
        Assert.Throws<InvalidOperationException>(() => purchase.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Assert.False(purchase.MatchesOwnedGroupComposition(purchase.PositionIds.Append(90)));
    }

    [Fact]
    public void FallsBackForLargerMixedOrFormulaGroupsIncludingTheLastMember()
    {
        var next = Number(100,SqlPositionNumericField.Quantity);
        foreach (var group in new[] { Group(9), Group(8,lastInput:"10"), Group(8,lastInput:"=2+5"),
            Group(8,lastOriginalFormula:"\"=2+6\"") })
        {
            Assert.False(group.TryGetInteractiveEstimatePurchase(out _));
            Assert.False(group.AllowsIndependentEstimateNumber(next));
        }
        Assert.True(Group(3,"0").TryGetInteractiveEstimatePurchase(out var zero));
        Assert.Equal(0m,zero);
    }
}
