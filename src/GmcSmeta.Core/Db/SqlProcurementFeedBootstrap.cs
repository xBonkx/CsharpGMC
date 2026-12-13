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
    {
        ArgumentNullException.ThrowIfNull(positions);
        if (contractId <= 0 || fields == 0 || (fields & ~SqlPositionFeedFields.ProcurementAll) != 0)
            throw new ArgumentOutOfRangeException(nameof(fields));
        var fieldCount = System.Numerics.BitOperations.PopCount((uint)fields);
        var maxRows = SqlNoteWriteBaseline.MaxRefreshPositions / (int)fieldCount;
        var ids = positions.Take(maxRows + 1).ToArray();
        if (ids.Length > maxRows || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Exact bounded procurement projection required.", nameof(positions));
        return ids;
    }

    public static SqlProcurementFeedBootstrap Capture(SqlConnection conn, SqlTransaction tx,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields)
    {
        var ids = ValidateSelection(contractId, positions, fields);
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Procurement bootstrap requires active Snapshot.");
        // Capture cursor BEFORE reading the displayed originals, in the same
        // transaction; never combine a freshly polled cursor with an old view.
        var cursor = SqlWriteNotificationFeed.CaptureCursor(conn, tx);
        var originals = SqlProcurementFeedProjection.Capture(conn, tx, contractId, ids, fields);
        var map = originals.Select(o => (o.ProcurementId, o.PositionId)).Distinct().ToArray();
        if (map.Length != ids.Length || originals.Any(o => o.ProtocolEpoch != cursor.ProtocolEpoch))
            throw new SqlWriteDependencyException("Procurement bootstrap identity or epoch changed.");
        return new(new SqlNoteFeedView(contractId, ids, fields, map), cursor, originals);
    }

    public static Task<SqlProcurementFeedBootstrap> CaptureAsync(string connectionString,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields, CancellationToken token = default)
    {
        var ids = ValidateSelection(contractId, positions, fields);
        return Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            SqlServerWorkspace.RequirePilotDatabase(connectionString);
            using var conn = await SqlServerDatabase.OpenAsync(connectionString, token).ConfigureAwait(false);
            using var tx = (SqlTransaction)await conn.BeginTransactionAsync(IsolationLevel.Snapshot, token).ConfigureAwait(false);
            var result = Capture(conn, tx, contractId, ids, fields);
            token.ThrowIfCancellationRequested();
            await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }, token);
    }
}
