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

    [Fact]
    public void QuantityFormulaUndoRedoPreservesExactNativeValuesAndRetainedGuards()
    {
        var session = Guid.NewGuid();
        var originalQty = 4.0000001d;
        var editedQty = 5.0000002d;
        var originalPrice = Math.BitIncrement(15d);
        var originalWork = Math.BitIncrement(12d);
        var originalSmr = Math.BitIncrement(48d);
        var editedSmr = Math.BitIncrement(60d);
        SqlWriteTarget Act(string field) => new(SqlWriteEntity.Act, 7, "position_31_" + field);
        var changes = new[]
        {
            new SqlWriteChange(Act("qty"), SqlWriteValue.From(originalQty), SqlWriteValue.From(editedQty)),
            new SqlWriteChange(Act("formula"), SqlWriteValue.From("@12*2"), SqlWriteValue.From("@12*3")),
            new SqlWriteChange(Act("historical_price"), SqlWriteValue.From(originalPrice), SqlWriteValue.From(originalPrice)),
            new SqlWriteChange(Act("historical_work_price"), SqlWriteValue.From(originalWork), SqlWriteValue.From(originalWork)),
            new SqlWriteChange(new(SqlWriteEntity.Act, 7, "smr_amount"), SqlWriteValue.From(originalSmr), SqlWriteValue.From(editedSmr))
        };
        var guards = new[]
        {
            new SqlWriteExpectation(new(SqlWriteEntity.Act, 7, "quantity_peer_native_fields"), SqlWriteValue.From("digest")),
            new SqlWriteExpectation(new(SqlWriteEntity.Contract, 2, "locked"), SqlWriteValue.From(false))
        };
        var source = new SqlWriteIntent(Guid.NewGuid(), session, SqlActQuantityCommand.FixtureKind, changes, guards,
            Guid.NewGuid(), Guid.NewGuid());
        var inverse = SqlWriteUndoStep.FromConfirmed(session, source, Confirm(source))
            .CreateInverse(Guid.NewGuid(), SqlActQuantityCommand.FixtureKind);
        Assert.Equal(source.Changes.Select(c => new SqlWriteChange(c.Target, c.Desired, c.Expected)), inverse.Changes);
        // The inverse carries one exact dependency per written target, holding the
        // receipt's before-value (unlike the intent, whose originals deduplicate
        // written targets out of the guard list). Untouched guards are retained.
        static SqlWriteExpectation[] Canonical(IEnumerable<SqlWriteExpectation> dependencies,
            IEnumerable<SqlWriteChange> written) =>
            dependencies.OrderBy(e => e.Target.Entity).ThenBy(e => e.Target.Id)
                .ThenBy(e => e.Target.Field, StringComparer.Ordinal).ToArray();
        var expectedDependencies = source.Changes.Select(c => new SqlWriteExpectation(c.Target, c.Expected))
            .Concat(guards).OrderBy(e => e.Target.Entity).ThenBy(e => e.Target.Id)
            .ThenBy(e => e.Target.Field, StringComparer.Ordinal).ToArray();
        // The inverse's dependencies are the *after*-values: they fence the undo
        // against exactly the state this operation produced.
        var expectedInverseDependencies = source.Changes.Select(c => new SqlWriteExpectation(c.Target, c.Desired))
            .Concat(guards).OrderBy(e => e.Target.Entity).ThenBy(e => e.Target.Id)
            .ThenBy(e => e.Target.Field, StringComparer.Ordinal).ToArray();
        Assert.Equal(expectedDependencies.Select(e => (e.Target, e.Expected.Value)),
            source.Expectations.Select(e => (e.Target, e.Expected.Value)));
        Assert.Equal(expectedInverseDependencies.Select(e => (e.Target, e.Expected.Value)),
            Canonical(inverse.Expectations, inverse.Changes).Select(e => (e.Target, e.Expected.Value)));
        Assert.Equal(session, inverse.ClientSessionId);
        Assert.Equal(source.AtomicGroupId, inverse.AtomicGroupId);
        Assert.Equal(source.ProtocolEpoch, inverse.ProtocolEpoch);
        double Restored(string field) => (double)inverse.Changes.Single(c => c.Target.Field == "position_31_" + field
            || field == "smr_amount" && c.Target.Field == field).Desired.Value!;
        Assert.Equal(BitConverter.DoubleToInt64Bits(originalQty), BitConverter.DoubleToInt64Bits(Restored("qty")));
        Assert.Equal(BitConverter.DoubleToInt64Bits(originalPrice), BitConverter.DoubleToInt64Bits(Restored("historical_price")));
        Assert.Equal(BitConverter.DoubleToInt64Bits(originalWork), BitConverter.DoubleToInt64Bits(Restored("historical_work_price")));
        Assert.Equal(BitConverter.DoubleToInt64Bits(originalSmr), BitConverter.DoubleToInt64Bits(
            (double)inverse.Changes.Single(c => c.Target.Field == "smr_amount").Desired.Value!));
        Assert.Equal("@12*2", inverse.Changes.Single(c => c.Target.Field == "position_31_formula").Desired.Value);

        var redo = SqlWriteUndoStep.FromConfirmed(session, inverse, Confirm(inverse))
            .CreateInverse(Guid.NewGuid(), SqlActQuantityCommand.FixtureKind);
        Assert.Equal(source.Changes, redo.Changes);
        // Redo fences against the undo's after-values, which are the operation's
        // original values; untouched guards survive both directions exactly.
        var expectedRedoDependencies = inverse.Changes.Select(c => new SqlWriteExpectation(c.Target, c.Desired))
            .Concat(guards).OrderBy(e => e.Target.Entity).ThenBy(e => e.Target.Id)
            .ThenBy(e => e.Target.Field, StringComparer.Ordinal).ToArray();
        Assert.Equal(expectedRedoDependencies.Select(e => (e.Target, e.Expected.Value)),
            redo.Expectations.Select(e => (e.Target, e.Expected.Value)));
        Assert.Equal(source.AtomicGroupId, redo.AtomicGroupId);
        Assert.Equal(source.ProtocolEpoch, redo.ProtocolEpoch);
        Assert.Throws<ArgumentException>(() => SqlWriteUndoStep.FromConfirmed(session, inverse, Confirm(inverse))
            .CreateInverse(inverse.OperationId, SqlActQuantityCommand.FixtureKind));
    }
}
