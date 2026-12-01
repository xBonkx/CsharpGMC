using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class MetalReportAcceptanceChecks
{
    private static readonly MethodInfo ExportMethod = typeof(MainWindow).Assembly
        .GetType("GmcSmeta.App.MetalWarehouseReport", true)!.GetMethod("Export")!;

    internal static void Run(string output)
    {
        // Only a freshly generated local database is ever opened or dropped.
        var admin = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("GMC_METAL_REPORT_TEST_ADMIN")
            ?? @"Server=.\SQLEXPRESS;Initial Catalog=master;Integrated Security=True;Encrypt=True;TrustServerCertificate=True")
            { InitialCatalog = "master", ConnectTimeout = 5, ApplicationName = "GmcMetalReportAcceptance" };
        Require(admin.DataSource is @".\SQLEXPRESS" or @"localhost\SQLEXPRESS" && admin.IntegratedSecurity,
            "Only local SQLEXPRESS with Windows authentication is accepted");
        var database = "GmcSmetaPilot_MetalReport_" + Guid.NewGuid().ToString("N");
        var scoped = new SqlConnectionStringBuilder(admin.ConnectionString) { InitialCatalog = database };
        var created = false;
        Directory.CreateDirectory(output);
        var path = Path.GetFullPath(Path.Combine(output, "warehouse.xlsx"));
        Require(!File.Exists(path), "Acceptance output must be new");
        using var master = new SqlConnection(admin.ConnectionString);
        master.Open();
        try
        {
            Execute(master, "CREATE DATABASE [" + database + "]");
            created = true;
            using (var c = new SqlConnection(scoped.ConnectionString))
            {
                c.Open();
                Execute(c, "CREATE TABLE dbo.meta([key] nvarchar(128) PRIMARY KEY,[value] nvarchar(128));" +
                    "INSERT dbo.meta VALUES(N'schema_version',N'28'),(N'rev',N'metal-report-synthetic');" +
                    "CREATE TABLE dbo.objects(id bigint PRIMARY KEY,name nvarchar(255));INSERT dbo.objects VALUES(1,N'Synthetic object');");
            }
            var source = new SqlServerMetalWarehouse(scoped.ConnectionString);
            Seed(scoped.ConnectionString);
            var snapshot = source.ReadSnapshot();
            Export(source, snapshot, path);
            VerifyWorkbook(path, 1508, 92m);
            Console.WriteLine("BUG-F32 seven-sheet export: 1508 movements, full keyset pages, exact fixture totals PASS");
            var original = Hash(path);

            // Write via a second real SQL client exactly before page two executes.
            using (var observer = new SqlProbe(database, command =>
                command.Parameters.Contains("@before") && command.Parameters["@before"].Value is not DBNull,
                () => AddMovement(scoped.ConnectionString, "between-pages")))
            {
                Reject(() => Export(source, snapshot, path), "Concurrent operation between journal pages");
                Require(observer.Fired, "Second-page SQL interception must execute");
            }
            Require(Hash(path) == original, "Concurrent modification must preserve existing workbook bytes");
            Require(source.ReadJournal(0, 1).Single().Note == "between-pages", "Second-client operation actually committed");
            NoTemporaryFiles(output);
            Reject(() => Export(source, snapshot, path), "Stale dashboard before export");
            Require(Hash(path) == original, "Stale dashboard must preserve workbook");
            Console.WriteLine("BUG-F32 real second-client operation between pages and stale dashboard refusal PASS");

            snapshot = source.ReadSnapshot();
            var probes = 0;
            using (var observer = new SqlProbe(database, command =>
                command.CommandText == "SELECT [value] FROM dbo.meta WHERE [key] = N'rev'"
                && command.Transaction is null && ++probes == 3,
                () =>
                {
                    Require(Directory.GetFiles(output, ".gmc-export-*").Length == 1, "Workbook must already be staged");
                    AddMovement(scoped.ConnectionString, "after-staging");
                }))
            {
                Reject(() => Export(source, snapshot, path), "Concurrent operation after XLSX serialization");
                Require(observer.Fired, "Final revision probe interception must execute");
            }
            Require(Hash(path) == original, "Post-serialization conflict must preserve previous workbook bytes");
            NoTemporaryFiles(output);

            snapshot = source.ReadSnapshot();
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Reject(() => Export(source, snapshot, path), "Existing workbook held by another application", filePublication: true);
            Require(Hash(path) == original, "Publication failure must preserve previous workbook bytes");
            NoTemporaryFiles(output);
            Console.WriteLine("BUG-F32 late revision conflict and real file publication failure preserve original SHA-256 PASS");

            Export(source, snapshot, path);
            VerifyWorkbook(path, 1510, 94m);
            NoTemporaryFiles(output);
            Console.WriteLine("BUG-F32 fresh read and successful replacement after both committed operations PASS");
        }
        finally
        {
            if (created)
            {
                SqlConnection.ClearAllPools();
                Execute(master, "ALTER DATABASE [" + database + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;DROP DATABASE [" + database + "]");
                Console.WriteLine("Disposable synthetic SQL database dropped; no working database opened.");
            }
        }
    }

    private static void AddMovement(string connection, string note)
    {
        var other = new SqlServerMetalWarehouse(connection);
        other.Post(new MetalOperation("Листы", "Sheet", "Корректировка", 1m,
            Destination: "Склад", Note: note, OperationId: Guid.NewGuid()), other.Revision());
    }

    private static void Seed(string connection)
    {
        using var c = new SqlConnection(connection);
        c.Open();
        Execute(c, """
INSERT dbo.gmc_metal_materials(category,material) VALUES(N'Листы',N'Sheet'),(N'Бухты',N'Coil');
INSERT dbo.gmc_metal_lots(material_id,supplier,invoice,area_milli,pieces) VALUES(2,N'Supplier',N'INV-1',100000,10);
;WITH n AS(SELECT TOP(1501) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) n FROM sys.all_objects a CROSS JOIN sys.all_objects b)
INSERT dbo.gmc_metal_movements(operation_id,material_id,kind,area_milli,note,employee)
SELECT NEWID(),1,N'Корректировка',0,CONCAT(N'row-',n),N'test' FROM n;
INSERT dbo.gmc_metal_movements(operation_id,material_id,kind,area_milli,reservation_milli,source_place,target_place,object_id,object_name,note,employee)
VALUES(NEWID(),1,N'Начальный остаток',100000,0,N'',N'Склад',NULL,N'',N'opening',N'test'),
(NEWID(),1,N'Потребность',40000,0,N'',N'',1,N'Synthetic object',N'demand',N'test'),
(NEWID(),1,N'Резерв',0,12000,N'Склад',N'',1,N'Synthetic object',N'reserve',N'test'),
(NEWID(),1,N'Выдача',10000,0,N'Склад',N'',1,N'Synthetic object',N'issue',N'test'),
(NEWID(),1,N'Возврат',2000,0,N'',N'Склад',1,N'Synthetic object',N'return',N'test');
INSERT dbo.gmc_metal_movements(operation_id,material_id,kind,area_milli,pieces,source_place,target_place,lot_id,supplier,invoice,note,employee)
VALUES(NEWID(),2,N'Оплата партии',100000,10,N'',N'У поставщиков',1,N'Supplier',N'INV-1',N'paid',N'test'),
(NEWID(),2,N'Получение партии',30000,3,N'У поставщиков',N'Склад',1,N'Supplier',N'INV-1',N'received',N'test');
""");
    }

    private static void VerifyWorkbook(string path, int movements, decimal sheetStock)
    {
        using var book = new XLWorkbook(path);
        Require(book.Worksheets.Select(w => w.Name).SequenceEqual(new[] { "Остатки", "По объектам", "Движения", "Выдано", "Резервы", "Партии", "Статистика" }), "Seven sheet names and order");
        var stock = book.Worksheet("Остатки");
        var sheet = stock.RowsUsed().Skip(1).Single(r => r.Cell(2).GetString() == "Sheet");
        var coil = stock.RowsUsed().Skip(1).Single(r => r.Cell(2).GetString() == "Coil");
        Number(sheet.Cell(3), sheetStock); Number(sheet.Cell(7), 32); Number(sheet.Cell(8), 12); Number(sheet.Cell(9), sheetStock - 12);
        Number(coil.Cell(3), 30); Number(coil.Cell(4), 3); Number(coil.Cell(5), 70); Number(coil.Cell(6), 7);
        var objects = book.Worksheet("По объектам");
        Require(objects.LastRowUsed()!.RowNumber() == 2 && objects.Cell(2, 1).GetString() == "Synthetic object", "Object identity");
        Number(objects.Cell(2, 4), 40); Number(objects.Cell(2, 5), 12); Number(objects.Cell(2, 6), 8); Number(objects.Cell(2, 7), 32);
        var journal = book.Worksheet("Движения");
        Require(journal.LastRowUsed()!.RowNumber() == movements + 1, "Journal must span more than one 1000-row page");
        var notes = journal.RowsUsed().Skip(1).Select(r => r.Cell(13).GetString()).ToArray();
        Require(notes.Distinct().Count() == movements, "No repeated journal rows");
        Require(Enumerable.Range(1, 1501).All(i => notes.Contains("row-" + i)), "Every marker across page boundary exported exactly once");
        var issued = book.Worksheet("Выдано");
        Require(issued.LastRowUsed()!.RowNumber() == 3, "Issue and return rows");
        Number(issued.Cell(2, 6), -2); Number(issued.Cell(3, 6), 10);
        var reserve = book.Worksheet("Резервы");
        Require(reserve.LastRowUsed()!.RowNumber() == 2 && reserve.Cell(2, 1).GetString() == "Synthetic object", "Reservation object");
        Number(reserve.Cell(2, 4), 12);
        var lots = book.Worksheet("Партии");
        Require(lots.LastRowUsed()!.RowNumber() == 2 && lots.Cell(2, 1).GetString() == "Supplier" && lots.Cell(2, 6).GetString() == "Да", "Paid lot identity");
        foreach (var (column, expected) in new[] { (4, 100m), (5, 10m), (7, 30m), (8, 3m), (9, 70m), (10, 7m) }) Number(lots.Cell(2, column), expected);
        var stats = book.Worksheet("Статистика");
        Require(stats.LastRowUsed()!.RowNumber() == 10, "All nine statistics rows");
        foreach (var (row, value) in new[] { (2, 2m), (3, sheetStock + 30), (4, 70m), (5, 32m), (6, 12m), (7, 0m), (8, 1m), (9, 1m), (10, (decimal)movements) }) Number(stats.Cell(row, 2), value);
        Require(book.Worksheets.All(w => w.AutoFilter.IsEnabled && w.SheetView.SplitRow == 1), "Filter and frozen header on every sheet");
    }

    private static void Export(SqlServerMetalWarehouse source, MetalSnapshot snapshot, string path)
    {
        try { ExportMethod.Invoke(null, new object[] { source, snapshot, path }); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); }
    }
    private static void Reject(Action action, string message, bool filePublication = false)
    {
        try { action(); }
        catch (InvalidOperationException error) when (error.Message.Contains("Склад изменился", StringComparison.Ordinal)) { return; }
        catch (Exception error) when (filePublication && error is IOException or UnauthorizedAccessException) { return; }
        throw new Exception("Expected refusal: " + message);
    }
    private static void Execute(SqlConnection c, string sql) { using var cmd = new SqlCommand(sql, c) { CommandTimeout = 60 }; cmd.ExecuteNonQuery(); }
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static void NoTemporaryFiles(string path) => Require(Directory.GetFiles(path, ".gmc-export-*").Length == 0, "No orphaned staged workbook");
    private static void Number(IXLCell cell, decimal expected) => Require(cell.DataType == XLDataType.Number && Math.Abs(cell.GetDouble() - (double)expected) < 0.0000001, $"Numeric {cell.Address}: expected {expected}");
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

    // Test-only SQL diagnostic interception: no sleeps or changes to application APIs.
    private sealed class SqlProbe : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly string _database;
        private readonly Func<SqlCommand, bool> _match;
        private readonly Action _action;
        private readonly List<IDisposable> _subscriptions = new();
        internal bool Fired { get; private set; }
        internal SqlProbe(string database, Func<SqlCommand, bool> match, Action action)
        { _database = database; _match = match; _action = action; _subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this)); }
        public void OnNext(DiagnosticListener listener)
        { if (listener.Name == "SqlClientDiagnosticListener") _subscriptions.Add(listener.Subscribe(this)); }
        public void OnNext(KeyValuePair<string, object?> entry)
        {
            if (Fired || !entry.Key.EndsWith("WriteCommandBefore", StringComparison.Ordinal) || entry.Value is null) return;
            var command = entry.Value.GetType().GetProperty("Command")?.GetValue(entry.Value) as SqlCommand;
            if (command?.Connection?.Database != _database || !_match(command)) return;
            Fired = true;
            _action();
        }
        public void OnError(Exception error) { }
        public void OnCompleted() { }
        public void Dispose() { foreach (var subscription in _subscriptions) subscription.Dispose(); }
    }
}
