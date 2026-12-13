using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed class SqlWriteScopeLockException : InvalidOperationException
{
    public int ReturnCode { get; }
    public int FailedIndex { get; }

    internal SqlWriteScopeLockException(int returnCode, int failedIndex)
        : base($"SQL write scope acquisition failed (code {returnCode}, index {failedIndex}); rollback required.")
    {
        ReturnCode = returnCode;
        FailedIndex = failedIndex;
    }
}

/// <summary>
/// Acquires an already proven plan inside the caller's existing transaction, in one command.
/// Does not start a writer, transaction or retry, and does not change application protocol admission.
/// Call only on a SQL worker; any failure requires caller-owned rollback before another attempt.
/// </summary>
public static class SqlWriteScopeLocks
{
    public static void Acquire(SqlConnection connection, SqlTransaction transaction,
        SqlWriteScopePlan plan, int lockTimeoutMs = 15000)
    {
        using var command = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        AppendAcquisition(command, plan, lockTimeoutMs);
        using var reader = command.ExecuteReader();
        ReadAcquisition(reader);
    }

    internal static void AppendAcquisition(SqlCommand command, SqlWriteScopePlan plan, int lockTimeoutMs = 15000)
    {
        var connection = command.Connection;
        var transaction = command.Transaction;
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(plan);
        if (lockTimeoutMs is < 0 or > 15000) throw new ArgumentOutOfRangeException(nameof(lockTimeoutMs));
        if (plan.Requests.Count > 1000) throw new ArgumentException("Scope plan exceeds the bounded SQL parameter budget.", nameof(plan));
        if (!ReferenceEquals(transaction.Connection, connection))
            throw new InvalidOperationException("Scope locks require the caller's active transaction on this connection.");
        SqlServerWorkspace.RequirePilotDatabase(connection.ConnectionString);

        command.Parameters.Add("@timeout", SqlDbType.Int).Value = lockTimeoutMs;
        var sql = new StringBuilder("DECLARE @result int;\n");
        for (var index = 0; index < plan.Requests.Count; index++)
        {
            var request = plan.Requests[index];
            command.Parameters.Add("@resource" + index, SqlDbType.NVarChar, 255).Value = request.Key.Resource;
            command.Parameters.Add("@mode" + index, SqlDbType.NVarChar, 32).Value =
                request.Mode == SqlWriteLockMode.Shared ? "Shared" : "Exclusive";
            // Index is a bounded local integer; all resource data remains parameterized.
            sql.Append("EXEC @result=sys.sp_getapplock @Resource=@resource").Append(index)
                .Append(",@LockMode=@mode").Append(index)
                .Append(",@LockOwner=N'Transaction',@LockTimeout=@timeout;\n")
                .Append("IF @result<0 BEGIN SELECT @result,").Append(index).Append("; RETURN; END;\n");
        }
        sql.Append("SELECT 0,-1;");
        command.CommandText = sql.ToString();
    }

    internal static void ReadAcquisition(SqlDataReader reader)
    {
        if (!reader.Read()) throw new InvalidOperationException("SQL scope acquisition returned no result; rollback required.");
        var code = reader.GetInt32(0);
        var failedIndex = reader.GetInt32(1);
        if (code < 0) throw new SqlWriteScopeLockException(code, failedIndex);
    }
}
