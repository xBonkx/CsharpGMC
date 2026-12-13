using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>
/// PERF-015/016 live acceptance: the first edit of an open estimate with its
/// Undo/Redo, a burst of queued edits and a window close while SQL is still
/// writing, in the production MainWindow against a disposable SQL Server pilot
/// database. The GmcSmeta.Pilot.E2E "estimate-write-live" scenario seeds the
/// data and starts this check on an isolated desktop.
/// </summary>
internal static class EstimateWriteLiveChecks
{
    private const string ConnectionVariable = "GMC_ESTIMATE_WRITE_LIVE_CONNECTION";
    private const string ContractVariable = "GMC_ESTIMATE_WRITE_LIVE_CONTRACT";
    private const string DeferredClose = "Закрытие отложено: SQL Server ещё сохраняет правки.";
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    // Reads of the reference belong to their own step, whatever step is being measured.
    private static ShipmentLiveSqlCounter Reference = null!;

    internal static void Run(string outputDirectory)
    {
        var output = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(output);
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable)
            ?? throw new InvalidOperationException("Set " + ConnectionVariable + " to the disposable pilot database.");
        var catalog = new SqlConnectionStringBuilder(connection).InitialCatalog;
        Require(catalog.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase),
            "Live estimate write acceptance requires an isolated GmcSmetaPilot_* database.");
        var contract = int.Parse(Environment.GetEnvironmentVariable(ContractVariable)
            ?? throw new InvalidOperationException("Set " + ContractVariable + "."), CultureInfo.InvariantCulture);
        var uiThread = Environment.CurrentManagedThreadId;
        // An exception that escapes a UI callback must fail the check with its message, not crash the process.
        var crashed = false;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
        {
            crashed = true;
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
        };
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", connection);
        var queueSave = typeof(EstimateView).GetMethod("QueueSaveAsync", Private)
            ?? throw new InvalidOperationException("EstimateView.QueueSaveAsync was renamed.");
        using var sql = Reference = new ShipmentLiveSqlCounter(catalog);
        using var heartbeat = new ShipmentLiveSupport.Heartbeat();
        var report = new ShipmentLiveSupport.Report();
        var names = Rows(connection, contract);
        var ids = names.Select(n => n.id).ToArray();
        Require(ids.Length == 2500, "PERF-015: 2500 rows expected; got " + ids.Length + ".");
        Task<bool> Queue(EstimateView page, int row, string text) =>
            (Task<bool>)queueSave.Invoke(page, [checked((int)ids[row]), "price", text, null])!;
        string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

        // 1. The first edit through the grid editor, then Undo and Redo through their buttons.
        var window = OpenWorkspace(connection, contract, out var page, out var revision);
        var grid = (DataGrid)page.FindName("EstimateGrid");
        var undo = MainWindow.Undo;
        var undoButton = (Button)page.FindName("UndoButton");
        var redoButton = (Button)page.FindName("RedoButton");
        try
        {
            Require(grid.Items.Count == ids.Length + 1 && Name(grid.Items[6]) == names[5].name,
                "PERF-015: the grid must show the section header above the 2500 named rows.");
            sql.Phase = "reference";
            var snapshotStarted = Stopwatch.GetTimestamp();
            var before = Snapshot(connection, contract);
            var rowsBefore = Dump(connection, contract);
            report.Add("undo-snapshot-read", "ms", Stopwatch.GetElapsedTime(snapshotStarted).TotalMilliseconds);
            report.Add("undo-snapshot-read", "commands", sql.Take("reference").Length);

            sql.Phase = "first-edit";
            heartbeat.Reset();
            var started = Stopwatch.GetTimestamp();
            MaterialUndoAcceptanceChecks.EditCell(grid, grid.Items[6], c => c.SortMemberPath == "price", "555");
            Program.PumpUntil(() => Idle(page) && undo.CanUndo(contract), "the first edit saved and exposed for Undo");
            Program.PumpUntil(() => heartbeat.Ticks >= 30, "UI heartbeat after the first edit");
            var first = sql.Measure("first-edit", started, heartbeat, uiThread);
            Measure(report, first);
            Require(Prices(connection, contract)[ids[5]] == 555m && undoButton.IsEnabled && first.UiThreadCommands == 0,
                "PERF-015: the first edit must be saved off the UI thread and offer Undo.");

            sql.Phase = "undo";
            undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(() => Idle(page) && undo.CanRedo(contract), "Undo of the first edit");
            sql.Phase = "reference";
            var afterUndo = Prices(connection, contract)[ids[5]];
            var restored = Snapshot(connection, contract).Equals(before);
            var diff = Dump(connection, contract);
            var differences = (from id in rowsBefore.Keys from column in rowsBefore[id].Keys
                where !Equals(rowsBefore[id][column], diff[id][column])
                select id + "." + column + ": " + rowsBefore[id][column] + " -> " + diff[id][column]).Take(6).ToArray();
            report.Add("undo", "raw-column-differences", differences.Length);
            sql.Phase = "redo";
            redoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(() => Idle(page) && undo.CanUndo(contract), "Redo of the first edit");
            var afterRedo = Prices(connection, contract)[ids[5]];
            Require(restored && afterUndo == 100m && afterRedo == 555m,
                "PERF-015: Undo must restore the exact state before the edit and Redo must apply it again; snapshot equal=" +
                restored + ", price after Undo=" + afterUndo + ", after Redo=" + afterRedo + "; raw rows: " + string.Join(" | ", differences) + ".");
            report.Add("undo-redo", "commands", sql.Take("undo").Length + sql.Take("redo").Length);
            ShipmentLiveSupport.Render(page, Path.Combine(output, "estimate-write-live-01-first-edit.png"));

            // 2. Another client writes a different row: Undo keeps that foreign edit.
            sql.Phase = "own-edit";
            var own = Queue(page, 7, "111");
            Program.PumpUntil(() => own.IsCompleted && Idle(page), "own edit before the foreign one");
            Require(own.GetAwaiter().GetResult(), "Own edit saved");
            sql.Phase = "second-client";
            var foreign = Task.Run(() => SqlServerDatabase.SaveCell(connection, ids[8], "note", "чужая правка", Revision(connection)));
            Program.PumpUntil(() => foreign.IsCompleted, "the foreign edit");
            Require(foreign.GetAwaiter().GetResult().Saved, "Foreign edit saved");
            sql.Phase = "undo-foreign";
            undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(() => Idle(page) && (undo.CanRedo(contract) || !undo.CanUndo(contract)), "Undo with a foreign edit in between");
            sql.Phase = "reference";
            var mixed = Prices(connection, contract);
            var note = Notes(connection, contract)[ids[8]];
            var ownUndone = undo.CanRedo(contract) && mixed[ids[7]] == 100m;
            // Either the own edit is undone, or Undo refuses the whole step because of the foreign revision.
            Require(note == "чужая правка" && (ownUndone || mixed[ids[7]] == 111m),
                "PERF-015: Undo must not revert the edit of another client; note='" + note + "', price=" + mixed[ids[7]] + ".");
            report.Add("undo-foreign", "own-edit-undone", ownUndone ? 1 : 0);

            // 3. One queued edit alone: the reference cost per edit.
            sql.Phase = "single-edit";
            heartbeat.Reset();
            started = Stopwatch.GetTimestamp();
            var single = Queue(page, 13, "333");
            Program.PumpUntil(() => single.IsCompleted && Idle(page), "the single queued edit");
            Program.PumpUntil(() => heartbeat.Ticks >= 30, "UI heartbeat after the single edit");
            var singleStep = sql.Measure("single-edit", started, heartbeat, uiThread);
            Measure(report, singleStep);
            Require(single.GetAwaiter().GetResult() && singleStep.Commands > 0, "The single queued edit must be saved.");

            // 4. A burst: three quick values for three rows and one value for 300 rows, queued without pumping.
            sql.Phase = "burst";
            heartbeat.Reset();
            var queued = new List<Task<bool>>();
            foreach (var row in new[] { 10, 11, 12 })
                for (var v = 1; v <= 3; v++) queued.Add(Queue(page, row, Number(1000 + row * 10 + v)));
            for (var k = 0; k < 300; k++) queued.Add(Queue(page, 20 + k, Number(5000 + k)));
            Require(queued.Count == 309 && Pending(page) > 0, "PERF-016: the burst must be queued while SQL writes.");
            started = Stopwatch.GetTimestamp();
            Program.PumpUntil(() => queued.All(t => t.IsCompleted) && Idle(page), "the burst of queued edits");
            Program.PumpUntil(() => heartbeat.Ticks >= 30, "UI heartbeat after the burst");
            var burst = sql.Measure("burst", started, heartbeat, uiThread);
            Measure(report, burst);
            report.Add("burst", "edits", queued.Count);
            report.Add("burst", "commands-per-edit", (double)burst.Commands / queued.Count);
            var prices = Prices(connection, contract);
            Require(queued.All(t => t.Result) && new[] { 10, 11, 12 }.All(row => prices[ids[row]] == 1000 + row * 10 + 3) &&
                Enumerable.Range(0, 300).All(k => prices[ids[20 + k]] == 5000 + k),
                "PERF-016: a burst must keep the order of edits and save every row with its last value.");
            Require((double)burst.Commands / queued.Count < singleStep.Commands,
                "PERF-016: queued edits must share SQL round trips; per edit " + (double)burst.Commands / queued.Count +
                " commands against " + singleStep.Commands + " for a single edit.");
            ShipmentLiveSupport.Render(page, Path.Combine(output, "estimate-write-live-02-after-burst.png"));

            // 5. Closing the window while SQL is still writing.
            sql.Phase = "close-during-write";
            heartbeat.Reset();
            queued = Enumerable.Range(0, 400).Select(k => Queue(page, 600 + k, Number(7000 + k))).ToList();
            started = Stopwatch.GetTimestamp();
            window.Close();
            var deferred = window.IsLoaded && Status(window).Text == DeferredClose;
            report.Add("close-during-write", "close-deferred", deferred ? 1 : 0);
            Program.PumpUntil(() => queued.All(t => t.IsCompleted) && Idle(page), "the writes queued before the close");
            Program.PumpUntil(() => heartbeat.Ticks >= 30, "UI heartbeat after the deferred writes");
            var closed = sql.Measure("close-during-write", started, heartbeat, uiThread);
            Measure(report, closed);
            Require(deferred, "PERF-016: a close during a write must be deferred; status='" + Status(window).Text + "'.");
            prices = Prices(connection, contract);
            Require(queued.All(t => t.Result) && Enumerable.Range(0, 400).All(k => prices[ids[600 + k]] == 7000 + k),
                "PERF-016: the writes queued before the close must all be saved.");
            window.Close();
            Program.PumpUntil(() => !window.IsLoaded, "the second close");
        }
        finally
        {
            if (window.IsLoaded) window.Close();
        }

        // 6. A new window loads what was saved; then all 2500 rows are edited as one burst.
        window = OpenWorkspace(connection, contract, out page, out revision);
        grid = (DataGrid)page.FindName("EstimateGrid");
        Require(grid.Items.Count == ids.Length + 1, "The reopened estimate must show its 2500 rows.");
        sql.Phase = "burst-2500";
        heartbeat.Reset();
        var all = Enumerable.Range(0, ids.Length).Select(i => Queue(page, i, Number(20000 + i))).ToList();
        var allStarted = Stopwatch.GetTimestamp();
        PumpLong(() => all.All(t => t.IsCompleted) && Idle(page), () => all.Count(t => t.IsCompleted), "the burst over all 2500 rows");
        Program.PumpUntil(() => heartbeat.Ticks >= 30, "UI heartbeat after the burst over all rows");
        var every = sql.Measure("burst-2500", allStarted, heartbeat, uiThread);
        Measure(report, every);
        report.Add("burst-2500", "edits", all.Count);
        report.Add("burst-2500", "commands-per-edit", (double)every.Commands / all.Count);
        var finalPrices = Prices(connection, contract);
        Require(all.All(t => t.Result) && ids.Select((id, i) => finalPrices[id] == 20000 + i).All(ok => ok),
            "PERF-016: the burst over all rows must save every row with its queued value.");
        ShipmentLiveSupport.Render(page, Path.Combine(output, "estimate-write-live-03-after-2500.png"));
        window.Close();
        Program.PumpUntil(() => !window.IsLoaded, "the final close");

        Require(!crashed, "An exception escaped a UI callback.");
        report.Save(Path.Combine(output, "estimate-write-live.csv"));
        File.WriteAllLines(Path.Combine(output, "estimate-write-live-sql.csv"),
            new[] { "step,read,startedTicks,ms,failed,thread" }.Concat(sql.Taken.Select(s => string.Join(",",
                s.Phase, s.Read, s.Started.ToString(CultureInfo.InvariantCulture),
                s.Ms.ToString("F3", CultureInfo.InvariantCulture), s.Failed, s.Thread))));
        Console.WriteLine("PASS PERF-015: the first edit of a live estimate is saved off the UI thread with exact Undo and Redo; a foreign edit is kept");
        Console.WriteLine("PASS PERF-016: bursts of queued edits keep their order and share SQL round trips; a close during a write is deferred and saves every queued edit");
        Console.WriteLine("PERF-015/016 evidence: " + output);
    }

    // The pump helper waits a minute; a burst over thousands of rows takes longer.
    private static void PumpLong(Func<bool> complete, Func<int> progress, string operation)
    {
        var limit = Stopwatch.StartNew();
        while (!complete())
        {
            if (limit.Elapsed > TimeSpan.FromMinutes(7))
                throw new TimeoutException("Timed out: " + operation + "; completed " + progress());
            var checkpoint = progress();
            var slice = Stopwatch.StartNew();
            Program.PumpUntil(() => complete() || slice.Elapsed > TimeSpan.FromSeconds(50), operation);
            Console.WriteLine("PERF-015/016 progress: " + operation + " — " + progress() + " completed.");
        }
    }

    private static Window OpenWorkspace(string connection, int contract, out EstimateView page, out string revision)
    {
        var window = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false };
        window.InitializeWorkspaceNavigation();
        window.Show();
        var startup = window.InitializeWorkspaceAsync(offerRetry: false);
        Program.PumpUntil(() => startup.IsCompleted, "initialize the estimate workspace");
        Require(startup.GetAwaiter().GetResult(), "Workspace initialization");
        var current = revision = Revision(connection);
        window.RetentionOpen(contract);
        var host = (ContentControl)window.FindName("PageHost");
        Program.PumpUntil(() => host.Content is EstimateView view && view.IsLoaded && view.IsEnabled &&
            view.CanReuseCacheRevision(current) && Idle(view), "the estimate opened and settled");
        page = (EstimateView)host.Content;
        return window;
    }

    private static bool Idle(EstimateView page) => Pending(page) == 0 && !(bool)Field(page, "_refreshing")! &&
        !(bool)Field(page, "_saveAwaitingReadback")!;

    private static int Pending(EstimateView page) => (int)Field(page, "_pendingWrites")!;

    private static object? Field(object target, string name) =>
        target.GetType().GetField(name, Private)?.GetValue(target)
        ?? throw new InvalidOperationException(target.GetType().Name + "." + name + " was renamed.");

    private static string Name(object row) => (string)row.GetType().GetProperty("Name")!.GetValue(row)!;

    private static TextBlock Status(Window window) => (TextBlock)window.FindName("StatusText");

    private static string Revision(string connection)
    {
        using var conn = SqlServerDatabase.Open(connection);
        return SqlServerDatabase.Revision(conn);
    }

    // Every column of every row, to tell a real difference from one inside the undo snapshot only.
    private static Dictionary<long, Dictionary<string, object?>> Dump(string connection, int contract)
    {
        Reference.Phase = "reference";
        var rows = new Dictionary<long, Dictionary<string, object?>>();
        using var conn = SqlServerDatabase.Open(connection);
        using var cmd = new SqlCommand("SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id " +
            "WHERE s.contract_id=@id AND p.parent_id IS NULL", conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows[Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture)] = row;
        }
        return rows;
    }

    private static UndoSnapshot Snapshot(string connection, int contract)
    {
        Reference.Phase = "reference";
        using var conn = SqlServerDatabase.Open(connection);
        return SqlServerUndo.Snapshot(conn, null, contract)!;
    }

    private static (long id, string name)[] Rows(string connection, int contract)
    {
        var rows = new List<(long, string)>();
        using var conn = SqlServerDatabase.Open(connection);
        using var cmd = new SqlCommand("SELECT p.id,p.name FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id " +
            "WHERE s.contract_id=@id AND p.parent_id IS NULL ORDER BY p.id", conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) rows.Add((Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture), reader.GetString(1)));
        return rows.ToArray();
    }

    private static Dictionary<long, decimal> Prices(string connection, int contract) => Numbers(connection, contract, "price");

    // A null note reads as an empty string.
    private static Dictionary<long, string> Notes(string connection, int contract)
    {
        var rows = new Dictionary<long, string>();
        foreach (var pair in Texts(connection, contract, "ISNULL(note,N'')")) rows[pair.Key] = pair.Value;
        return rows;
    }

    private static Dictionary<long, decimal> Numbers(string connection, int contract, string column)
    {
        Reference.Phase = "reference";
        var rows = new Dictionary<long, decimal>();
        using var conn = SqlServerDatabase.Open(connection);
        using var cmd = new SqlCommand(Select("CAST(" + column + " AS decimal(18,2))"), conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) rows[Id(reader)] = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        return rows;
    }

    private static Dictionary<long, string> Texts(string connection, int contract, string expression)
    {
        Reference.Phase = "reference";
        var rows = new Dictionary<long, string>();
        using var conn = SqlServerDatabase.Open(connection);
        using var cmd = new SqlCommand(Select(expression), conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) rows[Id(reader)] = reader.GetString(1);
        return rows;
    }

    private static string Select(string expression) =>
        "SELECT p.id," + expression + " FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id " +
        "WHERE s.contract_id=@id AND p.parent_id IS NULL";

    private static long Id(SqlDataReader reader) => Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);

    private static void Measure(ShipmentLiveSupport.Report report, ShipmentLiveSupport.Step step)
    {
        report.Add(step.Name, "wall-ms", step.WallMs);
        report.Add(step.Name, "ui-stall-ms", step.UiStallMs);
        report.Add(step.Name, "commands", step.Commands);
        report.Add(step.Name, "sql-ms", step.SqlMs);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
