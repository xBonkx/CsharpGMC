using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerUndo
{
    private static void RestoreOrderCells(SqlConnection conn, SqlTransaction tx,
        int contractId, IReadOnlyList<UndoCellPatch.OrderEdit> edits)
    {
        if (edits.Count == 0) return;
        EstimateMutationScope.RequireDocument(conn, tx, contractId, allowLocked: false);
        if (SqlServerWorkspace.IsKpArchived(conn, tx, contractId))
            throw new DBConcurrencyException("КП архивировано.");
        // The entire topology was compared under meta.rev. Only update order,
        // never the row's price, content, parent, or system membership.
        // Set-based updates use the same statement semantics as drag-and-drop.
        foreach (var group in edits.GroupBy(edit => edit.Table))
        {
            var table = group.Key;
            if (table is not ("positions" or "systems"))
                throw new InvalidOperationException("Неизвестный тип перестановки.");
            using (var create = new SqlCommand(
                "CREATE TABLE #undo_order (id BIGINT PRIMARY KEY, old_ord INT NOT NULL, new_ord INT NOT NULL)", conn, tx))
                create.ExecuteNonQuery();
            var count = 0;
            foreach (var chunk in group.Chunk(200))
            {
                using var fill = new SqlCommand { Connection = conn, Transaction = tx };
                var values = new List<string>(chunk.Length);
                for (var i = 0; i < chunk.Length; i++)
                {
                    values.Add($"(@id{i},@old{i},@new{i})");
                    fill.Parameters.Add($"@id{i}", SqlDbType.BigInt).Value = chunk[i].Id;
                    fill.Parameters.Add($"@old{i}", SqlDbType.Int).Value = chunk[i].Expected;
                    fill.Parameters.Add($"@new{i}", SqlDbType.Int).Value = chunk[i].Target;
                }
                fill.CommandText = "INSERT #undo_order VALUES " + string.Join(",", values);
                fill.ExecuteNonQuery();
                count += chunk.Length;
            }
            using (var update = new SqlCommand(table == "positions"
                ? "UPDATE p SET [order]=o.new_ord FROM dbo.positions p JOIN #undo_order o ON o.id=p.id " +
                  "JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@contract AND p.[order]=o.old_ord"
                : "UPDATE sy SET [order]=o.new_ord FROM dbo.systems sy JOIN #undo_order o ON o.id=sy.id " +
                  "WHERE sy.contract_id=@contract AND sy.[order]=o.old_ord", conn, tx))
            {
                update.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
                if (update.ExecuteNonQuery() != count)
                    throw new DBConcurrencyException("Порядок строк изменился. Отмена не записана.");
            }
            using var drop = new SqlCommand("DROP TABLE #undo_order", conn, tx);
            drop.ExecuteNonQuery();
        }
    }
}
