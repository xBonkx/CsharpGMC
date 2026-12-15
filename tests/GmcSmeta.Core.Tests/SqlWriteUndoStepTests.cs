using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteUndoStepTests
{
    private static SqlWriteIntent Source(object? before = null, string? after = "new") =>
        new(Guid.NewGuid(), Guid.NewGuid(), "note", [new(new(SqlWriteEntity.Position, 1, "note"),
            SqlWriteValue.From(before), SqlWriteValue.From(after))],
            [new(new(SqlWriteEntity.Contract, 2, "locked"), SqlWriteValue.From(false))],
            Guid.NewGuid(), Guid.NewGuid());

    private static SqlWriteExecutionResult Confirm(SqlWriteIntent intent) =>
        new(SqlWriteExecutionState.ConfirmedApplied, new(intent,
            intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  исходное \t\r\n")]
    public void InverseKeepsExactOriginalAndDependencies(object? original)
    {
        var source = Source(original);
        var inverse = SqlWriteUndoStep.FromConfirmed(source.ClientSessionId, source, Confirm(source)).CreateInverse(Guid.NewGuid(), "note_history");
        Assert.Equal(source.ClientSessionId, inverse.ClientSessionId);
        Assert.Equal(source.ProtocolEpoch, inverse.ProtocolEpoch);
        Assert.Equal(source.AtomicGroupId, inverse.AtomicGroupId);
        Assert.Equal(source.Changes[0].Desired, inverse.Changes[0].Expected);
        Assert.Equal(source.Changes[0].Expected, inverse.Changes[0].Desired);
        Assert.Contains(inverse.Expectations, e => e.Target.Entity == SqlWriteEntity.Contract && e.Expected.Equals(SqlWriteValue.From(false)));
        Assert.NotEqual(source.RequestFingerprint, inverse.RequestFingerprint);
        var redo = SqlWriteUndoStep.FromConfirmed(source.ClientSessionId, inverse, Confirm(inverse)).CreateInverse(Guid.NewGuid(), "note_history");
        Assert.Equal(source.Changes, redo.Changes);

        // A multi-target inverse keeps exact native predecessors, including
        // unchanged members of a changed atomic group and read-only guards
        // on either side of the canonical target ordering.
        var note = new SqlWriteTarget(SqlWriteEntity.Position, 3, "note");
        var number = new SqlWriteTarget(SqlWriteEntity.Position, 3, "purchase_price");
        var unchanged = new SqlWriteTarget(SqlWriteEntity.Position, 4, "note");
        var parent = new SqlWriteTarget(SqlWriteEntity.Position, 3, "parent_id");
        var owner = new SqlWriteTarget(SqlWriteEntity.Contract, 2, "locked");
        var trailing = new SqlWriteTarget(SqlWriteEntity.Position, 9, "unit");
        var group = new SqlWriteIntent(Guid.NewGuid(), source.ClientSessionId, "mixed",
            [new(unchanged, SqlWriteValue.From("  "), SqlWriteValue.From("  ")),
             new(number, SqlWriteValue.From(null), SqlWriteValue.From(12.3456789012345d)),
             new(note, SqlWriteValue.From(""), SqlWriteValue.From("  \u0410\r\n"))],
            [new(trailing, SqlWriteValue.From("шт")), new(parent, SqlWriteValue.From(null)),
             new(owner, SqlWriteValue.From(false)), new(unchanged, SqlWriteValue.From("  "))],
            Guid.NewGuid(), source.ProtocolEpoch);
        var groupInverse = SqlWriteUndoStep.FromConfirmed(group.ClientSessionId, group, Confirm(group))
            .CreateInverse(Guid.NewGuid(), "mixed_history");
        Assert.Equal(group.Changes.Select(x => new SqlWriteChange(x.Target, x.Desired, x.Expected)),
            groupInverse.Changes);
        var written = group.Changes.Select(x => x.Target).ToHashSet();
        Assert.Equal(group.Expectations.Where(x => !written.Contains(x.Target)),
            groupInverse.Expectations.Where(x => !written.Contains(x.Target)));
        Assert.Equal(group.Changes.Select(x => new SqlWriteExpectation(x.Target, x.Desired)),
            groupInverse.Expectations.Where(x => written.Contains(x.Target)));
        Assert.Equal(group.AtomicGroupId, groupInverse.AtomicGroupId);
        Assert.Equal(group.ProtocolEpoch, groupInverse.ProtocolEpoch);
        var groupRedo = SqlWriteUndoStep.FromConfirmed(group.ClientSessionId, groupInverse, Confirm(groupInverse))
            .CreateInverse(Guid.NewGuid(), "mixed_history");
        Assert.Equal(group.Changes, groupRedo.Changes);
        Assert.Equal(group.Expectations, groupRedo.Expectations);
    }

    [Theory]
    [InlineData(SqlWriteExecutionState.Rejected)]
    [InlineData(SqlWriteExecutionState.Unconfirmed)]
    [InlineData(SqlWriteExecutionState.ConfirmedFenced)]
    public void NonAppliedOutcomeCannotBecomeHistory(SqlWriteExecutionState state)
    {
        var source = Source();
        Assert.Throws<InvalidOperationException>(() => SqlWriteUndoStep.FromConfirmed(source.ClientSessionId, source, new(state)));
    }

    [Fact]
    public void ForeignSessionForeignReceiptNoopAndReusedIdentityAreRejected()
    {
        var source = Source();
        var confirmed = Confirm(source);
        Assert.Throws<InvalidOperationException>(() => SqlWriteUndoStep.FromConfirmed(Guid.NewGuid(), source, confirmed));
        Assert.Throws<InvalidOperationException>(() => SqlWriteUndoStep.FromConfirmed(source.ClientSessionId, source, Confirm(Source())));
        var noop = Source("same", "same");
        Assert.Throws<InvalidOperationException>(() => SqlWriteUndoStep.FromConfirmed(noop.ClientSessionId, noop, Confirm(noop)));
        var step = SqlWriteUndoStep.FromConfirmed(source.ClientSessionId, source, confirmed);
        Assert.Throws<ArgumentException>(() => step.CreateInverse(source.OperationId, "note_history"));
    }
}
