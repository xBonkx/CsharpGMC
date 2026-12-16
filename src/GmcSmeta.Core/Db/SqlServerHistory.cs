using System.Data;
using System.Data.Common;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Чтение журнала изменений SQL Server — перенос history_dialog.show_history.
/// Только SELECT: история одного документа вместе со строками его объекта либо
/// последние записи всей базы, свежие сверху.
/// </summary>
public static class SqlServerHistory
{
    public const int Limit = 3000;

    public sealed record HistoryEntry(long Id, DateTime? Ts, string User, string Entity,
        long? EntityId, string Action, string Details, long? ContractId, long? ObjectId);

    public sealed record HistoryScope(string Title, string ObjectName);
    public sealed record HistorySnapshot(HistoryScope? Scope, IReadOnlyList<HistoryEntry> Entries);

    /// <summary>
    /// Read a document heading and history through one connection. Reject a mixed
    /// revision (including a document moved or removed between the two SELECTs).
    /// Global history has no separate heading query.
    /// </summary>
    public static HistorySnapshot ReadSnapshot(string connectionString, long? contractId = null,
        int limit = Limit, CancellationToken token = default)
    {
        ValidateLimit(limit);
        token.ThrowIfCancellationRequested();
        using var conn = OpenRead(connectionString, token);
        if (contractId is not long id)
            return new HistorySnapshot(null, List(conn, null, limit, token));

        string Revision() => token.CanBeCanceled
            ? SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Revision(conn);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var before = Revision();
            var scope = ContractScope(conn, id, token);
            var entries = scope is null
                ? Array.Empty<HistoryEntry>()
                : List(conn, id, limit, token);
            var after = Revision();
            token.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(before) && before == after)
                return new HistorySnapshot(scope, entries);
        }
        throw new InvalidOperationException("Документ изменился при чтении истории. Откройте её повторно.");
    }

    internal static (HistorySnapshot Snapshot, SqlWriteFeedCursor Cursor) ReadOwnedSchema32OnWorker(string connectionString, string nonce,
        long? contractId, long? expectedObjectId, SqlWriteFeedCursor? displayed, int limit = Limit, CancellationToken token = default)
    {
        ValidateLimit(limit);
        token.ThrowIfCancellationRequested();
        if (contractId.HasValue != expectedObjectId.HasValue)
            throw new ArgumentException("Expected history document owner required.", nameof(expectedObjectId));
        return SqlFeedSnapshot.RunOwnedSchema32OnWorker(connectionString, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var snapshot = contractId is long id
                ? ReadDocumentProjection(conn, tx, id, expectedObjectId!.Value, limit, ct)
                : new HistorySnapshot(null, List(conn, null, limit, ct, tx));
            return (snapshot, cursor);
        }, token);
    }

    private static SqlConnection OpenRead(string connectionString, CancellationToken token) =>
        token.CanBeCanceled
            ? SqlServerDatabase.OpenAsync(connectionString, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Open(connectionString);

    private static void ValidateLimit(int limit)
    {
        if (limit is < 1 or > Limit) throw new ArgumentOutOfRangeException(nameof(limit));
    }

    /// <summary>
    /// Заголовок и объект документа для окна истории. null — документ не найден
    /// (Python в этом случае просто не открывает окно).
    /// </summary>
    public static HistoryScope? ContractScope(string connectionString, long contractId,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var conn = OpenRead(connectionString, token);
        return ContractScope(conn, contractId, token);
    }

    private const string ScopeSql =
        "SELECT c.kind,c.number,c.[date],c.name,o.name FROM dbo.contracts c " +
        "JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@contractId";

    private static HistorySnapshot ReadDocumentProjection(SqlConnection conn, SqlTransaction tx,
        long contractId, long expectedObjectId, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // The heading and log belong to the same Snapshot. Skip the log for
        // a missing document, as in the original two-command route, or
        // a moved document whose new parent does not match the modal owner.
        using var cmd = new SqlCommand(ScopeSql + " AND c.object_id=@expectedObjectId; IF @@ROWCOUNT = 0 RETURN; " + ListSql,
            conn, tx) { CommandTimeout = 20 };
        AddListParameters(cmd, contractId, limit);
        cmd.Parameters.Add("@expectedObjectId", SqlDbType.BigInt).Value = expectedObjectId;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var scope = reader.Read() ? ReadScope(reader) : null;
        token.ThrowIfCancellationRequested();
        IReadOnlyList<HistoryEntry> entries = Array.Empty<HistoryEntry>();
        if (scope is not null)
        {
            if (!reader.NextResult())
                throw new InvalidDataException("Нет журнала в ответе SQL.");
            entries = ReadEntries(reader, token);
        }
        if (reader.NextResult())
            throw new InvalidDataException("Лишний результат SQL журнала.");
        token.ThrowIfCancellationRequested();
        return new HistorySnapshot(scope, entries);
    }

    private static HistoryScope? ContractScope(SqlConnection conn, long contractId, CancellationToken token,
        SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand(ScopeSql, conn, transaction) { CommandTimeout = 20 };
        cmd.Parameters.Add("@contractId", SqlDbType.BigInt).Value = contractId;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!r.Read()) { token.ThrowIfCancellationRequested(); return null; }
        token.ThrowIfCancellationRequested();
        return ReadScope(r);
    }

    private static HistoryScope ReadScope(DbDataReader r)
    {
        string Text(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
        return new HistoryScope(
            Documents.ContractTitleText(Text(0), Text(1), Text(2), Text(3)), Text(4));
    }

    /// <summary>
    /// Записи change_log по убыванию id. Для документа — его собственные строки плюс
    /// строки без contract_id, привязанные к объекту документа (ведомости, объект,
    /// выдача); для null — последние limit записей всей базы. Пустая таблица — пустой
    /// список, не исключение.
    /// </summary>
    public static IReadOnlyList<HistoryEntry> List(string connectionString,
        long? contractId = null, int limit = Limit, CancellationToken token = default)
    {
        ValidateLimit(limit);
        token.ThrowIfCancellationRequested();
        using var conn = OpenRead(connectionString, token);
        return List(conn, contractId, limit, token);
    }

    private const string ListSql =
            "SELECT TOP (@limit) id,ts,[user],entity,entity_id,action,details,contract_id,object_id " +
            "FROM dbo.change_log " +
            "WHERE @contractId IS NULL " +
            "   OR contract_id=@contractId " +
            "   OR (contract_id IS NULL AND object_id=" +
            "       (SELECT object_id FROM dbo.contracts WHERE id=@contractId)) " +
            "ORDER BY id DESC";

    private static void AddListParameters(SqlCommand cmd, long? contractId, int limit)
    {
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = limit;
        cmd.Parameters.Add("@contractId", SqlDbType.BigInt).Value =
            contractId is long id ? id : DBNull.Value;
    }

    private static IReadOnlyList<HistoryEntry> List(SqlConnection conn, long? contractId,
        int limit, CancellationToken token, SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand(ListSql, conn, transaction) { CommandTimeout = 20 };
        AddListParameters(cmd, contractId, limit);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadEntries(r, token);
    }

    private static IReadOnlyList<HistoryEntry> ReadEntries(DbDataReader r, CancellationToken token)
    {
        var rows = new List<HistoryEntry>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            string Text(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            long? Id(int i) => r.IsDBNull(i) ? null : SqlInteger.ReadInt64(r, i);
            rows.Add(new HistoryEntry(
                SqlInteger.ReadInt64(r, 0),
                r.IsDBNull(1) ? null : Convert.ToDateTime(r.GetValue(1), CultureInfo.InvariantCulture),
                Text(2), Text(3), Id(4), Text(5), Text(6), Id(7), Id(8)));
        }
        token.ThrowIfCancellationRequested();
        return rows;
    }
}
