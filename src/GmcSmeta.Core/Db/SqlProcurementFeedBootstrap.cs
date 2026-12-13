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
        long contractId, long[] ids, SqlPositionFeedFields fields, CancellationToken token, bool schema32Fixture = false)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        token.ThrowIfCancellationRequested();
        // Capture cursor BEFORE reading the displayed originals, in the same
        // transaction; never combine a freshly polled cursor with an old view.
        var cursor = SqlWriteNotificationFeed.CaptureCursor(conn, tx, token, requireCompleteGuardCoverage: schema32Fixture);
        token.ThrowIfCancellationRequested();
        var originals = new List<SqlProcurementFieldOriginal>();
        var budget = new SqlFeedProjectionBudget();
        var groupCount = System.Numerics.BitOperations.PopCount((uint)fields);
        foreach (var batch in SqlFeedSnapshot.Batches(ids, fields))
        {
            token.ThrowIfCancellationRequested();
            var result = SqlProcurementFeedProjection.Capture(conn, tx, contractId, batch, fields, token, budget, schema32Fixture);
            if (result.Count != batch.Count * groupCount ||
                result.Any(o => o.ProtocolEpoch != cursor.ProtocolEpoch))
                throw new SqlWriteDependencyException("Procurement bootstrap projection or epoch changed.");
            originals.AddRange(result);
        }
        token.ThrowIfCancellationRequested();
        var map = originals.Select(o => (o.ProcurementId, o.PositionId)).Distinct().ToArray();
        if (map.Length != ids.Length)
            throw new SqlWriteDependencyException("Procurement bootstrap identity changed.");
        return new(new SqlNoteFeedView(contractId, ids, fields, map), cursor, originals.AsReadOnly());
    }

    internal static Task<SqlProcurementFeedBootstrap> CaptureOwnedSchema32Async(string cs, string nonce,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields, CancellationToken token = default)
    {
        var ids = ValidateLargeSelection(contractId, positions, fields);
        if (ids.Length == 0) throw new ArgumentException("Select displayed procurement rows.", nameof(positions));
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            if (!SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, fields, ct))
                throw new InvalidOperationException("Schema32 procurement fixture admission changed.");
            return CaptureCore(conn, tx, contractId, ids, fields, ct, schema32Fixture: true);
        }, token);
    }

    /// <summary>Explicit bounded multi-batch projection; one Snapshot, cursor and
    /// cumulative text budget. No intermediate publication.</summary>
    public static SqlProcurementFeedBootstrap CaptureLarge(SqlConnection conn, SqlTransaction tx,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields)
        => CaptureCore(conn, tx, contractId, ValidateLargeSelection(contractId, positions, fields), fields, default);

    internal static long[] ValidateLargeSelection(long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields)
        => SqlFeedSnapshot.ValidateSelection(contractId, positions, fields, SqlPositionFeedFields.ProcurementAll, large: true);

    public static Task<SqlProcurementFeedBootstrap> CaptureLargeAsync(string connectionString,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields, CancellationToken token = default)
    {
        var ids = ValidateLargeSelection(contractId, positions, fields);
        return SqlFeedSnapshot.RunAsync(connectionString,
            (conn, tx, ct) => CaptureCore(conn, tx, contractId, ids, fields, ct), token);
    }

    public static Task<SqlProcurementFeedBootstrap> CaptureAsync(string connectionString,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields, CancellationToken token = default)
    {
        var ids = ValidateSelection(contractId, positions, fields);
        return SqlFeedSnapshot.RunAsync(connectionString,
            (conn, tx, ct) => CaptureCore(conn, tx, contractId, ids, fields, ct), token);
    }
}
