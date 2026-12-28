using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerPeopleAccess
{
    internal sealed record Issue(long Id, long ObjectId, DateTime CreatedAt, string Author)
    {
        public string Caption => $"№ {Id} · {CreatedAt:dd.MM.yyyy HH:mm} · {Author}";
    }
    // Never read a stored file path, personal details, or the payload for all historical lists.
    private const string ActiveOwner = """
         FROM dbo.access_lists a JOIN dbo.objects o ON o.id=a.object_id
         WHERE a.object_id=@owner AND o.archived=0
        """;
    private const string ListOwner = ActiveOwner + " AND a.kind=N'list'";

    internal static Task<(List<Issue> Items, bool More, SqlWriteFeedCursor Cursor)> IssuedListsAsync(
        string connection, string nonce, SqlWriteFeedCursor floor, long owner, CancellationToken token) =>
        IssuedHeadersAsync(connection, nonce, floor, owner, "list", token);

    internal static Task<(List<Issue> Items, bool More, SqlWriteFeedCursor Cursor)> IssuedOrdersAsync(
        string connection, string nonce, SqlWriteFeedCursor floor, long owner, CancellationToken token) =>
        IssuedHeadersAsync(connection, nonce, floor, owner, "order", token);

    private static Task<(List<Issue> Items, bool More, SqlWriteFeedCursor Cursor)> IssuedHeadersAsync(
        string connection, string nonce, SqlWriteFeedCursor floor, long owner, string kind, CancellationToken token)
    {
        if (owner <= 0) throw new ArgumentOutOfRangeException(nameof(owner));
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, floor);
            using var cmd = Command(conn, tx, "SELECT TOP (201) a.id,a.object_id,a.created_at,a.[user],a.kind " + ActiveOwner +
                " AND a.kind=@kind ORDER BY a.id DESC", ("@owner",owner), ("@kind",kind));
            using var r = cmd.ExecuteReaderAsync(ct).GetAwaiter().GetResult();
            var items = new List<Issue>();
            while (r.ReadAsync(ct).GetAwaiter().GetResult())
            {
                if (SqlInteger.ReadInt64(r,1) != owner || r.GetString(4) != kind) throw new InvalidDataException("Некорректный владелец или вид записи выдачи.");
                if (items.Count == 200) return (items,true,cursor);
                items.Add(new(SqlInteger.ReadInt64(r,0),owner,r.GetDateTime(2),r.GetString(3)));
            }
            return (items,false,cursor);
        },token);
    }
    internal static Task<(IReadOnlyList<AccessListHistoryPreview.Row> Rows, SqlWriteFeedCursor Cursor)> IssuedListRowsAsync(
        string connection, string nonce, SqlWriteFeedCursor floor, long owner, Issue issue, CancellationToken token)
    {
        // Synchronous owner validation is preserved before creating the task.
        return ReadRowsAsync(IssuedListDataAsync(connection, nonce, floor, owner, issue, token));
        static async Task<(IReadOnlyList<AccessListHistoryPreview.Row>, SqlWriteFeedCursor)> ReadRowsAsync(
            Task<(string Data, SqlWriteFeedCursor Cursor)> pending)
        {
            var selected = await pending.ConfigureAwait(false);
            return (AccessListHistoryPreview.Read(selected.Data), selected.Cursor);
        }
    }

    // Reuse the same bounded selected-record projection for restoring local
    // checkmarks in the issue composer. No historical file path is loaded.
    internal static Task<(string Data, SqlWriteFeedCursor Cursor)> IssuedListDataAsync(
        string connection, string nonce, SqlWriteFeedCursor floor, long owner, Issue issue, CancellationToken token)
    {
        if (owner <= 0 || issue.ObjectId != owner || issue.Id <= 0) throw new ArgumentException("Список другого объекта.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, floor);
            using var cmd = Command(conn, tx, "SELECT a.id,a.object_id,a.created_at,a.[user],a.kind,CASE WHEN DATALENGTH(a.[data])<=4194304 THEN a.[data] END " + ListOwner + " AND a.id=@id", ("@owner",owner),("@id",issue.Id));
            using var r = cmd.ExecuteReaderAsync(ct).GetAwaiter().GetResult();
            if (!r.ReadAsync(ct).GetAwaiter().GetResult() || r.GetString(4) != "list" ||
                new Issue(SqlInteger.ReadInt64(r,0), SqlInteger.ReadInt64(r,1), r.GetDateTime(2),r.GetString(3)) != issue)
                throw new SqlWriteDependencyException("Запись выдачи изменилась. Откройте историю заново.");
            if (r.IsDBNull(5)) throw new InvalidDataException("Сохранённый состав отсутствует или слишком велик для просмотра.");
            return (r.GetString(5),cursor);
        },token);
    }
}
