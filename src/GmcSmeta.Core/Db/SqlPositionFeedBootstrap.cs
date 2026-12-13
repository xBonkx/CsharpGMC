using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Shared bounded selection and worker lifetime for read-only scoped feed snapshots.</summary>
internal static class SqlFeedSnapshot
{
    internal static long[] ValidateSelection(long contractId, IEnumerable<long> positions,
        SqlPositionFeedFields fields, SqlPositionFeedFields allowed)
    {
        ArgumentNullException.ThrowIfNull(positions);
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        if (fields == 0 || (fields & ~allowed) != 0)
            throw new ArgumentOutOfRangeException(nameof(fields));
        var fieldCount = System.Numerics.BitOperations.PopCount((uint)fields);
        var maxRows = SqlNoteWriteBaseline.MaxRefreshPositions / (int)fieldCount;
        var ids = positions.Take(maxRows + 1).ToArray();
        if (ids.Length > maxRows || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Exact bounded feed projection required.", nameof(positions));
        return ids;
    }

    internal static void RequireSnapshot(SqlConnection conn, SqlTransaction tx)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(tx);
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Feed requires active Snapshot.");
        SqlServerWorkspace.RequirePilotDatabase(conn.ConnectionString);
    }

    // Only read-only operations may use this worker. Cancellation is cooperative
    // around synchronous SQL stages; the caller must retain its physical slot.
    internal static Task<T> RunAsync<T>(string connectionString,
        Func<SqlConnection, SqlTransaction, CancellationToken, T> read, CancellationToken token)
        => Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            SqlServerWorkspace.RequirePilotDatabase(connectionString);
            using var conn = await SqlServerDatabase.OpenAsync(connectionString, token).ConfigureAwait(false);
            using var tx = (SqlTransaction)await conn.BeginTransactionAsync(IsolationLevel.Snapshot, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var result = read(conn, tx, token);
            token.ThrowIfCancellationRequested();
            await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }, token);
}

/// <summary>Exact initial note/numeric originals and notification watermark from one
/// caller-owned read-only Snapshot. Not a complete document or financial projection.
/// Publish only after successful transaction completion.</summary>
public sealed class SqlPositionFeedBootstrap
{
    public SqlNoteFeedView View { get; }
    public SqlWriteFeedCursor Cursor { get; }
    public IReadOnlyList<SqlNoteWriteBaseline> Notes { get; }
    public IReadOnlyList<SqlPurchasePriceOriginal> NumericOriginals { get; }

    private SqlPositionFeedBootstrap(SqlNoteFeedView view, SqlWriteFeedCursor cursor,
        IReadOnlyList<SqlNoteWriteBaseline> notes, IReadOnlyList<SqlPurchasePriceOriginal> numbers)
    { View = view; Cursor = cursor; Notes = notes; NumericOriginals = numbers; }

    internal static long[] ValidateSelection(long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields)
        => SqlFeedSnapshot.ValidateSelection(contractId, positions, fields, SqlPositionFeedFields.All);

    public static SqlPositionFeedBootstrap Capture(SqlConnection conn, SqlTransaction tx,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields)
        => CaptureCore(conn, tx, contractId, ValidateSelection(contractId, positions, fields), fields, default);

    private static SqlPositionFeedBootstrap CaptureCore(SqlConnection conn, SqlTransaction tx,
        long contractId, long[] ids, SqlPositionFeedFields fields, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        token.ThrowIfCancellationRequested();
        // Capture cursor FIRST, never combine a fresh watermark with a stale display.
        var cursor = SqlWriteNotificationFeed.CaptureCursor(conn, tx, token);
        token.ThrowIfCancellationRequested();
        if (ids.Length == 0)
            return new(new SqlNoteFeedView(contractId, ids, fields), cursor, [], []);
        var result = SqlPositionFeedProjection.Read(conn, tx, contractId,
            ids.Select(id => (id, fields)).ToArray(), token);
        token.ThrowIfCancellationRequested();
        var noteCount = (fields & SqlPositionFeedFields.Note) != 0 ? ids.Length : 0;
        var numericCount = ids.Length * System.Numerics.BitOperations.PopCount((uint)(fields & SqlPositionFeedFields.Numeric));
        if (result.Notes.Count != noteCount || result.Numbers.Count != numericCount ||
            result.Notes.Any(o => o.ProtocolEpoch != cursor.ProtocolEpoch) ||
            result.Numbers.Any(o => o.ProtocolEpoch != cursor.ProtocolEpoch))
            throw new SqlWriteDependencyException("Position bootstrap projection or epoch changed.");
        return new(new SqlNoteFeedView(contractId, ids, fields), cursor, result.Notes, result.Numbers);
    }

    public static Task<SqlPositionFeedBootstrap> CaptureAsync(string connectionString,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields, CancellationToken token = default)
    {
        var ids = ValidateSelection(contractId, positions, fields);
        return SqlFeedSnapshot.RunAsync(connectionString,
            (conn, tx, ct) => CaptureCore(conn, tx, contractId, ids, fields, ct), token);
    }
}
