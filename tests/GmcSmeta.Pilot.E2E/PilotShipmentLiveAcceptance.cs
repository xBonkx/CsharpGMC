using System.Diagnostics;
using System.Globalization;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

/// <summary>
/// PERF-027/028: shipments seeded through the product APIs, then the live
/// ShipmentsPane acceptance in its own process on an isolated desktop.
/// </summary>
internal static class PilotShipmentLiveAcceptance
{
    private const int LargeRows = 2500;

    internal static void Run(PilotRunner p)
    {
        var cs = p.PilotConnection;
        using (var c = p.Conn())
        {
            var small = SmallObject(p, cs);
            var large = LargeObject(p, cs, c);
            RunWpf(p, small, large);
        }
    }

    // №1 issued (Материал А 6, Материал Г 2), №2 draft with a recipient
    // (Материал А 3, Материал Б 2), №3 draft above stock (Материал Б 15).
    // Receipts 8/10/12, the return from the object 1, the supplier return 4.
    private static long SmallObject(PilotRunner p, string cs)
    {
        var obj = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("PERF-027/028 выдача"), p.Revision());
        var doc = checked((int)SqlServerWorkspace.CreateEmptyContract(cs, obj,
            new SqlServerWorkspace.NewContractData("main", "PERF-SHIP", "", "PERF-027/028 fixture", null, null),
            p.Revision()));
        var system = SqlServerDatabase.AddSection(cs, doc, "Материалы", false, null, p.Revision()).SystemId!.Value;
        long Position(string name, string qty, string price)
        {
            var id = SqlServerDatabase.AddPosition(cs, doc, system, null, null, p.Revision()).PositionId!.Value;
            Saved(SqlServerDatabase.SaveCell(cs, id, "name", name, p.Revision(), doc));
            Saved(SqlServerDatabase.SaveCell(cs, id, "qty", qty, p.Revision(), doc));
            Saved(SqlServerDatabase.SaveCell(cs, id, "price", price, p.Revision(), doc));
            return id;
        }
        var a = Position("Материал А", "10", "100");
        var b = Position("Материал Б", "20", "50");
        var v = Position("Материал В", "7", "30");
        var g = Position("Материал Г", "4", "20");
        void Movement(long position, string kind, decimal qty) => Saved(SqlServerProcurement.AddMovements(cs, doc,
            [new(position, qty)], kind, DateTime.Today, "PERF-027/028 fixture", "", p.Revision()));
        Movement(a, "in", 8m);
        Movement(b, "in", 10m);
        Movement(g, "in", 12m);
        var issued = SqlServerShipments.Create(cs, obj, p.Revision());
        Saved(SqlServerShipments.AddRowsBatch(cs, issued, [(a, 6m), (g, 2m)], p.Revision(), expectedObjectId: obj));
        Saved(SqlServerShipments.Fix(cs, issued, p.Revision(), obj));
        var draft = SqlServerShipments.Create(cs, obj, p.Revision());
        using (var conn = SqlServerDatabase.Open(cs))
        {
            var info = SqlServerShipments.ShipmentsOf(conn, obj, draft).Single();
            Saved(SqlServerShipments.SaveDetails(cs, draft, info.Number, info.Date, "Прораб Пётр", "Склад", false,
                p.Revision(), obj));
        }
        Saved(SqlServerShipments.AddRowsBatch(cs, draft, [(a, 3m), (b, 2m)], p.Revision(), expectedObjectId: obj));
        var over = SqlServerShipments.Create(cs, obj, p.Revision());
        Saved(SqlServerShipments.AddRowsBatch(cs, over, [(b, 15m)], p.Revision(), expectedObjectId: obj));
        Movement(a, "back", 1m);
        Movement(b, "back_supplier", 4m);
        // The issued row becomes a work: its line must stay visible as a historical one.
        Saved(SqlServerDatabase.SaveCell(cs, g, "name", "Монтаж Г", p.Revision(), doc));
        using (var conn = SqlServerDatabase.Open(cs))
        {
            var rows = SqlServerShipments.IssuableRows(conn, obj).ToDictionary(r => r.Name);
            PilotRunner.Check(rows.Count == 3, "The work named after the issue left the issuable rows");
            PilotRunner.Check(rows["Материал А"].Received == 8m && rows["Материал А"].Issued == 5m &&
                rows["Материал Б"].Received == 6m && rows["Материал Б"].Issued == 0m && rows["Материал В"].Received == 0m,
                "Receipts, the object return and the supplier return are seeded");
            PilotRunner.Check(SqlServerShipments.LinesOf(conn, issued).Count == 2 &&
                SqlServerShipments.LinesOf(conn, draft).Count == 2 && SqlServerShipments.LinesOf(conn, over).Count == 1 &&
                SqlServerShipments.ShipmentsOf(conn, obj).Select(s => s.Fixed).SequenceEqual([true, false, false]),
                "Three shipments as seeded");
        }
        return obj;
    }

    // A contract of 2500 material rows: a draft with 300 lines, an issued list
    // with 400 lines and an empty draft. Shipments cover "main" and "dop"
    // contracts only, so the "kp" estimates of the common fixture cannot be used.
    private static long LargeObject(PilotRunner p, string cs, Microsoft.Data.SqlClient.SqlConnection c)
    {
        var obj = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("PERF-027/028 2500 строк"), p.Revision());
        var doc = checked((int)SqlServerWorkspace.CreateEmptyContract(cs, obj,
            new SqlServerWorkspace.NewContractData("main", "PERF-SHIP-L", "", "PERF-027/028 large fixture", null, null),
            p.Revision()));
        var system = SqlServerDatabase.AddSection(cs, doc, "Материалы", false, null, p.Revision()).SystemId!.Value;
        // Material rows of the estimate, as in the other bulk WPF scenarios.
        PilotRunner.Execute(c,
            "INSERT dbo.positions(system_id,name,unit,qty,purchase_price,price) SELECT TOP(" +
            LargeRows.ToString(CultureInfo.InvariantCulture) + ") @sys," +
            "N'Материал '+CONVERT(nvarchar(20),ROW_NUMBER() OVER(ORDER BY (SELECT NULL))),N'шт',1,10,20 " +
            "FROM sys.all_objects a CROSS JOIN sys.all_objects b;", ("@sys", system));
        long[] materials;
        using (var conn = SqlServerDatabase.Open(cs))
            materials = SqlServerShipments.IssuableRows(conn, obj).Select(r => r.PositionId).ToArray();
        PilotRunner.Check(materials.Length == LargeRows, "2500 material rows of the contract");
        Saved(SqlServerProcurement.AddMovements(cs, doc,
            materials.Select(id => new SqlServerProcurement.MovementInput(id, 5m)).ToArray(), "in",
            DateTime.Today, "PERF-027/028 fixture", "", p.Revision()));
        static (long PositionId, decimal Qty)[] Lines(IEnumerable<long> ids, int count) =>
            ids.Take(count).Select(id => (id, 1m)).ToArray();
        var draft = SqlServerShipments.Create(cs, obj, p.Revision());
        Saved(SqlServerShipments.AddRowsBatch(cs, draft, Lines(materials, 300), p.Revision(), expectedObjectId: obj));
        var issued = SqlServerShipments.Create(cs, obj, p.Revision());
        Saved(SqlServerShipments.AddRowsBatch(cs, issued, Lines(materials.Skip(300), 400), p.Revision(), expectedObjectId: obj));
        Saved(SqlServerShipments.Fix(cs, issued, p.Revision(), obj));
        SqlServerShipments.Create(cs, obj, p.Revision());
        return obj;
    }

    private static void RunWpf(PilotRunner p, long small, long large)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        PilotRunner.Check(root is not null, "Repository root");
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(root!.FullName, "tools/local-qa/Invoke-IsolatedWpf.ps1"),
            "-Mode", "--shipment-live-check outputs/shipment-live", "-Log", "shipment-live-wpf.log",
            "-TimeoutSeconds", "240" })
            start.ArgumentList.Add(arg);
        start.Environment["GMC_SHIPMENT_LIVE_CONNECTION"] = p.PilotConnection;
        start.Environment["GMC_SHIPMENT_LIVE_OBJECT"] = small.ToString(CultureInfo.InvariantCulture);
        start.Environment["GMC_SHIPMENT_LIVE_LARGE_OBJECT"] = large.ToString(CultureInfo.InvariantCulture);
        start.Environment["GMC_SMETA_STARTUP_TRACE_DIR"] =
            Path.Combine(root.FullName, "outputs", "shipment-live", "trace");
        var log = Path.Combine(root.FullName, "outputs", "shipment-live-wpf.log");
        if (File.Exists(log)) File.Delete(log);
        using var process = Process.Start(start)!;
        var finished = process.WaitForExit(300000);
        // The explicit PASS line is required as well: a crashed check must never pass by its exit code.
        var verdict = finished && process.ExitCode == 0 && File.Exists(log) &&
            File.ReadAllText(log).Contains("PASS PERF-028:", StringComparison.Ordinal);
        PilotRunner.Check(verdict, "shipment-live WPF acceptance (exit " + (finished ? process.ExitCode : -1) + ")");
    }

    private static void Saved(SqlServerDatabase.SaveResult result) =>
        PilotRunner.Check(result.Saved, result.Error ?? "Missing SQL receipt");
}
