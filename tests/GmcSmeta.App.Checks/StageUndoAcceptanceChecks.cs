using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class StageUndoAcceptanceChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        Require(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1", "Separate desktop required");
        var cs = Environment.GetEnvironmentVariable("GMC_STAGE_UNDO_CONNECTION") ?? throw new Exception("Owned fixture required");
        var nonce = Environment.GetEnvironmentVariable("GMC_STAGE_UNDO_NONCE") ?? "";
        var b = new SqlConnectionStringBuilder(cs);
        Require(nonce.Length == 32 && b.InitialCatalog == "GmcSmetaPilot_E2E_" + nonce[..12], "Owned database name");
        var doc = int.Parse(Environment.GetEnvironmentVariable("GMC_STAGE_UNDO_DOCUMENT")!);
        var position = int.Parse(Environment.GetEnvironmentVariable("GMC_STAGE_UNDO_POSITION")!);
        using var c = SqlServerDatabase.Open(cs);
        using (var guard = new SqlCommand("SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME", c))
        {
            guard.Parameters.AddWithValue("@token", nonce);
            Require(Convert.ToInt32(guard.ExecuteScalar()) == 1, "Nonce/server/catalog provenance");
        }
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", cs);
        var host = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false };
        host.InitializeWorkspaceNavigation();
        var startup = host.InitializeWorkspaceAsync(offerRetry: false);
        Program.PumpUntil(() => startup.IsCompleted, "initialize stage workspace");
        Require(startup.GetAwaiter().GetResult(), "Workspace initialization");
        host.Show();
        typeof(MainWindow).GetMethod("OpenEstimate", Private, null,
            new[] { typeof(int), typeof(int?), typeof(bool), typeof(bool) }, null)!
            .Invoke(host, new object?[] { doc, null, false, false });
        var page = (EstimateView)((ContentControl)host.FindName("PageHost")).Content;
        var undo = MainWindow.Undo;
        object? Field(string name) => typeof(EstimateView).GetField(name, Private)!.GetValue(page);
        bool Idle() => (int)Field("_pendingWrites")! == 0 && !(bool)Field("_refreshing")! && !(bool)Field("_saveAwaitingReadback")!;
        UndoSnapshot Snapshot() => SqlServerUndo.Snapshot(c, null, doc)!;
        var undoButton = (Button)page.FindName("UndoButton");
        var redoButton = (Button)page.FindName("RedoButton");
        try
        {
            Program.PumpUntil(() => page.IsLoaded && Field("_estimate") is not null && Idle(), "load live stage");
            var before = Snapshot();
            var save = (Task<bool>)typeof(EstimateView).GetMethod("QueueSaveAsync", Private)!
                .Invoke(page, new object?[] { position, "note", "Правка в открытом этапе", null })!;
            Program.PumpUntil(() => save.IsCompleted && Idle() && undo.CanUndo(doc), "save stage and checkpoint");
            Require(save.GetAwaiter().GetResult() && undoButton.IsEnabled, "Stage edit exposes Undo button");
            var after = Snapshot();
            undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(() => Idle() && undo.CanRedo(doc), "live stage Undo and readback");
            Require(Snapshot().Equals(before) && redoButton.IsEnabled && !(bool)Field("_serverConflict")!, "Live Undo restores exact stage");
            redoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(() => Idle() && undo.CanUndo(doc), "live stage Redo and readback");
            Require(Snapshot().Equals(after) && !(bool)Field("_serverConflict")!, "Live Redo restores exact stage");
            Console.WriteLine("PASS: real MainWindow/EstimateView stage edit queue, Undo/Redo button events, SQL snapshots and mandatory readback.");
        }
        catch
        {
            Console.WriteLine("Stage diagnostic: " + string.Join("; ", new[] { "_pendingWrites", "_refreshing", "_serverConflict", "_saveError" }
                .Select(name => name + "=" + Field(name))));
            throw;
        }
        finally
        {
            typeof(EstimateView).GetMethod("DetachSaveCloseGuard", Private)!.Invoke(page, new object[] { true });
            host.Close();
        }
    }

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
    }
}
