using System.Data;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerStages
{
    internal static string? StageUndoProblem(SqlConnection conn, SqlTransaction tx, long fullId, long stageId) =>
        StageGuardProblem(conn, tx, fullId, stageId, StageMutationPolicy.Operation.Quantity);

    internal static void ReconcileStageUndo(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, bool quantitiesChanged)
    {
        RequireEditableStage(conn, tx, fullId, stageId, StageMutationPolicy.Operation.Quantity);
        // Recreated stage anchors must still point to the source KP. Independent
        // stage-only rows have no stage_src and are not allocations.
        using (var links = new SqlCommand("""
            SELECT TOP(1) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@stage AND p.stage_src IS NOT NULL AND NOT EXISTS(
              SELECT 1 FROM dbo.positions src JOIN dbo.systems source_sy ON source_sy.id=src.system_id
              WHERE src.id=p.stage_src AND source_sy.contract_id=@full)
            """, conn, tx))
        {
            links.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
            links.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            if (links.ExecuteScalar() is not null)
                throw new InvalidOperationException("Отмена затронула строку, не принадлежащую полному КП.");
        }
        var (_, rows) = StageTable(conn, fullId, tx);
        if (rows.Any(row => row.Rest < -(decimal)Eps))
            throw new InvalidOperationException("Отмена превысила доступный объём полного КП. Обновите этап.");
        if (quantitiesChanged && RestDoc(conn, tx, fullId) is long rest)
            SyncRestCore(conn, tx, fullId, rest);
    }
}
