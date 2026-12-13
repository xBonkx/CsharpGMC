namespace GmcSmeta.Core.Db;

public sealed record SqlWriteConflict(SqlWriteTarget Target, SqlWriteValue Expected, SqlWriteValue Current,
    SqlWriteValue Entered, bool Isolated);

public sealed class SqlWriteConflictException(SqlWriteConflict conflict) : InvalidOperationException("The submitted field was changed by another writer.")
{
    public SqlWriteConflict Conflict { get; } = conflict;
}

public sealed class SqlWriteDependencyException(string message) : InvalidOperationException(message);
