using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One typed staging relation for a complete procurement mutation.
/// Large inputs use the caller's existing transaction, never separate business
/// batches. The same DML, CAS, audit and native receipt consume either shape.</summary>
internal static class SqlProcurementFieldBatch
{
    internal const int BulkThreshold = 64;
    internal const string TableName = "#scoped_procurement_requested";

    internal static (string Input, int ChangedCount, bool Bulk) Bind(SqlCommand cmd,
        SqlWriteIntent intent, IReadOnlyList<SqlProcurementFieldOriginal> originals,
        SqlProcurementField field)
    {
        var storage = SqlProcurementFieldPolicy.Storage(field);
        var companionSize = SqlProcurementFieldPolicy.CompanionSize(field);
        var shape = "(id bigint PRIMARY KEY,position_id bigint NOT NULL,b " + storage.SqlType +
            ",a " + storage.SqlType + ",bs nvarchar(16),as_ nvarchar(16),changed bit NOT NULL,details nvarchar(max))";
        var changedCount = 0;
        using var table = originals.Count >= BulkThreshold ? CreateBulkInput(intent, originals, field, out changedCount) : null;
        if (table is null)
        {
            var columnName = SqlProcurementFieldPolicy.Column(field);
            var companion = SqlProcurementFieldPolicy.CompanionColumn(field);
            var sql = new StringBuilder("DECLARE @requested TABLE").Append(shape)
                .Append("; INSERT @requested(id,position_id,b,a,bs,as_,changed,details) VALUES ");
            for (var i = 0; i < originals.Count; i++)
            {
                var o = originals[i];
                var (change, stageChange, details) = DescribeRow(intent, o, i, columnName, companion);
                if (details is not null) changedCount++;

                var suffix = i.ToString(CultureInfo.InvariantCulture);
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
                if (details is not null)
                {
                    sql.Append(",1,@details").Append(suffix).Append(')');
                    cmd.Parameters.Add("@details" + suffix, SqlDbType.NVarChar, -1).Value = details;
                }
                else sql.Append(",0,NULL)");
            }
            return (sql.AppendLine(";").ToString(), changedCount, false);
        }

        var conn = cmd.Connection ?? throw new InvalidOperationException("Staging requires the active connection.");
        var tx = cmd.Transaction ?? throw new InvalidOperationException("Staging requires the active transaction.");
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Staging requires the caller's write transaction.");
        using (var create = new SqlCommand("CREATE TABLE " + TableName + " " + shape, conn, tx))
            create.ExecuteNonQuery();
        using (var copy = new SqlBulkCopy(conn, SqlBulkCopyOptions.KeepNulls | SqlBulkCopyOptions.CheckConstraints, tx)
            { DestinationTableName = TableName, BatchSize = SqlNoteWriteBaseline.MaxRefreshPositions, BulkCopyTimeout = 30 })
        {
            foreach (DataColumn column in table.Columns)
                copy.ColumnMappings.Add(column.ColumnName, column.ColumnName);
            copy.WriteToServer(table);
        }
        cmd.Parameters.Add("@staged_count", SqlDbType.Int).Value = originals.Count;
        return ("IF (SELECT COUNT(*) FROM " + TableName +
            ")<>@staged_count THROW 51007,'Procurement staging incomplete',1; ", changedCount, true);
    }

    // Build the exact typed relation consumed by the existing caller-owned bulk
    // copy. Producing the input is not admission to the transaction or executor.
    internal static DataTable CreateBulkInput(SqlWriteIntent intent, IReadOnlyList<SqlProcurementFieldOriginal> originals,
        SqlProcurementField field, out int changedCount)
    {
        if (originals.Count is < BulkThreshold or > SqlProcurementFieldCommand.MaxOwnedPositions)
            throw new ArgumentException("Exact bounded procurement bulk input required.", nameof(originals));
        var storage = SqlProcurementFieldPolicy.Storage(field);
        var columnName = SqlProcurementFieldPolicy.Column(field);
        var companion = SqlProcurementFieldPolicy.CompanionColumn(field);
        var table = CreateTable(storage.Type, storage.Size, SqlProcurementFieldPolicy.CompanionSize(field));
        try
        {
            table.MinimumCapacity = originals.Count;
            changedCount = 0;
            for (var i = 0; i < originals.Count; i++)
            {
                var o = originals[i];
                var (change, stageChange, details) = DescribeRow(intent, o, i, columnName, companion);
                var changed = details is not null;
                if (changed) changedCount++;
                table.Rows.Add(o.ProcurementId, o.PositionId,
                    change.Expected.Value ?? DBNull.Value, change.Desired.Value ?? DBNull.Value,
                    stageChange?.Expected.Value ?? DBNull.Value, stageChange?.Desired.Value ?? DBNull.Value,
                    changed, (object?)details ?? DBNull.Value);
            }
            return table;
        }
        catch
        {
            table.Dispose();
            throw;
        }
    }

    private static (SqlWriteChange Value, SqlWriteChange? Companion, string? Details) DescribeRow(
        SqlWriteIntent intent, SqlProcurementFieldOriginal original, int index, string columnName, string? companion)
    {
        var (change, stageChange) = SqlProcurementFieldCommand.Changes(intent, original, index);
        var changed = !change.Expected.Equals(change.Desired) ||
            stageChange is not null && !stageChange.Expected.Equals(stageChange.Desired);
        var details = changed ? $"{columnName}: {change.Desired.Value}" +
            (stageChange is not null && !stageChange.Expected.Equals(stageChange.Desired)
                ? $"; {companion} → {stageChange.Desired.Value}" : "") : null;
        return (change, stageChange, details);
    }

    internal static DataTable CreateTable(SqlDbType type, int size, int companionSize)
    {
        var native = type switch
        {
            SqlDbType.Float => typeof(double),
            SqlDbType.BigInt => typeof(long),
            SqlDbType.Bit => typeof(bool),
            SqlDbType.Date => typeof(DateTime),
            SqlDbType.NVarChar => typeof(string),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        var table = new DataTable { Locale = CultureInfo.InvariantCulture };
        table.Columns.Add("id", typeof(long)).AllowDBNull = false;
        table.Columns.Add("position_id", typeof(long)).AllowDBNull = false;
        foreach (var name in new[] { "b", "a" })
        {
            var column = table.Columns.Add(name, native);
            if (type == SqlDbType.Date) column.DateTimeMode = DataSetDateTime.Unspecified;
            if (type == SqlDbType.NVarChar) column.MaxLength = size;
        }
        table.Columns.Add("bs", typeof(string)).MaxLength = companionSize;
        table.Columns.Add("as_", typeof(string)).MaxLength = companionSize;
        table.Columns.Add("changed", typeof(bool)).AllowDBNull = false;
        table.Columns.Add("details", typeof(string));
        return table;
    }
}
