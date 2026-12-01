using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerUndo
{
    // Dependency evidence only: these rows are never restored. Ignore computed
    // rest quantities/money, which the stage's own allocation legitimately changes.
    // Keep parent/source and other real stages, so Undo cannot overwrite a stale
    // allocation after another editor changed the family outside this document.
    private const string StageUndoContextSql = """
        SELECT full_kp.id AS parent_id,
          (SELECT c.* FROM dbo.contracts c
           WHERE c.id=full_kp.id OR (c.stage_of=full_kp.id AND c.id<>@id AND ISNULL(c.stage_rest,0)=0)
           ORDER BY c.id FOR JSON PATH, INCLUDE_NULL_VALUES) AS documents,
          (SELECT sy.* FROM dbo.systems sy JOIN dbo.contracts c ON c.id=sy.contract_id
           WHERE c.id=full_kp.id OR (c.stage_of=full_kp.id AND c.id<>@id AND ISNULL(c.stage_rest,0)=0)
           ORDER BY sy.id FOR JSON PATH, INCLUDE_NULL_VALUES) AS systems,
          (SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
           JOIN dbo.contracts c ON c.id=sy.contract_id
           WHERE c.id=full_kp.id OR (c.stage_of=full_kp.id AND c.id<>@id AND ISNULL(c.stage_rest,0)=0)
           ORDER BY p.id FOR JSON PATH, INCLUDE_NULL_VALUES) AS positions,
          (SELECT c.id,c.object_id,c.stage_of,c.stage_rest,c.locked,c.stage_sum FROM dbo.contracts c
           WHERE c.stage_of=full_kp.id AND c.stage_rest=1 ORDER BY c.id
           FOR JSON PATH, INCLUDE_NULL_VALUES) AS remainder
        FROM dbo.contracts stage JOIN dbo.contracts full_kp ON full_kp.id=stage.stage_of
        WHERE stage.id=@id
        """;

    private static long? StageParent(UndoSnapshot snapshot)
    {
        var row = snapshot.Rows("contract").Single();
        return row.TryGetValue("stage_of", out var parent) && parent is not null
            ? Convert.ToInt64(parent, CultureInfo.InvariantCulture) : null;
    }

    private static string? StageUndoProblem(SqlConnection conn, SqlTransaction tx, int id,
        UndoSnapshot target, UndoSnapshot now)
    {
        var parent = StageParent(now);
        if (parent is null)
            return StageParent(target) is not null ? "Отмена не может изменить связь документа с этапами." : null;
        if (StageParent(target) != parent || now.Rows("stage_context").Count != 1 ||
            JsonSerializer.Serialize(target.Rows("stage_context")) != JsonSerializer.Serialize(now.Rows("stage_context")))
            return "Полное КП или другие этапы изменились. Обновите этап перед отменой.";
        var current = now.Rows("contract").Single();
        var desired = target.Rows("contract").Single();
        foreach (var column in new[] { "id", "object_id", "kind", "stage_of", "stage_no", "stage_rest", "stage_sum", "locked" })
            if (!Equals(current.GetValueOrDefault(column), desired.GetValueOrDefault(column)))
                return "Отмена не может изменить принадлежность, подпись или договорную сумму этапа.";
        return SqlServerStages.StageUndoProblem(conn, tx, parent.Value, id);
    }

    private static void ReconcileStageUndo(SqlConnection conn, SqlTransaction tx, int id,
        UndoSnapshot target, UndoSnapshot before)
    {
        if (StageParent(target) is not long parent) return;
        // A text/price/order edit must not rewrite a computed remainder. A real
        // quantity/structure restoration must reconcile it in the SAME transaction.
        static string Quantities(UndoSnapshot snapshot) => JsonSerializer.Serialize(snapshot.Rows("positions")
            .Select(row => new { Id = row["id"], Source = row.GetValueOrDefault("stage_src"),
                Parent = row.GetValueOrDefault("parent_id"), Quantity = row.GetValueOrDefault("qty"),
                Outside = row.GetValueOrDefault("out_of_kp") }).OrderBy(row => Convert.ToInt64(row.Id)));
        SqlServerStages.ReconcileStageUndo(conn, tx, parent, id, Quantities(target) != Quantities(before));
    }
}
