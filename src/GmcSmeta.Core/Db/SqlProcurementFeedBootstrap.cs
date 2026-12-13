using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One coherent initial narrow projection and feed cursor. Caller must
/// finish its read-only Snapshot before publication, and install a fresh owner
/// gate for the resulting view. This is not a full purchasing/financial screen.</summary>
public sealed class SqlProcurementFeedBootstrap
{
    public SqlNoteFeedView View { get; }
    public SqlWriteFeedCursor Cursor { get; }
    public IReadOnlyList<SqlProcurementFieldOriginal> Originals { get; }

    private SqlProcurementFeedBootstrap(SqlNoteFeedView view, SqlWriteFeedCursor cursor,
        IReadOnlyList<SqlProcurementFieldOriginal> originals)
    { View = view; Cursor = cursor; Originals = originals; }

    internal static long[] ValidateSelection(long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields)
        => SqlFeedSnapshot.ValidateSelection(contractId, positions, fields, SqlPositionFeedFields.ProcurementAll);

    public static SqlProcurementFeedBootstrap Capture(SqlConnection conn, SqlTransaction tx,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields)
        => CaptureCore(conn, tx, contractId, ValidateSelection(contractId, positions, fields), fields, default);

    private static SqlProcurementFeedBootstrap CaptureCore(SqlConnection conn, SqlTransaction tx,
        long contractId, long[] ids, SqlPositionFeedFields fields, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        token.ThrowIfCancellationRequested();
        // Capture cursor BEFORE reading the displayed originals, in the same
        // transaction; never combine a freshly polled cursor with an old view.
        var cursor = SqlWriteNotificationFeed.CaptureCursor(conn, tx, token);
        token.ThrowIfCancellationRequested();
        var originals = SqlProcurementFeedProjection.Capture(conn, tx, contractId, ids, fields, token);
        token.ThrowIfCancellationRequested();
        var map = originals.Select(o => (o.ProcurementId, o.PositionId)).Distinct().ToArray();
        if (map.Length != ids.Length || originals.Any(o => o.ProtocolEpoch != cursor.ProtocolEpoch))
            throw new SqlWriteDependencyException("Procurement bootstrap identity or epoch changed.");
        return new(new SqlNoteFeedView(contractId, ids, fields, map), cursor, originals);
    }

    public static Task<SqlProcurementFeedBootstrap> CaptureAsync(string connectionString,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields, CancellationToken token = default)
    {
        var ids = ValidateSelection(contractId, positions, fields);
        return SqlFeedSnapshot.RunAsync(connectionString,
            (conn, tx, ct) => CaptureCore(conn, tx, contractId, ids, fields, ct), token);
    }
}
