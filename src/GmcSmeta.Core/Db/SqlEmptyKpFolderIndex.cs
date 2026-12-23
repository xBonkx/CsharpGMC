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
    internal const string ProbeSql = "SELECT CASE WHEN EXISTS(SELECT 1 " + NativeKey + """

          AND EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k
            ON k.object_id=i.object_id AND k.index_id=i.index_id
            WHERE i.object_id=c.object_id AND k.column_id=c.column_id
              AND k.key_ordinal=1 AND k.is_included_column=0 AND i.type IN (1,2)
              AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0 AND i.allow_row_locks=1)
        ) THEN 1 ELSE 0 END;
        """;
    internal const string CreateSql = "IF NOT EXISTS(SELECT 1 " + NativeKey + """

        ) OR EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.contracts',N'U')
             AND name=N'IX_gmc_contracts_folder_object')
          THROW 51006,'Cannot prepare the folder membership seek index',1;
        CREATE NONCLUSTERED INDEX [IX_gmc_contracts_folder_object] ON dbo.contracts(object_id);
        """;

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
