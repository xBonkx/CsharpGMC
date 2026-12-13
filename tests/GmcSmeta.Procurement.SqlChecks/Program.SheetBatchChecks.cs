using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using System.Text.Json;

internal static partial class Program
{
    private static void SheetBatchChecks(string connection)
    {
        // The reference schema requires these fields but provides no defaults. Do not let
        // the broader shared Pilot fixture hide a missing column in the real INSERT.
        Execute(connection, """
            DECLARE @ddl nvarchar(max)=N'';
            SELECT @ddl=@ddl+N'ALTER TABLE dbo.procurement DROP CONSTRAINT '+QUOTENAME(d.name)+N';'
              FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
              WHERE d.parent_object_id=OBJECT_ID(N'dbo.procurement') AND c.name IN(N'responsible',N'buy_name');
            EXEC sys.sp_executesql @ddl;
            ALTER TABLE dbo.procurement ADD CONSTRAINT ck_s1_sheet_late_failure CHECK(invoice_ref<>N'S1lateSQLfailure');
            """);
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
        // A final-row SQL constraint error occurs after four full provider batches have executed.
        // All earlier rows, their audit, and the supplier created in the first batch must roll back.
        var lateFailure = rows.ToArray();
        lateFailure[^1] = lateFailure[^1] with { InvoiceRef = "S1lateSQLfailure" };
        var rejected = false;
        try { SqlServerProcurement.ApplySheet(connection, 1, lateFailure, preview.Revision); }
        catch (SqlException error) when (error.Number == 547) { rejected = true; }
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
        SheetRawPriceChecks(connection);
    }

    private static void SheetRawPriceChecks(string connection)
    {
        Execute(connection, """
            INSERT dbo.positions(system_id,name,unit,qty,purchase_price,[order]) VALUES
              (1,N'QA-sheet-raw-existing',N'шт',1,90,30001),
              (1,N'QA-sheet-raw-fallback',N'шт',1,0.12345678901234567,30002),
              (1,N'QA-sheet-raw-new',N'шт',1,123.45678901234567,30003);
            INSERT dbo.procurement(position_id,cost_price,responsible,buy_name)
              SELECT id,CASE WHEN [order]=30001 THEN CONVERT(float,123.45678901234567) ELSE NULL END,N'',N'raw original'
              FROM dbo.positions WHERE [order] IN(30001,30002) AND name LIKE N'QA-sheet-raw-%';
            """);
        var rows = new List<SqlServerProcurement.SheetRow>();
        using (var conn = new SqlConnection(connection))
        {
            conn.Open();
            using var query = new SqlCommand("SELECT id,name FROM dbo.positions WHERE name LIKE N'QA-sheet-raw-%' ORDER BY id", conn);
            using var reader = query.ExecuteReader();
            while (reader.Read()) rows.Add(new(reader.GetInt64(0), "ОВ-1", reader.GetString(1), "шт", 1,
                "", "", "", "", null, null, "", "only fill note"));
        }
        Check(rows.Count == 3 && SqlServerProcurement.ApplySheet(connection, 1, rows, Revision(connection)).Saved,
            "Raw-price import failed without procurement field defaults");
        Check(Count(connection, """
            SELECT COUNT_BIG(*) FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
            WHERE p.name LIKE N'QA-sheet-raw-%' AND pr.note=N'only fill note' AND
              ((p.[order]=30001 AND CONVERT(binary(8),pr.cost_price)=CONVERT(binary(8),CONVERT(float,123.45678901234567)))
               OR (p.[order] IN(30002,30003) AND CONVERT(binary(8),pr.cost_price)=CONVERT(binary(8),p.purchase_price)))
            """) == 3, "Unrelated note import rounded an existing/fallback SQL-native price");
        Check(Count(connection, """
            SELECT COUNT_BIG(*) FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
            WHERE p.name=N'QA-sheet-raw-new' AND pr.responsible=N'' AND pr.buy_name=p.name
            """) == 1, "New procurement row omitted explicit required metadata");
        var tooLong = rows.Select(r => r with { OrderRef = new string('x', 129) }).ToArray();
        var revision = Revision(connection);
        var audit = Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log");
        Check(SqlServerProcurement.PreviewSheet(connection, 1, tooLong).Blocked == 3 &&
            !SqlServerProcurement.ApplySheet(connection, 1, tooLong, revision).Saved && Revision(connection) == revision &&
            Count(connection, "SELECT COUNT_BIG(*) FROM dbo.change_log") == audit,
            "129-character reference reached SQL mutation despite the128-character storage limit");
    }
}
