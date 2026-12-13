using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteCompactReceiptTests
{
    private static SqlWriteIntent Intent()
    {
        var changes = new[]
        {
            new SqlWriteChange(new(SqlWriteEntity.Position, 3, "note"), SqlWriteValue.From("  exact "), SqlWriteValue.From("new")),
            new SqlWriteChange(new(SqlWriteEntity.Position, 3, "price"), SqlWriteValue.From(12m), SqlWriteValue.From(15m)),
            new SqlWriteChange(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From(null), SqlWriteValue.From(null)),
            new SqlWriteChange(new(SqlWriteEntity.Contract, 2, "locked"), SqlWriteValue.From(false), SqlWriteValue.From(true))
        };
        return new(Guid.NewGuid(), Guid.NewGuid(), "group", changes,
            [new(new(SqlWriteEntity.Object, 9, "archived"), SqlWriteValue.From(false))],
            Guid.NewGuid(), Guid.NewGuid());
    }

    [Fact]
    public void ReceiptCanonicalizesArbitraryOrderAndKeepsExactActualValues()
    {
        var intent = Intent();
        var actual = intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)).ToArray();
        var shuffled = new[] { actual[2], actual[0], actual[3], actual[1] };
        var receipt = new SqlWriteReceipt(intent, shuffled);
        Assert.Equal(actual, receipt.Changes.ToArray());
        var bytes = SqlWriteReceiptCodec.Encode(receipt);
        Assert.Equal(bytes, SqlWriteReceiptCodec.Encode(new SqlWriteReceipt(intent, actual)));
        Assert.Equal(actual, SqlWriteReceiptCodec.Decode(bytes, intent).Changes.ToArray());
        Assert.Throws<InvalidOperationException>(() => new SqlWriteReceipt(intent, [actual[2], actual[0], actual[2], actual[1]]));
        Assert.Throws<InvalidOperationException>(() => new SqlWriteReceipt(intent, actual.Append(actual[0])));
        Assert.Throws<InvalidOperationException>(() => new SqlWriteReceipt(intent, actual.Skip(1)));
    }

    [Fact]
    public void CompactUndoPreservesWholeGroupIncludingNoopAndAllNonwrittenDependencies()
    {
        var intent = Intent();
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var step = SqlWriteUndoStep.FromConfirmed(intent.ClientSessionId, intent,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt));
        var first = step.CreateInverse(Guid.NewGuid(), "history");
        var second = step.CreateInverse(Guid.NewGuid(), "history");
        Assert.Equal(intent.ProtocolEpoch, first.ProtocolEpoch);
        Assert.Equal(intent.AtomicGroupId, first.AtomicGroupId);
        Assert.Equal(intent.Changes.Count, first.Changes.Count);
        Assert.Equal(first.Changes.ToArray(), second.Changes.ToArray());
        Assert.Equal(first.Expectations.ToArray(), second.Expectations.ToArray());
        Assert.Contains(first.Expectations, e => e.Target.Entity == SqlWriteEntity.Object && e.Expected.Equals(SqlWriteValue.From(false)));
        foreach (var (original, inverse) in intent.Changes.Zip(first.Changes))
        {
            Assert.Equal(original.Target, inverse.Target);
            Assert.Equal(original.Desired, inverse.Expected);
            Assert.Equal(original.Expected, inverse.Desired);
        }
    }

    [Fact]
    public void ConfirmedReceiptGuardRejectsForeignOperationSessionAndUnconfirmedOutcome()
    {
        var intent = Intent();
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var confirmed = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        Assert.Same(receipt, SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId, intent, confirmed));
        Assert.False(SqlWriteReceipt.IsConfirmed(Guid.NewGuid(), intent, confirmed));
        Assert.False(SqlWriteReceipt.IsConfirmed(intent.ClientSessionId, Intent(), confirmed));
        Assert.False(SqlWriteReceipt.IsConfirmed(intent.ClientSessionId, intent, new(SqlWriteExecutionState.Unconfirmed, receipt)));
        Assert.Throws<InvalidOperationException>(() => SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId, intent,
            new(SqlWriteExecutionState.ConfirmedApplied)));
        var changed = new SqlWriteIntent(intent.OperationId, intent.ClientSessionId, "different_kind", intent.Changes,
            intent.Expectations, intent.AtomicGroupId, intent.ProtocolEpoch);
        Assert.False(SqlWriteReceipt.IsConfirmed(intent.ClientSessionId, changed, confirmed));
    }

    [Fact]
    public void CompactUndoKeepsInterleavedAndTrailingUnwrittenOriginals()
    {
        SqlWriteTarget Target(long id) => new(SqlWriteEntity.Position, id, "note");
        var old = SqlWriteValue.From("old");
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "group",
            [new(Target(2), old, SqlWriteValue.From("new")), new(Target(4), old, old)],
            [new(Target(1), old), new(Target(3), old), new(Target(5), old)]);
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var inverse = SqlWriteUndoStep.FromConfirmed(intent.ClientSessionId, intent,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt)).CreateInverse(Guid.NewGuid(), "history");
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, inverse.Expectations.Select(e => e.Target.Id));
        Assert.Equal(new long[] { 2, 4 }, inverse.Changes.Select(c => c.Target.Id));
        Assert.All(inverse.Expectations.Where(e => e.Target.Id != 2), e => Assert.Equal(old, e.Expected));
        Assert.Equal(SqlWriteValue.From("new"), inverse.Expectations.Single(e => e.Target.Id == 2).Expected);
    }

}
