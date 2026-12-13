using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

internal static partial class Probe
{
    static int StartupProbe(Assembly checks, bool firstMaterials = false, string costTab = "materials", bool admission = false, bool background = false)
    {
        void Require(bool ok, string text) { if (!ok) throw new Exception(text); Console.WriteLine("PASS: " + text); }
        void Pump(Func<bool> done, string text)
        {
            var elapsed = Stopwatch.StartNew();
            while (!done())
            {
                if (elapsed.Elapsed.TotalSeconds > 45) throw new TimeoutException(text);
                var frame = new DispatcherFrame();
                var tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
                tick.Tick += (_, _) => { tick.Stop(); frame.Continue = false; };
                tick.Start(); Dispatcher.PushFrame(frame);
            }
        }
        object? Call(object target, string name, params object?[] values) => target.GetType().GetMethods(All)
            .Single(m => m.Name == name && m.GetParameters().Length == values.Length).Invoke(target, values);
        var cs = Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_CONNECTION") ?? throw new Exception("Owned fixture required");
        var nonce = Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_NONCE") ?? "";
        var sql = Assembly.Load("Microsoft.Data.SqlClient");
        using var connection = (System.Data.IDbConnection)Activator.CreateInstance(sql.GetType("Microsoft.Data.SqlClient.SqlConnection")!, cs)!;
        connection.Open();
        using (var guard = PairCommand(connection,
            "SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME"))
        {
            PairAdd(guard, "@token", nonce);
            Require(nonce.Length == 32 && connection.Database == "GmcSmetaPilot_E2E_" + nonce[..12] &&
                Convert.ToInt32(guard.ExecuteScalar()) == 1, "STARTUP fixture ownership");
        }
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", cs);
        var gcPauseBefore = GC.GetTotalPauseDuration().TotalMilliseconds;
        var allocatedBefore = GC.GetTotalAllocatedBytes(false);
        var gcBefore = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
        var totalStartedTimestamp = Stopwatch.GetTimestamp();
        var total = Stopwatch.StartNew();
        var app = (Application)checks.GetType("Program")!.GetMethod("CreateApplication", All)!.Invoke(null, null)!;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var resourcesMs = total.Elapsed.TotalMilliseconds;
        var product = AssemblyLoadContext.Default.Assemblies.Single(a => a.GetName().Name == "GMC-Smeta-Next");
        var core = AssemblyLoadContext.Default.Assemblies.Single(a => a.GetName().Name == "GmcSmeta.Core");
        var windowType = product.GetType("GmcSmeta.App.MainWindow")!;
        // All persisted UI state belongs to this lab fixture/profile, not the user's settings.
        var labRoot = new DirectoryInfo(AppContext.BaseDirectory);
        while (labRoot is not null && !File.Exists(Path.Combine(labRoot.FullName, "Run-Background.ps1"))) labRoot = labRoot.Parent;
        var settings = Path.Combine(labRoot!.FullName, "Results", "GLM", firstMaterials ? "Step7" : "Step6", "startup-profiles", nonce);
        var resultOverride = Environment.GetEnvironmentVariable("GMC_F61_PROBE_RESULT_DIR");
        if (!string.IsNullOrWhiteSpace(resultOverride))
        {
            var full = Path.GetFullPath(resultOverride);
            if (!full.StartsWith(labRoot.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new Exception("Probe results must be in lab");
            settings = Path.Combine(full, "profile");
        }
        else settings = Path.Combine(settings, DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ")+"-"+Environment.ProcessId);
        Directory.CreateDirectory(settings);
        if (firstMaterials)
            product.GetType("GmcSmeta.App.EstimateUiSettings")!.GetProperty("CheckProfileDirectory", All)!.SetValue(null, settings);
        var phase = "startup";
        using var providerTrace = firstMaterials ? (IDisposable)Activator.CreateInstance(
            checks.GetType("F61NetworkSqlTrace")!, All, null,
            new object[] { connection.Database, new Func<string>(() => Volatile.Read(ref phase)) }, null)! : null;
        Window CreateWindow()
        {
            var window = (Window)Activator.CreateInstance(windowType)!;
            windowType.GetField("_navigationSettings", All)!.SetValue(window,
                Activator.CreateInstance(core.GetType("GmcSmeta.Core.WpfSettingsStore")!, Path.Combine(settings, Guid.NewGuid()+".json")));
            window.WindowState = WindowState.Normal; window.ShowActivated = false; window.ShowInTaskbar = false;
            window.Width = 1200; window.Height = 800;
            return window;
        }
        var last = Stopwatch.GetTimestamp(); double gapMs = 0;
        var pulses = new List<object>();
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) => {
            var now = Stopwatch.GetTimestamp(); var gap = Stopwatch.GetElapsedTime(last, now).TotalMilliseconds;
            gapMs = Math.Max(gapMs, gap);
            if (firstMaterials) pulses.Add(new { Phase=phase, StartedTimestamp=last, FinishedTimestamp=now, GapMs=gap });
            last = now;
        };
        timer.Start();
        var ctor = Stopwatch.StartNew(); var host = CreateWindow(); var ctorMs = ctor.Elapsed.TotalMilliseconds;
        try
        {
            Call(host, "InitializeWorkspaceNavigation");
            var init = (Task<bool>)Call(host, "InitializeWorkspaceAsync", false)!;
            Pump(() => init.IsCompleted, "workspace init");
            Require(init.GetAwaiter().GetResult(), "STARTUP workspace ready");
            var readyMs = total.Elapsed.TotalMilliseconds;
            var rendered = false; var idle = false;
            host.ContentRendered += (_, _) => rendered = true;
            host.Show();
            if (firstMaterials)
            {
                phase = "estimate";
                var document=background && Environment.GetEnvironmentVariable("GMC_F61_TWO_CLIENT_ROLE")=="b" ? 2 : 1;
                var openMs = total.Elapsed.TotalMilliseconds;
                Call(host, "OpenEstimate", document, null, false, false);
                FrameworkElement? page = null;
                bool Idle() => page is not null && Equals(Get(page, "_pendingWrites"), 0) &&
                    Equals(Get(page, "_refreshing"), false) && Equals(Get(page, "_saveAwaitingReadback"), false);
                Pump(() => {
                    if ((host.FindName("PageHost") as ContentControl)?.Content is not FrameworkElement view ||
                        view.GetType().Name != "EstimateView" || !view.IsEnabled || Convert.ToInt32(Get(view,"_contractId")) != document) return false;
                    page = view; return Get(page,"_estimate") is not null && Idle();
                }, "first estimate data");
                var estimateMs = total.Elapsed.TotalMilliseconds;
                (Get(page,"_reloadTimer") as DispatcherTimer)?.Stop();
                var parentBaseline = Get(page,"_cellWriteBaseline");
                var totalsUnpublished=costTab=="totals" && Environment.GetEnvironmentVariable("GMC_F61_TOTALS_UNPUBLISHED_PARENT")=="1";
                if(totalsUnpublished) page!.GetType().GetField("_publishedEstimateRevision",All)!.SetValue(page,"");
                phase = costTab+"_read_bind";
                var selectedMs = total.Elapsed.TotalMilliseconds;
                var tabName=costTab switch {"materials"=>"Materials", "summary"=>"Summary", _=>"Totals"};
                ((RadioButton)page!.FindName(tabName+"ModeTab")).IsChecked = true;
                Pump(() => Idle() && Equals(Get(page,tabName+"SnapshotReady"),true), "first "+costTab+" data");
                var dataMs = total.Elapsed.TotalMilliseconds;
                (Get(page,"_reloadTimer") as DispatcherTimer)?.Stop();
                phase = costTab+"_layout_idle";
                host.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => idle = true));
                Pump(() => idle, "first materials layout idle");
                var idleMs = total.Elapsed.TotalMilliseconds;
                timer.Stop();
                var grid = Get(page,tabName+"Grid") as DataGrid;
                Require(grid is not null && grid.Items.Count > 0 && !Equals(Get(page,"_serverConflict"),true), "FIRST_"+costTab.ToUpperInvariant()+" real rows and no conflict");
                if(admission) return CellAdmissionProbe(page!,grid!,host,settings,costTab);
                if(background) return BackgroundCostWriteProbe(page!,grid!,host,settings,costTab,labRoot,document);
                var metrics = new { RecordedUtc=DateTime.UtcNow, ResourcesMs=resourcesMs, ConstructorMs=ctorMs,
                    TotalStartedTimestamp=totalStartedTimestamp, StopwatchFrequency=Stopwatch.Frequency,
                    UiThread=Environment.CurrentManagedThreadId,
                    WorkspaceReadyMs=readyMs, DocumentOpenMs=openMs, EstimateDataReadyMs=estimateMs,
                    MaterialsSelectedMs=selectedMs, MaterialsDataReadyMs=dataMs, MaterialsIdleMs=idleMs,
                    EstimatePhaseMs=estimateMs-openMs, MaterialsReadBindMs=dataMs-selectedMs,
                    MaterialsLayoutTailMs=idleMs-dataMs, DispatcherMaxGapMs=gapMs,
                    Rows=grid!.Items.Count, Columns=grid.Columns.Count,
                    Note="hidden desktop; ready is observed by dispatcher polling and may already include layout; provider Ms excludes later reader consumption; idle is not a physical monitor frame" };
                // Observe after idle/timer stop; never force layout or GC for the measurement.
                var realized = new List<DataGridRow>();
                void Visit(System.Windows.DependencyObject node)
                {
                    if (node is DataGridRow row) realized.Add(row);
                    for (var i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)
                        Visit(System.Windows.Media.VisualTreeHelper.GetChild(node,i));
                }
                Visit(grid);
                var observation = new { RealizedRows=realized.Count, TotalItems=grid.Items.Count,
                    GridHeight=grid.ActualHeight, GridWidth=grid.ActualWidth,
                    FirstRealizedIndex=realized.Count==0 ? -1 : realized.Min(r=>r.GetIndex()),
                    LastRealizedIndex=realized.Count==0 ? -1 : realized.Max(r=>r.GetIndex()),
                    GcPauseDeltaMs=GC.GetTotalPauseDuration().TotalMilliseconds-gcPauseBefore,
                    AllocatedBytes=GC.GetTotalAllocatedBytes(false)-allocatedBefore,
                    Collections=Enumerable.Range(0,3).Select(i=>GC.CollectionCount(i)-gcBefore[i]).ToArray(),
                    Note="client process only; observations after idle, no forced GC/layout, not server RAM telemetry" };
                var payload = JsonSerializer.Serialize(new { Metrics=metrics, Observation=observation, Pulses=pulses, ProviderEvents=Get(providerTrace,"Samples") });
                object displayMetrics=metrics;
                if(costTab=="totals")
                {
                    string Hash(string value)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
                    var baseline=Get(page,"_totalsCellBaseline");
                    Require(parentBaseline is not null && baseline is not null,"FIRST_TOTALS baselines available");
                    var parentCanonical=(string)Get(Get(parentBaseline,"Snapshot"),"Canonical")!;
                    var canonical=(string)Get(Get(baseline,"Snapshot"),"Canonical")!;
                    var context=(string)Get(baseline,"Context")!;var parentContext=(string)Get(parentBaseline,"Context")!;
                    Require(canonical==parentCanonical && context==parentContext,"FIRST_TOTALS baseline canonical/context equal parent");
                    var totalsJson=JsonSerializer.Serialize(Get(page,"_costTotalsData"),new JsonSerializerOptions{IncludeFields=true});
                    var displayedJson=JsonSerializer.Serialize(grid.Items.Cast<object>().ToArray());
                    File.WriteAllText(Path.Combine(settings,"totals-data.json"),totalsJson);
                    var evidence=new { BaselineReused=ReferenceEquals(parentBaseline,baseline),BaselineHash=Hash(canonical),
                        BaselineContextHash=Hash(context),FinancialHash=Hash(totalsJson),DisplayedRowsHash=Hash(displayedJson),
                        Revision=(string)Get(page,"_totalsRevision")!,SameBaselineAsParent=true };
                    if(totalsUnpublished) Require(!evidence.BaselineReused,"FIRST_TOTALS unpublished parent uses SQL fallback");
                    var totalsMetrics=new {RecordedUtc=DateTime.UtcNow,TotalStartedTimestamp=totalStartedTimestamp,
                        StopwatchFrequency=Stopwatch.Frequency,UiThread=Environment.CurrentManagedThreadId,
                        WorkspaceReadyMs=readyMs,DocumentOpenMs=openMs,EstimateDataReadyMs=estimateMs,
                        TotalsSelectedMs=selectedMs,TotalsDataReadyMs=dataMs,TotalsIdleMs=idleMs,
                        TotalsReadBindMs=dataMs-selectedMs,TotalsLayoutTailMs=idleMs-dataMs,
                        DispatcherMaxGapMs=gapMs,Rows=grid.Items.Count,Columns=grid.Columns.Count,
                        Note="hidden desktop; observed data-ready may include layout; evidence serialized after measured interval; not a physical frame"};
                    displayMetrics=totalsMetrics;
                    payload=JsonSerializer.Serialize(new {Metrics=totalsMetrics,Evidence=evidence,Observation=observation,
                        Pulses=pulses,ProviderEvents=Get(providerTrace,"Samples")});
                }
                var stem=costTab=="materials" ? "FIRST_MATERIALS" : "FIRST_TOTALS";
                var detailName=costTab=="materials" ? "first-materials.json" : "first-totals.json";
                File.WriteAllText(Path.Combine(settings,detailName),payload);
                Console.WriteLine(stem+"_METRICS " + JsonSerializer.Serialize(displayMetrics));
                Console.WriteLine(stem+"_DETAIL " + Path.Combine(settings,detailName));
                Console.WriteLine("PASS: "+stem+"_PROBE_COMPLETE");
                return 0;
            }
            host.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => idle = true));
            Pump(() => rendered && idle, "first content render/idle");
            timer.Stop();
            Console.WriteLine("STARTUP_METRICS " + JsonSerializer.Serialize(new {
                RecordedUtc=DateTime.UtcNow, ResourcesMs=resourcesMs, ConstructorMs=ctorMs,
                WorkspaceReadyMs=readyMs, FirstRenderIdleMs=total.Elapsed.TotalMilliseconds, DispatcherMaxGapMs=gapMs,
                Note="hidden desktop; render/idle is not physical monitor presentation" }));
            if (windowType.GetField("_earlyStartupRead", All) is not null)
            {
                foreach (var scenario in new[] { "close_immediately", "close_completed", "close_failed", "close_during_initialize" })
                {
                    Window orphan;
                    try
                    {
                        if (scenario == "close_failed") Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", " ");
                        orphan = CreateWindow();
                    }
                    finally { Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", cs); }
                    var lease = Get(orphan, "_earlyStartupRead")!;
                    var read = (Task)Get(lease, "_read")!;
                    if (scenario is "close_completed" or "close_failed") Pump(() => read.IsCompleted, scenario);
                    if (scenario == "close_completed") Require(read.Status == TaskStatus.RanToCompletion, "STARTUP unclaimed successful read ready");
                    Task<bool>? interrupted = null;
                    if (scenario == "close_during_initialize")
                    {
                        Call(orphan, "InitializeWorkspaceNavigation");
                        interrupted = (Task<bool>)Call(orphan, "InitializeWorkspaceAsync", false)!;
                        Require(!interrupted.IsCompleted, "STARTUP yields before taking the early result");
                    }
                    var pendingAtClose = !read.IsCompleted;
                    orphan.Close();
                    var cleanup = (Task)Get(orphan, "_startupReadRetirement")!;
                    Pump(() => cleanup.IsCompleted, "startup retirement"); cleanup.GetAwaiter().GetResult();
                    if (interrupted is not null)
                    {
                        Pump(() => interrupted.IsCompleted, "close during initialization");
                        Require(!interrupted.GetAwaiter().GetResult(), "STARTUP close during yield cancelled publication");
                    }
                    Require(Get(orphan, "_serverConn") is null && Equals(Get(orphan, "_ready"), false), "STARTUP " + scenario + " never published");
                    if (read.Status == TaskStatus.RanToCompletion)
                    {
                        var result = Get(read, "Result")!;
                        Require(((System.Data.IDbConnection)Get(result,"Connection")!).State == System.Data.ConnectionState.Closed,
                            "STARTUP " + scenario + " connection released");
                    }
                    if (scenario == "close_failed") Require(read.IsFaulted, "STARTUP early error observed without publication");
                    Console.WriteLine("STARTUP_LIFECYCLE " + JsonSerializer.Serialize(new { Scenario=scenario, PendingAtClose=pendingAtClose, Status=read.Status.ToString() }));
                }
            }
            Console.WriteLine("PASS: STARTUP_PROBE_COMPLETE");
            return 0;
        }
        finally { timer.Stop(); host.Close(); }
    }
}
