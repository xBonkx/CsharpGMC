using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>One of two actual WPF processes; file barriers never send desktop input.</summary>
internal static class ConcurrentCellChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        Require(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1", "Separate desktop");
        var cs = Environment.GetEnvironmentVariable("GMC_F61_CONNECTION") ?? throw new Exception("Owned fixture required");
        var nonce = Environment.GetEnvironmentVariable("GMC_F61_NONCE") ?? "";
        var role = Environment.GetEnvironmentVariable("GMC_F61_ROLE") ?? "";
        var b = new SqlConnectionStringBuilder(cs);
        Require(nonce.Length == 32 && b.InitialCatalog == "GmcSmetaPilot_E2E_" + nonce[..12] && role is "a" or "b", "Owned fixture/role");
        var doc = int.Parse(Environment.GetEnvironmentVariable("GMC_F61_DOCUMENT")!);
        var position = int.Parse(Environment.GetEnvironmentVariable("GMC_F61_POSITION")!);
        var otherDoc = int.Parse(Environment.GetEnvironmentVariable("GMC_F61_OTHER_DOCUMENT")!);
        var otherPosition = int.Parse(Environment.GetEnvironmentVariable("GMC_F61_OTHER_POSITION")!);
        using var c = SqlServerDatabase.Open(cs);
        using (var guard = new SqlCommand("SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME", c))
        {
            guard.Parameters.AddWithValue("@token", nonce);
            Require(Convert.ToInt32(guard.ExecuteScalar()) == 1, "Nonce/server/catalog");
        }
        var directory = Path.Combine(AppContext.BaseDirectory, "f61-" + nonce);
        Directory.CreateDirectory(directory);
        string Marker(string peer, string phase) => Path.Combine(directory, peer + "-" + phase);
        void Mark(string phase) => File.WriteAllText(Marker(role, phase), "ok");
        void Wait(string peer, string phase) => Program.PumpUntil(() => File.Exists(Marker(peer, phase)), peer + " " + phase);
        void Barrier(string phase) { Mark(phase); Wait(role == "a" ? "b" : "a", phase); }

        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", cs);
        var host = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false };
        host.InitializeWorkspaceNavigation();
        var startup = host.InitializeWorkspaceAsync(offerRetry: false);
        Program.PumpUntil(() => startup.IsCompleted, "initialize synthetic workspace");
        Require(startup.GetAwaiter().GetResult(), "Workspace initialization");
        // A standalone editor avoids the shell's external-change polling. Both
        // clients must really retain their old revision at the controlled barrier.
        var page = new EstimateView(c, Workspace.ReadDocumentMetadata(c, doc)!, cs);
        var editorHost = new Window { Content = page, ShowActivated = false, ShowInTaskbar = false, Width = 1200, Height = 800 };
        editorHost.Show();
        object? Field(string name) => typeof(EstimateView).GetField(name, Private)!.GetValue(page);
        bool Idle() => (int)Field("_pendingWrites")! == 0 && !(bool)Field("_refreshing")! && !(bool)Field("_saveAwaitingReadback")!;
        void StopTimer() => ((EstimateRefreshScheduler)Field("_reloadTimer")!).Stop();
        void Load()
        {
            Program.PumpUntil(() => page.IsLoaded && Field("_estimate") is not null && Idle(), "load live editor");
            StopTimer();
        }
        bool Save(int row, string field, string input)
        {
            var task = (Task<bool>)typeof(EstimateView).GetMethod("QueueSaveAsync", Private)!
                .Invoke(page, new object?[] { row, field, input, null })!;
            Program.PumpUntil(() => task.IsCompleted, "cell receipt");
            StopTimer(); return task.GetAwaiter().GetResult();
        }
        void Reload()
        {
            var task = (Task)typeof(EstimateView).GetMethod("ReloadDocumentAsync", Private)!
                .Invoke(page, new object[] { false, false })!;
            Program.PumpUntil(() => task.IsCompleted && Idle(), "authoritative readback");
            task.GetAwaiter().GetResult(); StopTimer();
        }
        void Check(decimal qty, decimal price)
        {
            var row = ((EstimateDocument)Field("_estimate")!).Rows.Single(row => row.Id == position && !row.IsSystem);
            Require(row.Qty == qty && row.Price == price && row.Amount == qty * price, "Visible row and exact amount");
        }
        void CloseEditor()
        {
            typeof(EstimateView).GetMethod("DetachSaveCloseGuard", Private)!.Invoke(page, new object[] { true });
            editorHost.Close();
        }
        try
        {
            Load(); Barrier("loaded");
            Require(Save(position, role == "a" ? "qty" : "price", role == "a" ? "25" : "75"), "Concurrent independent cells");
            Barrier("independent-written"); Reload(); Check(25, 75);
            Require(!(bool)Field("_serverConflict")! && !(bool)typeof(EstimateView).GetProperty("HasCellRecovery", Private)!.GetValue(page)!, "No false recovery");
            Barrier("independent-readback");
            Console.WriteLine("PASS " + role + ": independent qty/price, visible readback, sums, no recovery");

            // The B editor still displays 25 when A commits 26. Suppress only
            // automatic presentation of a modal recovery dialog in this harness.
            typeof(EstimateView).GetField("_lastPresentedCellRecovery", Private)!.SetValue(page, long.MaxValue);
            if (role == "a") { Require(Save(position, "qty", "26"), "First same-cell write"); Mark("same-cell-written"); Wait("b", "conflict-rejected"); }
            else
            {
                Wait("a", "same-cell-written");
                Require(!Save(position, "qty", "27"), "Stale same-cell write must reject");
                Require((bool)Field("_serverConflict")! && (string)Field("_saveError")! is { } error &&
                    error.Contains("25") && error.Contains("26") && error.Contains("27"), "Three-way conflict reaches WPF");
                var ledger = (CellEditRecoveryLedger)Field("_cellRecovery")!;
                Require(ledger.Snapshot().Any(entry => entry.Edit.Input == "27"), "Exact rejected input retained");
                Mark("conflict-rejected");
            }
            Reload(); Check(26, 75); Barrier("conflict-readback");
            Console.WriteLine("PASS " + role + ": same-cell conflict, original/current/input, readback without replay");

            // Closing/reopening starts a new baseline. B opens the independent
            // document, A reopens the original, in separate Windows processes.
            CloseEditor();
            var selected = role == "a" ? doc : otherDoc;
            page = new EstimateView(c, Workspace.ReadDocumentMetadata(c, selected)!, cs);
            editorHost = new Window { Content = page, ShowActivated = false, ShowInTaskbar = false, Width = 1200, Height = 800 };
            editorHost.Show(); Load(); Barrier("documents-loaded");
            Require(Save(role == "a" ? position : otherPosition, "qty", role == "a" ? "28" : "8"), "Independent documents");
            Barrier("documents-written"); Reload();
            Require(!(bool)Field("_serverConflict")!, "Independent documents have no conflict");
            Console.WriteLine("PASS " + role + ": fresh WPF open, independent documents");
            Barrier("documents-readback");
            if (role == "a")
            {
                CloseEditor(); host.Show();
                typeof(MainWindow).GetMethod("OpenEstimate", Private, null,
                    new[] { typeof(int), typeof(int?), typeof(bool), typeof(bool) }, null)!
                    .Invoke(host, new object?[] { doc, null, false, false });
                page = (EstimateView)((ContentControl)host.FindName("PageHost")).Content;
                editorHost = host; Load();
                var grid = (DataGrid)page.FindName("EstimateGrid");
                var anchor = grid.Items.OfType<EditableEstimateRow>().First(row => row.Id == position && !row.IsSystem);
                grid.SelectedItem = anchor; grid.CurrentCell = new DataGridCellInfo(anchor, grid.Columns[0]);
                var add = (Task)typeof(EstimateView).GetMethod("AddPositionAsync", Private)!.Invoke(page, new object[] { false })!;
                var draft = grid.Items.OfType<EditableEstimateRow>().Single(row => row.IsPendingInsert);
                Require((bool)typeof(EstimateView).GetMethod("CommitPendingInsertCell", Private)!
                    .Invoke(page, new object[] { draft, "qty", "41" })!, "Buffer quantity during actual WPF insertion");
                Program.PumpUntil(() => add.IsCompleted, "insert and buffered cell receipt"); add.GetAwaiter().GetResult();
                StopTimer(); Require(Field("_saveError") is null, "Old baseline must not reject own inserted row");
                // Add intentionally leaves the new row's editor open. End that
                // UI edit before requesting the authoritative reload it protects.
                grid.CommitEdit(DataGridEditingUnit.Cell, true);
                grid.CommitEdit(DataGridEditingUnit.Row, true);
                System.Windows.Input.Keyboard.ClearFocus();
                Reload();
                Require(((EstimateDocument)Field("_estimate")!).Rows.Any(row => !row.IsSystem && row.Id != position && row.Qty == 41),
                    "Buffered input saved to new SQL row");
                Console.WriteLine("PASS a: actual WPF insert and buffered input use committed insertion revision");
                if (Environment.GetEnvironmentVariable("GMC_F61_RELEASE_SUMMARY") == "1")
                    SummaryReleaseChecks.Run(page, c, doc, position);
                Mark("insert-done");
            }
            else Wait("a", "insert-done");
            Barrier("complete");
        }
        finally { CloseEditor(); host.Close(); }
    }

    private static void Require(bool ok, string error) { if (!ok) throw new Exception(error); }
}
