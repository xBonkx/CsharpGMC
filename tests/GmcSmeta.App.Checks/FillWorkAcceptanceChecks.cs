using System.Data;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class FillWorkAcceptanceChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1")
            throw new Exception("A separate desktop is required");
        var cs = Environment.GetEnvironmentVariable("GMC_FILL_WORK_CONNECTION") ?? throw new Exception("Owned fixture required");
        var nonce = Environment.GetEnvironmentVariable("GMC_FILL_WORK_NONCE") ?? "";
        var b = new SqlConnectionStringBuilder(cs);
        if (nonce.Length != 32 || b.InitialCatalog != "GmcSmetaPilot_E2E_" + nonce[..12])
            throw new Exception("Not an owned ephemeral database");
        var doc = int.Parse(Environment.GetEnvironmentVariable("GMC_FILL_WORK_DOCUMENT")!);
        var position = long.Parse(Environment.GetEnvironmentVariable("GMC_FILL_WORK_POSITION")!);
        using var c = SqlServerDatabase.Open(cs);
        using (var guard = new SqlCommand("SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME", c))
        {
            guard.Parameters.AddWithValue("@token", nonce);
            Require(Convert.ToInt32(guard.ExecuteScalar()) == 1, "Nonce/server/catalog guard");
        }
        void Execute(string sql)
        {
            using var command = new SqlCommand(sql, c);
            if (sql.Contains("@id", StringComparison.Ordinal)) command.Parameters.AddWithValue("@id", position);
            command.ExecuteNonQuery();
        }
        double? Price()
        {
            using var read = new SqlCommand("SELECT work_price FROM dbo.positions WHERE id=@id", c);
            read.Parameters.AddWithValue("@id", position);
            var value = read.ExecuteScalar();
            return value is DBNull ? null : Convert.ToDouble(value);
        }
        Execute("UPDATE dbo.positions SET work_price=NULL WHERE id=@id");
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", cs);
        var host = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false };
        host.InitializeWorkspaceNavigation();
        var startup = host.InitializeWorkspaceAsync(offerRetry: false);
        Program.PumpUntil(() => startup.IsCompleted, "initialize owned workspace");
        Require(startup.GetAwaiter().GetResult(), "Workspace initialization");
        host.Show();
        typeof(MainWindow).GetMethod("OpenEstimate", Private, null,
            new[] { typeof(int), typeof(int?), typeof(bool), typeof(bool) }, null)!
            .Invoke(host, new object?[] { doc, null, false, false });
        var page = (EstimateView)((System.Windows.Controls.ContentControl)host.FindName("PageHost")).Content;
        var manager = MainWindow.Undo;
        object? Field(string name) => typeof(EstimateView).GetField(name, Private)!.GetValue(page);
        void Invoke(string name) => typeof(EstimateView).GetMethod(name, Private)!.Invoke(page, new object[] { page, new RoutedEventArgs() });
        bool Idle() => (int)Field("_pendingWrites")! == 0 && !(bool)Field("_refreshing")! &&
            !(bool)Field("_saveAwaitingReadback")!;
        void Wait(string label) => Program.PumpUntil(() => Idle(), label);
        try
        {
            Program.PumpUntil(() => page.IsLoaded && Field("_estimate") is not null && Idle(), "load live estimate");
            Console.WriteLine("Loaded editor; invoking fill.");
            Invoke("FillWork_Click");
            Program.PumpUntil(() => Idle() && manager.CanUndo(doc), "fill and checkpoint readback");
            Require(Price() == 11d && !(bool)Field("_serverConflict")!, "Live fill acknowledged");
            Invoke("Undo_Click");
            Program.PumpUntil(() => Idle() && manager.CanRedo(doc), "Ctrl+Z handler and readback");
            Require(Price() is null, "Live Undo restores empty price");
            Invoke("Redo_Click");
            Program.PumpUntil(() => Idle() && manager.CanUndo(doc), "Ctrl+Y handler and readback");
            Require(Price() == 11d, "Live Redo restores filled price");
            Invoke("FillWork_Click");
            Wait("no-op fill readback");
            Require(manager.CanUndo(doc), "No-op does not forget Undo");
            // Return to empty through the actual Undo handler before injecting a late SQL fault.
            Invoke("Undo_Click");
            Program.PumpUntil(() => Idle() && manager.CanRedo(doc), "undo before fault");
            Require(Price() is null, "Fault starts from empty price");
            using (var fault = new CommitFailureProbe(b.InitialCatalog))
            {
                Invoke("FillWork_Click");
                Program.PumpUntil(() => (int)Field("_pendingWrites")! == 0 && Field("_saveError") is string,
                    "failure reaches live editor");
                ((EstimateRefreshScheduler)Field("_reloadTimer")!).Stop();
                Require(Price() is null && (bool)Field("_serverConflict")! && (bool)Field("_saveAwaitingReadback")!,
                    "Failed fill blocked until readback; no false success");
                Require(fault.Fired, "Real SqlClient COMMIT was reached before disconnect");
            }
            var readback = (System.Threading.Tasks.Task)typeof(EstimateView).GetMethod("ReloadDocumentAsync", Private)!.Invoke(page, new object?[] { false, false, null, System.Threading.CancellationToken.None, null })!;
            Program.PumpUntil(() => readback.IsCompleted && Idle(), "failure reconciliation without replay");
            readback.GetAwaiter().GetResult();
            Require(Price() is null, "Readback does not replay failed fill");
            Console.WriteLine("PASS: loaded WPF fill, no-op, Undo/Redo handlers and late SQL fault; no global input or focus switching.");
        }
        catch
        {
            Console.WriteLine("Editor diagnostic: " + string.Join("; ", new[] {
                "_pendingWrites", "_refreshing", "_saveAwaitingReadback", "_serverConflict", "_saveError",
                "_serverRevision", "_publishedEstimateRevision", "_undoCheckpointNeeded", "_detached" }
                .Select(name => name + "=" + Field(name))) + "; price=" + Price() +
                "; undo=" + manager.CanUndo(doc) + "; checkpoint=" + manager.HasCheckpoint(doc));
            throw;
        }
        finally
        {
            // A failed assertion must not open the production close-confirmation dialog.
            typeof(EstimateView).GetMethod("DetachSaveCloseGuard", Private)!.Invoke(page, new object[] { true });
            host.Close();
        }
    }

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
    }

    // Test-only diagnostic observer; no fault hook or retry is added to the application.
    // Close only this nonce database connection at SqlClient's real COMMIT boundary.
    private sealed class CommitFailureProbe : IObserver<DiagnosticListener>,
        IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly string _database;
        private readonly List<IDisposable> _subscriptions = new();
        internal bool Fired { get; private set; }
        internal CommitFailureProbe(string database)
        {
            _database = database;
            _subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));
        }
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "SqlClientDiagnosticListener") _subscriptions.Add(listener.Subscribe(this));
        }
        public void OnNext(KeyValuePair<string, object?> entry)
        {
            if (Fired || !entry.Key.EndsWith("TransactionCommitBefore", StringComparison.Ordinal) || entry.Value is null) return;
            var connection = entry.Value.GetType().GetProperty("Connection")?.GetValue(entry.Value) as SqlConnection;
            Require(connection is not null, "COMMIT diagnostic exposes its connection");
            if (connection!.Database != _database) return;
            Fired = true;
            connection.Close();
        }
        public void OnError(Exception error) { }
        public void OnCompleted() { }
        public void Dispose() { foreach (var subscription in _subscriptions) subscription.Dispose(); }
    }
}
