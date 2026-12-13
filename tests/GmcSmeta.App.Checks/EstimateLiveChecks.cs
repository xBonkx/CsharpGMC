using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>
/// PERF-009/040 live acceptance: the production MainWindow opens an estimate
/// from its cache and the estimate search runs on real rows, both against a
/// disposable SQL Server pilot database. The GmcSmeta.Pilot.E2E
/// "estimate-live" scenario seeds the data and starts this check on an
/// isolated desktop.
/// </summary>
internal static class EstimateLiveChecks
{
    private const string ConnectionVariable = "GMC_ESTIMATE_LIVE_CONNECTION";
    private const string ContractVariable = "GMC_ESTIMATE_LIVE_CONTRACT";
    private const string Validating = "проверка актуальности данных…";
    private const string FailedTitle = "Не удалось проверить актуальность сметы.";
    private const string FailedStatus = "Смета не проверена · редактирование недоступно";
    // The search matches words in every field (quantity, prices), so the digits
    // below occur in the names only. "Материал" alone also matches the section "Материалы".
    private const string Letters = "Материал";
    private static readonly string[] Digits = { "25", "250", "2500" };
    private const int SectionRows = 1;

    internal static void Run(string outputDirectory)
    {
        var output = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(output);
        var connection = Environment.GetEnvironmentVariable(ConnectionVariable)
            ?? throw new InvalidOperationException("Set " + ConnectionVariable + " to the disposable pilot database.");
        var catalog = new SqlConnectionStringBuilder(connection).InitialCatalog;
        Require(catalog.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase),
            "Live estimate acceptance requires an isolated GmcSmetaPilot_* database.");
        Require(Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR") is { Length: > 0 },
            "Set GMC_SMETA_STARTUP_TRACE_DIR before the process starts.");
        var contract = int.Parse(Environment.GetEnvironmentVariable(ContractVariable)
            ?? throw new InvalidOperationException("Set " + ContractVariable + "."), CultureInfo.InvariantCulture);
        var uiThread = Environment.CurrentManagedThreadId;
        var crashed = false;
        // An exception that escapes a UI callback must fail the check with its message, not crash the process.
        System.Windows.Threading.Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
        {
            crashed = true;
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
        };
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", connection);
        using var sql = new ShipmentLiveSqlCounter(catalog);
        using var heartbeat = new ShipmentLiveSupport.Heartbeat();
        var report = new ShipmentLiveSupport.Report();

        var window = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.InitializeWorkspaceNavigation();
            window.Show();
            var startup = window.InitializeWorkspaceAsync(offerRetry: false);
            Program.PumpUntil(() => startup.IsCompleted, "initialize the estimate workspace");
            Require(startup.GetAwaiter().GetResult(), "Workspace initialization");
            var host = (ContentControl)window.FindName("PageHost");
            var status = (TextBlock)window.FindName("StatusText");
            string Revision()
            {
                sql.Phase = "reference";
                using var conn = SqlServerDatabase.Open(connection);
                return SqlServerDatabase.Revision(conn);
            }
            var _revision = Revision();
            bool Ready() => host.Content is EstimateView view && view.IsLoaded && view.IsEnabled &&
                view.CanReuseCacheRevision(_revision) && Grid(view).Items.Count > 0;
            var names = Rows(connection, contract);
            Require(names.Length == 2500, "PERF-040: 2500 named rows expected.");

            // 1. First open: an authoritative load.
            sql.Phase = "estimate-open";
            heartbeat.Reset();
            var started = Stopwatch.GetTimestamp();
            window.RetentionOpen(contract);
            Program.PumpUntil(() => Ready() || !ReferenceEquals(host.Content, null) && host.Content is not EstimateView,
                "the first estimate open");
            Require(Ready(), "PERF-009: the estimate must open from SQL.");
            Report(sql, heartbeat, uiThread, report, "estimate-open", started);
            var loaded = (EstimateView)host.Content;
            Require(Grid(loaded).Items.Count == names.Length + SectionRows, "PERF-040: the seeded estimate must have 2500 rows; shown " + Grid(loaded).Items.Count + ".");

            // 2. Reopen from the cache while SQL is held: rows at once, commands locked, the label shown.
            var marks = ShipmentLiveSupport.ShipmentMarks("estimate_cache_validation");
            var cachedStep = Held(connection, sql, heartbeat, uiThread, "estimate-cache", report,
                () => { window.RetentionClose(); Program.PumpUntil(() => host.Content is null, "the detached page"); window.RetentionOpen(contract); },
                () => status.Text.EndsWith(Validating, StringComparison.Ordinal) && Waiting(sql, "estimate-cache"),
                () =>
                {
                    Require(ReferenceEquals(host.Content, loaded) && !loaded.IsEnabled && Grid(loaded).Items.Count == names.Length + SectionRows &&
                        status.Text.EndsWith(Validating, StringComparison.Ordinal),
                        "PERF-009: the cache must be shown read-only with the validation label; status='" + status.Text + "'.");
                    Require(heartbeat.MaxStallMs < 300, "PERF-009: the UI must stay responsive during the validation; stall " +
                        heartbeat.MaxStallMs.ToString("F0") + " ms.");
                    Flush(window);
                    ShipmentLiveSupport.Render((FrameworkElement)window.Content, Path.Combine(output, "estimate-live-01-cache-validation.png"));
                },
                () => loaded.IsEnabled);
            Require(cachedStep.Reads.Keys.All(k => k is "OpenValidate" or "Revision"),
                "PERF-009: a cache hit must read the revision only; reads=" + string.Join(",", cachedStep.Reads.Keys) + ".");
            Require(ReferenceEquals(host.Content, loaded) && loaded.IsEnabled && cachedStep.UiThreadCommands == 0,
                "PERF-009: the validated cache must be unlocked.");
            Require(ShipmentLiveSupport.Delta(marks, ShipmentLiveSupport.ShipmentMarks("estimate_cache_validation"), "estimate_cache_validation_begin") == 1 &&
                ShipmentLiveSupport.Delta(marks, ShipmentLiveSupport.ShipmentMarks("estimate_cache_validation"), "estimate_cache_validation_end") == 1,
                "PERF-009: one completed validation.");

            // 3. The validation connection is killed on the server: explicit error, then the retry succeeds.
            marks = ShipmentLiveSupport.ShipmentMarks("estimate_cache_validation");
            var blocked = new MetaLock(connection);
            try
            {
                sql.Phase = "estimate-error";
                heartbeat.Reset();
                window.RetentionClose();
                Program.PumpUntil(() => host.Content is null, "the detached page before the error");
                window.RetentionOpen(contract);
                Program.PumpUntil(() => Waiting(sql, "estimate-error"), "the validation waiting on the server");
                Require(ReferenceEquals(host.Content, loaded) && !loaded.IsEnabled && status.Text.EndsWith(Validating, StringComparison.Ordinal),
                    "PERF-009: the cache is shown read-only while the validation waits.");
                blocked.KillBlocked();
                Program.PumpUntil(() => host.Content is StackPanel, "the validation error");
                var failed = sql.Measure("estimate-error", Stopwatch.GetTimestamp(), heartbeat, uiThread);
                Require(status.Text == FailedStatus && Find<TextBlock>((StackPanel)host.Content).Any(t => t.Text.StartsWith(FailedTitle, StringComparison.Ordinal)) &&
                    Find<Button>((StackPanel)host.Content).Any(b => Equals(b.Content, "Повторить загрузку")) && !loaded.IsEnabled,
                    "PERF-009: a failed validation must show the error with retry and keep the cache locked.");
                Require(ShipmentLiveSupport.Delta(marks, ShipmentLiveSupport.ShipmentMarks("estimate_cache_validation"), "estimate_cache_validation_failed") == 1,
                    "PERF-009: one failed validation.");
                Flush(window);
                ShipmentLiveSupport.Render((FrameworkElement)window.Content, Path.Combine(output, "estimate-live-02-validation-error.png"));
            }
            finally { blocked.Dispose(); }
            {
                sql.Phase = "estimate-retry";
                heartbeat.Reset();
                Find<Button>((StackPanel)host.Content).Single(b => Equals(b.Content, "Повторить загрузку")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Program.PumpUntil(Ready, "the retried validation");
                Require(ReferenceEquals(host.Content, loaded) && loaded.IsEnabled,
                    "PERF-009: retry must validate and unlock the same cached estimate.");
                
            }

            // 4. Another client writes: the cache is shown, then replaced by a new authoritative load.
            sql.Phase = "second-client";
            var written = Task.Run(() =>
            {
                using var conn = SqlServerDatabase.Open(connection);
                SqlServerDatabase.SaveCell(connection, names[0].id, "price", "777", SqlServerDatabase.Revision(conn));
            });
            Program.PumpUntil(() => written.IsCompleted, "second client write");
            written.GetAwaiter().GetResult();
            _revision = Revision();
            window.RetentionClose();
            Program.PumpUntil(() => host.Content is null, "the detached page after the write");
            sql.Phase = "estimate-stale";
            heartbeat.Reset();
            window.RetentionOpen(contract);
            Program.PumpUntil(() => ReferenceEquals(host.Content, loaded) && !loaded.IsEnabled, "the stale cache shown read-only");
            Program.PumpUntil(Ready, "the authoritative reload");
            Program.PumpUntil(() => heartbeat.Ticks >= 30, "UI heartbeat after the stale reload");
            var stale = sql.Measure("estimate-stale", Stopwatch.GetTimestamp(), heartbeat, uiThread);
            Report2(report, "estimate-stale", stale);
            var fresh = host.Content as EstimateView;
            Require(fresh is not null && !ReferenceEquals(fresh, loaded) && !loaded.IsEnabled,
                "PERF-009: a stale cache must be replaced; the old grid must never be unlocked.");
            Require(Grid(fresh!).Items.Count == names.Length + SectionRows && stale.UiThreadCommands == 0, "PERF-009: the reloaded estimate must have its 2500 rows.");

            // 5. Search on 2500 rows: every prefix shows exactly the matching rows without SQL.
            sql.Phase = "search-start";
            {
                var grid = Grid(fresh!);
                var box = (TextBox)fresh!.FindName("EstimateSearch");
                using var bindings = new ShipmentLiveSupport.PublishCounter(grid);
                var walls = new List<double>();
                var stalls = new List<double>();
                // The grid always shows the section header above the matching rows.
                // Every keystroke of the letters, then three whole queries.
                var typed = Enumerable.Range(1, Letters.Length).Select(n => Letters[..n])
                    .Concat(Digits.Select(d => Letters + " " + d)).ToArray();
                int Expected(string text)
                {
                    var space = text.IndexOf(' ');
                    var word = space < 0 ? "" : text[(space + 1)..];
                    return SectionRows + (word == "" ? names.Length
                        : names.Count(n => n.name.Contains(word, StringComparison.OrdinalIgnoreCase)));
                }
                for (var pass = 0; pass < 2; pass++)
                {
                    Clear(box, grid, names.Length + SectionRows);
                    foreach (var text in typed)
                    {
                        sql.Phase = "search-typed";
                        heartbeat.Reset();
                        var from = Stopwatch.GetTimestamp();
                        box.Text = text;
                        Program.PumpUntil(() => grid.Items.Count == Expected(text), "search '" + text + "' (" + Expected(text) + " rows; shown " + grid.Items.Count + ")");
                        Program.PumpUntil(() => heartbeat.Ticks >= 5, "UI heartbeat after the keystroke");
                        walls.Add(Stopwatch.GetElapsedTime(from).TotalMilliseconds);
                        stalls.Add(heartbeat.MaxStallMs);
                    }
                }
                Latencies(report, "search-typed", walls, stalls);
                // Eleven keystrokes without pumping end in the final result without rebinding the grid.
                Clear(box, grid, names.Length + SectionRows);
                var bound = bindings.Count;
                var items = grid.ItemsSource;
                sql.Phase = "search-burst";
                heartbeat.Reset();
                foreach (var text in typed) box.Text = text;
                Program.PumpUntil(() => grid.Items.Count == Expected(typed[^1]), "the debounced search");
                Program.PumpUntil(() => heartbeat.Ticks >= 30, "UI heartbeat after the burst");
                var burst = sql.Measure("search-burst", Stopwatch.GetTimestamp(), heartbeat, uiThread);
                report.Add("search-burst", "ui-stall-ms", burst.UiStallMs);
                report.Add("search-burst", "grid-rebinds", bindings.Count - bound);
                // The filtered view is updated in place: a keystroke burst does not rebind the grid.
                Require(bindings.Count == bound && ReferenceEquals(items, grid.ItemsSource),
                    "PERF-040: a keystroke burst must not rebind the grid; rebinds=" + (bindings.Count - bound) + ".");
                Clear(box, grid, names.Length + SectionRows);
                Require(sql.Take("search-typed").Length == 0 && burst.Commands == 0,
                    "PERF-040: search must not read SQL.");
                ShipmentLiveSupport.Render((FrameworkElement)window.Content, Path.Combine(output, "estimate-live-03-search.png"));
            }
            window.RetentionClose();
            Program.PumpUntil(() => host.Content is null, "the final detach");
        }
        finally { window.Close(); }
        Require(!crashed, "An exception escaped a UI callback.");
        report.Save(Path.Combine(output, "estimate-live.csv"));
        File.WriteAllLines(Path.Combine(output, "estimate-live-sql.csv"),
            new[] { "step,read,startedTicks,ms,failed,thread" }.Concat(sql.Taken.Select(s => string.Join(",",
                s.Phase, s.Read, s.Started.ToString(CultureInfo.InvariantCulture),
                s.Ms.ToString("F3", CultureInfo.InvariantCulture), s.Failed, s.Thread))));
        Console.WriteLine("PASS PERF-009: MainWindow opens a cached estimate live: read-only rows with the validation label, revision read in the background, error with retry, stale cache replaced");
        Console.WriteLine("PASS PERF-040: the estimate search on 2500 live rows shows exactly the matches, a keystroke burst does not rebind the grid, and it reads no SQL");
        Console.WriteLine("PERF-009/040 evidence: " + output);
    }

    // dbo.meta is locked, so the guarded open (schema check) is the first command that waits.
    private static bool Waiting(ShipmentLiveSqlCounter sql, string phase) =>
        sql.Pending(phase, "OpenValidate") + sql.Pending(phase, "Revision") >= 1;

    /// <summary>Holds dbo.meta, so every revision read of the application waits on the server.</summary>
    private sealed class MetaLock : IDisposable
    {
        private readonly SqlConnection _connection;
        private readonly SqlTransaction _transaction;
        private ManualResetEventSlim _released = new();
        internal MetaLock(string connection)
        {
            _connection = new SqlConnection(connection);
            _connection.Open();
            _transaction = _connection.BeginTransaction();
            using var cmd = new SqlCommand("SELECT TOP(1) 1 FROM dbo.meta WITH (TABLOCKX, HOLDLOCK)", _connection, _transaction);
            cmd.ExecuteScalar();
        }
        /// <summary>Kills the first session that waits for this lock: a lost connection for the application.</summary>
        internal void KillBlocked()
        {
            int session;
            using (var probe = new SqlConnection(_connection.ConnectionString))
            {
                probe.Open();
                using var cmd = new SqlCommand(
                    "SELECT TOP(1) session_id FROM sys.dm_exec_requests WHERE blocking_session_id=@holder ORDER BY session_id", probe);
                cmd.Parameters.Add("@holder", SqlDbType.Int).Value = _connection.ServerProcessId;
                session = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            // Null becomes 0: nothing waited for the lock.
            Require(session > 0, "No session waited for the revision lock.");
            // A plain connection: the lock holder is inside its own transaction.
            using var killer = new SqlConnection(_connection.ConnectionString);
            killer.Open();
            using var kill = new SqlCommand("KILL " + session.ToString(CultureInfo.InvariantCulture), killer);
            kill.ExecuteNonQuery();
        }
        public void Dispose()
        {
            _released.Set();
            _transaction.Rollback();
            _connection.Dispose();
            _released.Dispose();
        }
    }

    private static ShipmentLiveSupport.Step Held(string connection, ShipmentLiveSqlCounter sql,
        ShipmentLiveSupport.Heartbeat heartbeat, int uiThread, string phase, ShipmentLiveSupport.Report report,
        Action start, Func<bool> reached, Action whileWaiting, Func<bool> settled)
    {
        using var delay = new ShipmentLiveSupport.SqlDelay(connection, "dbo.meta");
        delay.WaitAcquired();
        sql.Phase = phase;
        heartbeat.Reset();
        var started = Stopwatch.GetTimestamp();
        start();
        Program.PumpUntil(reached, "the revision read reaching the server in '" + phase + "'");
        Program.PumpUntil(() => heartbeat.Ticks >= 5, "UI heartbeat while SQL waits in '" + phase + "'");
        whileWaiting();
        var waiting = heartbeat.MaxStallMs;
        delay.Release();
        Program.PumpUntil(settled, "settling '" + phase + "'");
        Program.PumpUntil(() => heartbeat.Ticks >= 30, "UI heartbeat after '" + phase + "'");
        var step = sql.Measure(phase, started, heartbeat, uiThread);
        report.Add(phase, "ui-stall-while-sql-waits-ms", waiting);
        report.Add(phase, "ui-stall-ms", step.UiStallMs);
        report.Add(phase, "wall-ms", step.WallMs);
        report.Add(phase, "commands", step.Commands);
        return step;
    }

    private static void Report(ShipmentLiveSqlCounter sql, ShipmentLiveSupport.Heartbeat heartbeat, int uiThread,
        ShipmentLiveSupport.Report report, string phase, long started)
    {
        Program.PumpUntil(() => heartbeat.Ticks >= 30, "UI heartbeat after '" + phase + "'");
        var step = sql.Measure(phase, started, heartbeat, uiThread);
        report.Add(phase, "wall-ms", step.WallMs);
        report.Add(phase, "ui-stall-ms", step.UiStallMs);
        report.Add(phase, "commands", step.Commands);
    }

    private static void Report2(ShipmentLiveSupport.Report report, string phase, ShipmentLiveSupport.Step step)
    {
        report.Add(phase, "wall-ms", step.WallMs);
        report.Add(phase, "ui-stall-ms", step.UiStallMs);
        report.Add(phase, "commands", step.Commands);
    }

    private static void Latencies(ShipmentLiveSupport.Report report, string step, List<double> walls, List<double> stalls)
    {
        var wall = ShipmentLiveSupport.Percentiles(walls);
        var stall = ShipmentLiveSupport.Percentiles(stalls);
        report.Add(step, "wall-p50-ms", wall.P50);
        report.Add(step, "wall-p95-ms", wall.P95);
        report.Add(step, "ui-stall-p50-ms", stall.P50);
        report.Add(step, "ui-stall-p95-ms", stall.P95);
    }

    private static string Status(ShipmentLiveSupport.Step step) => step.Name;

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    private static DataGrid Grid(DependencyObject view) =>
        ((FrameworkElement)view).FindName("EstimateGrid") as DataGrid
        ?? throw new InvalidOperationException("EstimateView.EstimateGrid was not found.");

    private static void Clear(TextBox box, DataGrid grid, int rows)
    {
        box.Clear();
        Program.PumpUntil(() => grid.Items.Count == rows, "the cleared search");
    }

    private static (long id, string name)[] Rows(string connection, int contract)
    {
        var rows = new List<(long, string)>();
        using var conn = SqlServerDatabase.Open(connection);
        using var cmd = new SqlCommand(
            "SELECT p.id,p.name FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id " +
            "WHERE s.contract_id=@id AND p.parent_id IS NULL ORDER BY p.id", conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            rows.Add((Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture), reader.GetString(1)));
        return rows.ToArray();
    }

    private static void Flush(Window window)
    {
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
