using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>Bounded diagnostic, not a release gate or an office-server load test.</summary>
internal static class F61TimingChecks
{
    private sealed record Sample(string Scenario, int Client, int Iteration, string Phase, double Ms);

    internal static int Run(bool materialsDrag = false)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var database = "GmcSmetaPilot_F61_" + nonce[..12];
        var samples = new ConcurrentBag<Sample>();
        var directory = Path.GetFullPath(Environment.GetEnvironmentVariable("GMC_F61_TIMING_OUT")
            ?? Path.Combine("outputs", "f61-timing-" + nonce[..12]));
        Directory.CreateDirectory(directory);
        var created = false;
        var cleaned = false;
        var status = "FAIL";
        var failure = "";
        SqlConnection? master = null;
        var cs = "";
        try
        {
            // No fallback to SQLEXPRESS or inherited office connection strings.
            var admin = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("GMC_F61_TIMING_ADMIN") ?? "");
            if (!Regex.IsMatch(admin.DataSource, @"\A\(localdb\)\\GmcF61Bench_[0-9a-f]{8}\z", RegexOptions.IgnoreCase)
                || !admin.IntegratedSecurity || !string.Equals(admin.InitialCatalog, "master", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Owned local benchmark instance required");
            admin.ConnectTimeout = 5;
            admin.ApplicationName = "F61 isolated timing";
            master = new SqlConnection(admin.ConnectionString);
            master.Open();
            using (var create = new SqlCommand($"CREATE DATABASE [{database}]", master)) create.ExecuteNonQuery();
            created = true;
            cs = new SqlConnectionStringBuilder(admin.ConnectionString) { InitialCatalog = database }.ConnectionString;
            using var seed = new SqlConnection(cs);
            seed.Open();
            void Execute(string text)
            {
                using var cmd = new SqlCommand(text, seed) { CommandTimeout = 30 };
                cmd.ExecuteNonQuery();
            }
            Execute(PilotSchema.Ddl);
            Execute($"INSERT dbo.__pilot_provenance(token,database_name,server_name) VALUES(N'{nonce}',DB_NAME(),@@SERVERNAME)");
            string Rev() => SqlServerDatabase.Revision(seed);
            var obj = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("Synthetic F61 timing"), Rev());
            var docs = new int[2];
            var rows = new long[2];
            for (var i = 0; i < 2; i++)
            {
                docs[i] = checked((int)SqlServerWorkspace.CreateEmptyContract(cs, obj,
                    new("kp", "Timing " + i, "11.12.2026", "Timing " + i, null, null), Rev()));
                var system = SqlServerDatabase.AddSection(cs, docs[i], "Synthetic rows", false, null, Rev()).SystemId!.Value;
                Execute($";WITH n AS(SELECT TOP(2501) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i FROM sys.all_objects a CROSS JOIN sys.all_objects b) INSERT dbo.positions(system_id,name,qty,price,[order]) SELECT {system},N'Row '+CONVERT(nvarchar(16),i),2,17.5,i FROM n");
                using var cmd = new SqlCommand($"SELECT MIN(id) FROM dbo.positions WHERE system_id={system}", seed);
                rows[i] = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            (CellWriteBaseline Baseline, string Revision) Baseline(int doc)
            {
                using var c = SqlServerDatabase.Open(cs);
                using var tx = c.BeginTransaction(IsolationLevel.Serializable);
                using (var guard = new SqlCommand("SELECT [value] FROM dbo.meta WITH(UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'", c, tx))
                    guard.ExecuteScalar();
                var b = SqlServerDatabase.ReadCellWriteBaseline(c, tx, doc)!;
                using var rev = new SqlCommand("SELECT [value] FROM dbo.meta WHERE [key]=N'rev'", c, tx);
                var revision = (string)rev.ExecuteScalar()!;
                tx.Commit();
                return (b, revision);
            }
            T Measure<T>(string scenario, int client, int iteration, string phase, Func<T> work)
            {
                var start = Stopwatch.GetTimestamp();
                try { return work(); }
                finally { samples.Add(new(scenario, client, iteration, phase, Stopwatch.GetElapsedTime(start).TotalMilliseconds)); }
            }
            void Verify(int doc, long row, decimal expected)
            {
                using var c = SqlServerDatabase.Open(cs);
                using var cmd = new SqlCommand("SELECT p.purchase_price FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@row AND s.contract_id=@doc", c);
                cmd.Parameters.AddWithValue("@row", row);
                cmd.Parameters.AddWithValue("@doc", doc);
                if (Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) != expected)
                    throw new InvalidOperationException("Authoritative value mismatch");
            }
            // One warmup per shape; eight measured operations per client, no unbounded load.
            if (materialsDrag) RunMaterialsWpf(cs, nonce, docs[0], rows[0], docs[1], rows[1]);
            foreach (var scenario in materialsDrag ? Array.Empty<string>() : new[] { "single", "different_documents", "same_document_different_rows" })
            {
                var clients = scenario == "single" ? 1 : 2;
                using var barrier = new Barrier(clients);
                var tasks = Enumerable.Range(0, clients).Select(client => Task.Run(() =>
                {
                    var doc = scenario == "different_documents" ? docs[client] : docs[0];
                    var row = scenario == "different_documents" ? rows[client] : rows[0] + client;
                    for (var iteration = -1; iteration < 8; iteration++)
                    {
                        var input = 100 + Array.IndexOf(new[] { "single", "different_documents", "same_document_different_rows" }, scenario) * 100 + iteration;
                        var original = Measure(scenario, client, iteration, "baseline", () => Baseline(doc));
                        if (!barrier.SignalAndWait(TimeSpan.FromSeconds(45))) throw new TimeoutException("Peer baseline barrier");
                        var result = Measure(scenario, client, iteration, "save", () =>
                            SqlServerCostSummary.SaveSummaryCells(cs, doc, [(row, input.ToString(CultureInfo.InvariantCulture))],
                                "purchase_price", original.Revision, purchaseBaseline: original.Baseline));
                        if (!result.Saved) throw new InvalidOperationException("Independent write rejected");
                        Measure(scenario, client, iteration, "full_readback", () =>
                        {
                            using var read = SqlServerDatabase.Open(cs);
                            return EstimateReader.Load(read, doc).Rows.Count;
                        });
                        Verify(doc, row, input);
                        if (!barrier.SignalAndWait(TimeSpan.FromSeconds(45))) throw new TimeoutException("Peer receipt barrier");
                    }
                })).ToArray();
                Task.WaitAll(tasks);
                Console.WriteLine("PASS " + scenario);
            }
            if (!materialsDrag)
            {
            var stale = Baseline(docs[0]);
            var first = SqlServerCostSummary.SaveSummaryCells(cs, docs[0], [(rows[0], "900")], "purchase_price", stale.Revision, purchaseBaseline: stale.Baseline);
            var second = SqlServerCostSummary.SaveSummaryCells(cs, docs[0], [(rows[0], "901")], "purchase_price", stale.Revision, purchaseBaseline: stale.Baseline);
            if (!first.Saved || second.Saved) throw new InvalidOperationException("Same cell conflict not protected");
            Verify(docs[0], rows[0], 900);
            Console.WriteLine("PASS same_cell_conflict");
            }
            status = "PASS";
        }
        catch (Exception ex) { failure = ex.GetType().Name; Console.Error.WriteLine("FAIL " + failure); }
        finally
        {
            try
            {
                SqlConnection.ClearAllPools();
                if (created && master is not null)
                {
                    using var owner = new SqlConnection(cs);
                    owner.Open();
                    using var check = new SqlCommand("SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME", owner);
                    check.Parameters.AddWithValue("@token", nonce);
                    if (Convert.ToInt32(check.ExecuteScalar()) != 1) throw new InvalidOperationException("Cleanup ownership mismatch");
                    owner.Close();
                    SqlConnection.ClearAllPools();
                    using var drop = new SqlCommand($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]", master);
                    drop.ExecuteNonQuery();
                    cleaned = true;
                }
            }
            catch (Exception ex) { status = "FAIL"; failure = "Cleanup:" + ex.GetType().Name; }
            master?.Dispose();
            var measured = samples.Where(s => s.Iteration >= 0).ToArray();
            var summary = measured.GroupBy(s => new { s.Scenario, s.Phase }).Select(g =>
            {
                var values = g.Select(s => s.Ms).Order().ToArray();
                return new { g.Key.Scenario, g.Key.Phase, Count = values.Length,
                    MedianMs = values[(values.Length - 1) / 2], MaxMs = values[^1] };
            }).ToArray();
            File.WriteAllText(Path.Combine(directory, "evidence.json"), JsonSerializer.Serialize(new
            {
                Status = status, FailureType = failure, Cleaned = cleaned, Topology = "LOCAL_PRIVATE_LOCALDB",
                RowsPerDocument = 2501, IterationsPerClient = materialsDrag ? 0 : 8, MaxClients = materialsDrag ? 1 : 2,
                Mode = materialsDrag ? "materials_drag_wpf" : "sql_timing",
                SourceSha = Environment.GetEnvironmentVariable("GMC_F61_TIMING_SHA") ?? "unspecified",
                Note = materialsDrag ? "Targeted WPF material move lifecycle on isolated desktop. No physical mouse injection or LAN/COMMIT fault coverage. See outputs/materials-drag-wpf.log." : "SQL API timings include client computation; baseline serializable; full readback is EstimateReader, not UI FIFO readback. No WPF, LAN, server wait attribution or physical COMMIT fault coverage. Failed phase durations remain in raw samples; summary is diagnostic only.",
                Summary = summary, Samples = samples.OrderBy(s => s.Scenario).ThenBy(s => s.Client).ThenBy(s => s.Iteration).ToArray()
            }, new JsonSerializerOptions { WriteIndented = true }));
            foreach (var s in summary) Console.WriteLine($"{s.Scenario}/{s.Phase}: median={s.MedianMs:F1} max={s.MaxMs:F1} ms n={s.Count}");
            Console.WriteLine("Evidence: " + directory);
        }
        return status == "PASS" && cleaned ? 0 : 1;
    }

    private static void RunMaterialsWpf(string cs, string nonce, int doc, long row, int other, long otherRow)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(root!.FullName, "tools/local-qa/Invoke-IsolatedWpf.ps1"), "-Mode", "--materials-drag-check", "-Log", "materials-drag-wpf.log" })
            start.ArgumentList.Add(arg);
        start.Environment["GMC_MATERIAL_DRAG_CONNECTION"] = cs;
        start.Environment["GMC_MATERIAL_DRAG_NONCE"] = nonce;
        start.Environment["GMC_MATERIAL_DRAG_DOCUMENT"] = doc.ToString();
        start.Environment["GMC_MATERIAL_DRAG_POSITION"] = row.ToString();
        start.Environment["GMC_MATERIAL_DRAG_OTHER"] = other.ToString();
        start.Environment["GMC_MATERIAL_DRAG_OTHER_ROW"] = otherRow.ToString();
        using var process = Process.Start(start)!;
        if (!process.WaitForExit(170000)) { process.Kill(entireProcessTree: true); process.WaitForExit(); throw new TimeoutException("Owned WPF child"); }
        if (process.ExitCode != 0) throw new InvalidOperationException("Materials WPF acceptance failed");
    }
}
