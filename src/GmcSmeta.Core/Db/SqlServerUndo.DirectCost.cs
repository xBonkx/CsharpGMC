using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerUndo
{
    // Same membership and field restrictions as SaveSummaryCells and
    // SetCostFormatting. Called only after the selective patch's exact
    // expected-value comparison and the existing Undo transaction guards.
    private static void RestoreDirectCostCell(SqlConnection conn, SqlTransaction tx,
        int contractId, UndoCellPatch.Edit edit)
    {
        if (!UndoCellPatch.IsDirectCostField(edit.Field))
            throw new InvalidOperationException("Неподдерживаемое поле себестоимости.");
        var text = UndoCellPatch.IsDirectCostText(edit.Field);
        if (text)
            EstimateMutationScope.RequireDocument(conn, tx, contractId, allowLocked: true);
        else if (!SqlServerCostSummary.SummaryDocumentWritable(conn, tx, contractId, edit.Field))
            throw new InvalidOperationException("Себестоимость недоступна для изменения.");
        // Whitelisted identifier, bound value. Formatting can target components;
        // internal work prices can only target top-level positions inside KP.
        using var update = new SqlCommand(
            $"UPDATE p SET [{edit.Field}]=@value FROM dbo.positions p " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE p.id=@position AND sy.contract_id=@contract AND ISNULL(p.out_of_kp,0)=0" +
            (text ? "" : " AND p.parent_id IS NULL"), conn, tx);
        var parameter = text
            ? update.Parameters.Add("@value", SqlDbType.NVarChar, edit.Field == "cost_color" ? 16 : -1)
            : update.Parameters.Add("@value", SqlDbType.Float);
        parameter.Value = edit.Target is null ? DBNull.Value :
            text ? edit.Target : Convert.ToDouble(edit.Target, CultureInfo.InvariantCulture);
        update.Parameters.Add("@position", SqlDbType.BigInt).Value = edit.Id;
        update.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        if (update.ExecuteNonQuery() != 1)
            throw new DBConcurrencyException("Позиция себестоимости недоступна для отмены.");
        // ApplyCore verifies the complete live projection before COMMIT and
        // writes the existing Undo/Redo log and one revision for the whole step.
    }
}
