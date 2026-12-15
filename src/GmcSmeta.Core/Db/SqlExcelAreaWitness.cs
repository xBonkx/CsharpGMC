using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Expected generated identities and remapping of the existing area
/// collapse for a NEW Excel document only. Caller owns the transaction.
/// No original workbook copy or second financial calculation is performed.</summary>
internal sealed class SqlExcelAreaWitness(
    Action<DataTable, string> stage, CancellationToken token) : IDisposable
{
    private const string MoveDestination = "#excel_area_moves";
    private const string SummaryDestination = "#excel_area_summaries";
    private const string SystemDestination = "#excel_sections";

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

    internal SqlExcelAreaWitness(SqlConnection conn, SqlTransaction tx, CancellationToken token)
        : this((table, destination) => Copy(conn, tx, table, destination), token) { }

    private static DataTable Table(params (string Name, Type Type)[] columns)
    {
        var table = new DataTable();
        foreach (var column in columns) table.Columns.Add(column.Name, column.Type);
        table.PrimaryKey = new[] { table.Columns[0] };
        return table;
    }

    internal void RecordMove(long id, long sourceSystem, int sourceOrder, long targetSystem,
        long parentId, string extraJson) =>
        Add(moves, MoveDestination, id, sourceSystem, sourceOrder, targetSystem, parentId, extraJson);

    internal void RecordSummary(long id, long system, int order, string name, decimal qty,
        decimal price, decimal? purchase, string note, string extraJson) =>
        Add(summaries, SummaryDestination, id, system, order, name, (double)qty, (double)price,
            purchase is decimal p ? (double)p : DBNull.Value, note, extraJson);

    internal void RecordSystem(long id, long contract, int order, string name) =>
        Add(systems, SystemDestination, id, contract, DBNull.Value, name, order, DBNull.Value, "", "");

    private void Add(DataTable table, string destination, params object[] values)
    {
        token.ThrowIfCancellationRequested();
        table.Rows.Add(values);
        // Keep only one chunk per proof table. SQL primary keys still enforce
        // uniqueness across chunks, and all proof rows survive until COMMIT.
        if (table.Rows.Count == SqlServerExcelPositionBatch.StagingBufferRows)
            Flush(table, destination);
    }

    private void Flush(DataTable table, string destination) =>
        SqlServerExcelPositionBatch.FlushRows(table, rows => stage(rows, destination), token);

    internal void Flush()
    {
        Flush(systems, SystemDestination);
        Flush(moves, MoveDestination);
        Flush(summaries, SummaryDestination);
    }

    private static void Copy(SqlConnection conn, SqlTransaction tx, DataTable table, string destination)
    {
        if (!ReferenceEquals(tx.Connection, conn))
            throw new InvalidOperationException("Area proof requires the active Excel transaction.");
        using var bulk = new SqlBulkCopy(conn, SqlBulkCopyOptions.Default, tx)
        {
            DestinationTableName = destination, BatchSize = 500, BulkCopyTimeout = 180
        };
        foreach (DataColumn column in table.Columns)
            bulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
        bulk.WriteToServer(table);
    }

    public void Dispose()
    {
        systems.Dispose();
        moves.Dispose();
        summaries.Dispose();
    }
}
