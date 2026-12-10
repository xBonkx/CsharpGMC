using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // Store only the archive marker in the existing SQL metadata table. No move,
    // copy, change of identity, signature, estimate data or legal links.
    private static string KpArchiveKey(long id) =>
        "gmc_kp_archived:" + id.ToString(CultureInfo.InvariantCulture);

    // For queries already joining dbo.contracts AS c, fold the marker
    // check into the existing locked read. Preserve the NULL semantics of
    // IsKpArchived, and take the same range lock on the marker key.
    internal const string KpArchiveExistsForContractSql =
        "EXISTS (SELECT 1 FROM dbo.meta AS km WITH (HOLDLOCK) " +
        "WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)";

    internal static bool IsKpArchived(SqlConnection conn, SqlTransaction tx, long id)
    {
        using var cmd = new SqlCommand("SELECT [value] FROM dbo.meta WITH (HOLDLOCK) WHERE [key]=@key", conn, tx);
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = KpArchiveKey(id);
        return cmd.ExecuteScalar() is not null and not DBNull;
    }

    internal static void RequireKpActive(SqlConnection conn, SqlTransaction tx, long id)
    {
        if (IsKpArchived(conn, tx, id))
            throw new InvalidOperationException("КП в архиве. Сначала верните его в работу.");
    }

    public static bool SetKpArchived(string connectionString, long documentId, bool archived, string expectedRevision,
        KpArchiveScope? original = null)
    {
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        if (original is null) CheckRevision(conn, tx, expectedRevision);
        else
        {
            LockHeaderRevision(conn, tx, expectedRevision, original.Revision);
            if (original.Document.Id != documentId)
                throw new DBConcurrencyException("Исходный снимок относится к другому КП.");
            RequireOriginalDocumentMetadata(conn, tx, original.Document);
        }

        long objectId;
        string name;
        using (var doc = new SqlCommand(
            @"SELECT c.object_id,c.name,c.kind,c.stage_of,c.stage_rest,c.base_contract_id,o.archived
              FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK)
              JOIN dbo.objects o WITH (UPDLOCK,HOLDLOCK) ON o.id=c.object_id
              WHERE c.id=@id", conn, tx))
        {
            doc.Parameters.Add("@id", SqlDbType.BigInt).Value = documentId;
            using var r = doc.ExecuteReader();
            if (!r.Read() || r.GetString(2) != "kp" || !r.IsDBNull(3) ||
                (!r.IsDBNull(4) && Convert.ToBoolean(r.GetValue(4))))
                throw new InvalidOperationException("Архивировать отдельно можно только самостоятельное КП.");
            if (!r.IsDBNull(6) && Convert.ToBoolean(r.GetValue(6)))
                throw new InvalidOperationException("Папка в архиве. Сначала верните папку в работу.");
            if (archived && !r.IsDBNull(5))
                throw new InvalidOperationException("КП связано с другим документом. Отдельное архивирование недоступно.");
            objectId = SqlInteger.RequireInt64(r.GetValue(0));
            name = r.IsDBNull(1) ? "" : r.GetString(1);
        }

        // Do not hide a parent while leaving its live stage or dependent
        // contract orphaned. The restore action is always allowed for a marker
        // in an active folder, even if a legacy client later added dependencies.
        if (archived)
        {
            using var deps = new SqlCommand(
                @"SELECT COUNT_BIG(*) FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK)
                  WHERE stage_of=@id OR base_contract_id=@id", conn, tx);
            deps.Parameters.Add("@id", SqlDbType.BigInt).Value = documentId;
            if (SqlInteger.RequireInt64(deps.ExecuteScalar()) != 0)
                throw new InvalidOperationException("У КП есть связанные этапы или документы. Отдельное архивирование пока недоступно.");
        }

        var key = KpArchiveKey(documentId);
        using (var read = new SqlCommand("SELECT [value] FROM dbo.meta WITH (UPDLOCK,HOLDLOCK) WHERE [key]=@key", conn, tx))
        {
            read.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = key;
            var current = read.ExecuteScalar();
            if ((current is not null && current is not DBNull) == archived) return false;
        }
        using (var write = new SqlCommand(archived
            ? "INSERT dbo.meta ([key],[value]) VALUES (@key,@date)"
            : "DELETE dbo.meta WHERE [key]=@key", conn, tx))
        {
            write.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = key;
            if (archived)
                write.Parameters.Add("@date", SqlDbType.NVarChar, 32).Value = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (write.ExecuteNonQuery() != 1)
                throw new DBConcurrencyException("Состояние архива изменилось.");
        }
        Log(conn, tx, "contract", documentId, archived ? "archive_kp" : "unarchive_kp",
            name, documentId, objectId);
        BumpRevision(conn, tx);
        tx.Commit();
        return true;
    }
}
