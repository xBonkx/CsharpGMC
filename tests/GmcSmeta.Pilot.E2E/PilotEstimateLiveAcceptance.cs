using System.Diagnostics;
using System.Globalization;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

/// <summary>
/// PERF-009/040: a 2500-row estimate seeded through the product APIs (the bulk
/// rows as in the other WPF scenarios), then the live MainWindow cached-open
/// and search acceptance in its own process on an isolated desktop.
/// </summary>
internal static class PilotEstimateLiveAcceptance
{
    private const int Rows = 2500;

    internal static void Run(PilotRunner p)
    {
        var cs = p.PilotConnection;
        using (var c = p.Conn())
        {
            var contract = LargeEstimate(p, cs, c);
            RunWpf(p, contract);
        }
    }

    private static int LargeEstimate(PilotRunner p, string cs, Microsoft.Data.SqlClient.SqlConnection c)
    {
        var obj = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("PERF-009/040 смета 2500 строк"), p.Revision());
        var doc = checked((int)SqlServerWorkspace.CreateEmptyContract(cs, obj,
            new SqlServerWorkspace.NewContractData("kp", "PERF-EST-L", "", "PERF-009/040 large fixture", null, null),
            p.Revision()));
        var system = SqlServerDatabase.AddSection(cs, doc, "Материалы", false, null, p.Revision()).SystemId!.Value;
        // Named rows of the estimate, as in the other bulk WPF scenarios.
        PilotRunner.Execute(c,
            "INSERT dbo.positions(system_id,name,unit,qty,purchase_price,price) SELECT TOP(" +
            Rows.ToString(CultureInfo.InvariantCulture) + ") @sys," +
            "N'Материал '+CONVERT(nvarchar(20),ROW_NUMBER() OVER(ORDER BY (SELECT NULL))),N'шт',1,10,20 " +
            "FROM sys.all_objects a CROSS JOIN sys.all_objects b;", ("@sys", system));
        using (var conn = SqlServerDatabase.Open(cs))
        {
            var count = PilotRunner.Long(conn,
                "SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id AND p.parent_id IS NULL",
                ("@id", (long)doc));
            PilotRunner.Check(count == Rows, "2500 rows of the estimate");
            var meta = Workspace.ReadDocumentMetadata(conn, doc);
            PilotRunner.Check(meta is { Locked: false, IsStage: false, StageRest: false },
                "The estimate must be an unlocked non-stage document of 2500 positions; metadata=" +
                (meta is null ? "none" : $"{meta.Positions} positions, locked={meta.Locked}, stage={meta.IsStage}, rest={meta.StageRest}"));
        }
        return doc;
    }

    private static void RunWpf(PilotRunner p, int contract)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        PilotRunner.Check(root is not null, "Repository root");
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(root!.FullName, "tools/local-qa/Invoke-IsolatedWpf.ps1"),
            "-Mode", "--estimate-live-check outputs/estimate-live", "-Log", "estimate-live-wpf.log",
            "-TimeoutSeconds", "240" })
            start.ArgumentList.Add(arg);
        var output = Path.Combine(root.FullName, "outputs", "estimate-live");
        start.Environment["GMC_ESTIMATE_LIVE_CONNECTION"] = p.PilotConnection;
        start.Environment["GMC_ESTIMATE_LIVE_CONTRACT"] = contract.ToString(CultureInfo.InvariantCulture);
        start.Environment["GMC_SMETA_STARTUP_TRACE_DIR"] = Path.Combine(output, "trace");
        // The real editor stores its preferences on unload: keep them out of the office profile.
        start.Environment["APPDATA"] = Path.Combine(output, "profile", "appdata");
        start.Environment["LOCALAPPDATA"] = Path.Combine(output, "profile", "local");
        start.Environment["TEMP"] = start.Environment["TMP"] = Path.Combine(output, "profile", "temp");
        var log = Path.Combine(root.FullName, "outputs", "estimate-live-wpf.log");
        if (File.Exists(log)) File.Delete(log);
        using var process = Process.Start(start)!;
        var finished = process.WaitForExit(300000);
        // The explicit PASS line is required as well: a crashed check must never pass by its exit code.
        var verdict = finished && process.ExitCode == 0 && File.Exists(log) &&
            File.ReadAllText(log).Contains("PASS PERF-040:", StringComparison.Ordinal);
        PilotRunner.Check(verdict, "estimate-live WPF acceptance (exit " + (finished ? process.ExitCode : -1) + ")");
    }
}
