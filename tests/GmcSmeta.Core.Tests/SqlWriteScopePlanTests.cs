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
    [Fact]
    public void LockBindingUsesOneParameterPerScopeAndClosedModeLiterals()
    {
        var plan = new SqlWriteScopePlan([Parent(), Field(1)]);
        using var command = new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteScopeLocks.BindAcquisition(command, plan, 123);
        Assert.Equal(3, command.Parameters.Count);
        Assert.Equal(123, command.Parameters["@timeout"].Value);
        Assert.Equal(plan.Requests[0].Key.Resource, command.Parameters["@resource0"].Value);
        Assert.Equal(plan.Requests[1].Key.Resource, command.Parameters["@resource1"].Value);
        Assert.Contains("@Resource=@resource0,@LockMode=N'Shared'", command.CommandText);
        Assert.Contains("@Resource=@resource1,@LockMode=N'Exclusive'", command.CommandText);
        Assert.DoesNotContain(plan.Requests[0].Key.Resource, command.CommandText);
        Assert.DoesNotContain(plan.Requests[1].Key.Resource, command.CommandText);
        Assert.DoesNotContain("\\n", command.CommandText);
        Assert.EndsWith("SELECT 0,-1;", command.CommandText);

        using var split = new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteScopeLocks.BindAcquisition(split, plan, 123, prefixCount: 1);
        Assert.Equal(2, split.Parameters.Count);
        split.CommandText += "SELECT 1; IF @@ROWCOUNT=0 BEGIN ";
        SqlWriteScopeLocks.AppendRemainingAcquisition(split, plan, 1);
        split.CommandText += " END;";
        Assert.Equal(3, split.Parameters.Count);
        Assert.Equal(plan.Requests[1].Key.Resource, split.Parameters["@resource1"].Value);
        Assert.True(split.CommandText.IndexOf("IF @@ROWCOUNT=0", StringComparison.Ordinal) <
            split.CommandText.IndexOf("@Resource=@resource1", StringComparison.Ordinal));
    }

    [Fact]
    public void SplitLockBindingRejectsDifferentPrefixKeyOrModeAndDuplicateSuffix()
    {
        var original = new SqlWriteScopePlan([Parent(), Field(1)]);
        var modeChanged = new SqlWriteScopePlan([Parent() with { Mode = SqlWriteLockMode.Exclusive }, Field(1)]);
        using var cmd = new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteScopeLocks.BindAcquisition(cmd, original, 123, prefixCount: 1);
        // The real preparation appends a journal lookup and unrelated
        // typed parameters before the branch that takes domain locks.
        cmd.Parameters.Add("@operation", System.Data.SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
        cmd.CommandText += "SELECT @operation; IF @@ROWCOUNT=0 BEGIN ";
        var before = cmd.CommandText;
        Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, modeChanged, 1));
        Assert.Equal(before, cmd.CommandText);
        var key = cmd.Parameters["@resource0"].Value;
        cmd.Parameters["@resource0"].Value = "different-operation";
        Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, original, 1));
        Assert.Equal(before, cmd.CommandText);
        Assert.Equal(3, cmd.Parameters.Count);
        cmd.Parameters["@resource0"].Value = key;
        SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, original, 1);
        Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, original, 1));
        Assert.Equal(4, cmd.Parameters.Count);
        Assert.Equal(original.Requests[1].Key.Resource, cmd.Parameters["@resource1"].Value);
        Assert.True(cmd.CommandText.IndexOf("IF @@ROWCOUNT=0", StringComparison.Ordinal) <
            cmd.CommandText.IndexOf("@Resource=@resource1", StringComparison.Ordinal));
    }

    [Fact]
    public void LockBindingPreservesBudgetAndOrderAtMaximumPlan()
    {
        var plan = new SqlWriteScopePlan(Enumerable.Range(1, 1000).Reverse().Select(i => Field(i)));
        using var command = new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteScopeLocks.BindAcquisition(command, plan, 0);
        Assert.Equal(1001, command.Parameters.Count);
        Assert.Equal(plan.Requests[999].Key.Resource, command.Parameters["@resource999"].Value);
        Assert.Throws<SqlWriteDependencyException>(() => SqlWriteScopeLocks.BindAcquisition(
            command, new SqlWriteScopePlan(Enumerable.Range(1, 1001).Select(i => Field(i))), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlWriteScopeLocks.BindAcquisition(command, plan, 15001));
    }

    [Fact]
    public void ScopeNormalizationStopsAtFirstExcessUniqueKeyButStillMergesDuplicates()
    {
        var limit = SqlWriteScopeLocks.MaxRequests;
        var visited = 0;
        IEnumerable<SqlWriteScopeRequest> Excess()
        {
            for (var index = 1; index <= limit + 1; index++)
            {
                visited++;
                yield return Field(index);
            }
            throw new InvalidOperationException("Oversized source was drained.");
        }
        Assert.Throws<SqlWriteDependencyException>(() => new SqlWriteScopePlan(Excess()));
        Assert.Equal(limit + 1, visited);
        var full = Enumerable.Range(1, limit).Select(i => Field(i) with { Mode = SqlWriteLockMode.Shared });
        var plan = new SqlWriteScopePlan(full.Concat(Enumerable.Repeat(Field(limit), limit + 1)));
        Assert.Equal(limit, plan.Requests.Count);
        Assert.True(plan.TryGetMode(Field(limit).Key, out var mode));
        Assert.Equal(SqlWriteLockMode.Exclusive, mode);
    }

    [Fact]
    public void BinaryScopeLookupMatchesCanonicalPlanAtBothBoundsAndMissingKeys()
    {
        var requests = Enumerable.Range(1, 999).Reverse().Select(i => Field(i))
            .Append(Parent()).Append(Parent(SqlWriteLockMode.Exclusive));
        var plan = new SqlWriteScopePlan(requests);
        Assert.Equal(1000, plan.Requests.Count);
        foreach (var request in plan.Requests)
        {
            Assert.True(plan.TryGetMode(request.Key, out var mode));
            Assert.Equal(request.Mode, mode);
        }
        Assert.False(plan.TryGetMode(Field(1000).Key, out _));
        Assert.False(plan.TryGetMode(Field(1, "price").Key, out _));
        var shared = new SqlWriteScopePlan([Parent(), Field(1)]);
        Assert.True(shared.TryGetMode(Parent().Key, out var sharedMode));
        Assert.Equal(SqlWriteLockMode.Shared, sharedMode);
        Assert.True(plan.TryGetMode(Parent().Key, out var exclusiveMode));
        Assert.Equal(SqlWriteLockMode.Exclusive, exclusiveMode);
    }

}
