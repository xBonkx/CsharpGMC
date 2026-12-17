using System.Data;
using System.Globalization;
using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal static class SqlProcurementFieldSql
{
    internal static SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction,
        SqlWriteIntent intent, IReadOnlyList<SqlProcurementFieldOriginal> originals)
    {
        if (originals.Count < 1 || originals.Count > SqlProcurementFieldCommand.PositionLimit(originals[0].Identity.Schema32Fixture))
            throw new ArgumentException("Bounded procurement group required.");
        var field = originals[0].Field;
        var column = SqlProcurementFieldPolicy.Column(field);
        var storage = SqlProcurementFieldPolicy.Storage(field);
        var companion = SqlProcurementFieldPolicy.CompanionColumn(field);
        var stage = companion is not null;
        if (originals.Any(o => o.Field != field) || intent.Changes.Count != originals.Count * (stage ? 2 : 1))
            throw new ArgumentException("Exact procurement evidence required.");
        string Exact(string left, string right, bool text) => text
            ? $"(({left} COLLATE Latin1_General_100_BIN2={right} COLLATE Latin1_General_100_BIN2 AND DATALENGTH({left})=DATALENGTH({right})) OR ({left} IS NULL AND {right} IS NULL))"
            : $"(({left}={right}) OR ({left} IS NULL AND {right} IS NULL))";
        var guard = "p.position_id=r.position_id AND " +
            Exact("p.[" + column + "]", "r.b", storage.Type == SqlDbType.NVarChar) +
            (stage ? " AND " + Exact("p.[" + companion + "]", "r.bs", true) : "");
        using var cmd = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        var staged = SqlProcurementFieldBatch.Bind(cmd, intent, originals, field);
        var sql = new StringBuilder("SET NOCOUNT ON; ").Append(staged.Input)
            .Append("DECLARE @actual TABLE(id bigint PRIMARY KEY,b ").Append(storage.SqlType)
            .Append(",bs nvarchar(16)); ");
        var changedCount = staged.ChangedCount;
        if (changedCount > 0)
        {
            cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = ChangeLog.CurrentUser;
            cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
            cmd.Parameters.Add("@changed_count", SqlDbType.Int).Value = changedCount;
            sql.Append("UPDATE p SET [").Append(column).Append("]=r.a")
                .Append(stage ? ",[" + companion + "]=r.as_" : "").Append(",updated_at=SYSDATETIME(),updated_by=@user ")
                .Append("OUTPUT inserted.id,deleted.[").Append(column)
                .Append(stage ? "],deleted.[" + companion + "]" : "],NULL")
                .Append(" INTO @actual FROM dbo.procurement p JOIN @requested r ON r.id=p.id WHERE r.changed=1 AND ")
                .Append(guard).AppendLine(";");
            sql.AppendLine("IF @@ROWCOUNT<>@changed_count THROW 51007,'Guarded procurement changed',1;");
        }
        if (changedCount < originals.Count)
        {
            sql.Append("INSERT @actual SELECT p.id,p.[").Append(column)
                .Append(stage ? "],p.[" + companion + "]" : "],NULL")
                .Append(" FROM dbo.procurement p JOIN @requested r ON r.id=p.id WHERE r.changed=0 AND ")
                .Append(guard).AppendLine(";");
        }
        cmd.Parameters.Add("@expected_count", SqlDbType.Int).Value = originals.Count;
        sql.AppendLine("IF (SELECT COUNT(*) FROM @actual)<>@expected_count THROW 51007,'Guarded procurement changed',1;");
        if (changedCount > 0)
            sql.AppendLine("""
                INSERT dbo.change_log(ts,[user],entity,entity_id,action,details)
                SELECT @ts,@user,N'procurement',r.position_id,N'update',r.details
                FROM @requested r WHERE r.changed=1 ORDER BY r.id OFFSET 0 ROWS;
                IF @@ROWCOUNT<>@changed_count THROW 51007,'Guarded procurement audit incomplete',1;
                """);
        // OUTPUT is pre-trigger. Read the actual committed candidate after both
        // procurement DML and its audit; the receipt validates native values
        // against the intent, including unchanged targets and NULL.
        sql.Append("SELECT a.id,a.b,p.[").Append(column).Append("],a.bs,")
            .Append(stage ? "p.[" + companion + "]" : "NULL")
            .AppendLine(" FROM @actual a JOIN @requested r ON r.id=a.id " +
                "JOIN dbo.procurement p ON p.id=a.id AND p.position_id=r.position_id ORDER BY a.id;");
        var mutation = sql.ToString();
        cmd.CommandText = staged.Bulk
            ? mutation.Replace("@requested", SqlProcurementFieldBatch.TableName, StringComparison.Ordinal) +
                " DROP TABLE " + SqlProcurementFieldBatch.TableName + ";"
            : mutation;
        // The owned schema proves note is NVARCHAR(MAX). The receipt reads
        // the ID, preimage and post-audit text in ascending column order.
        var streamNote = originals[0].Identity.Schema32Fixture && field == SqlProcurementField.Note;
        using var reader = cmd.ExecuteReader(streamNote ? CommandBehavior.SequentialAccess : CommandBehavior.Default);
        var witness = new SqlNativeValueWitness(bufferedSqlText: !streamNote, sequentialSqlText: streamNote);
        return new SqlWriteReceipt(intent, Actual());

        IEnumerable<SqlWriteAppliedChange> Actual()
        {
            var index = 0;
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                while (index < originals.Count && originals[index].ProcurementId < id) index++;
                if (index >= originals.Count || originals[index].ProcurementId != id)
                    throw new InvalidOperationException("Actual receipt does not match the exact submitted command.");
                var (change, stageChange) = SqlProcurementFieldCommand.Changes(intent, originals[index], index);
                index++;
                if (!witness.Matches(reader, 1, change.Expected) || !witness.Matches(reader, 2, change.Desired) ||
                    stageChange is not null && (!witness.Matches(reader, 3, stageChange.Expected) ||
                        !witness.Matches(reader, 4, stageChange.Desired)))
                    throw new InvalidOperationException("Actual receipt does not match the exact submitted command.");
                yield return new(change.Target, change.Expected, change.Desired);
                if (stageChange is not null) yield return new(stageChange.Target, stageChange.Expected, stageChange.Desired);
            }
            if (reader.NextResult()) throw new InvalidDataException("Unexpected procurement evidence.");
        }
    }

    // A later order part (or its audit trigger) may modify a target already
    // checked by an earlier part. Recheck the entire outer intent in bounded reads,
    // before its receipt can reach the journal. Only explicit order columns
    // are admitted; omitted fields are not asserted as part of this intent.
    internal static void RequireOrderReadback(SqlConnection connection, SqlTransaction transaction,
        SqlWriteIntent intent, IReadOnlyList<(long ProcurementId, long PositionId)> keys)
    {
        string[] fields = ["order_ref", "stage", "supplier_id", "source", "invoice_ref", "paid_date"];
        var expected = intent.Changes.ToDictionary(c => c.Target, c => c.Desired);
        if (keys.Count is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions ||
            keys.Select(k => k.ProcurementId).Distinct().Count() != keys.Count ||
            keys.Select(k => k.PositionId).Distinct().Count() != keys.Count ||
            expected.Keys.Any(t => t.Entity != SqlWriteEntity.Procurement || !fields.Contains(t.Field)))
            throw new InvalidOperationException("Exact bounded order readback required.");
        // Keep each physical read below the provider bound, with one shared
        // expected set. Every batch is inside the same caller transaction.
        var witness = new SqlNativeValueWitness(bufferedSqlText: true);
        foreach (var batch in keys.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
        {
            using var cmd = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
            var sql = new StringBuilder("SELECT p.id,p.order_ref,p.stage,CONVERT(bigint,p.supplier_id),p.source,p.invoice_ref,p.paid_date " +
                "FROM dbo.procurement p JOIN (VALUES ");
            for (var i = 0; i < batch.Length; i++)
            {
                if (i != 0) sql.Append(',');
                var suffix = i.ToString(CultureInfo.InvariantCulture);
                sql.Append("(@id").Append(suffix).Append(",@position").Append(suffix).Append(')');
                cmd.Parameters.Add("@id" + suffix, SqlDbType.BigInt).Value = batch[i].ProcurementId;
                cmd.Parameters.Add("@position" + suffix, SqlDbType.BigInt).Value = batch[i].PositionId;
            }
            sql.Append(") r(id,position_id) ON p.id=r.id AND p.position_id=r.position_id ORDER BY p.id;");
            cmd.CommandText = sql.ToString();
            using var reader = cmd.ExecuteReader();
            var rows = 0;
            while (reader.Read())
            {
                rows++;
                var id = SqlInteger.ReadInt64(reader, 0);
                for (var i = 0; i < fields.Length; i++)
                {
                    var target = new SqlWriteTarget(SqlWriteEntity.Procurement, id, fields[i]);
                    if (!expected.Remove(target, out var desired)) continue;
                    if (!witness.Matches(reader, i + 1, desired))
                        throw new InvalidDataException("Сохранённые реквизиты заказа / оплаты отличаются от операции.");
                }
            }
            if (rows != batch.Length || reader.NextResult())
                throw new InvalidDataException("Не получен полный итог заказа / оплаты.");
        }
        if (expected.Count != 0)
            throw new InvalidDataException("Не получен полный итог заказа / оплаты.");
    }
}
