using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One bounded DML/audit batch; exact actual values are returned for every target, including no-ops.</summary>
internal static class SqlNoteWriteSql
{
    internal static SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction,
        SqlWriteIntent intent, IReadOnlyList<SqlNoteWriteBaseline> originals)
    {
        using var command = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        var sql = new StringBuilder("SET NOCOUNT ON; DECLARE @actual TABLE(id bigint PRIMARY KEY,before_value nvarchar(max),after_value nvarchar(max));\n");
        command.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        command.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        for (var index = 0; index < originals.Count; index++)
        {
            var original = originals[index];
            var change = intent.Changes[index];
            var suffix = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var id = "@id" + suffix;
            var before = "@before" + suffix;
            var after = "@after" + suffix;
            var predicate = "id=" + id + " AND ((note COLLATE Latin1_General_100_BIN2=" + before +
                " COLLATE Latin1_General_100_BIN2 AND DATALENGTH(note)=DATALENGTH(" + before +
                ")) OR (note IS NULL AND " + before + " IS NULL))";
            var unchanged = change.Expected.Equals(change.Desired);
            sql.Append(unchanged ? "INSERT @actual SELECT id,note,note FROM dbo.positions WHERE " :
                "UPDATE dbo.positions SET note=" + after + " OUTPUT inserted.id,deleted.note,inserted.note INTO @actual WHERE ")
                .Append(predicate).Append("; IF @@ROWCOUNT<>1 THROW 51007,'Guarded note target changed',1;\n");
            command.Parameters.Add(id, SqlDbType.BigInt).Value = original.PositionId;
            command.Parameters.Add(before, SqlDbType.NVarChar, -1).Value = change.Expected.Value ?? DBNull.Value;
            command.Parameters.Add(after, SqlDbType.NVarChar, -1).Value = change.Desired.Value ?? DBNull.Value;
            if (unchanged) continue;
            // Text is prepared from the immutable exact expected/desired values, then the receipt
            // verifies actual equality before the executor may record or COMMIT this entire group.
            sql.Append("INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) VALUES(@ts,@user,N'position',")
                .Append(id).Append(",N'update',@details").Append(suffix).Append(",@contract").Append(suffix)
                .Append(",@object").Append(suffix).Append(");\n");
            command.Parameters.Add("@contract" + suffix, SqlDbType.BigInt).Value = original.ContractId;
            command.Parameters.Add("@object" + suffix, SqlDbType.BigInt).Value = original.ObjectId;
            command.Parameters.Add("@details" + suffix, SqlDbType.NVarChar, -1).Value =
                $"{original.ContractName} / {original.SystemName} / {original.Name.Value}: note: «{change.Expected.Value ?? ""}» → «{change.Desired.Value ?? ""}»";
        }
        sql.Append("SELECT id,before_value,after_value FROM @actual ORDER BY id;");
        command.CommandText = sql.ToString();
        using var reader = command.ExecuteReader();
        var actual = new List<SqlWriteAppliedChange>(originals.Count);
        while (reader.Read())
        {
            actual.Add(new(new(SqlWriteEntity.Position, reader.GetInt64(0), "note"),
                SqlWriteValue.From(reader.IsDBNull(1) ? null : reader.GetValue(1)),
                SqlWriteValue.From(reader.IsDBNull(2) ? null : reader.GetValue(2))));
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected guarded note mutation result.");
        return new(intent, actual);
    }
}
