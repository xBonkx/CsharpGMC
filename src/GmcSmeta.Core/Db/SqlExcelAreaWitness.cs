using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Expected generated identities and remapping of the existing area
/// collapse for a NEW Excel document only. Caller owns the transaction.
/// No original workbook copy or second financial calculation is performed.</summary>
internal sealed class SqlExcelAreaWitness : IDisposable
{
    private readonly DataTable moves = Table(
        ("id",typeof(long)), ("source_system_id",typeof(long)), ("source_order",typeof(int)),
        ("system_id",typeof(long)), ("parent_id",typeof(long)), ("extra_json",typeof(string)));
    private readonly DataTable summaries = Table(
        ("id",typeof(long)), ("system_id",typeof(long)), ("row_order",typeof(int)),
        ("name",typeof(string)), ("qty",typeof(double)), ("price",typeof(double)),
        ("purchase_price",typeof(double)), ("note",typeof(string)), ("extra_json",typeof(string)));
    private readonly DataTable systems = Table(
        ("id",typeof(long)), ("contract_id",typeof(long)), ("parent_id",typeof(long)),
        ("name",typeof(string)), ("row_order",typeof(int)), ("smr_amount",typeof(double)),
        ("heading",typeof(string)), ("source_num",typeof(string)));

    private static DataTable Table(params (string Name, Type Type)[] columns)
    {
        var table = new DataTable();
        foreach (var column in columns) table.Columns.Add(column.Name, column.Type);
        table.PrimaryKey = new[] { table.Columns[0] };
        return table;
    }

    internal void RecordMove(long id, long sourceSystem, int sourceOrder, long targetSystem,
        long parentId, string extraJson) =>
        moves.Rows.Add(id, sourceSystem, sourceOrder, targetSystem, parentId, extraJson);

    internal void RecordSummary(long id, long system, int order, string name, decimal qty,
        decimal price, decimal? purchase, string note, string extraJson) =>
        summaries.Rows.Add(id, system, order, name, (double)qty, (double)price,
            purchase is decimal p ? (double)p : DBNull.Value, note, extraJson);

    internal void RecordSystem(long id, long contract, int order, string name) =>
        systems.Rows.Add(id, contract, DBNull.Value, name, order, DBNull.Value, "", "");

    internal void Flush(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        if (!ReferenceEquals(tx.Connection, conn))
            throw new InvalidOperationException("Area proof requires the active Excel transaction.");
        void Copy(DataTable table, string destination)
        {
            token.ThrowIfCancellationRequested();
            if (table.Rows.Count == 0) return;
            using var bulk = new SqlBulkCopy(conn, SqlBulkCopyOptions.Default, tx)
            {
                DestinationTableName = destination, BatchSize = 500, BulkCopyTimeout = 180
            };
            foreach (DataColumn column in table.Columns)
                bulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
            bulk.WriteToServer(table);
        }
        Copy(systems, "#excel_sections");
        Copy(moves, "#excel_area_moves");
        Copy(summaries, "#excel_area_summaries");
        token.ThrowIfCancellationRequested();
    }

    public void Dispose()
    {
        systems.Dispose();
        moves.Dispose();
        summaries.Dispose();
    }
}
