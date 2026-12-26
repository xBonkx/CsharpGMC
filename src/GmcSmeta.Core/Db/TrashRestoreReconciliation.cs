using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Thrown when the connection cannot confirm COMMIT. The caller MUST NOT retry the
/// restore; it must refresh server state or escalate with a correlation ID.
/// </summary>
public sealed class TrashCommitUnknownException : Exception
{
    public TrashCommitUnknownException(Exception cause)
        : base("Неизвестный результат SQL COMMIT: нужна сверка состояния сервера.", cause) { }
}

public static partial class SqlServerTrash
{
    /// <summary>
    /// Read-only reconciliation on a NEW SQL connection after an uncertain COMMIT.
    /// Confirm success only when the generated ID exists and its trash item is gone.
    /// Never replay an INSERT, DELETE or UPDATE here.
    /// </summary>
    private static bool RestoreReadbackConfirmed(string connectionString, RestoredItem item, long trashId)
    {
        try
        {
            SqlServerWorkspace.RequirePilotDatabase(connectionString);
            using var conn = SqlServerDatabase.Open(connectionString);
            using var tx = item.FolderMode is null ? null : conn.BeginTransaction(IsolationLevel.Serializable);
            var table = item.Kind == "object" ? "objects" :
                item.Kind == "contract" ? "contracts" :
                throw new InvalidDataException("Неизвестный тип восстановления.");
            using var cmd = new SqlCommand(
                $"SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.[{table}] WHERE id=@created) " +
                "AND NOT EXISTS(SELECT 1 FROM dbo.trash WHERE id=@trash) " +
                "THEN 1 ELSE 0 END", conn, tx);
            cmd.Parameters.Add("@created", SqlDbType.BigInt).Value = item.Id;
            cmd.Parameters.Add("@trash", SqlDbType.BigInt).Value = trashId;
            if (!SqlFlag.Require(cmd.ExecuteScalar())) return false;
            item.FolderMode?.RequireCurrent(conn, tx!, item.Id);
            return true;
        }
        catch (Exception ex) when (ex is SqlException or IOException or InvalidOperationException)
        {
            return false; // cannot establish success, so the caller reports UNKNOWN
        }
    }
}
