using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact affected-row proof for one caller-owned DML statement, independent of session NOCOUNT.</summary>
internal static class SqlDmlCount
{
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
                commands[index].CommandText = originals[index] + "; SELECT CONVERT(int,@@ROWCOUNT) AS gmc_affected_rows;";
                batch.BatchCommands.Add(commands[index]);
            }
            using var reader = batch.ExecuteReader();
            var counts = new int[commands.Count];
            for (var index = 0; index < counts.Length; index++)
            {
                if (reader.FieldCount != 1 || reader.GetName(0) != "gmc_affected_rows" || !reader.Read())
                    throw new InvalidDataException("Missing exact DML batch count.");
                counts[index] = reader.GetInt32(0);
                if (reader.Read() || reader.NextResult() != (index + 1 < counts.Length))
                    throw new InvalidDataException("Unexpected DML batch result.");
            }
            return counts; // NextResult=false also proves no late provider error was discarded.
        }
        finally
        {
            for (var index = 0; index < commands.Count; index++) commands[index].CommandText = originals[index];
        }
    }

    internal static int Execute(SqlCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.CommandType != CommandType.Text || command.Transaction is null ||
            !ReferenceEquals(command.Transaction.Connection, command.Connection))
            throw new InvalidOperationException("A single DML statement in the caller's active transaction is required.");
        var original = command.CommandText;
        command.CommandText = original + "; SELECT CONVERT(int,@@ROWCOUNT);";
        try { return SqlInteger.RequireInt32(command.ExecuteScalar()); }
        finally { command.CommandText = original; }
    }
}
