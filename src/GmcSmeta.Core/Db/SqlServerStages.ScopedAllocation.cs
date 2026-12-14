using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerStages
{
    // One transaction-local DML loop for exact scoped single or selected
    // allocations. Do not call the public revision-based writer per cell.
    // The adapter proves every selected source and target before this call.
    internal static void ApplyScopedAllocations(SqlConnection conn, SqlTransaction tx,
        long fullId, IReadOnlyList<SqlStageAllocationCommand.Edit> edits)
    {
        var stages = edits.Select(edit => edit.Input.StageId).Distinct().OrderBy(id => id).ToArray();
        foreach (var stage in stages)
            RequireEditableStage(conn, tx, fullId, stage, StageMutationPolicy.Operation.Quantity);
        var audit = new List<(long Id, string Details)>(250);
        var names = StagesOf(conn, fullId, rest: false, tx: tx).ToDictionary(s => s.Id, s => s.Name);
        var objectId = ObjectOfContract(conn, tx, fullId);
        foreach (var edit in edits)
        {
            var input = edit.Input;
            var stageId = input.StageId;
            var root = edit.Current.Source[0];
            var prior = edit.Current.Destination(stageId).FirstOrDefault();
            var removes = input.Quantity <= (input.Inline ? (decimal)Eps : 0m);
            ScopedRemoval? removal = null;
            if (removes)
            {
                if (prior is null) continue;
                removal = RequireNoAllocationCascade(conn, tx, prior.Id);
                if (removal.SystemId != prior.SystemId ||
                    removal.Children != edit.Current.Destination(stageId).Count - 1)
                    throw new SqlWriteDependencyException("Состав удаляемой позиции этапа изменился.");
            }
            SetQtyCore(conn, tx, stageId, fullId, root.Id, root.SystemId, root.DisplayQuantity,
                input.Quantity, prior?.Id, input.Formula, input.Inline, removal);
            audit.Add((root.Id, $"Распределение: {names[stageId]} / {prior?.DisplayQuantity ?? 0m:0.######} → {input.Quantity:0.######}"));
            if (audit.Count == 250)
            {
                SqlServerDatabase.LogPositionChanges(conn, tx, fullId, objectId, "edit", audit);
                audit.Clear();
            }
        }
        if (audit.Count != 0)
        {
            SqlServerDatabase.LogPositionChanges(conn, tx, fullId, objectId, "edit", audit);
        }
        RefreshAllocationMoneyAndRest(conn, tx, fullId, stages, verify: true);
    }
}
