using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using GmcSmeta.F61Diagnostics;

/// <summary>Two real WPF clients using existing cost-tab queues, on hidden desktops.</summary>
internal static class F61NetworkClientChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    internal static void Run()
    {
        string Env(string key) => Environment.GetEnvironmentVariable("GMC_F61_NET_" + key) ?? throw new InvalidOperationException("Missing network fixture");
        var nonce = Env("NONCE"); var role = Env("ROLE"); var directory = Env("OUT"); var cs = Env("CS");
        var b = new SqlConnectionStringBuilder(cs);
        var homeHost = Environment.GetEnvironmentVariable("GMC_F61_NET_HOME_HOST");
        var target = homeHost is null ? F61NetworkTarget.Office : F61NetworkTarget.ForHome(homeHost,
            Environment.GetEnvironmentVariable("GMC_F61_NET_HOME_PORT") == "1433" ? 1433 : 14333);
        Require(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1" &&
            role is "a" or "b" && target.MatchesFixture(b, nonce), "Pinned synthetic fixture/desktop/TLS");
        var docs = Env("DOCS").Split(',').Select(int.Parse).ToArray();
        var rows = Env("ROWS").Split(',').Select(long.Parse).ToArray();
        var client = role == "a" ? 0 : 1;
        var profile = Path.Combine(directory, "profile-" + role);
        Directory.CreateDirectory(profile);
        EstimateUiSettings.CheckProfileDirectory = profile;
        // All harness SQL verification is on workers, separate from the measured UI.
        var provenance = Task.Run(() => {
            using var c = new SqlConnection(cs); c.Open();
            using (var identity = new SqlCommand("SELECT CONVERT(nvarchar(128),@@SERVERNAME),CONVERT(nvarchar(128),SERVERPROPERTY('ComputerNamePhysicalNetBIOS')),CONVERT(nvarchar(32),CONNECTIONPROPERTY('net_transport'))", c) { CommandTimeout = 5 })
            using (var reader = identity.ExecuteReader())
                Require(reader.Read() && target.MatchesServer(reader.GetString(0), reader.GetString(1), reader.GetString(2)), "Pinned actual SQL server");
            using var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME", c) { CommandTimeout = 5 };
            cmd.Parameters.AddWithValue("@token", nonce);
            Require(Convert.ToInt32(cmd.ExecuteScalar()) == 1, "Nonce/server/catalog");
        });
        Program.PumpUntil(() => provenance.IsCompleted, "network fixture provenance");
        provenance.GetAwaiter().GetResult();
        var records = new List<object>(); var pulses = new List<object>();
        var phase = "startup"; var status = "FAIL"; var error = ""; var stack = ""; var assertion = "";
        EstimateView? page = null;
        using var sqlTrace = new F61NetworkSqlTrace(b.InitialCatalog, () => phase);
        var previous = Stopwatch.GetTimestamp();
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => { var now = Stopwatch.GetTimestamp(); pulses.Add(new { Phase = phase, GapMs = Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds,
            PendingWrites = page is null ? 0 : (int)Field("_pendingWrites")!,
            MaterialsQueue = page is null ? 0 : ((System.Collections.ICollection)Field("_materialEdits")!).Count,
            SummaryQueue = page is null ? 0 : ((System.Collections.ICollection)Field("_summaryCellQueue")!).Count }); previous = now; };
        timer.Start();
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", cs);
        var host = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false, Width = 1200, Height = 800 };
        typeof(MainWindow).GetField("_navigationSettings", Private)!.SetValue(host,
            new GmcSmeta.Core.WpfSettingsStore(Path.Combine(profile, "settings.json")));
        object? Field(string name) => typeof(EstimateView).GetField(name, Private)!.GetValue(page);
        void Set(string name, object value) => typeof(EstimateView).GetField(name, Private)!.SetValue(page, value);
        bool Idle() => (int)Field("_pendingWrites")! == 0 && !(bool)Field("_refreshing")! && !(bool)Field("_saveAwaitingReadback")!;
        void Wait(Func<bool> done, string label)
        {
            var watch = Stopwatch.StartNew();
            Program.PumpUntil(() => {
                if (File.Exists(Path.Combine(directory, "STOP"))) throw new InvalidOperationException("Runner stopped admission");
                if (watch.Elapsed.TotalSeconds > 35) throw new TimeoutException(label);
                return done();
            }, label);
        }
        void StopPoll() => ((EstimateRefreshScheduler)Field("_reloadTimer")!).Stop();
        void Mark(string label) => File.WriteAllText(Path.Combine(directory, role + "-" + label), "ok");
        void Peer(string label) => Wait(() => File.Exists(Path.Combine(directory, (role == "a" ? "b" : "a") + "-" + label)), label);
        void Barrier(string label) { Mark(label); Peer(label); }
        void Await(Task task, string label) { Wait(() => task.IsCompleted, label); task.GetAwaiter().GetResult(); }
        void Measure(string label, Action action)
        {
            phase = label; var start = Stopwatch.GetTimestamp(); var ok = false;
            try { action(); ok = true; }
            finally { records.Add(new { Phase = label, StartedTimestamp = start, FinishedTimestamp = Stopwatch.GetTimestamp(), Ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds, Passed = ok }); }
        }
        void ClosePage()
        {
            if (page is null) return;
            // Drain potentially committing work before closing or dropping fixture.
            Program.PumpUntil(Idle, "drain owned writer before close");
            typeof(EstimateView).GetMethod("DetachSaveCloseGuard", Private)!.Invoke(page, new object[] { true });
        }
        void Open(int doc, string tab)
        {
            ClosePage();
            Measure(tab + "/load", () => {
                typeof(MainWindow).GetMethod("OpenEstimate", Private, null,
                    new[] { typeof(int), typeof(int?), typeof(bool), typeof(bool) }, null)!
                    .Invoke(host, new object?[] { doc, null, false, false });
                Wait(() => {
                    if (((ContentControl)host.FindName("PageHost")).Content is not EstimateView target || !target.IsEnabled ||
                        (int)typeof(EstimateView).GetField("_contractId", Private)!.GetValue(target)! != doc) return false;
                    page = target; return true;
                }, "actual target document/cache validation");
                Wait(() => Field("_estimate") is not null && Idle(), "estimate load"); StopPoll();
                ((RadioButton)page.FindName(tab + "ModeTab")).IsChecked = true;
                Wait(() => Idle() && (bool)typeof(EstimateView).GetProperty(tab + "SnapshotReady", Private)!.GetValue(page)!, tab + " load");
                StopPoll(); Set("_lastPresentedCellRecovery", long.MaxValue);
            });
        }
        Task Queue(string tab, long row, string field, string input)
        {
            var start = Stopwatch.GetTimestamp();
            try {
                if (tab == "Materials")
                    return (Task)typeof(EstimateView).GetMethod("QueueMaterialsCells", Private)!.Invoke(page,
                        new object[] { field == "purchase_price" ? "Закуп за ед." : "Цена клиенту", new long[] { row }, input })!;
                return (Task)typeof(EstimateView).GetMethod("QueueSummaryCellAsync", Private)!.Invoke(page,
                    new object[] { field == "purchase_price" ? "m_ucost" : "m_uprice", new List<long> { row }, input, (string)Field("_summaryRevision")! })!;
            }
            finally { records.Add(new { Phase = phase + "/queue_admission_ui", Ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds }); }
        }
        void Reload(string tab)
        {
            Await((Task)typeof(EstimateView).GetMethod("ReloadDocumentAsync", Private)!.Invoke(page, new object?[] { false, false, null, System.Threading.CancellationToken.None, null })!, "reload estimate");
            Wait(Idle, "reload idle");
            ((RadioButton)page!.FindName(tab + "ModeTab")).IsChecked = true;
            Wait(() => Idle() && (bool)typeof(EstimateView).GetProperty(tab + "SnapshotReady", Private)!.GetValue(page)!, "reload cost tab"); StopPoll();
        }
        void Verify(int doc, long row, string field, decimal expected)
        {
            Require(field is "purchase_price" or "price", "Verification field allowlist");
            var task = Task.Run(() => {
                using var c = new SqlConnection(cs); c.Open();
                using var cmd = new SqlCommand($"SELECT p.[{field}] FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc", c) { CommandTimeout = 5 };
                cmd.Parameters.AddWithValue("@id", row); cmd.Parameters.AddWithValue("@doc", doc);
                Require(Convert.ToDecimal(cmd.ExecuteScalar()) == expected, "SQL final value mismatch");
                using var sum = new SqlCommand("SELECT SUM(qty*price),COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc", c) { CommandTimeout = 5 };
                sum.Parameters.AddWithValue("@doc", doc); using var r = sum.ExecuteReader(); r.Read();
                Require(r.GetInt32(1) == 2501 && Convert.ToDecimal(r.GetValue(0)) > 0, "SQL document integrity");
            }); Await(task, "independent SQL verification");
        }
        try
        {
            host.InitializeWorkspaceNavigation();
            var startup = host.InitializeWorkspaceAsync(offerRetry: false); Await(startup, "workspace initialization");
            Require(startup.GetAwaiter().GetResult(), "Synthetic workspace"); host.Show();
            var tabOnly = Environment.GetEnvironmentVariable("GMC_F61_NET_TAB");
            Require(tabOnly is null or "Summary", "Tab selection allowlist");
            foreach (var tab in tabOnly is null ? new[] { "Materials", "Summary" } : new[] { tabOnly })
            {
                foreach (var shape in new[] { "different_documents", "different_rows", "different_fields" })
                {
                    var doc = shape == "different_documents" ? docs[client] : docs[0];
                    var row = shape == "different_documents" ? rows[client] : rows[0] + (shape == "different_rows" ? client : 0);
                    var field = shape == "different_fields" && client == 1 ? "price" : "purchase_price";
                    Open(doc, tab); Barrier(tab + shape + "-loaded");
                    Measure(tab + "/" + shape + "/queue_to_receipt_and_idle", () => {
                        // Two edits admitted without waiting: actual existing FIFO, no bypass writer.
                        var one = Queue(tab, row, field, "101");
                        var two = Queue(tab, row, field, "102");
                        Await(Task.WhenAll(one, two), "queue receipts"); Wait(Idle, "queue readback"); StopPoll();
                        Require(Field("_saveError") is null && !(bool)Field("_serverConflict")!, "Independent edit rejected");
                        Require(!((CellEditRecoveryLedger)Field("_cellRecovery")!).Snapshot().Any(x => x.Edit.Input is "101" or "102"), "No silent rejected independent input");
                    });
                    Barrier(tab + shape + "-written");
                    Measure(tab + "/" + shape + "/verified_readback", () => Verify(doc, row, field, 102));
                    Barrier(tab + shape + "-verified");
                }
                Open(docs[0], tab); Barrier(tab + "-conflict-loaded");
                phase = tab + "/real_conflict";
                if (client == 0) {
                    Await(Queue(tab, rows[0], "purchase_price", "401"), "first write"); Wait(Idle, "first readback");
                    Require(Field("_saveError") is null, "First conflict write"); Mark(tab + "-first"); Peer(tab + "-rejected");
                } else {
                    Peer(tab + "-first"); Await(Queue(tab, rows[0], "purchase_price", "402"), "stale write"); Wait(Idle, "conflict readback");
                    var ledger = (CellEditRecoveryLedger)Field("_cellRecovery")!;
                    Require(ledger.Snapshot().Any(x => x.Edit.Input == "402"), "Rejected input must remain recoverable");
                    ledger.Acknowledge(ledger.Snapshot()); Mark(tab + "-rejected");
                }
                Verify(docs[0], rows[0], "purchase_price", 401); Barrier(tab + "-conflict-verified");
                Measure(tab + "/conflict/reload", () => Reload(tab)); Barrier(tab + "-done");
                // One bounded transaction rollback in the owned fixture only; peer stays idle.
                phase = tab + "/sql_failure";
                if (client == 0)
                {
                    void Ddl(string text) => Await(Task.Run(() => {
                        using var c = new SqlConnection(cs); c.Open(); using var cmd = new SqlCommand(text, c) { CommandTimeout = 5 }; cmd.ExecuteNonQuery();
                    }), "owned fault fixture");
                    Ddl("CREATE TRIGGER dbo.f61_network_fault ON dbo.meta AFTER UPDATE AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE [key]=N'rev') THROW 51037,'Synthetic network rollback',1; END");
                    try {
                        Measure(tab + "/sql_failure/queue_to_recovery", () => {
                            Await(Queue(tab, rows[0], "purchase_price", "777"), "rejected SQL receipt"); Wait(Idle, "failure readback");
                            var ledger = (CellEditRecoveryLedger)Field("_cellRecovery")!;
                            Require(ledger.Snapshot().Any(x => x.Edit.Input == "777"), "Failed input retained");
                            ledger.Acknowledge(ledger.Snapshot());
                            Verify(docs[0], rows[0], "purchase_price", 401);
                        });
                    } finally { Ddl("DROP TRIGGER dbo.f61_network_fault"); }
                    Mark(tab + "-fault-done");
                } else Peer(tab + "-fault-done");
                Barrier(tab + "-fault-verified");
            }
            status = "PASS";
        }
        catch (Exception ex) { error = ex.GetBaseException().GetType().Name; stack = ex.GetBaseException().StackTrace ?? ""; assertion = Convert.ToString(ex.Data["NetworkAssertion"]) ?? ""; throw new InvalidOperationException("Network WPF diagnostic failed: " + error); }
        finally
        {
            timer.Stop();
            File.WriteAllText(Path.Combine(directory, "client-" + role + ".json"), JsonSerializer.Serialize(new {
                Status = status, ErrorType = error, Stack = stack, Assertion = assertion, Role = role, StopwatchFrequency = Stopwatch.Frequency, Records = records, DispatcherPulses = pulses, ProviderEvents = sqlTrace.Samples,
                Note = "Queue-to-idle includes write receipt and UI reconciliation; not isolated SQL COMMIT time. 20 ms Dispatcher pulse; gaps include WPF load/bind and harness overhead. Tiny fixed sample, no capacity or stable p95 claim."
            }, new JsonSerializerOptions { WriteIndented = true }));
            ClosePage(); host.Close();
        }
    }
    private static void Require(bool ok, string error) { if (!ok) { var ex = new InvalidOperationException(error); ex.Data["NetworkAssertion"] = error; throw ex; } }
}
