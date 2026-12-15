using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Reads the unique existing parent row of a source allocation.
/// Uses the caller's transaction; no independent connection or write.
/// </summary>
internal static class StageExistingRowReader
{
    internal sealed record Row(long Id, decimal Quantity, double? NativeQuantity = null);

    internal const string ReadSql =
        "SELECT TOP(2) p.id,p.qty FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
        "WHERE sy.contract_id=@stage AND p.stage_src=@src AND p.parent_id IS NULL AND p.out_of_kp=0";

    internal static Row? Read(SqlConnection conn, SqlTransaction tx, long stageId, long sourceId)
    {
        using var cmd = new SqlCommand(ReadSql, conn, tx);
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
        cmd.Parameters.Add("@src", SqlDbType.BigInt).Value = sourceId;
        using var reader = cmd.ExecuteReader();
        var row = ReadUnique(reader);
        if (reader.NextResult()) throw new InvalidDataException("Unexpected stage row result.");
        return row;
    }

    // Same exact parent-row scope as Read. The caller owns a serializable
    // transaction; no independent connection. Bulk callers consume each
    // stage/source once and still perform the live dependency checks on DML.
    internal const string ReadStageSql =
        "SELECT p.stage_src,p.id,p.qty FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
        "WHERE sy.contract_id=@stage AND p.stage_src IS NOT NULL AND p.parent_id IS NULL AND p.out_of_kp=0";

    internal static Dictionary<long, Row> ReadStage(SqlConnection conn, SqlTransaction tx, long stageId,
        IEnumerable<long>? selectedSources = null)
    {
        var result = new Dictionary<long, Row>();
        void ReadBatch(long[]? ids)
        {
            using var cmd = new SqlCommand(ReadStageSql, conn, tx);
            cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
            if (ids is not null)
            {
                var names = new string[ids.Length];
                for (var index = 0; index < ids.Length; index++)
                {
                    names[index] = "@src" + index.ToString(CultureInfo.InvariantCulture);
                    cmd.Parameters.Add(names[index], SqlDbType.BigInt).Value = ids[index];
                }
                cmd.CommandText += " AND p.stage_src IN (" + string.Join(",", names) + ")";
            }
            using var reader = cmd.ExecuteReader();
            ReadStageRows(reader, result);
            if (reader.NextResult()) throw new InvalidDataException("Unexpected stage membership result.");
        }
        if (selectedSources is null) ReadBatch(null);
        else foreach (var chunk in selectedSources.Distinct().Chunk(500)) ReadBatch(chunk);
        return result;
    }

    internal static Dictionary<long, Row> ReadStageRows(IDataReader reader)
    {
        var result = new Dictionary<long, Row>();
        ReadStageRows(reader, result);
        return result;
    }

    private static void ReadStageRows(IDataReader reader, Dictionary<long, Row> result)
    {
        while (reader.Read())
        {
            var source = SqlInteger.ReadInt64(reader, 0);
            var id = SqlInteger.ReadInt64(reader, 1);
            double? native = reader.IsDBNull(2) ? null :
                Convert.ToDouble(reader.GetValue(2), CultureInfo.InvariantCulture);
            var qty = native is double value ? Money.FromDouble(value) : 0m;
            if (!result.TryAdd(source, new Row(id, qty, native)))
                throw new InvalidOperationException("Повторяющаяся исходная позиция в этапе. Проверьте распределение.");
        }
    }

    internal static Row? ReadUnique(IDataReader reader)
    {
        if (!reader.Read()) return null;
        var id = SqlInteger.ReadInt64(reader, 0);
        double? native = reader.IsDBNull(1) ? null :
            Convert.ToDouble(reader.GetValue(1), CultureInfo.InvariantCulture);
        var qty = native is double value ? Money.FromDouble(value) : 0m;
        if (reader.Read())
            throw new InvalidOperationException("Повторяющаяся исходная позиция в этапе. Проверьте распределение.");
        return new Row(id, qty, native);
    }
}
