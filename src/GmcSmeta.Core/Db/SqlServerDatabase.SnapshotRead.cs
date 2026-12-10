using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerDatabase
{
    // Do not change database options. Only opt in to an already enabled
    // snapshot isolation mode. RCSI alone is statement-level consistency
    // and cannot protect a multi-command document read.
    public static async Task<SqlTransaction?> TryBeginSnapshotReadAsync(SqlConnection conn,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var command = new SqlCommand(
            "SELECT snapshot_isolation_state FROM sys.databases WHERE database_id=DB_ID()", conn);
        var state = await command.ExecuteScalarAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (state is null or DBNull || Convert.ToInt32(state, System.Globalization.CultureInfo.InvariantCulture) != 1)
            return null;
        return (SqlTransaction)await conn.BeginTransactionAsync(IsolationLevel.Snapshot, token).ConfigureAwait(false);
    }
}
