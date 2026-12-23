using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Administrative prerequisite for the existing folder membership FORCESEEK.
// The write path never creates an index, drops its range lock or falls back to a scan.
internal static class SqlEmptyKpFolderIndex
{
    private const string NativeKey = """
        FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
        WHERE t.object_id=OBJECT_ID(N'dbo.contracts',N'U') AND t.is_memory_optimized=0
          AND c.name=N'object_id' AND c.user_type_id=c.system_type_id
          AND c.system_type_id=TYPE_ID(N'bigint') AND c.max_length=8 AND c.is_computed=0
        """;
    private const string HasIndex = "EXISTS(SELECT 1 " + NativeKey + """

          AND EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k
            ON k.object_id=i.object_id AND k.index_id=i.index_id
            WHERE i.object_id=c.object_id AND k.column_id=c.column_id
              AND k.key_ordinal=1 AND k.is_included_column=0 AND i.type IN (1,2)
              AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0 AND i.allow_row_locks=1)
        )
        """;
    internal const string ProbeSql = "SELECT CASE WHEN " + HasIndex + " THEN 1 ELSE 0 END;";
    internal const string StatusSql = "SELECT CONVERT(nvarchar(128),SERVERPROPERTY(N'ServerName')),DB_NAME(),CASE WHEN " +
        HasIndex + " THEN 1 WHEN HAS_PERMS_BY_NAME(N'dbo.contracts',N'OBJECT',N'VIEW DEFINITION')=1 THEN 0 END;";
    internal const string CreateSql = "IF NOT EXISTS(SELECT 1 " + NativeKey + """

        ) OR EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.contracts',N'U')
             AND name=N'IX_gmc_contracts_folder_object')
          THROW 51006,'Cannot prepare the folder membership seek index',1;
        CREATE NONCLUSTERED INDEX [IX_gmc_contracts_folder_object] ON dbo.contracts(object_id);
        """;

    internal sealed class CaptureFailure(string source,string database,SqlWriteFeedCursor floor,SqlException error)
        : Exception("SQL 8622: не удалось прочитать документы выбранной папки.",error)
    {
        internal Task<string> DescribeAsync(string connection,string nonce) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
            {
                // The failed snapshot is gone. Check the original transport and generation,
                // then read metadata only. Never parse or display a connection string here.
                if (conn.DataSource!=source || conn.Database!=database) return Describe(null,null,null);
                _=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
                using var cmd=new SqlCommand(StatusSql,conn,tx) { CommandTimeout=10 };
                using var r=SqlReadCancellation.ExecuteReader(cmd,ct);
                if (!r.Read()) return Describe(null,null,null);
                var result=Describe(r.IsDBNull(0)?null:r.GetString(0),r.IsDBNull(1)?null:r.GetString(1),
                    r.IsDBNull(2)?null:r.GetInt32(2)==1);
                return r.Read() || r.NextResult() ? Describe(null,null,null) : result;
            },default);
    }

    internal static string Describe(string? server,string? database,bool? ready)
    {
        // Keep only ordinary identifier labels in the user-copyable diagnostic.
        static bool Label(string? s) => !string.IsNullOrWhiteSpace(s) && s.Length<=128 &&
            s.All(c=>char.IsLetterOrDigit(c) || @" ._-$#()\".Contains(c));
        var target = Label(server) && Label(database) ? $" Сервер: {server}; база: {database}." : "";
        var status = (target.Length==0 ? null : ready) switch
        {
            true => "Подходящий индекс dbo.contracts(object_id) есть, но SQL отклонил адресный план. Не создавайте дублирующий индекс.",
            false => "В этой базе нет подходящего индекса dbo.contracts с первым ключом object_id.",
            null => "Наличие подходящего индекса dbo.contracts(object_id) не удалось подтвердить."
        };
        return $"SQL 8622: не удалось прочитать документы папки. Создание КП не начиналось.{target} {status} " +
            "Передайте администратору этот текст для проверки --empty-kp-folder-status.";
    }

    internal static bool Ready(SqlConnection conn, SqlTransaction tx)
    {
        using var probe = new SqlCommand(ProbeSql,conn,tx) { CommandTimeout = 10 };
        return Equals(probe.ExecuteScalar(),1);
    }

    internal static bool Ensure(SqlConnection conn, SqlTransaction tx)
    {
        if (!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Folder index preparation requires the administrative transaction.");
        if (Ready(conn,tx)) return false;
        using var create = new SqlCommand(CreateSql,conn,tx) { CommandTimeout = 120 };
        create.ExecuteNonQuery();
        if (!Ready(conn,tx)) throw new InvalidOperationException("Не подтверждён адресный индекс документов папки.");
        return true;
    }
}
