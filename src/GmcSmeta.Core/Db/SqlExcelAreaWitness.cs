using System.Data;
using GmcSmeta.Core.Domain;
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

    // All projection columns match ReadCollapsePositions. Only the import
    // staging tables define plan inputs: an earlier sheet's triggers must
    // never become this sheet's source metadata or financial operands.
    internal const string StagedPositions = """
        SELECT root.id,r.system_id,sy.name,r.name,r.unit,r.qty,r.price,r.purchase_price,
               CAST(NULL AS FLOAT),r.row_order,r.extra_json,0,
               CASE WHEN EXISTS(SELECT 1 FROM #excel_rows child WHERE child.parent_idx=r.idx)
                    THEN 1 ELSE 0 END,
               CASE WHEN EXISTS(SELECT 1 FROM dbo.movements WHERE position_id=root.id)
                      OR EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE position_id=root.id)
                      OR EXISTS(SELECT 1 FROM dbo.act_lines WHERE position_id=root.id)
                      OR EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id=root.id)
                    THEN 1 ELSE 0 END
        FROM #excel_sections sy JOIN #excel_rows r ON r.system_id=sy.id
        JOIN #excel_ids root ON root.idx=r.idx
        WHERE sy.contract_id=@contract AND r.parent_idx IS NULL;
        SELECT s.id,s.row_order,ISNULL(MAX(r.row_order),-1),
            CASE WHEN s.name COLLATE DATABASE_DEFAULT=@all THEN 1 ELSE 0 END
        FROM #excel_sections s LEFT JOIN #excel_rows r ON r.system_id=s.id
        WHERE s.contract_id=@contract GROUP BY s.id,s.row_order,s.name;
        """;

    // Match the native before-image *in the existing UPDATE*, before fields
    // are overwritten. Staged NULL, empty text and trailing spaces differ.
    internal const string MoveGuard = """
         AND EXISTS (SELECT 1 FROM #excel_ids root JOIN #excel_rows r ON r.idx=root.idx
           WHERE root.id=@id AND r.system_id=dbo.positions.system_id
             AND r.row_order=dbo.positions.[order] AND r.qty=dbo.positions.qty
             AND r.price=dbo.positions.price
             AND NOT EXISTS(SELECT r.purchase_price EXCEPT SELECT dbo.positions.purchase_price)
             AND dbo.positions.area_manual IS NULL AND dbo.positions.out_of_kp=0
             AND DATALENGTH(r.extra_json)=DATALENGTH(CONVERT(nvarchar(max),dbo.positions.extra_json))
             AND CONVERT(varbinary(max),r.extra_json)=CONVERT(varbinary(max),CONVERT(nvarchar(max),dbo.positions.extra_json)))
        """;

    // Same append order as the legacy MAX+1, including kit rows and children
    // already moved into a whole-document section. Never trust a MAX changed
    // by a trigger on the preceding sheet. Scope is one new contract only.
    internal sealed class Orders
    {
        private readonly Dictionary<long, int> highest = new();
        internal long? AllSystem { get; private set; }
        internal int HighestSection { get; private set; } = -1;
        internal void AddSection(long id, int order, int lastRow, bool all)
        {
            highest.Add(id, lastRow);
            HighestSection = Math.Max(HighestSection, order);
            if (all && (AllSystem is null || id < AllSystem)) AllSystem = id;
        }
        internal int NextSummary(long system) => highest[system] = checked(highest[system] + 1);
        internal void Moved(long system, int order) => highest[system] = Math.Max(highest[system], order);
    }

    internal static Orders ReadOrders(SqlDataReader reader)
    {
        if (!reader.NextResult() || reader.FieldCount != 4)
            throw new DBConcurrencyException("Нет исходных порядков разделов Excel.");
        var orders = new Orders();
        while (reader.Read()) orders.AddSection(SqlInteger.ReadInt64(reader, 0), reader.GetInt32(1),
            reader.GetInt32(2), SqlFlag.Read(reader, 3));
        if (reader.NextResult()) throw new DBConcurrencyException("Лишний результат исходных порядков Excel.");
        return orders;
    }

    internal static void VerifySummary(AreaCollapsePlan.Group group,
        IReadOnlyDictionary<long, AreaCollapsePlan.Position> staged, AreaCollapsePlan.SummaryValues observed)
    {
        var expected = AreaCollapsePlan.SumSourceRows(group.Rows.OrderBy(x => x.Order).ThenBy(x => x.Id)
            .Select(x => staged[x.Id]).Select(x => new AreaCollapsePlan.SummaryComponent(
                x.Name, x.Unit, x.Qty, x.Price, x.Purchase, x.Manual)).ToArray());
        if (expected != observed)
            throw new DBConcurrencyException("Итог свёртки м² не совпадает с исходными строками Excel.");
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
