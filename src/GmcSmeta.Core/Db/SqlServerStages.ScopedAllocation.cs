using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerStages
{
    // One transaction-local DML loop for exact scoped single or selected
    // allocations. Do not call the public revision-based writer per cell.
    // The adapter proves every selected source and target before this call.
    internal static void ApplyScopedAllocations(SqlConnection conn, SqlTransaction tx,
        long fullId, long stageId, IReadOnlyList<SqlStageAllocationCommand.Edit> edits)
    {
        RequireEditableStage(conn, tx, fullId, stageId, StageMutationPolicy.Operation.Quantity);
        var audit = new List<(long Id, string Details)>(250);
        var stageName = ContractName(conn, tx, stageId);
        var objectId = ObjectOfContract(conn, tx, fullId);
        foreach (var edit in edits)
        {
            var root = edit.Current.Source[0];
            var prior = edit.Current.Destination.FirstOrDefault();
            var removes = edit.Quantity <= (edit.Inline ? (decimal)Eps : 0m);
            if (removes && prior is not null)
                RequireNoAllocationCascade(conn, tx, prior.Id);
            if (removes && prior is null) continue;
            SetQtyCore(conn, tx, stageId, root.Id, root.SystemId, "", root.DisplayQuantity,
                edit.Quantity, prior?.Id, edit.Formula, edit.Inline);
            audit.Add((root.Id, $"Распределение: {stageName} / {prior?.DisplayQuantity ?? 0m:0.######} → {edit.Quantity:0.######}"));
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
        RefreshAllocationMoneyAndRest(conn, tx, fullId, [stageId], stageId, verify: true);
    }
}
