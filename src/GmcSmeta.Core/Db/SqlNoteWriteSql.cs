using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One bounded set-based DML/audit batch; exact actual values for every target, including no-ops.</summary>
internal static class SqlNoteWriteSql
{
    private static string ExactBefore(string field,string requestedColumn="before_value",string tableAlias="p") => $"""
        (({tableAlias}.[{field}] COLLATE Latin1_General_100_BIN2=r.{requestedColumn} COLLATE Latin1_General_100_BIN2
          AND DATALENGTH({tableAlias}.[{field}])=DATALENGTH(r.{requestedColumn}))
         OR ({tableAlias}.[{field}] IS NULL AND r.{requestedColumn} IS NULL))
        """;

    internal static SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction,
        SqlWriteIntent intent, IReadOnlyList<SqlNoteWriteBaseline> originals)
    {
        if (originals.Count is < 1 or > SqlNoteWriteBatchAdapter.MaxPositions || originals.Count != intent.Changes.Count)
            throw new ArgumentException("Exact bounded note group required.");
        var field = SqlNoteWriteBaseline.RequireTextField(originals[0].Field, originals[0].Schema32Fixture);
        var membership = originals[0].Schema32Fixture ? " AND ISNULL(p.out_of_kp,0)=0" : "";
        using var command = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        var sql = new StringBuilder($"""
            SET NOCOUNT ON;
            DECLARE @requested TABLE(id bigint PRIMARY KEY,before_value nvarchar(max),after_value nvarchar(max),
              changed bit NOT NULL,contract_id bigint,object_id bigint,details nvarchar(max),
              system_id bigint,parent_id bigint,after_name nvarchar(max),after_unit nvarchar(max),after_catalog bigint,form nvarchar(max));
            DECLARE @actual TABLE(id bigint PRIMARY KEY,before_value nvarchar(max));
            INSERT @requested(id,before_value,after_value,changed,contract_id,object_id,details,system_id,parent_id,after_name,after_unit,after_catalog,form) VALUES
            """);
        var changedCount = 0;
        for (var index = 0; index < originals.Count; index++)
        {
            var original = originals[index];
            var change = intent.Changes[index];
            if (change.Target.Id != original.PositionId || change.Target.Entity != SqlWriteEntity.Position || change.Target.Field != field || original.Field != field)
                throw new InvalidOperationException("Note group target order mismatch.");
            var suffix = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var id = "@id" + suffix;
            var before = "@before" + suffix;
            var after = "@after" + suffix;
            var changed = !change.Expected.Equals(change.Desired);
            if (index != 0) sql.Append(',');
            sql.Append('(').Append(id).Append(',').Append(before).Append(',').Append(after)
                .Append(changed ? ",1," : ",0,");
            command.Parameters.Add(id, SqlDbType.BigInt).Value = original.PositionId;
            command.Parameters.Add(before, SqlDbType.NVarChar, -1).Value = change.Expected.Value ?? DBNull.Value;
            command.Parameters.Add(after, SqlDbType.NVarChar, -1).Value = change.Desired.Value ?? DBNull.Value;
            // Ownership evidence is required for unchanged members too.
            sql.Append("@contract").Append(suffix).Append(",@object").Append(suffix).Append(',');
            command.Parameters.Add("@contract" + suffix, SqlDbType.BigInt).Value = original.ContractId;
            command.Parameters.Add("@object" + suffix, SqlDbType.BigInt).Value = original.ObjectId;
            if (changed)
            {
                changedCount++;
                sql.Append("@details").Append(suffix);
                command.Parameters.Add("@details" + suffix, SqlDbType.NVarChar, -1).Value =
                    $"{original.ContractName} / {original.SystemName} / {original.Name.Value}: {field}: «{change.Expected.Value ?? ""}» → «{change.Desired.Value ?? ""}»";
            }
            else sql.Append("NULL");
            // Reuse @after for the changed identity key instead of duplicating its text.
            sql.Append(",@system").Append(suffix).Append(",@parent").Append(suffix)
                .Append(',').Append(field == "name" ? after : "@finalName" + suffix)
                .Append(',').Append(field == "unit" ? after : "@finalUnit" + suffix)
                .Append(",@finalCatalog").Append(suffix).Append(",@form").Append(suffix);
            command.Parameters.Add("@system" + suffix, SqlDbType.BigInt).Value = original.SystemId;
            command.Parameters.Add("@parent" + suffix, SqlDbType.BigInt).Value = (object?)original.ParentId ?? DBNull.Value;
            if (field != "name")
                command.Parameters.Add("@finalName" + suffix, SqlDbType.NVarChar, -1).Value = original.Name.Value ?? DBNull.Value;
            if (field != "unit")
                command.Parameters.Add("@finalUnit" + suffix, SqlDbType.NVarChar, -1).Value = original.Unit.Value ?? DBNull.Value;
            command.Parameters.Add("@finalCatalog" + suffix, SqlDbType.BigInt).Value = original.CatalogId.Value ?? DBNull.Value;
            command.Parameters.Add("@form" + suffix, SqlDbType.NVarChar, -1).Value = original.Form.Value ?? DBNull.Value;
            sql.Append(')');
        }
        sql.AppendLine(";");
        // Skip empty business DML entirely: a statement with zero affected rows can still fire a trigger.
        if (changedCount > 0)
        {
            sql.Append($"""
                UPDATE p SET [{field}]=r.after_value
                OUTPUT inserted.id,deleted.[{field}] INTO @actual
                FROM dbo.positions p JOIN @requested r ON r.id=p.id WHERE r.changed=1 AND
                """).Append(' ').Append(ExactBefore(field)).Append(membership).AppendLine(";");
            sql.AppendLine("IF @@ROWCOUNT<>@changed_count THROW 51007,'Guarded note target changed',1;");
            command.Parameters.Add("@changed_count", SqlDbType.Int).Value = changedCount;
        }
        if (changedCount < originals.Count)
        {
            sql.Append($"""
                INSERT @actual SELECT p.id,p.[{field}] FROM dbo.positions p
                JOIN @requested r ON r.id=p.id WHERE r.changed=0 AND
                """).Append(' ').Append(ExactBefore(field)).Append(membership).AppendLine(";");
        }
        // Both actual sets must be complete before any business audit is inserted.
        sql.AppendLine("IF (SELECT COUNT(*) FROM @actual)<>@expected_count THROW 51007,'Guarded note target changed',1;");
        command.Parameters.Add("@expected_count", SqlDbType.Int).Value = originals.Count;
        if (changedCount > 0)
        {
            command.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
            command.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            sql.AppendLine("""
                INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                SELECT @ts,@user,N'position',r.id,N'update',r.details,r.contract_id,r.object_id
                FROM @requested r WHERE r.changed=1 ORDER BY r.id OFFSET 0 ROWS;
                IF @@ROWCOUNT<>@changed_count THROW 51007,'Guarded note audit incomplete',1;
                """);
        }
        // OUTPUT is pre-trigger evidence. Only the deleted value belongs in
        // the witness table; confirm the persisted target after UPDATE and
        // audit triggers in the same transaction, including no-op members.
        var actualJoin = "JOIN @requested r ON r.id=a.id JOIN dbo.positions p ON p.id=a.id" + membership +
            " AND p.system_id=r.system_id AND p.stage_src IS NULL" +
            " AND (p.parent_id=r.parent_id OR (p.parent_id IS NULL AND r.parent_id IS NULL)) AND " +
            ExactBefore("name","after_name") + " AND " + ExactBefore("unit","after_unit") +
            " AND (p.catalog_item_id=r.after_catalog OR (p.catalog_item_id IS NULL AND r.after_catalog IS NULL))" +
            " JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=r.contract_id" +
            " JOIN dbo.contracts c ON c.id=sy.contract_id AND c.object_id=r.object_id AND " +
            ExactBefore("form","form","c") +
            (field is "cost_note" or "cost_color" ? "" : " AND c.locked=0") +
            " JOIN dbo.objects o ON o.id=c.object_id AND o.archived=0";
        sql.AppendLine($"SELECT a.id,a.before_value,p.[{field}] FROM @actual a {actualJoin} ORDER BY a.id;");
        command.CommandText = sql.ToString();
        using var reader = command.ExecuteReader();
        return new SqlWriteReceipt(intent, Actual());

        IEnumerable<SqlWriteAppliedChange> Actual()
        {
            while (reader.Read())
                yield return new(new(SqlWriteEntity.Position, reader.GetInt64(0), field),
                    SqlWriteValue.From(reader.IsDBNull(1) ? null : reader.GetValue(1)),
                    SqlWriteValue.From(reader.IsDBNull(2) ? null : reader.GetValue(2)));
            if (reader.NextResult()) throw new InvalidDataException("Unexpected guarded note mutation result.");
        }
    }
}
