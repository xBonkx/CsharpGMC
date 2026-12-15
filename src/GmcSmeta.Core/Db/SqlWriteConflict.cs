namespace GmcSmeta.Core.Db;

public sealed record SqlWriteConflict(SqlWriteTarget Target, SqlWriteValue Expected, SqlWriteValue Current,
    SqlWriteValue Entered, bool Isolated)
{
    // A conflict must describe one actual submitted change, not an arbitrary
    // target or a dependency whose proposed value was never entered.
    internal bool MatchesIntent(SqlWriteIntent intent)
    {
        if (Target is null || Current is null) return false;
        var index = SqlWriteReceipt.FindTarget(intent, Target);
        if (index < 0) return false;
        var change = intent.Changes[index];
        return change.Expected.Equals(Expected) && change.Desired.Equals(Entered) &&
            !change.Expected.Equals(Current);
    }
}

public sealed class SqlWriteConflictException(SqlWriteConflict conflict) : InvalidOperationException("The submitted field was changed by another writer.")
{
    public SqlWriteConflict Conflict { get; } = conflict;
}

public sealed class SqlWriteDependencyException(string message) : InvalidOperationException(message);
