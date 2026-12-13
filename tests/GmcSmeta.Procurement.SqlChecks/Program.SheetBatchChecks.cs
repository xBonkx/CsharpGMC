using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using System.Text.Json;

internal static partial class Program
{
    private static void SheetBatchChecks(string connection)
    {
        Execute(connection, """
            ;WITH n AS(SELECT TOP(257) ROW_NUMBER() OVER(ORDER BY a.object_id,b.object_id) n
              FROM sys.all_objects a CROSS JOIN sys.all_objects b)
            INSERT dbo.positions(system_id,name,unit,qty,[order])
              SELECT 1,N'QA-sheet-'+CONVERT(nvarchar(20),n),N'шт',1,20000+n FROM n;
            INSERT dbo.procurement(position_id,note,responsible,buy_name)
              SELECT id,N'  Manual raw  ',N'original responsible',N'original buy name'
              FROM dbo.positions WHERE name LIKE N'QA-sheet-%' AND [order]%2=0;
            """);
        var ids = new List<(long Id, string Name, bool Existing)>();
        using (var conn = new SqlConnection(connection))
        {
            conn.Open();
            using var query = new SqlCommand("SELECT id,name,[order]%2 FROM dbo.positions WHERE name LIKE N'QA-sheet-%' ORDER BY [order]", conn);
            using var reader = query.ExecuteReader();
            while (reader.Read()) ids.Add((reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2) == 0));
        }
        Check(ids.Count == 257, "Sheet fixture did not cross four 64-row write boundaries");
        var rows = ids.Select(target => new SqlServerProcurement.SheetRow(target.Id, "ОВ-1", target.Name, "шт", 1,
            "S1 sheet supplier", "ordered", "sheet-order", "sheet-invoice", 12.25m, new DateTime(2026, 12, 20),
            "replacement", target.Existing ? "manual raw" : "new note")).ToArray();
        var preview = SqlServerProcurement.PreviewSheet(connection, 1, rows);
        Check(preview.Ready == 257 && preview.Blocked == 0, "Sheet preview: ready=" + preview.Ready +
            "; blocked=" + preview.Blocked + "; " + string.Join("; ", preview.Decisions.Where(d => d.State == "BLOCKED").Take(2).Select(d => d.Reason)));
        var beforeCount = Count(connection, "SELECT COUNT_BIG(*) FROM dbo.procurement");
        var beforeAudit = Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log");
        // A final-row SQL storage error occurs after four full provider batches have executed.
        // All earlier rows, their audit, and the supplier created in the first batch must roll back.
        var lateFailure = rows.ToArray();
        lateFailure[^1] = lateFailure[^1] with { InvoiceRef = new string('x', 129) };
        var rejected = false;
        try { SqlServerProcurement.ApplySheet(connection, 1, lateFailure, preview.Revision); }
        catch (SqlException error) when (error.Number is 2628 or 8152) { rejected = true; }
        Check(rejected && Revision(connection) == preview.Revision &&
            Count(connection, "SELECT COUNT_BIG(*) FROM dbo.procurement") == beforeCount &&
            Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log") == beforeAudit &&
            Count(connection, "SELECT COUNT_BIG(*) FROM dbo.suppliers WHERE name=N'S1 sheet supplier'") == 0 &&
            Count(connection, "SELECT COUNT_BIG(*) FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id WHERE p.name LIKE N'QA-sheet-%' AND (pr.stage<>N'' OR pr.cost_price IS NOT NULL)") == 0,
            "Late sheet failure partially committed a prior batch or supplier/audit");
        SqlServerDatabase.SaveResult applied;
        object[] samples;
        using (var trace = new F61NetworkSqlTrace(new SqlConnectionStringBuilder(connection).InitialCatalog, () => "sheet257/save"))
        {
            applied = SqlServerProcurement.ApplySheet(connection, 1, rows, preview.Revision);
            samples = trace.Samples.ToArray();
        }
        var commands = samples.Count(sample => JsonSerializer.SerializeToElement(sample).GetProperty("Kind").GetString() == "command");
        var commits = samples.Count(sample => JsonSerializer.SerializeToElement(sample).GetProperty("Kind").GetString() == "commit");
        var output = Environment.GetEnvironmentVariable("GMC_SQL_CONCUR_OUT");
        if (!string.IsNullOrWhiteSpace(output)) File.WriteAllText(Path.Combine(output, "sheet-provider.json"),
            JsonSerializer.Serialize(new { Rows = rows.Length, Commands = commands, Commits = commits, ProviderSamples = samples }));
        Check(commands == 10 && commits == 1, "Sheet257 provider command budget: " + commands + " commands / " + commits + " commits");
        Check(applied.Saved && applied.Revision != preview.Revision, "257-row mixed INSERT/UPDATE sheet batch failed");
        Check(Count(connection, """
            SELECT COUNT_BIG(*) FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
            JOIN dbo.suppliers s ON s.id=pr.supplier_id WHERE p.name LIKE N'QA-sheet-%'
            AND s.name=N'S1 sheet supplier' AND pr.stage=N'ordered' AND pr.order_ref=N'sheet-order'
            AND pr.invoice_ref=N'sheet-invoice' AND pr.cost_price=12.25 AND pr.due_date='20261220'
            AND pr.replacement=N'replacement'
            """) == 257 && Count(connection, "SELECT COUNT_BIG(*) FROM dbo.suppliers WHERE name=N'S1 sheet supplier'") == 1,
            "Sheet fields or repeated supplier identity differ from the input");
        Check(Count(connection, """
            SELECT COUNT_BIG(*) FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
            WHERE p.name LIKE N'QA-sheet-%' AND p.[order]%2=0
            AND pr.note COLLATE Latin1_General_100_BIN2=N'  Manual raw  ' AND DATALENGTH(pr.note)=28
            AND pr.responsible=N'original responsible' AND pr.buy_name=N'original buy name'
            """) == 128, "Sheet rewrote raw manual note or unrelated procurement fields");
        Check(Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE details LIKE N'Безопасный импорт контрольной ведомости: QA-sheet-%'") == 257,
            "Sheet audit did not contain exactly one entry per changed row");
        var unchanged = SqlServerProcurement.ApplySheet(connection, 1, rows, applied.Revision);
        Check(unchanged.Saved && unchanged.Revision == applied.Revision &&
            Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE details LIKE N'Безопасный импорт контрольной ведомости: QA-sheet-%'") == 257,
            "Unchanged sheet import bumped revision or duplicated audit");
        AssertCannotSave(SqlServerProcurement.ApplySheet(connection, 1, rows, preview.Revision), "Stale sheet preview accepted");
    }
}
