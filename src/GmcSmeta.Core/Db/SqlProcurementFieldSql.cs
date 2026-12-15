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
        if (originals.Count is < 1 or > SqlProcurementFieldCommand.MaxPositions)
            throw new ArgumentException("Bounded procurement group required.");
        var field = originals[0].Field;
        var column = SqlProcurementFieldPolicy.Column(field);
        var storage = SqlProcurementFieldPolicy.Storage(field);
        var companion = SqlProcurementFieldPolicy.CompanionColumn(field);
        var stage = companion is not null;
        var companionSize = SqlProcurementFieldPolicy.CompanionSize(field);
        if (originals.Any(o => o.Field != field) || intent.Changes.Count != originals.Count * (stage ? 2 : 1))
            throw new ArgumentException("Exact procurement evidence required.");
        string Exact(string left, string right, bool text) => text
            ? $"(({left} COLLATE Latin1_General_100_BIN2={right} COLLATE Latin1_General_100_BIN2 AND DATALENGTH({left})=DATALENGTH({right})) OR ({left} IS NULL AND {right} IS NULL))"
            : $"(({left}={right}) OR ({left} IS NULL AND {right} IS NULL))";
        var guard = "p.position_id=r.position_id AND " +
            Exact("p.[" + column + "]", "r.b", storage.Type == SqlDbType.NVarChar) +
            (stage ? " AND " + Exact("p.[" + companion + "]", "r.bs", true) : "");
        using var cmd = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        var sql = new StringBuilder("SET NOCOUNT ON; DECLARE @requested TABLE(id bigint PRIMARY KEY,position_id bigint NOT NULL,b ")
            .Append(storage.SqlType).Append(",a ").Append(storage.SqlType)
            .Append(",bs nvarchar(16),as_ nvarchar(16),changed bit NOT NULL,details nvarchar(max)); ")
            .Append("DECLARE @actual TABLE(id bigint PRIMARY KEY,b ").Append(storage.SqlType).Append(",a ")
            .Append(storage.SqlType).Append(",bs nvarchar(16),as_ nvarchar(16)); ")
            .Append("INSERT @requested(id,position_id,b,a,bs,as_,changed,details) VALUES ");
        var changedCount = 0;
        for (var i = 0; i < originals.Count; i++)
        {
            var o = originals[i];
            var (change, stageChange) = SqlProcurementFieldCommand.Changes(intent, o, i);
            var suffix = i.ToString(CultureInfo.InvariantCulture);
            var changed = !change.Expected.Equals(change.Desired) ||
                stageChange is not null && !stageChange.Expected.Equals(stageChange.Desired);
            if (i != 0) sql.Append(',');
            sql.Append("(@id").Append(suffix).Append(",@position").Append(suffix).Append(",@b").Append(suffix)
                .Append(",@a").Append(suffix);
            cmd.Parameters.Add("@id" + suffix, SqlDbType.BigInt).Value = o.ProcurementId;
            cmd.Parameters.Add("@position" + suffix, SqlDbType.BigInt).Value = o.PositionId;
            cmd.Parameters.Add("@b" + suffix, storage.Type, storage.Size).Value = change.Expected.Value ?? DBNull.Value;
            cmd.Parameters.Add("@a" + suffix, storage.Type, storage.Size).Value = change.Desired.Value ?? DBNull.Value;
            if (stageChange is not null)
            {
                sql.Append(",@bs").Append(suffix).Append(",@as").Append(suffix);
                cmd.Parameters.Add("@bs" + suffix, SqlDbType.NVarChar, companionSize).Value = stageChange.Expected.Value ?? DBNull.Value;
                cmd.Parameters.Add("@as" + suffix, SqlDbType.NVarChar, companionSize).Value = stageChange.Desired.Value ?? DBNull.Value;
            }
            else sql.Append(",NULL,NULL");
            if (changed)
            {
                changedCount++;
                sql.Append(",1,@details").Append(suffix).Append(')');
                cmd.Parameters.Add("@details" + suffix, SqlDbType.NVarChar, -1).Value =
                    $"{column}: {change.Desired.Value}" + (stageChange is not null && !stageChange.Expected.Equals(stageChange.Desired)
                        ? $"; {companion} → {stageChange.Desired.Value}" : "");
            }
            else sql.Append(",0,NULL)");
        }
        sql.AppendLine(";");
        if (changedCount > 0)
        {
            cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = ChangeLog.CurrentUser;
            cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
            cmd.Parameters.Add("@changed_count", SqlDbType.Int).Value = changedCount;
            sql.Append("UPDATE p SET [").Append(column).Append("]=r.a")
                .Append(stage ? ",[" + companion + "]=r.as_" : "").Append(",updated_at=SYSDATETIME(),updated_by=@user ")
                .Append("OUTPUT inserted.id,deleted.[").Append(column).Append("],inserted.[").Append(column)
                .Append(stage ? "],deleted.[" + companion + "],inserted.[" + companion + "]" : "],NULL,NULL")
                .Append(" INTO @actual FROM dbo.procurement p JOIN @requested r ON r.id=p.id WHERE r.changed=1 AND ")
                .Append(guard).AppendLine(";");
            sql.AppendLine("IF @@ROWCOUNT<>@changed_count THROW 51007,'Guarded procurement changed',1;");
        }
        if (changedCount < originals.Count)
        {
            sql.Append("INSERT @actual SELECT p.id,p.[").Append(column).Append("],p.[").Append(column)
                .Append(stage ? "],p.[" + companion + "],p.[" + companion + "]" : "],NULL,NULL")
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
        cmd.CommandText = sql.ToString();
        using var reader = cmd.ExecuteReader();
        return new SqlWriteReceipt(intent, Actual());

        SqlWriteValue Value(int ordinal) => SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal));
        IEnumerable<SqlWriteAppliedChange> Actual()
        {
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                yield return new(new(SqlWriteEntity.Procurement, id, column), Value(1), Value(2));
                if (stage) yield return new(new(SqlWriteEntity.Procurement, id, companion!), Value(3), Value(4));
            }
            if (reader.NextResult()) throw new InvalidDataException("Unexpected procurement evidence.");
        }
    }

    // A later order part (or its audit trigger) may modify a target already
    // checked by an earlier part. Recheck the outer intent in one bounded read,
    // before its receipt can reach the journal. Only explicit order columns
    // are admitted; unrelated fields are not read or asserted.
    internal static void RequireOrderReadback(SqlConnection connection, SqlTransaction transaction,
        SqlWriteIntent intent, IReadOnlyList<(long ProcurementId, long PositionId)> keys)
    {
        string[] fields = ["order_ref", "stage", "supplier_id", "source", "invoice_ref", "paid_date"];
        var expected = intent.Changes.ToDictionary(c => c.Target, c => c.Desired);
        if (keys.Count is < 1 or > SqlProcurementFieldCommand.MaxPositions ||
            keys.Select(k => k.ProcurementId).Distinct().Count() != keys.Count ||
            keys.Select(k => k.PositionId).Distinct().Count() != keys.Count ||
            expected.Keys.Any(t => t.Entity != SqlWriteEntity.Procurement || !fields.Contains(t.Field)))
            throw new InvalidOperationException("Exact bounded order readback required.");
        using var cmd = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        var sql = new StringBuilder("SELECT p.id,p.order_ref,p.stage,CONVERT(bigint,p.supplier_id),p.source,p.invoice_ref,p.paid_date " +
            "FROM dbo.procurement p JOIN (VALUES ");
        for (var i = 0; i < keys.Count; i++)
        {
            if (i != 0) sql.Append(',');
            var suffix = i.ToString(CultureInfo.InvariantCulture);
            sql.Append("(@id").Append(suffix).Append(",@position").Append(suffix).Append(')');
            cmd.Parameters.Add("@id" + suffix, SqlDbType.BigInt).Value = keys[i].ProcurementId;
            cmd.Parameters.Add("@position" + suffix, SqlDbType.BigInt).Value = keys[i].PositionId;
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
                if (!desired.Equals(SqlWriteValue.From(reader.IsDBNull(i + 1) ? null : reader.GetValue(i + 1))))
                    throw new InvalidDataException("Сохранённые реквизиты заказа / оплаты отличаются от операции.");
            }
        }
        if (rows != keys.Count || expected.Count != 0 || reader.NextResult())
            throw new InvalidDataException("Не получен полный итог заказа / оплаты.");
    }
}
