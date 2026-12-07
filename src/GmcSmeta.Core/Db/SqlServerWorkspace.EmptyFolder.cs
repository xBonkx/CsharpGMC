using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    private static string EmptyObjectModeKey(long objectId) =>
        "gmc_empty_object_mode:" + objectId.ToString(CultureInfo.InvariantCulture);

    private static void ClearEmptyObjectMode(SqlConnection conn, SqlTransaction tx, long objectId)
    {
        using var cmd = new SqlCommand("DELETE dbo.meta WHERE [key]=@key", conn, tx);
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = EmptyObjectModeKey(objectId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Shared navigation preference for an empty object, not a document conversion.</summary>
    public static void SetEmptyObjectMode(string connectionString, long objectId,
        NavigationMode mode, string expectedRevision)
    {
        if (mode is not (NavigationMode.Kp or NavigationMode.Contracts))
            throw new ArgumentOutOfRangeException(nameof(mode));
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, expectedRevision);
        using (var obj = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.objects WITH (UPDLOCK,HOLDLOCK) WHERE id=@id AND archived=0", conn, tx))
        {
            obj.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            if (Convert.ToInt64(obj.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
                throw new InvalidOperationException("Папка не найдена или находится в архиве.");
        }
        using (var docs = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE object_id=@id", conn, tx))
        {
            docs.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            if (Convert.ToInt64(docs.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
                throw new InvalidOperationException("Перенос доступен только для пустой папки. Документы не изменены.");
        }
        if (SqlServerAgreements.Enabled(conn, tx))
        {
            using var legal = new SqlCommand(
                "SELECT COUNT_BIG(*) FROM dbo.agreements WITH (UPDLOCK,HOLDLOCK) WHERE object_id=@id", conn, tx);
            legal.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            if (Convert.ToInt64(legal.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
                throw new InvalidOperationException("В папке уже есть юридический договор.");
        }
        if (mode == NavigationMode.Kp) ClearEmptyObjectMode(conn, tx, objectId);
        else
        {
            using var write = new SqlCommand(
                "UPDATE dbo.meta SET [value]=N'contracts' WHERE [key]=@key; " +
                "IF @@ROWCOUNT=0 INSERT dbo.meta ([key],[value]) VALUES (@key,N'contracts');", conn, tx);
            write.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = EmptyObjectModeKey(objectId);
            write.ExecuteNonQuery();
        }
        Log(conn, tx, "object", objectId, "empty_object_mode",
            mode == NavigationMode.Contracts ? "Пустая папка → Договоры" : "Пустая папка → КП", null, objectId);
        BumpRevision(conn, tx);
        tx.Commit();
    }
}
