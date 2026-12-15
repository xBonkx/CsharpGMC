using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One bounded set-based DML/audit batch; exact actual values for every target, including no-ops.</summary>
internal static class SqlNoteWriteSql
{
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
              changed bit NOT NULL,details nvarchar(max),{SqlPlainPositionWriteIdentity.Shape});
            DECLARE @actual TABLE(id bigint PRIMARY KEY,before_value nvarchar(max));
            INSERT @requested(id,before_value,after_value,changed,details,{SqlPlainPositionWriteIdentity.Columns}) VALUES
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
            if (changed)
            {
                changedCount++;
                sql.Append("@details").Append(suffix);
                command.Parameters.Add("@details" + suffix, SqlDbType.NVarChar, -1).Value =
                    $"{original.ContractName} / {original.SystemName} / {original.Name.Value}: {field}: «{change.Expected.Value ?? ""}» → «{change.Desired.Value ?? ""}»";
            }
            else sql.Append("NULL");
            var identityField = field is "name" or "unit" ? field : null;
            SqlPlainPositionWriteIdentity.AppendValues(sql, command, original, suffix,
                identityField, identityField is null ? null : after);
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
                """).Append(' ').Append(SqlPlainPositionWriteIdentity.ExactText(field, "before_value")).Append(membership).AppendLine(";");
            sql.AppendLine("IF @@ROWCOUNT<>@changed_count THROW 51007,'Guarded note target changed',1;");
            command.Parameters.Add("@changed_count", SqlDbType.Int).Value = changedCount;
        }
        if (changedCount < originals.Count)
        {
            sql.Append($"""
                INSERT @actual SELECT p.id,p.[{field}] FROM dbo.positions p
                JOIN @requested r ON r.id=p.id WHERE r.changed=0 AND
                """).Append(' ').Append(SqlPlainPositionWriteIdentity.ExactText(field, "before_value")).Append(membership).AppendLine(";");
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
        var estimateNoteOnly = originals[0].EstimateNoteOnly;
        if (estimateNoteOnly)
            sql.AppendLine(SqlPlainPositionRead.EstimateNoteReceiptSql());
        else
        {
            var costText = field is "cost_note" or "cost_color";
            var requireUnsigned = !costText || field == "cost_color" &&
                intent.Expectations.Any(e => e.Target.Entity == SqlWriteEntity.Contract &&
                    e.Target.Field == "locked" && Equals(e.Expected.Value, false));
            var actualJoin = SqlPlainPositionWriteIdentity.FinalJoin(originals[0].Schema32Fixture,
                requireUnsigned, originals[0].Schema32Fixture);
            if (costText)
                actualJoin += " " + (requireUnsigned && field == "cost_color"
                    ? SqlPlainPositionRead.EstimateColorReceiptEligibility : SqlPlainPositionRead.CostTextReceiptEligibility);
            sql.AppendLine($"SELECT a.id,a.before_value,p.[{field}] FROM @actual a {actualJoin} ORDER BY a.id;");
        }
        command.CommandText = sql.ToString();
        using var reader = command.ExecuteReader();
        var witness = new SqlNativeValueWitness();
        return new SqlWriteReceipt(intent, Actual());

        IEnumerable<SqlWriteAppliedChange> Actual()
        {
            if (estimateNoteOnly)
            {
                var original = originals.Single(); // only a single-cell note can use this route
                if (reader.Read())
                {
                    if (reader.GetInt32(10) != 0) throw new InvalidDataException("Unexpected note receipt ordinal.");
                    var budget = new SqlFeedProjectionBudget();
                    var actual = SqlPlainPositionRead.ReadEstimateNoteOriginal(reader,
                        original.ContractId, original.PositionId, budget);
                    if (!SqlPlainPositionRead.SameIdentity(original, actual))
                        throw new InvalidOperationException("Incomplete actual receipt.");
                    var ordinal = SqlPlainPositionRead.EstimateNoteBeforeOrdinal;
                    budget.Charge(reader, ordinal);
                    var change = intent.Changes.Single();
                    if (!witness.Matches(reader, ordinal, change.Expected) || !change.Desired.Equals(actual.OriginalNote))
                        throw new InvalidOperationException("Actual receipt does not match the exact submitted command.");
                    yield return new(change.Target, change.Expected, change.Desired);
                }
                if (reader.Read()) throw new InvalidDataException("Ambiguous note receipt.");
            }
            else
            {
                var index = 0;
                while (reader.Read())
                {
                    var id = reader.GetInt64(0);
                    // Missing rows must remain incomplete receipts, not an
                    // apparent conflict on the next otherwise valid row.
                    while (index < intent.Changes.Count && intent.Changes[index].Target.Id < id) index++;
                    if (index >= intent.Changes.Count)
                        throw new InvalidOperationException("Actual receipt does not match the exact submitted command.");
                    var change = intent.Changes[index++];
                    if (change.Target != new SqlWriteTarget(SqlWriteEntity.Position, id, field) ||
                        !witness.Matches(reader, 1, change.Expected) || !witness.Matches(reader, 2, change.Desired))
                        throw new InvalidOperationException("Actual receipt does not match the exact submitted command.");
                    yield return new(change.Target, change.Expected, change.Desired);
                }
            }
            if (reader.NextResult()) throw new InvalidDataException("Unexpected guarded note mutation result.");
        }
    }
}
