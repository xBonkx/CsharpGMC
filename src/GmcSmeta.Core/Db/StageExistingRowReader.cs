using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Reads the unique existing parent row of a source allocation.
/// Uses the caller's transaction; no independent connection or write.
/// </summary>
internal static class StageExistingRowReader
{
    internal sealed record Row(long Id, decimal Quantity);

    internal const string ReadSql =
        "SELECT TOP(2) p.id,p.qty FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
        "WHERE sy.contract_id=@stage AND p.stage_src=@src AND p.parent_id IS NULL AND p.out_of_kp=0";

    internal static Row? Read(SqlConnection conn, SqlTransaction tx, long stageId, long sourceId)
    {
        using var cmd = new SqlCommand(ReadSql, conn, tx);
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
        cmd.Parameters.Add("@src", SqlDbType.BigInt).Value = sourceId;
        using var reader = cmd.ExecuteReader();
        return ReadUnique(reader);
    }

    internal static Row? ReadUnique(IDataReader reader)
    {
        if (!reader.Read()) return null;
        var id = SqlInteger.ReadInt64(reader, 0);
        var qty = reader.IsDBNull(1) ? 0m :
            Money.FromDouble(Convert.ToDouble(reader.GetValue(1), CultureInfo.InvariantCulture));
        if (reader.Read())
            throw new InvalidOperationException("Повторяющаяся исходная позиция в этапе. Проверьте распределение.");
        return new Row(id, qty);
    }
}
