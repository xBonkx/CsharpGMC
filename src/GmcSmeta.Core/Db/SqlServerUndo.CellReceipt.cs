using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerUndo
{
    // Same row shape and CLR values as Snapshot's positions result set.
    // Called under the same SERIALIZABLE/meta.rev lock as the full
    // before-image. Numeric leaf paths additionally prove no live links.
    // Nonstandard triggers, cascading updates or computed columns invalidate
    // the single-row assumption. NULL metadata also fails closed.
    private const string IsolatedCellReceiptSql = """
            SELECT p.* FROM dbo.positions p
            JOIN dbo.systems s ON s.id=p.system_id
            JOIN dbo.contracts c ON c.id=s.contract_id
            WHERE p.id=@position AND s.contract_id=@id
              AND (@leaf=0 OR (
                c.stage_of IS NULL AND p.parent_id IS NULL AND p.stage_src IS NULL
                AND NOT EXISTS (SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id)
                AND NOT EXISTS (SELECT 1 FROM dbo.contracts stage WHERE stage.stage_of=c.id)
                AND NOT EXISTS (SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
                -- UPDATE of zero act_lines may still fire an UPDATE trigger.
                AND OBJECTPROPERTY(OBJECT_ID(N'dbo.act_lines'), 'TableHasUpdateTrigger')=0
                AND OBJECTPROPERTY(OBJECT_ID(N'dbo.acts'), 'TableHasUpdateTrigger')=0
                AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys
                    WHERE referenced_object_id IN (OBJECT_ID(N'dbo.act_lines'), OBJECT_ID(N'dbo.acts'))
                      AND update_referential_action<>0)
              ))
              AND OBJECTPROPERTY(OBJECT_ID(N'dbo.positions'), 'TableHasUpdateTrigger')=0
              AND OBJECTPROPERTY(OBJECT_ID(N'dbo.meta'), 'TableHasUpdateTrigger')=0
              AND OBJECTPROPERTY(OBJECT_ID(N'dbo.change_log'), 'TableHasInsertTrigger')=0
              AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys
                  WHERE referenced_object_id IN (OBJECT_ID(N'dbo.positions'), OBJECT_ID(N'dbo.meta'))
                    AND update_referential_action<>0)
              AND NOT EXISTS (SELECT 1 FROM sys.computed_columns)
            """;

    internal static Dictionary<string, object?>? ReadIsolatedCellReceiptRow(
        SqlConnection conn, SqlTransaction tx, int contractId, long positionId,
        bool requireUnlinkedLeaf = false)
    {
        using var cmd = new SqlCommand(IsolatedCellReceiptSql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = positionId;
        cmd.Parameters.Add("@leaf", SqlDbType.Bit).Value = requireUnlinkedLeaf;
        using var reader = cmd.ExecuteReader();
        var rows = ReadRows(reader);
        return rows.Count == 1 ? rows[0] : null;
    }

    // Bounded batch: same schema-side-effect guard as the isolated cell.
    // Missing, foreign or duplicate rows invalidate the entire projection.
    internal static List<Dictionary<string, object?>>? ReadPurchaseReceiptRows(
        SqlConnection conn, SqlTransaction tx, int contractId, IReadOnlySet<long> ids)
    {
        if (ids.Count is < 1 or > 512 || ids.Any(id => id <= 0)) return null;
        var parameters = string.Join(",", Enumerable.Range(0, ids.Count).Select(i => "@p" + i));
        var sql = IsolatedCellReceiptSql.Replace("p.id=@position", "p.id IN (" + parameters + ")", StringComparison.Ordinal);
        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@leaf", SqlDbType.Bit).Value = false;
        var index = 0;
        foreach (var id in ids)
            cmd.Parameters.Add("@p" + index++, SqlDbType.BigInt).Value = id;
        using var reader = cmd.ExecuteReader();
        var rows = ReadRows(reader);
        return rows.Count == ids.Count ? rows : null;
    }
}
