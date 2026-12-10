using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerUndo
{
    // Same row shape and CLR values as Snapshot's positions result set.
    // Called only for SaveCellCore note/purchase_price, after its writes and
    // under the same SERIALIZABLE/meta.rev lock as the full before-image.
    // Nonstandard triggers, cascading updates or computed columns invalidate
    // the single-row assumption. NULL metadata also fails closed.
    internal static Dictionary<string, object?>? ReadIsolatedCellReceiptRow(
        SqlConnection conn, SqlTransaction tx, int contractId, long positionId)
    {
        const string sql = """
            SELECT p.* FROM dbo.positions p
            JOIN dbo.systems s ON s.id=p.system_id
            WHERE p.id=@position AND s.contract_id=@id
              AND OBJECTPROPERTY(OBJECT_ID(N'dbo.positions'), 'TableHasUpdateTrigger')=0
              AND OBJECTPROPERTY(OBJECT_ID(N'dbo.meta'), 'TableHasUpdateTrigger')=0
              AND OBJECTPROPERTY(OBJECT_ID(N'dbo.change_log'), 'TableHasInsertTrigger')=0
              AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys
                  WHERE referenced_object_id IN (OBJECT_ID(N'dbo.positions'), OBJECT_ID(N'dbo.meta'))
                    AND update_referential_action<>0)
              AND NOT EXISTS (SELECT 1 FROM sys.computed_columns)
            """;
        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = positionId;
        using var reader = cmd.ExecuteReader();
        var rows = ReadRows(reader);
        return rows.Count == 1 ? rows[0] : null;
    }
}
