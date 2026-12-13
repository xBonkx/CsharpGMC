using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact affected-row proof for one caller-owned DML statement, independent of session NOCOUNT.</summary>
internal static class SqlDmlCount
{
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
