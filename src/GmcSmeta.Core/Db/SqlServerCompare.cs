using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Сравнение двух документов на SQL Server (ui/compare_view → compare.py).</summary>
public static class SqlServerCompare
{
    public static CompareResult Compare(string connectionString, int idA, int idB,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var conn = token.CanBeCanceled
            ? SqlServerDatabase.OpenAsync(connectionString, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Open(connectionString);
        string Revision() => SqlReadCancellation.Revision(conn, token);
        var revision = Revision();
        if (string.IsNullOrWhiteSpace(revision))
            throw new InvalidOperationException("Не удалось прочитать ревизию документов.");
        var a = token.CanBeCanceled
            ? EstimateReader.LoadSqlAsync(conn, idA, token).GetAwaiter().GetResult()
            : EstimateReader.Load(conn, idA);
        token.ThrowIfCancellationRequested();
        var b = token.CanBeCanceled
            ? EstimateReader.LoadSqlAsync(conn, idB, token).GetAwaiter().GetResult()
            : EstimateReader.Load(conn, idB);
        token.ThrowIfCancellationRequested();
        if (revision != Revision())
            throw new InvalidOperationException("Документы изменились при сравнении. Повторите загрузку.");
        var result = DocumentCompare.CompareDocuments(a, b, token);
        token.ThrowIfCancellationRequested();
        return result;
    }

    // Called on the dialog's existing read worker. Both documents are
    // resolved inside a single admitted Snapshot; comparison itself is CPU
    // work and must not extend the SQL transaction's lifetime.
    internal static (CompareResult Result, SqlWriteFeedCursor Cursor, IReadOnlySet<string> Kinds) CompareOwnedSchema32(string connectionString, string nonce,
        int objectId, int idA, int idB, SqlWriteFeedCursor? displayed, CancellationToken token)
    {
        RequirePair(objectId, idA, idB);
        var documents = SqlFeedSnapshot.RunOwnedSchema32OnWorker(connectionString, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var kinds = SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, ct);
            var pair = ReadOwnedPair(conn, tx, objectId, idA, idB, ct);
            return (Pair: pair, Cursor: cursor, Kinds: kinds);
        }, token);
        var result = DocumentCompare.CompareDocuments(documents.Pair.A, documents.Pair.B, token);
        token.ThrowIfCancellationRequested();
        return (result, documents.Cursor, documents.Kinds);
    }

    internal static Task<SqlWriteFeedCursor> ProveOwnedExportAsync(string connectionString, string nonce,
        int objectId, int idA, int idB, CompareResult rendered, SqlWriteFeedCursor? cursor,
        IReadOnlySet<string>? kinds, CancellationToken token)
    {
        RequirePair(objectId, idA, idB);
        return SqlKpExportProjection.VerifyAsync(connectionString, nonce, cursor, kinds,
            (conn, tx, ct) => ReadOwnedPair(conn, tx, objectId, idA, idB, ct),
            pair => SqlKpExportProjection.SameComparison(rendered,
                DocumentCompare.CompareDocuments(pair.A, pair.B, token)), token);
    }

    private sealed record OwnedPair(EstimateDocument A, EstimateDocument B);

    private static void RequirePair(int objectId, int idA, int idB)
    {
        if (objectId <= 0 || idA <= 0 || idB <= 0 || idA == idB)
            throw new ArgumentException("Two distinct documents of the displayed object are required.");
    }

    private static OwnedPair ReadOwnedPair(SqlConnection conn, SqlTransaction tx, int objectId,
        int idA, int idB, CancellationToken ct)
    {
        // Do not compare a document moved to another object since the
        // dialog's selection was populated. No global revision check.
        using (var command = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.contracts WHERE object_id=@object AND id IN (@a,@b)", conn, tx))
        {
            command.Parameters.Add("@object", System.Data.SqlDbType.Int).Value = objectId;
            command.Parameters.Add("@a", System.Data.SqlDbType.Int).Value = idA;
            command.Parameters.Add("@b", System.Data.SqlDbType.Int).Value = idB;
            using var cancel = SqlReadCancellation.Register(command, ct);
            if (!Equals(command.ExecuteScalarAsync(ct).GetAwaiter().GetResult(), 2L))
                throw new InvalidOperationException("Состав документов изменился. Откройте сравнение заново.");
        }
        var a = EstimateReader.LoadSqlAsync(conn, idA, ct, tx, includeDiscount: true).GetAwaiter().GetResult();
        var b = EstimateReader.LoadSqlAsync(conn, idB, ct, tx, includeDiscount: true).GetAwaiter().GetResult();
        return new(a, b);
    }
}
