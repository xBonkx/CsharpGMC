using System.Diagnostics;
using System.Globalization;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

/// <summary>
/// PERF-034/020: a contract with three acts and a KP-only object seeded through
/// the product APIs, then the live DirectorView/ActsEditorView acceptance in its
/// own process on an isolated desktop.
/// </summary>
internal static class PilotDirectorActsLiveAcceptance
{
    internal static void Run(PilotRunner p)
    {
        var cs = p.PilotConnection;
        using (var c = p.Conn())
        {
            var contract = ContractWithActs(p, cs);
            var kpPosition = KpOnlyObject(p, cs);
            RunWpf(p, contract, kpPosition);
        }
    }

    // Акт 1: Материал А 4, подписан. Акт 2: Материал Б 7, черновик. Акт 3: пустой черновик.
    private static int ContractWithActs(PilotRunner p, string cs)
    {
        var obj = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("PERF-034/020 объект с актами"), p.Revision());
        var doc = checked((int)SqlServerWorkspace.CreateEmptyContract(cs, obj,
            new SqlServerWorkspace.NewContractData("main", "PERF-KS", "", "PERF-034/020 fixture", null, null),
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
        Position("Материал В", "5", "1000");
        long NewAct() => SqlServerActs.Create(cs, doc, p.Revision());
        var signed = NewAct();
        Saved(SqlServerActs.SetQty(cs, signed, a, 4m, p.Revision()));
        Saved(SqlServerActs.ToggleSigned(cs, signed, true, p.Revision()));
        var draft = NewAct();
        Saved(SqlServerActs.SetQty(cs, draft, b, 7m, p.Revision()));
        NewAct();
        using (var conn = SqlServerDatabase.Open(cs))
        {
            var acts = SqlServerActs.ActsOf(conn, doc);
            PilotRunner.Check(acts.Count == 3 && acts.Select(x => x.Lines).SequenceEqual([1, 1, 0]) &&
                acts.Select(x => x.Signed).SequenceEqual([true, false, false]), "Three acts as seeded");
            PilotRunner.Check(SqlServerDirector.DirectorRows(cs, "contracts").Any(r => r.ObjectId == obj),
                "The contract object is not in the director summary");
        }
        return doc;
    }

    private static long KpOnlyObject(PilotRunner p, string cs)
    {
        var obj = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("PERF-034/020 только КП"), p.Revision());
        var doc = checked((int)SqlServerWorkspace.CreateEmptyContract(cs, obj,
            new SqlServerWorkspace.NewContractData("kp", "PERF-KP-B", "", "PERF-034/020 KP fixture", null, null),
            p.Revision()));
        var system = SqlServerDatabase.AddSection(cs, doc, "Рамка", false, null, p.Revision()).SystemId!.Value;
        var id = SqlServerDatabase.AddPosition(cs, doc, system, null, null, p.Revision()).PositionId!.Value;
        Saved(SqlServerDatabase.SaveCell(cs, id, "name", "Стойка", p.Revision(), doc));
        Saved(SqlServerDatabase.SaveCell(cs, id, "qty", "3", p.Revision(), doc));
        Saved(SqlServerDatabase.SaveCell(cs, id, "price", "200", p.Revision(), doc));
        return id;
    }

    private static void RunWpf(PilotRunner p, int contract, long kpPosition)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        PilotRunner.Check(root is not null, "Repository root");
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(root!.FullName, "tools/local-qa/Invoke-IsolatedWpf.ps1"),
            "-Mode", "--director-acts-live-check outputs/director-acts-live", "-Log", "director-acts-live-wpf.log",
            "-TimeoutSeconds", "240" })
            start.ArgumentList.Add(arg);
        start.Environment["GMC_DIRECTOR_ACTS_LIVE_CONNECTION"] = p.PilotConnection;
        start.Environment["GMC_DIRECTOR_ACTS_LIVE_CONTRACT"] = contract.ToString(CultureInfo.InvariantCulture);
        start.Environment["GMC_DIRECTOR_ACTS_LIVE_KP_POSITION"] = kpPosition.ToString(CultureInfo.InvariantCulture);
        start.Environment["GMC_SMETA_STARTUP_TRACE_DIR"] =
            Path.Combine(root.FullName, "outputs", "director-acts-live", "trace");
        var log = Path.Combine(root.FullName, "outputs", "director-acts-live-wpf.log");
        if (File.Exists(log)) File.Delete(log);
        using var process = Process.Start(start)!;
        var finished = process.WaitForExit(300000);
        // The explicit PASS line is required as well: a crashed check must never pass by its exit code.
        var verdict = finished && process.ExitCode == 0 && File.Exists(log) &&
            File.ReadAllText(log).Contains("PASS PERF-020:", StringComparison.Ordinal);
        PilotRunner.Check(verdict, "director-acts-live WPF acceptance (exit " + (finished ? process.ExitCode : -1) + ")");
    }

    private static void Saved(SqlServerDatabase.SaveResult result) =>
        PilotRunner.Check(result.Saved, result.Error ?? "Missing SQL receipt");
}
