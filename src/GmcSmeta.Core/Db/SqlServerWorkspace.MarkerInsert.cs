using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // The strict diagnostic observer receives a SqlCommand, not its typed caller. Associate
    // only these private, locally constructed commands with their original object and data.
    // No API accepts a command, SQL text or caller-provided metadata key for registration.
    private sealed record MarkerInsert(long Id, bool Archive, string? Value, SqlTransaction Transaction);
    private static readonly ConditionalWeakTable<SqlCommand, MarkerInsert> MarkerInserts = new();

    internal static int InsertFolderMode(SqlConnection conn, SqlTransaction tx, long id, string? value) =>
        InsertMarker(conn, new(id, false, value, tx));

    private static int InsertArchiveMarker(SqlConnection conn, SqlTransaction tx, long id, string? date) =>
        InsertMarker(conn, new(id, true, date, tx));

    private static int InsertMarker(SqlConnection conn, MarkerInsert insert)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(insert.Id);
        using var cmd = new SqlCommand(insert.Archive
            ? "INSERT dbo.meta ([key],[value]) VALUES (@key,@date)"
            : "INSERT dbo.meta ([key],[value]) VALUES (@key,@value)", conn, insert.Transaction);
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, insert.Archive ? 512 : 64).Value =
            insert.Archive ? KpArchiveKey(insert.Id) : EmptyObjectModeKey(insert.Id);
        cmd.Parameters.Add(insert.Archive ? "@date" : "@value", SqlDbType.NVarChar, insert.Archive ? 32 : -1)
            .Value = (object?)insert.Value ?? DBNull.Value;
        MarkerInserts.Add(cmd, insert);
        try { return SqlDmlCount.Execute(cmd); }
        finally { MarkerInserts.Remove(cmd); }
    }

    // null: not our writer. A registered command must pass the complete independent proof;
    // a change in SqlDmlCount's suffix, parameter layout or key grammar requires re-review.
    internal static bool? IsExactMarkerInsert(SqlCommand cmd)
    {
        if (!MarkerInserts.TryGetValue(cmd, out var insert)) return null;
        const string start = "INSERT dbo.meta ([key],[value]) VALUES (@key,";
        const string end = "); SELECT CONVERT(int,@@ROWCOUNT) AS gmc_affected_rows;";
        var archive = insert.Archive;
        var name = archive ? "@date" : "@value";
        var key = (archive ? "gmc_kp_archived:" : "gmc_empty_object_mode:") +
            insert.Id.ToString(CultureInfo.InvariantCulture);
        return insert.Id > 0 && cmd.CommandType == CommandType.Text && cmd.CommandText == start + name + end &&
            ReferenceEquals(cmd.Transaction, insert.Transaction) && ReferenceEquals(cmd.Connection, insert.Transaction.Connection) &&
            cmd.Parameters.Count == 2 && Exact(cmd.Parameters[0], "@key", archive ? 512 : 64, key) &&
            Exact(cmd.Parameters[1], name, archive ? 32 : -1, (object?)insert.Value ?? DBNull.Value) &&
            (archive ? DateOnly.TryParseExact(insert.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                : insert.Value is null or { Length: <= SqlWriteBinaryCodec.MaxTextLength });

        static bool Exact(SqlParameter p, string name, int size, object value) =>
            p.ParameterName == name && p.SqlDbType == SqlDbType.NVarChar && p.Direction == ParameterDirection.Input &&
            p.Size == size && p.Offset == 0 && Equals(p.Value, value);
    }
}
