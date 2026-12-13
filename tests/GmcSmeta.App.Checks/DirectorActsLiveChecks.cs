using System.ComponentModel;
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
using Microsoft.Data.SqlClient;

/// <summary>
/// PERF-034/020 live acceptance: the production DirectorView and ActsEditorView
/// in real WPF windows against a disposable SQL Server pilot database. The
/// GmcSmeta.Pilot.E2E "director-acts-live" scenario seeds the data through the
/// product APIs and starts this check on an isolated desktop.
/// </summary>
internal static class DirectorActsLiveChecks
{
    private const string ConnectionVariable = "GMC_DIRECTOR_ACTS_LIVE_CONNECTION";
    private const string ContractVariable = "GMC_DIRECTOR_ACTS_LIVE_CONTRACT";
    private const string KpPositionVariable = "GMC_DIRECTOR_ACTS_LIVE_KP_POSITION";
    private const string DirectorLoading = "Загрузка сводки из SQL Server…";
    private const string KpHeading = "КП — предварительные просчёты";
    private const string ContractsHeading = "Договоры и группы — в работе";
    private const string BusyStatus = "Завершите ввод и сохранение текущей КС-2 перед переключением.";
    private const string ActTitle = "PERF-020 · акты";

    internal static void Run(string outputDirectory)
    {
        var output = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(output);
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable)
            ?? throw new InvalidOperationException("Set " + ConnectionVariable + " to the disposable pilot database.");
        var catalog = new SqlConnectionStringBuilder(connection).InitialCatalog;
        Require(catalog.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase),
            "Live director/acts acceptance requires an isolated GmcSmetaPilot_* database.");
        Require(Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR") is { Length: > 0 },
            "Set GMC_SMETA_STARTUP_TRACE_DIR before the process starts.");
        var uiThread = Environment.CurrentManagedThreadId;
        // An exception that escapes a UI callback must fail the check with its message, not crash the process.
        var crashed = false;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
        {
            crashed = true;
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
        };
        using var sql = new ShipmentLiveSqlCounter(catalog);
        using var heartbeat = new ShipmentLiveSupport.Heartbeat();
        var report = new ShipmentLiveSupport.Report();
        var contract = int.Parse(Environment.GetEnvironmentVariable(ContractVariable)
            ?? throw new InvalidOperationException("Set " + ContractVariable + "."), CultureInfo.InvariantCulture);
        var kpPosition = long.Parse(Environment.GetEnvironmentVariable(KpPositionVariable)
            ?? throw new InvalidOperationException("Set " + KpPositionVariable + "."), CultureInfo.InvariantCulture);
        Director(connection, sql, heartbeat, uiThread, report, output, kpPosition);
        Acts(connection, contract, sql, heartbeat, uiThread, report, output);
        Require(!crashed, "An exception escaped a UI callback.");
        report.Save(Path.Combine(output, "director-acts-live.csv"));
        File.WriteAllLines(Path.Combine(output, "director-acts-live-sql.csv"),
            new[] { "step,read,startedTicks,ms,failed,thread" }.Concat(sql.Taken.Select(s => string.Join(",",
                s.Phase, s.Read, s.Started.ToString(CultureInfo.InvariantCulture),
                s.Ms.ToString("F3", CultureInfo.InvariantCulture), s.Failed, s.Thread))));
        Console.WriteLine("PASS PERF-034: DirectorView loads off the UI thread live; indicator, cancel, error and the latest mode are shown");
        Console.WriteLine("PASS PERF-020: ActsEditorView switches acts live with generation/cancel; editing is locked while loading, an error leaves no old rows, a pending write keeps its act");
        Console.WriteLine("PERF-034/020 evidence: " + output);
    }

    // ------------------------------------------------------------------ director (PERF-034)

    private static void Director(string connection, ShipmentLiveSqlCounter sql, ShipmentLiveSupport.Heartbeat heartbeat,
        int uiThread, ShipmentLiveSupport.Report report, string output, long kpPosition)
    {
        var view = new DirectorView(connection);
        using var host = new ViewHost<DirectorView>(view);
        var grid = Element<DataGrid>(view, "DirectorGrid");
        var status = Element<TextBlock>(view, "LoadStatus");
        var panel = Element<FrameworkElement>(view, "LoadStatusPanel");
        var export = Element<Button>(view, "ExportButton");
        var retry = Element<Button>(view, "RetryButton");
        var heading = Element<TextBlock>(view, "HeadingText");
        var totalCaption = Element<TextBlock>(view, "TileTotalCaption");
        var combo = Element<ComboBox>(view, "ModeCombo");
        using var bindings = new Bindings(grid);
        Require(combo.Items.Count == 2, "PERF-034: expected the contracts and KP modes.");
        var kpIndex = IndexOfTag(combo, "kp");
        var contractsIndex = IndexOfTag(combo, "contracts");
        long[] Displayed() => (grid.ItemsSource as IEnumerable<DirectorPreviewRow>)?.Select(r => r.ObjectId).ToArray() ?? [];
        long[] Reference(string mode)
        {
            sql.Phase = "reference";
            var ids = SqlServerDirector.DirectorRows(connection, mode).Select(r => r.ObjectId).ToArray();
            return ids;
        }

        // 1. First open while SQL is held: indicator, export off, empty grid, free UI thread.
        var marks = ShipmentLiveSupport.ShipmentMarks("director_");
        var open = Held(connection, "dbo.objects", sql, heartbeat, uiThread, "director-open", report,
            () => host.Show(), () => sql.Pending("director-open", "DirectorRows") == 1,
            () =>
            {
                Require(status.Text == DirectorLoading && panel.Visibility == Visibility.Visible && !export.IsEnabled &&
                    grid.ItemsSource is null, "PERF-034: the loading indicator must be shown before SQL answers.");
                Require(heartbeat.MaxStallMs < 300, "PERF-034: the UI must stay responsive while the summary is read; stall " +
                    heartbeat.MaxStallMs.ToString("F0") + " ms.");
                host.Flush();
                ShipmentLiveSupport.Render(view, Path.Combine(output, "director-acts-live-01-director-loading.png"));
            }, () => grid.ItemsSource is not null);
        Require(open.UiThreadCommands == 0 && open.FailedCommands == 0, "PERF-034: the summary must be read off the UI thread.");
        var contractsRows = Reference("contracts");
        Require(contractsRows.Length > 0 && Displayed().SequenceEqual(contractsRows), "PERF-034: rows of the contracts mode.");
        Require(panel.Visibility == Visibility.Collapsed && export.IsEnabled && retry.Visibility == Visibility.Collapsed &&
            heading.Text == ContractsHeading && Element<TextBlock>(view, "TileTotalValue").Text != "—",
            "PERF-034: the loaded summary hides the indicator and allows export.");
        Require(MarkDelta(marks, "director_load_begin") == 1 && MarkDelta(marks, "director_load_end") == 1 &&
            MarkDelta(marks, "director_load_failed") == 0, "PERF-034: one completed load.");

        // 2. A mode switch cancels the read that waits on the server; only the latest mode may publish.
        var bound = bindings.Count;
        var cancelled = Held(connection, "dbo.objects", sql, heartbeat, uiThread, "director-cancel", report,
            () => view.RequestRefresh(), () => sql.Pending("director-cancel", "DirectorRows") == 1,
            () =>
            {
                combo.SelectedIndex = kpIndex;
                Program.PumpUntil(() => sql.Failures("director-cancel") == 1 && sql.Pending("director-cancel", "DirectorRows") == 1,
                    "the cancelled read and the KP read on the server");
                Require(heading.Text == KpHeading && totalCaption.Text == "КП всего, с НДС" && status.Text == DirectorLoading &&
                    !export.IsEnabled, "PERF-034: the latest mode must be shown while its data is still loading.");
            }, () => grid.ItemsSource is not null);
        var kpRows = Reference("kp");
        Require(cancelled.FailedCommands == 1 && bindings.Count == bound + 1 && Displayed().SequenceEqual(kpRows),
            "PERF-034: only the read of the latest mode may publish; cancelled=" + cancelled.FailedCommands +
            ", bound=" + (bindings.Count - bound) + ".");

        // 3. The other mode again: shown at once, read in the background.
        bound = bindings.Count;
        var mode = Held(connection, "dbo.objects", sql, heartbeat, uiThread, "director-mode", report,
            () => combo.SelectedIndex = contractsIndex, () => sql.Pending("director-mode", "DirectorRows") == 1,
            () => Require(heading.Text == ContractsHeading && totalCaption.Text == "Договоры всего, с НДС" &&
                panel.Visibility == Visibility.Visible, "PERF-034: the mode must change before its rows arrive."),
            () => grid.ItemsSource is not null);
        Require(mode.UiThreadCommands == 0 && bindings.Count == bound + 1 && Displayed().SequenceEqual(contractsRows),
            "PERF-034: the contracts mode is read in the background and published once.");

        // 4. Leaving the page cancels the waiting read; returning resumes it.
        bound = bindings.Count;
        var left = Held(connection, "dbo.objects", sql, heartbeat, uiThread, "director-leave", report,
            () => view.RequestRefresh(), () => sql.Pending("director-leave", "DirectorRows") == 1,
            () =>
            {
                host.Leave();
                Program.PumpUntil(() => sql.Failures("director-leave") == 1 && sql.PendingOther("director-leave") == 0,
                    "the read cancelled by leaving the page");
                Require(!view.IsLoaded, "PERF-034: the page is left.");
                host.Enter();
            }, () => view.IsLoaded && grid.ItemsSource is not null);
        Require(left.FailedCommands == 1 && bindings.Count == bound + 1 && Displayed().SequenceEqual(contractsRows),
            "PERF-034: leaving must cancel the read and returning must load the page once.");

        // 5. Returning with a valid snapshot reloads nothing but the revision.
        var items = grid.ItemsSource;
        sql.Phase = "director-return";
        heartbeat.Reset();
        host.Reenter();
        Program.PumpUntil(() => panel.Visibility == Visibility.Collapsed && grid.ItemsSource is not null, "director on return");
        var returned = sql.Measure("director-return", Stopwatch.GetTimestamp(), heartbeat, uiThread);
        report.Add("director-return", "commands", returned.Commands);
        Require(returned.Reads.GetValueOrDefault("DirectorRows") == 0 && ReferenceEquals(items, grid.ItemsSource),
            "PERF-034: a valid snapshot must not be read again on every Loaded; commands=" + returned.Commands + ".");

        // 6. Another client writes: the next return reads the new revision.
        sql.Phase = "second-client";
        var written = Task.Run(() =>
        {
            using var conn = SqlServerDatabase.Open(connection);
            SqlServerDatabase.SaveCell(connection, kpPosition, "price", "250", SqlServerDatabase.Revision(conn));
        });
        Program.PumpUntil(() => written.IsCompleted, "second client write");
        written.GetAwaiter().GetResult();
        sql.Phase = "director-after-write";
        heartbeat.Reset();
        host.Reenter();
        Program.PumpUntil(() => panel.Visibility == Visibility.Collapsed && grid.ItemsSource is not null, "director after the write");
        var afterWrite = sql.Measure("director-after-write", Stopwatch.GetTimestamp(), heartbeat, uiThread);
        report.Add("director-after-write", "commands", afterWrite.Commands);
        Require(afterWrite.Reads.GetValueOrDefault("DirectorRows") == 1 && !ReferenceEquals(items, grid.ItemsSource),
            "PERF-034: a changed revision must be read on return.");

        // 7. An unreachable server: explicit error and retry, nothing to export.
        var failing = new DirectorView(new SqlConnectionStringBuilder(connection) { DataSource = "tcp:127.0.0.1,1" }.ConnectionString);
        using var failingHost = new ViewHost<DirectorView>(failing);
        sql.Phase = "director-error";
        heartbeat.Reset();
        var failingStatus = Element<TextBlock>(failing, "LoadStatus");
        failingHost.Show();
        Program.PumpUntil(() => failingStatus.Text.StartsWith("Не удалось загрузить сводку", StringComparison.Ordinal),
            "director error status");
        var error = sql.Measure("director-error", Stopwatch.GetTimestamp(), heartbeat, uiThread);
        report.Add("director-error", "commands", error.Commands);
        Require(Element<FrameworkElement>(failing, "LoadStatusPanel").Visibility == Visibility.Visible &&
            Element<Button>(failing, "RetryButton").Visibility == Visibility.Visible &&
            !Element<Button>(failing, "ExportButton").IsEnabled && Element<DataGrid>(failing, "DirectorGrid").ItemsSource is null,
            "PERF-034: a failed load must show the error with retry and allow no export.");
        Require(error.Commands == 0, "PERF-034: an unreachable server must produce no command.");
        failingHost.Flush();
        ShipmentLiveSupport.Render(failing, Path.Combine(output, "director-acts-live-06-director-error.png"));
    }

    // ------------------------------------------------------------------ acts editor (PERF-020)

    private static void Acts(string connection, int contract, ShipmentLiveSqlCounter sql,
        ShipmentLiveSupport.Heartbeat heartbeat, int uiThread, ShipmentLiveSupport.Report report, string output)
    {
        var view = new ActsEditorView();
        using var host = new ViewHost<ActsEditorView>(view);
        var grid = Element<DataGrid>(view, "ActGrid");
        var editor = Element<FrameworkElement>(view, "EditorRoot");
        var loading = Element<FrameworkElement>(view, "ActLoadingPanel");
        using var bindings = new Bindings(grid);
        var statuses = new List<string>();
        view.StatusRequested += (_, message) => statuses.Add(message);
        bool Loading() => Get<bool>(view, "_loadingAct");
        long ActId() => Get<long>(view, "_actId");
        int LinesInAct() => grid.Items.OfType<KsRowVm>().Count(r => r.InAct);

        // 1. Binding while SQL is held: the editor is locked and shows the loading state.
        var open = Held(connection, "dbo.act_lines", sql, heartbeat, uiThread, "acts-open", report,
            () => { host.Show(); Program.PumpUntil(() => view.IsLoaded, "acts editor loaded"); view.Bind(connection, contract, ActTitle); },
            () => sql.PendingOther("acts-open") >= 1,
            () =>
            {
                Require(Loading() && !editor.IsEnabled && loading.Visibility == Visibility.Visible,
                    "PERF-020: editing must be locked until the act is fully loaded.");
                Require(heartbeat.MaxStallMs < 300, "PERF-020: the UI must stay responsive while the act is read; stall " +
                    heartbeat.MaxStallMs.ToString("F0") + " ms.");
                host.Flush();
                ShipmentLiveSupport.Render(view, Path.Combine(output, "director-acts-live-02-acts-loading.png"));
            }, () => !Loading());
        var acts = view.ActsSnapshot.ToArray();
        Require(open.UiThreadCommands == 0 && open.FailedCommands == 0 && acts.Length == 3 &&
            new[] { 1, 1, 0 }.SequenceEqual(acts.Select(a => a.Lines)) && acts[0].Signed && !acts[1].Signed,
            "PERF-020: the three seeded acts must be read off the UI thread.");
        Require(editor.IsEnabled && editor.Visibility == Visibility.Visible && loading.Visibility == Visibility.Collapsed &&
            !Get<bool>(view, "_loadFailed"), "PERF-020: the loaded editor is unlocked.");

        // 2. A fast second selection cancels the first read; only the second act may publish.
        var bound = bindings.Count;
        var cancelled = Held(connection, "dbo.act_lines", sql, heartbeat, uiThread, "acts-cancel", report,
            () => view.SelectAct(acts[0].Id),
            () => sql.PendingOther("acts-cancel") >= 1 && Get<long>(view, "_activeReadActId") == acts[0].Id,
            () =>
            {
                view.SelectAct(acts[1].Id);
                Program.PumpUntil(() => sql.Failures("acts-cancel") >= 1 && Get<long>(view, "_activeReadActId") == acts[1].Id,
                    "the cancelled act read");
                Require(!editor.IsEnabled && loading.Visibility == Visibility.Visible,
                    "PERF-020: the editor stays locked between two selections.");
            }, () => !Loading());
        Require(cancelled.FailedCommands >= 1 && bindings.Count == bound + 1 && ActId() == acts[1].Id &&
            LinesInAct() == acts[1].Lines, "PERF-020: only the last requested act may be shown; cancelled=" +
            cancelled.FailedCommands + ", bound=" + (bindings.Count - bound) + ", shown=" + ActId() + ".");

        // 3. Sequential switches: every requested act is shown as loaded.
        var walls = new List<double>();
        var stalls = new List<double>();
        sql.Phase = "acts-switch";
        for (var round = 0; round < 4; round++)
            foreach (var act in acts)
            {
                heartbeat.Reset();
                var started = Stopwatch.GetTimestamp();
                view.SelectAct(act.Id);
                Program.PumpUntil(() => !Loading() && ActId() == act.Id, "switching to act " + act.Number);
                Program.PumpUntil(() => heartbeat.Ticks >= 5, "UI heartbeat after the switch");
                walls.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                stalls.Add(heartbeat.MaxStallMs);
                Require(LinesInAct() == act.Lines && editor.IsEnabled, "PERF-020: act " + act.Number + " must be shown as loaded.");
            }
        var switchStep = sql.Measure("acts-switch", Stopwatch.GetTimestamp(), heartbeat, uiThread);
        report.Add("acts-switch", "commands-per-switch", (double)switchStep.Commands / walls.Count);
        report.Add("acts-switch", "ui-thread-commands", switchStep.UiThreadCommands);
        Latencies(report, "acts-switch", walls, stalls);

        // 4. A burst of selections without pumping: only the last one is shown.
        // Most cancelled reads stop before they send a command, so the read generation counts them.
        bound = bindings.Count;
        var generationBefore = Get<long>(view, "_actLoadGeneration");
        sql.Phase = "acts-burst";
        heartbeat.Reset();
        var last = acts[^1].Id;
        for (var i = 0; i < 21; i++)
        {
            last = acts[i % acts.Length].Id;
            view.SelectAct(last);
        }
        Program.PumpUntil(() => !Loading() && ActId() == last, "the burst settling");
        Program.PumpUntil(() => heartbeat.Ticks >= 30, "UI heartbeat after the burst");
        var burst = sql.Measure("acts-burst", Stopwatch.GetTimestamp(), heartbeat, uiThread);
        report.Add("acts-burst", "ui-stall-ms", burst.UiStallMs);
        report.Add("acts-burst", "commands", burst.Commands);
        Require(bindings.Count == bound + 1 && Get<long>(view, "_actLoadGeneration") - generationBefore == 21 &&
            burst.UiThreadCommands == 0, "PERF-020: a burst of 21 selections must start 21 reads and publish once; bound=" +
            (bindings.Count - bound) + ", reads=" + (Get<long>(view, "_actLoadGeneration") - generationBefore) + ".");

        // 5. A read error never leaves the old rows under the new ID; retry loads again.
        host.Reenter();
        view.SelectAct(acts[1].Id);
        Program.PumpUntil(() => !Loading() && ActId() == acts[1].Id, "act 2 before the error");
        host.Flush();
        Require(LinesInAct() == 1, "PERF-020: an act with rows is shown before the failing selection.");
        sql.Phase = "acts-error";
        heartbeat.Reset();
        var missing = acts.Max(a => a.Id) + 1000;
        Require(view.TryStartOverviewActLoad(connection, contract, ActTitle, missing, out var failedLoad),
            "PERF-020: the failing selection must start.");
        Program.PumpUntil(() => Get<bool>(view, "_loadFailed"), "the failed act read");
        failedLoad.GetAwaiter().GetResult();
        var failed = sql.Measure("acts-error", Stopwatch.GetTimestamp(), heartbeat, uiThread);
        report.Add("acts-error", "commands", failed.Commands);
        Require(grid.ItemsSource is null && editor.Visibility == Visibility.Collapsed &&
            Element<FrameworkElement>(view, "EmptyPanel").Visibility == Visibility.Visible &&
            Element<TextBlock>(view, "EmptyTitle").Text == "Не удалось открыть КС-2" &&
            Element<TextBlock>(view, "EmptyDescription").Text.Contains("недоступна", StringComparison.Ordinal) &&
            Element<Button>(view, "RetryActButton").Visibility == Visibility.Visible && ActId() == missing && LinesInAct() == 0,
            "PERF-020: old rows must not stay under an act that failed to load.");
        Require(failed.UiThreadCommands == 0, "PERF-020: the failed read ran off the UI thread.");
        host.Flush();
        ShipmentLiveSupport.Render(view, Path.Combine(output, "director-acts-live-03-acts-error.png"));
        // Retry asks for the requested act again; for a missing act that is the same error.
        sql.Phase = "acts-retry";
        var retried = Get<long>(view, "_actLoadGeneration") + 1;
        Element<Button>(view, "RetryActButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.PumpUntil(() => !Loading() && Get<long>(view, "_actLoadGeneration") == retried, "the retried act read");
        Require(Get<bool>(view, "_loadFailed") && grid.ItemsSource is null && LinesInAct() == 0,
            "PERF-020: retrying a missing act must keep the error and show no rows.");
        // Selecting an existing act recovers the editor.
        view.SelectAct(acts[0].Id);
        Program.PumpUntil(() => !Get<bool>(view, "_loadFailed") && !Loading() && ActId() == acts[0].Id, "the recovery act read");
        Require(editor.Visibility == Visibility.Visible && editor.IsEnabled && LinesInAct() == acts[0].Lines,
            "PERF-020: selecting an existing act must recover the editor.");
        host.Reenter();
        view.SelectAct(acts[1].Id);
        Program.PumpUntil(() => !Loading() && ActId() == acts[1].Id, "act 2 before the write");

        // 6. A selection during a pending write is refused: the write keeps its act.
        var statusesBefore = statuses.Count;
        var secondLine = grid.Items.OfType<KsRowVm>().Single(r => r.InAct && !r.IsSection).PositionId;
        var save = typeof(ActsEditorView).GetMethod("SaveQtyAsync", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("ActsEditorView.SaveQtyAsync was renamed.");
        Task pendingWrite = Task.CompletedTask;
        var generation = Get<long>(view, "_actLoadGeneration");
        var write = Held(connection, "dbo.act_lines", sql, heartbeat, uiThread, "acts-write", report,
            () => pendingWrite = (Task)save.Invoke(view, [secondLine, 6m, "", 0, false, null, null])!,
            () => Get<int>(view, "_pendingActWrites") == 1 && sql.PendingOther("acts-write") >= 1,
            () =>
            {
                view.SelectAct(acts[0].Id);
                Require(Get<int>(view, "_pendingActWrites") == 1 && Get<long>(view, "_activeReadActId") == acts[1].Id &&
                    Get<long>(view, "_actLoadGeneration") == generation && !Loading() && statuses.Count == statusesBefore + 1 &&
                    statuses[^1] == BusyStatus, "PERF-020: a selection must not redirect a pending write to another act.");
            }, () => Get<int>(view, "_pendingActWrites") == 0);
        pendingWrite.GetAwaiter().GetResult();
        Require(write.UiThreadCommands == 0 && LinesInAct() == 1 && ActId() == acts[1].Id,
            "PERF-020: the pending write must finish on its own act.");
        sql.Phase = "reference";
        decimal stored;
        using (var conn = SqlServerDatabase.Open(connection))
        using (var cmd = new SqlCommand("SELECT CAST(qty AS decimal(18,2)) FROM dbo.act_lines WHERE act_id=@act AND position_id=@pos", conn))
        {
            cmd.Parameters.Add("@act", SqlDbType.BigInt).Value = acts[1].Id;
            cmd.Parameters.Add("@pos", SqlDbType.BigInt).Value = secondLine;
            stored = Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        Require(stored == 6m, "PERF-020: the saved quantity must be 6 on act 2; stored=" + stored + ".");
        view.SelectAct(acts[0].Id);
        Program.PumpUntil(() => !Loading() && ActId() == acts[0].Id, "switching after the write");
        Require(LinesInAct() == 1, "PERF-020: act 1 keeps its single line.");
    }

    /// <summary>
    /// Holds an exclusive lock, starts a load, waits until its read waits on the
    /// server, inspects the UI, releases the lock and measures the whole step.
    /// </summary>
    private static ShipmentLiveSupport.Step Held(string connection, string table, ShipmentLiveSqlCounter sql,
        ShipmentLiveSupport.Heartbeat heartbeat, int uiThread, string phase, ShipmentLiveSupport.Report report,
        Action start, Func<bool> reached, Action whileWaiting, Func<bool> settled)
    {
        using var delay = new ShipmentLiveSupport.SqlDelay(connection, table);
        delay.WaitAcquired();
        sql.Phase = phase;
        heartbeat.Reset();
        var started = Stopwatch.GetTimestamp();
        start();
        Program.PumpUntil(reached, "the read reaching the server in '" + phase + "'");
        Program.PumpUntil(() => heartbeat.Ticks >= 5, "UI heartbeat while SQL waits in '" + phase + "'");
        whileWaiting();
        var waiting = heartbeat.MaxStallMs;
        var held = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        delay.Release();
        Program.PumpUntil(settled, "settling '" + phase + "'");
        Program.PumpUntil(() => heartbeat.Ticks >= 30, "UI heartbeat after '" + phase + "'");
        var step = sql.Measure(phase, started, heartbeat, uiThread);
        report.Add(phase, "sql-held-ms", held);
        report.Add(phase, "ui-stall-while-sql-waits-ms", waiting);
        report.Add(phase, "wall-ms", step.WallMs);
        report.Add(phase, "ui-stall-ms", step.UiStallMs);
        report.Add(phase, "commands", step.Commands);
        return step;
    }

    private static void Latencies(ShipmentLiveSupport.Report report, string step, List<double> walls, List<double> stalls)
    {
        var wall = ShipmentLiveSupport.Percentiles(walls);
        var stall = ShipmentLiveSupport.Percentiles(stalls);
        report.Add(step, "wall-p50-ms", wall.P50);
        report.Add(step, "wall-p95-ms", wall.P95);
        report.Add(step, "wall-p99-ms", wall.P99);
        report.Add(step, "ui-stall-p50-ms", stall.P50);
        report.Add(step, "ui-stall-p95-ms", stall.P95);
        report.Add(step, "ui-stall-p99-ms", stall.P99);
    }

    private static int MarkDelta(Dictionary<string, int> before, string phase) =>
        ShipmentLiveSupport.Delta(before, ShipmentLiveSupport.ShipmentMarks("director_"), phase);

    private static int IndexOfTag(ComboBox combo, string tag) =>
        Enumerable.Range(0, combo.Items.Count).Single(i => (combo.Items[i] as ComboBoxItem)?.Tag?.ToString() == tag);

    private static T Element<T>(FrameworkElement root, string name) where T : class =>
        root.FindName(name) as T ?? throw new InvalidOperationException(root.GetType().Name + "." + name + " was not found.");

    private static T Get<T>(object target, string field) =>
        (T)(target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(target.GetType().Name + "." + field + " was renamed.")).GetValue(target)!;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>Counts how often rows were bound to a grid (null assignments excluded).</summary>
    private sealed class Bindings : IDisposable
    {
        private readonly ItemsControl _grid;
        private readonly DependencyPropertyDescriptor _descriptor;
        internal int Count { get; private set; }
        internal Bindings(ItemsControl grid)
        {
            _grid = grid;
            _descriptor = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, grid.GetType());
            _descriptor.AddValueChanged(grid, Changed);
        }
        private void Changed(object? sender, EventArgs e)
        {
            if (_grid.ItemsSource is not null) Count++;
        }
        public void Dispose() => _descriptor.RemoveValueChanged(_grid, Changed);
    }

    /// <summary>A production view in a real window on the isolated desktop.</summary>
    private sealed class ViewHost<T> : IDisposable where T : UserControl
    {
        private readonly Border _border = new() { Background = Brushes.White };
        internal ViewHost(T view) => View = view;
        internal T View { get; }
        internal Window? Window { get; private set; }
        internal void Show()
        {
            _border.Child = View;
            Window = new Window
            {
                Width = 1366, Height = 820, ShowInTaskbar = false, ShowActivated = false,
                WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0, Top = 0, Background = Brushes.White, Content = _border,
            };
            Window.Show();
            Program.PumpUntil(() => View.IsLoaded, "the view loaded");
        }
        /// <summary>Unloaded: the page is left.</summary>
        internal void Leave()
        {
            _border.Child = null;
            Program.PumpUntil(() => !View.IsLoaded, "the view unloaded");
        }
        /// <summary>Loaded again: the page is entered.</summary>
        internal void Enter()
        {
            _border.Child = View;
            Program.PumpUntil(() => View.IsLoaded, "the view loaded again");
        }
        internal void Reenter()
        {
            Leave();
            Enter();
        }
        internal void Flush()
        {
            Window!.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Window.UpdateLayout();
            Window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        public void Dispose()
        {
            _border.Child = null;
            Window?.Close();
        }
    }
}
