using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Transport only. The existing physical CAS, exact native witness and journal
// still own validation and mutation. No business table is bulk inserted.
internal static class SqlNumericBatchTransport
{
    internal const string TableName = "#gmc_numeric_requested";

    internal static DataTable CreateRows(IReadOnlyList<SqlPurchasePricePhysicalEdit> edits, bool hasFormula, bool markup)
    {
        if (edits.Count is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions)
            throw new ArgumentException("Exact bounded financial batch required.");
        var table = new DataTable();
        void Column(string name, Type type) => table.Columns.Add(name, type);
        Column("id", typeof(long)); Column("bp", typeof(double)); Column("ap", typeof(double));
        Column("bf", typeof(string)); Column("af", typeof(string)); Column("changed", typeof(bool));
        Column("details", typeof(string)); Column("contract_id", typeof(long)); Column("object_id", typeof(long));
        Column("system_id", typeof(long)); Column("parent_id", typeof(long));
        Column("after_name", typeof(string)); Column("after_unit", typeof(string));
        Column("after_catalog", typeof(long)); Column("after_form", typeof(string));
        if (markup) Column("bc", typeof(double));
        long bytes = 0;
        long previous = 0;
        foreach (var edit in edits)
        {
            var original = edit.Original;
            if (original.PositionId <= previous || !original.Identity.Schema32Fixture ||
                (!hasFormula && (edit.Formulas.Expected.Value is not null || edit.Formulas.Desired.Value is not null)))
                throw new ArgumentException("Ordered native financial targets required.");
            previous = original.PositionId;
            var changed = !edit.Price.Expected.Equals(edit.Price.Desired) || !edit.Formulas.Expected.Equals(edit.Formulas.Desired);
            var values = new List<object?>
            {
                original.PositionId, edit.Price.Expected.Value, edit.Price.Desired.Value,
                hasFormula ? edit.Formulas.Expected.Value : null, hasFormula ? edit.Formulas.Desired.Value : null,
                changed, changed ? edit.Details : null, original.ContractId, original.Identity.ObjectId,
                original.Identity.SystemId, original.Identity.ParentId, original.Identity.Name.Value,
                original.Identity.Unit.Value, original.Identity.CatalogId.Value, original.Identity.Form.Value
            };
            if (markup) values.Add(original.MarkupCost!.Value);
            foreach (var text in values.OfType<string>())
            {
                bytes += 2L * text.Length;
                if (text.Length > SqlWriteBinaryCodec.MaxTextLength || bytes > SqlWriteBinaryCodec.MaxPayloadBytes)
                    throw new SqlWriteDependencyException("Native financial transport exceeds its byte budget.");
            }
            table.Rows.Add(values.Select(value => value ?? DBNull.Value).ToArray());
        }
        return table;
    }

    internal static void Stage(SqlConnection connection, SqlTransaction transaction,
        IReadOnlyList<SqlPurchasePricePhysicalEdit> edits, bool hasFormula, bool markup)
    {
        if (!ReferenceEquals(transaction.Connection, connection) || transaction.IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Financial staging requires the existing executor transaction.");
        using var rows = CreateRows(edits, hasFormula, markup);
        using (var create = new SqlCommand("IF OBJECT_ID(N'tempdb.." + TableName + "') IS NOT NULL DROP TABLE " + TableName + "; CREATE TABLE " + TableName +
            "(id bigint PRIMARY KEY,bp float,ap float,bf nvarchar(max),af nvarchar(max)," +
            "changed bit NOT NULL,details nvarchar(max)," + SqlPlainPositionWriteIdentity.Shape +
            (markup ? ",bc float" : "") + ");", connection, transaction))
            create.ExecuteNonQuery();
        // Explicit external transaction: copying all batches is one part of
        // the same atomic operation; there is no internal transaction/COMMIT.
        using var copy = new SqlBulkCopy(connection, SqlBulkCopyOptions.KeepNulls | SqlBulkCopyOptions.CheckConstraints, transaction)
        { DestinationTableName = TableName, BulkCopyTimeout = 90, BatchSize = 1024 };
        foreach (DataColumn column in rows.Columns) copy.ColumnMappings.Add(column.ColumnName, column.ColumnName);
        copy.WriteToServer(rows);
    }
}
