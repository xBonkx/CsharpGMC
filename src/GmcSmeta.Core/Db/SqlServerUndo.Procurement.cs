using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerUndo
{
    private static void RestoreProcurementCell(SqlConnection conn, SqlTransaction tx,
        int contractId, UndoCellPatch.ProcurementEdit edit)
    {
        if (!UndoCellPatch.IsProcurementField(edit.Field))
            throw new InvalidOperationException("Неподдерживаемое поле закупки.");
        EstimateMutationScope.RequireDocument(conn, tx, contractId, allowLocked: false);
        if (SqlServerWorkspace.IsKpArchived(conn, tx, contractId))
            throw new DBConcurrencyException("КП архивировано.");
        if (edit.Field == "supplier_id" && edit.Target is not null)
        {
            using var supplier = new SqlCommand(
                "SELECT 1 FROM dbo.suppliers WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx);
            supplier.Parameters.Add("@id", SqlDbType.BigInt).Value = edit.Target;
            if (supplier.ExecuteScalar() is null)
                throw new DBConcurrencyException("Исходный поставщик больше не существует.");
        }
        // Existing row identity only: no insertion/deletion or supplier-table
        // rewrites. Preserve every column that is not in this exact receipt.
        using var update = new SqlCommand(
            $"UPDATE pr SET [{edit.Field}]=@value,updated_at=SYSDATETIME(),updated_by=@user " +
            "FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE pr.id=@id AND pr.position_id=@position AND sy.contract_id=@contract", conn, tx);
        var type = edit.Field switch
        {
            "supplier_id" => SqlDbType.BigInt,
            "cost_price" => SqlDbType.Float,
            "due_date" or "paid_date" => SqlDbType.Date,
            _ => SqlDbType.NVarChar
        };
        var value = type == SqlDbType.NVarChar
            ? update.Parameters.Add("@value", type, -1) : update.Parameters.Add("@value", type);
        value.Value = edit.Target ?? DBNull.Value;
        update.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = ChangeLog.CurrentUser;
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = edit.Id;
        update.Parameters.Add("@position", SqlDbType.BigInt).Value = edit.PositionId;
        update.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        if (update.ExecuteNonQuery() != 1)
            throw new DBConcurrencyException("Запись закупки исчезла при отмене.");
    }
}
