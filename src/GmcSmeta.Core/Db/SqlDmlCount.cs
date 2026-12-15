using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact affected-row proof for one caller-owned DML statement, independent of session NOCOUNT.</summary>
internal static class SqlDmlCount
{
    private const string CountColumn = "gmc_affected_rows";
    private const string CountSuffix = "; SELECT CONVERT(int,@@ROWCOUNT) AS " + CountColumn + ";";

    // Each command must end in the DML whose exact count is required, with no result sets.
    // Earlier setup (including a conditional insert) is allowed, but its count is not evidence.
    // No transaction, scheduling or retries are owned by this bounded provider batch.
    internal static int[] ExecuteBatch(SqlConnection connection, SqlTransaction transaction,
        IReadOnlyList<SqlBatchCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(commands);
        if (!ReferenceEquals(transaction.Connection, connection) || commands.Count is < 1 or > 128 ||
            commands.Any(command => command is null || command.CommandType != CommandType.Text) ||
            commands.Distinct().Count() != commands.Count)
            throw new InvalidOperationException("One to128 distinct final-DML commands in the caller's active transaction required.");
        var originals = commands.Select(command => command.CommandText).ToArray();
        using var batch = new SqlBatch(connection, transaction);
        try
        {
            for (var index = 0; index < commands.Count; index++)
            {
                commands[index].CommandText = originals[index] + CountSuffix;
                batch.BatchCommands.Add(commands[index]);
            }
            using var reader = batch.ExecuteReader();
            var counts = new int[commands.Count];
            for (var index = 0; index < counts.Length; index++)
            {
                counts[index] = ReadCount(reader, index + 1 < counts.Length);
            }
            return counts; // NextResult=false also proves no late provider error was discarded.
        }
        finally
        {
            for (var index = 0; index < commands.Count; index++) commands[index].CommandText = originals[index];
        }
    }

    internal static int Execute(SqlCommand command, string postconditionSql = "")
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.CommandType != CommandType.Text || command.Transaction is null ||
            !ReferenceEquals(command.Transaction.Connection, command.Connection))
            throw new InvalidOperationException("A single DML statement in the caller's active transaction is required.");
        var original = command.CommandText;
        // Optional trusted read-only verification can THROW after the count.
        // It must not emit a result set; the same reader drains its outcome.
        command.CommandText = original + CountSuffix + postconditionSql;
        try
        {
            using var reader = command.ExecuteReader();
            return ReadCount(reader, expectNextResult: false);
        }
        finally { command.CommandText = original; }
    }

    // Consume every expected result, including the final NextResult=false.
    // ExecuteScalar or reader disposal alone can discard unexpected results or
    // late provider errors and falsely certify a caller-owned transaction.
    private static int ReadCount(DbDataReader reader, bool expectNextResult)
    {
        if (reader.FieldCount != 1 || reader.GetName(0) != CountColumn ||
            reader.GetFieldType(0) != typeof(int) || !reader.Read() || reader.IsDBNull(0))
            throw new InvalidDataException("Missing exact DML count.");
        var count = reader.GetInt32(0);
        if (count < 0 || reader.Read() || reader.NextResult() != expectNextResult)
            throw new InvalidDataException("Unexpected DML count result.");
        return count;
    }
}
