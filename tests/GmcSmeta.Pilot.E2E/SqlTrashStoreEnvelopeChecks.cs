using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlTrashStoreEnvelopeChecks
{
    // Called only during the unpublished nonce-owned schema32 fixture seed. The
    // savepoint removes the trigger, control table and provisional trash rows.
    internal static void RequirePostInsertMetadata(SqlConnection conn, SqlTransaction tx, string nonce, long owner)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        tx.Save("trash_metadata_proof");
        try
        {
            void Run(string sql)
            {
                using var cmd = new SqlCommand(sql, conn, tx);
                cmd.ExecuteNonQuery();
            }
            Run("CREATE TABLE #trash_fault(n int NOT NULL); INSERT #trash_fault VALUES(0);");
            Run("""
                CREATE TRIGGER dbo.tr_fixture_trash_metadata ON dbo.trash AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE t SET kind=CASE WHEN f.n=1 THEN UPPER(i.kind) ELSE i.kind END,
                        title=CASE WHEN f.n=2 THEN i.title+N' ' ELSE i.title END,
                        object_name=CASE WHEN f.n=3 THEN i.object_name+N' ' ELSE i.object_name END,
                        deleted_at=CASE WHEN f.n=4 THEN DATEADD(day,1,i.deleted_at) ELSE i.deleted_at END,
                        deleted_by=CASE WHEN f.n=5 THEN N'' ELSE i.deleted_by END,
                        [rows]=CASE WHEN f.n=6 THEN i.[rows]+1 ELSE i.[rows] END,
                        data=CASE WHEN f.n=7 THEN i.data+N' ' ELSE i.data END
                    FROM dbo.trash t JOIN inserted i ON i.id=t.id CROSS JOIN #trash_fault f;
                END;
                """);
            if (SqlServerTrash.KeepObject(conn, tx, owner) <= 0)
                throw new InvalidOperationException("Unchanged physical trash record must return its generated ID.");
            for (int fault = 1; fault <= 7; fault++)
            {
                using var select = new SqlCommand("UPDATE #trash_fault SET n=@fault;", conn, tx);
                select.Parameters.Add("@fault", SqlDbType.Int).Value = fault;
                select.ExecuteNonQuery();
                try { _ = SqlServerTrash.KeepObject(conn, tx, owner); }
                catch (DBConcurrencyException) { continue; }
                throw new InvalidOperationException($"Changed trash field {fault} was certified.");
            }
        }
        finally { tx.Rollback("trash_metadata_proof"); }
    }
}
