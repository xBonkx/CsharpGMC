using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    internal static DateTime ObjectArchiveDateInYear(DateTime oldDate, int year)
    {
        DateOnly target;
        try { target = new(year, oldDate.Month, oldDate.Day); }
        catch (ArgumentOutOfRangeException) { target = new(year, 2, 28); }
        return target.ToDateTime(TimeOnly.MinValue);
    }

    private static WorkspaceAuditEvidence? ApplyObjectArchiveCore(SqlConnection conn, SqlTransaction tx, long id,
        bool? setArchived, DateTime? date, string action, string details, bool exactAudit = false)
    {
        using var update = new SqlCommand(setArchived.HasValue
            ? "UPDATE dbo.objects SET archived=@archived, archived_on=@on WHERE id=@id"
            : "UPDATE dbo.objects SET archived_on=@on WHERE id=@id", conn, tx);
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        if (setArchived.HasValue) update.Parameters.Add("@archived", SqlDbType.Bit).Value = setArchived.Value;
        update.Parameters.Add("@on", SqlDbType.Date).Value = (object?)date ?? DBNull.Value;
        if (SqlDmlCount.Execute(update) != 1) throw new DBConcurrencyException("Объект был удалён.");
        return Log(conn, tx, "object", id, action, details, null, id, exactAudit);
    }
}
