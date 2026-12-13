using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteScopePlanTests
{
    private static SqlWriteScopeRequest Parent(SqlWriteLockMode mode = SqlWriteLockMode.Shared) =>
        new(new(SqlWriteEntity.Contract, 1, SqlWriteScopeRole.Structure), mode);
    private static SqlWriteScopeRequest Field(long row, string field = "note") =>
        new(new(SqlWriteEntity.Position, row, SqlWriteScopeRole.Field, field), SqlWriteLockMode.Exclusive);

    [Fact]
    public void SharedParentDoesNotSerializeDifferentRowsOrFields()
    {
        var first = new SqlWriteScopePlan([Parent(), Field(1)]);
        var otherRow = new SqlWriteScopePlan([Parent(), Field(2)]);
        var otherField = new SqlWriteScopePlan([Parent(), Field(1, "purchase_price")]);
        Assert.False(first.ConflictsWith(otherRow));
        Assert.False(first.ConflictsWith(otherField));
        Assert.False(otherField.ConflictsWith(first));
    }

    [Fact]
    public void SameFieldAndRealStructuralOverlapConflict()
    {
        var first = new SqlWriteScopePlan([Parent(), Field(1)]);
        Assert.True(first.ConflictsWith(new([Parent(), Field(1, "NOTE")])));
        Assert.True(first.ConflictsWith(new([Parent(SqlWriteLockMode.Exclusive)])));
    }

    [Fact]
    public void LockOrderAndStrongestModeAreIndependentOfInputOrder()
    {
        var inputs = new[] { Field(2), Parent(), Field(1), Parent(SqlWriteLockMode.Exclusive) };
        var first = new SqlWriteScopePlan(inputs);
        var reversed = new SqlWriteScopePlan(inputs.Reverse());
        Assert.Equal(first.Requests, reversed.Requests);
        Assert.Equal(3, first.Requests.Count);
        Assert.Equal(SqlWriteLockMode.Exclusive, first.Requests.Single(r => r.Key == Parent().Key).Mode);
        Assert.True(first.Requests.Select(r => r.Key.Resource).SequenceEqual(first.Requests.Select(r => r.Key.Resource).Order(StringComparer.Ordinal)));
        inputs[0] = Field(999);
        Assert.DoesNotContain(first.Requests, r => r.Key == Field(999).Key);
        Assert.Throws<NotSupportedException>(() => ((IList<SqlWriteScopeRequest>)first.Requests).Clear());
    }

    [Fact]
    public void IncompleteOrMalformedScopeIsNotSilentlyAccepted()
    {
        Assert.Throws<ArgumentException>(() => new SqlWriteScopePlan([]));
        Assert.Throws<ArgumentException>(() => new SqlWriteScopePlan([new(Parent().Key, (SqlWriteLockMode)999)]));
        Assert.Throws<ArgumentException>(() => new SqlWriteScopeKey(SqlWriteEntity.Position, 1, SqlWriteScopeRole.Field));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqlWriteScopeKey(SqlWriteEntity.Position, 0, SqlWriteScopeRole.State));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqlWriteScopeKey(SqlWriteEntity.Position, 1, (SqlWriteScopeRole)999));
    }
}
