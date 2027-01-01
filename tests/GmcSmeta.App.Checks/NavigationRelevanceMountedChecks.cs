using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Demo;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// A1348 is a local presentation/settings acceptance. Mount the actual shell,
// supply a confirmed in-memory navigation card at the native-read boundary,
// and let the real Stopwatch, navigation events and close-save routes run.
// This is not a native SQL load or an assertion about SQL transport.
internal static class NavigationRelevanceMountedChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string ServerA = "a1348-first.invalid", ServerB = "a1348-other.invalid";
    private const string CatalogA = "A1348_A", CatalogB = "A1348_B";
    private static readonly string ProfileA = Profile(ServerA, CatalogA), ProfileB = Profile(ServerB, CatalogB);
    private static string Profile(string server, string database) => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(server.ToUpperInvariant() + "\0" + database)));
    private static void Need(bool condition, string message)
    { if (!condition) throw new InvalidOperationException("A1348: " + message); }
    private static FieldInfo Field(string name) => typeof(MainWindow).GetField(name, Private) ?? throw new MissingFieldException(name);
    private static T Get<T>(MainWindow shell, string name) => (T)Field(name).GetValue(shell)!;
    private static void Set(MainWindow shell, string name, object? value) => Field(name).SetValue(shell, value);
    private static object? Invoke(MainWindow shell, string name, params object?[] args) =>
        typeof(MainWindow).GetMethod(name, Private)?.Invoke(shell, args) ??
        (typeof(MainWindow).GetMethod(name, Private)?.ReturnType == typeof(void) ? null : throw new MissingMethodException(name));
    private static T Control<T>(MainWindow shell, string name) where T : FrameworkElement =>
        (T)(shell.FindName(name) ?? throw new InvalidOperationException("Missing real control " + name));
    private static NavigationUse[] History(MainWindow shell) => Get<NavigationUse[]>(shell, "_navigationActivity");
    private static int Points(MainWindow shell, NavigationMode mode, int id) =>
        History(shell).SingleOrDefault(u => u.Mode == mode && u.ObjectId == id)?.Points ?? 0;
    private static List<ObjectRow> Objects(MainWindow shell) => Get<List<ObjectRow>>(shell, "_objects");
    private static List<DocRow> Docs(MainWindow shell) => Get<List<DocRow>>(shell, "_docs");
    private static TreeView Tree(MainWindow shell) => Control<TreeView>(shell, "NavigationTree");
    private static TreeViewItem Folder(MainWindow shell, int id) => Get<Dictionary<int, TreeViewItem>>(shell, "_objectNodes")[id];
    private static TreeViewItem Document(MainWindow shell, int id) => Get<Dictionary<int, TreeViewItem>>(shell, "_documentNodes")[id];
    private static void Layout(MainWindow shell)
    { shell.UpdateLayout(); shell.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); shell.UpdateLayout(); }
    private static void NoSql(MainWindow shell) => Need(Field("_serverConn").GetValue(shell) is null &&
        Field("_sqlConnectionString").GetValue(shell) is null &&
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")), "offline shell acquired a SQL target");
    private static void Refresh(MainWindow shell) { NoSql(shell); Invoke(shell, "RefreshNavigation"); Layout(shell); NoSql(shell); }
    private static void Mode(MainWindow shell, NavigationMode mode)
    {
        var name = mode == NavigationMode.Kp ? "KpMode" : mode == NavigationMode.Contracts ? "ContractsMode" : "ArchiveMode";
        var button = Control<RadioButton>(shell, name);
        Need(button.IsVisible && button.IsEnabled, "mode control not mounted: " + mode);
        button.IsChecked = true; // actual WPF Checked -> production RefreshNavigation + ShowEmptyPage
        Layout(shell);
        Need(button.IsChecked == true && Get<NavigationMode?>(shell, "_shownMode") == mode, "mode did not publish: " + mode);
        NoSql(shell);
    }
    private static string CurrentYear => DateTime.Today.Year.ToString("D4");
    private static string OldYear => (DateTime.Today.Year - 1).ToString("D4");
    private static TreeViewItem Year(MainWindow shell, string year) => Tree(shell).Items.OfType<TreeViewItem>().Single(n => Equals(n.Tag, year));
    private static int[] Order(MainWindow shell, string year) => Year(shell, year).Items.OfType<TreeViewItem>()
        .Select(n => ((ObjectRow)n.Tag).Id).ToArray();
    private static void OrderIs(MainWindow shell, string year, params int[] expected) => Need(Order(shell, year).SequenceEqual(expected),
        $"year {year} folder order {string.Join(',', Order(shell, year))} != {string.Join(',', expected)}");
    private static int[] ChildIds(TreeViewItem node) => node.Items.OfType<TreeViewItem>().Select(n => ((DocRow)n.Tag).Id).ToArray();
    private static void OpenFolder(MainWindow shell, int id, string year)
    { Year(shell, year).IsExpanded = true; Folder(shell, id).IsExpanded = true; Layout(shell); }
    private static ObjectRow Object(int id, string year, bool archived = false) =>
        new(id, "A1348 object " + id, "", "", archived, archived ? year + "-04-04" : "") { CreatedAt = year + "-03-03" };
    private static DocRow Doc(int id, int owner, string kind) =>
        new(id, owner, kind, kind, "A1348/" + id, "A1348/" + id, id.ToString(), "01.01.2026", false, 1, 2, 3, 10);
    private static void Seed(MainWindow shell, bool reordered)
    {
        // Independent, explicit incoming order per year; no production DB.
        var ids = reordered ? new[] { 8, 2, 9, 1, 3, 5, 4, 6, 7 } : new[] { 1, 2, 3, 5, 4, 6, 7 };
        Objects(shell).AddRange(ids.Select(id => Object(id, id is 4 or 5 or 6 or 7 ? OldYear : CurrentYear, id is 6 or 7)));
        foreach (var id in ids)
        {
            Docs(shell).Add(Doc(id * 100 + 1, id, "kp"));
            Docs(shell).Add(Doc(id * 100 + 5, id, "main"));
            Docs(shell).Add(Doc(id * 100 + 6, id, "dop") with { BaseContractId = id * 100 + 5 });
        }
        // Actual stage hierarchy; input intentionally not in stage order.
        Docs(shell).Add(Doc(204, 2, "kp") with { StageOf = 201, StageNo = 1, StageRest = true });
        Docs(shell).Add(Doc(203, 2, "kp") with { StageOf = 201, StageNo = 2 });
        Docs(shell).Add(Doc(202, 2, "kp") with { StageOf = 201, StageNo = 1 });
    }
    private static MainWindow Mount(string server, string catalog, string profile, bool reordered)
    {
        Need(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")), "SQL env before shell construction");
        var shell = new MainWindow { Width = 1280, Height = 820, WindowState = WindowState.Normal,
            ShowActivated = false, ShowInTaskbar = false };
        try
        {
            // Constructor's early task can only observe the null connection. Retire it
            // before furnishing temporary, nonconnectable profile-key inputs.
            Invoke(shell, "RetireEarlyStartupRead");
            if (Field("_startupReadRetirement").GetValue(shell) is Task retirement)
            { Program.PumpUntil(() => retirement.IsCompleted, "A1348 retire offline startup"); retirement.GetAwaiter().GetResult(); }
            NoSql(shell);
            Need(Get<WpfSettingsStore>(shell, "_navigationSettings").FilePath == new WpfSettingsStore().FilePath,
                "shell not using exact isolated real store");
            Set(shell, "_sqlConnectionString", $"Data Source={server};Initial Catalog={catalog};Integrated Security=true");
            try { Invoke(shell, "RestoreNavigationMode"); }
            finally { Set(shell, "_sqlConnectionString", null); }
            Need(Get<string>(shell, "_navigationProfile") == profile && History(shell).All(u => u.Profile == profile),
                "database hash/profile restoration detached");
            NoSql(shell);
            Seed(shell, reordered);
            var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 1, 1, 8);
            Set(shell, "_ownedShellCursor", cursor); // synthetic complete read-boundary witness only, no transport
            shell.InitializeWorkspaceNavigation();
            Control<FrameworkElement>(shell, "RootLayout").IsEnabled = true;
            shell.Show();
            Program.PumpUntil(() => shell.IsLoaded && shell.IsVisible, "A1348 actual mounted shell");
            Refresh(shell);
            Set(shell, "_ready", true);
            NoSql(shell);
            return shell;
        }
        catch { Set(shell, "_ready", false); shell.Close(); throw; }
    }
    private static void PublishCard(MainWindow shell, int id)
    {
        NoSql(shell);
        var objects = Objects(shell);
        var before = objects.Select(o => o.Id).ToArray();
        var original = objects.Single(o => o.Id == id);
        var fresh = original with { Customer = "confirmed local fixture " + Guid.NewGuid().ToString("N") };
        var members = Docs(shell).Where(d => d.ObjectId == id).ToArray();
        var prior = Get<SqlWriteFeedCursor>(shell, "_ownedShellCursor");
        var cursor = new SqlWriteFeedCursor(prior.ProtocolEpoch, prior.Version + 1, prior.TrackingStartVersion, prior.JournalTableObjectId);
        Invoke(shell, "PublishScopedObjectRows", new Workspace.ScopedObjectNavigation(fresh, members, null, cursor));
        Need(objects.Select(o => o.Id).SequenceEqual(before) && ReferenceEquals(objects.Single(o => o.Id == id), fresh) &&
            Docs(shell).Where(d => d.ObjectId == id).SequenceEqual(members, ReferenceEqualityComparer.Instance) &&
            ReferenceEquals(Get<SqlWriteFeedCursor>(shell, "_ownedShellCursor"), cursor), "card publication moved its original slot or changed exact source");
        Refresh(shell);
    }
    private static object StartVisit(MainWindow shell, int id, NavigationMode mode)
    {
        var folder = Folder(shell, id);
        folder.IsSelected = true; Layout(shell);
        Need(ReferenceEquals(Tree(shell).SelectedItem, folder), "actual folder selection refused");
        PublishCard(shell, id);
        var owner = Objects(shell).Single(o => o.Id == id);
        Need(ReferenceEquals(Folder(shell, id).Tag, owner) && ReferenceEquals(Tree(shell).SelectedItem, Folder(shell, id)),
            "confirmed source lost the selected owner");
        var page = Control<FrameworkElement>(shell, "ObjectPage");
        Set(shell, "_selectedObject", owner); Set(shell, "_displayedObjectId", id);
        Invoke(shell, "PrepareObjectHeader", owner, mode, null);
        Invoke(shell, "ShowPage", page);
        Invoke(shell, "BeginNavigationVisit", id, mode, page);
        Layout(shell); NoSql(shell);
        Need(ReferenceEquals(Control<ContentControl>(shell, "PageHost").Content, page) && page.IsVisible &&
            Control<TextBlock>(shell, "ObjectTitle").Text.Contains(owner.Name, StringComparison.Ordinal), "actual confirmed mounted object page not owned");
        return Field("_navigationVisit").GetValue(shell)!;
    }
    private static void EndVisit(MainWindow shell)
    {
        Invoke(shell, "ShowEmptyPage"); Layout(shell);
        Need(Field("_navigationVisit").GetValue(shell) is null, "page exit did not complete visit"); NoSql(shell);
    }
    private static long Stamp(object visit) => (long)visit.GetType().GetProperty("Started")!.GetValue(visit)!;
    private static void Dwell(MainWindow shell, object visit, int id, NavigationMode mode, int seconds)
    {
        Need(visit is not null && Equals(visit.GetType().GetProperty("ObjectId")!.GetValue(visit), id) &&
            Equals(visit.GetType().GetProperty("Mode")!.GetValue(visit), mode), "actual visit identity missing");
        var stamp = Stamp(visit); var elapsed = Stopwatch.StartNew(); var frame = new DispatcherFrame(); Exception? failure = null;
        var timer = new DispatcherTimer(DispatcherPriority.Background, shell.Dispatcher) { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            try
            {
                NoSql(shell);
                Need(ReferenceEquals(Field("_navigationVisit").GetValue(shell), visit) && Stamp(visit) == stamp &&
                    ReferenceEquals(Control<ContentControl>(shell, "PageHost").Content, Control<FrameworkElement>(shell, "ObjectPage")) && shell.IsVisible,
                    "visit owner/time changed during real dwell");
                if (elapsed.Elapsed >= TimeSpan.FromSeconds(seconds)) frame.Continue = false;
            }
            catch (Exception ex) { failure = ex; frame.Continue = false; }
        };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        if (failure is not null) throw failure;
        var real = Stopwatch.GetElapsedTime(stamp);
        Need(elapsed.Elapsed.TotalSeconds >= seconds && real.TotalSeconds >= seconds &&
            (seconds >= 300 || real < TimeSpan.FromMinutes(5)), "dwell threshold not genuinely elapsed");
        Console.WriteLine($"A1348_DWELL_PASS mode={mode} object={id} elapsed_s={real.TotalSeconds:F2} owner_exact=true sql=NONE");
    }
    private static void SnapshotSelection(MainWindow shell)
    {
        OpenFolder(shell, 2, CurrentYear);
        var root = Document(shell, 201); root.IsExpanded = true;
        Document(shell, 202).IsSelected = true;
        Folder(shell, 3).IsExpanded = false; Layout(shell);
        Need(ReferenceEquals(Tree(shell).SelectedItem, Document(shell, 202)) && ChildIds(root).SequenceEqual([202, 203, 204]),
            "nested stage selection/order fixture missing");
        PublishCard(shell, 2);
        Need(ReferenceEquals(Tree(shell).SelectedItem, Document(shell, 202)) && Document(shell, 202).IsSelected &&
            Year(shell, CurrentYear).IsExpanded && Folder(shell, 2).IsExpanded && Document(shell, 201).IsExpanded &&
            !Folder(shell, 3).IsExpanded && ChildIds(Document(shell, 201)).SequenceEqual([202, 203, 204]),
            "same-mode refreshed selection/expansion/stage tree changed");
        OrderIs(shell, CurrentYear, 1, 2, 3);
        Console.WriteLine("A1348_REFRESH_PASS same_slot=true selected_stage=202 expanded_exact=true stage_order=202,203,204 sql=NONE");
    }
    private static void ContractsShape(MainWindow shell, int id)
    {
        OpenFolder(shell, id, CurrentYear);
        Need(ChildIds(Folder(shell, id)).SequenceEqual([id * 100 + 5, id * 100 + 6]) &&
            ((DocRow)Document(shell, id * 100 + 6).Tag).BaseContractId == id * 100 + 5, "contract/DS order or link changed");
    }
    private static void FreshSource(MainWindow shell)
    {
        var original = Objects(shell).ToDictionary(o => o.Id);
        Objects(shell).Clear();
        foreach (var id in new[] { 3, 8, 2, 9, 1, 5, 4, 6, 7 })
        {
            Objects(shell).Add(original.GetValueOrDefault(id) ?? Object(id, CurrentYear));
            if (!original.ContainsKey(id))
            {
                Docs(shell).Add(Doc(id * 100 + 1, id, "kp"));
                Docs(shell).Add(Doc(id * 100 + 5, id, "main"));
                Docs(shell).Add(Doc(id * 100 + 6, id, "dop") with { BaseContractId = id * 100 + 5 });
            }
        }
        Refresh(shell);
        Need(Objects(shell).Select(o => o.Id).SequenceEqual([3,8,2,9,1,5,4,6,7]), "local sorting changed incoming native listing");
        OrderIs(shell, CurrentYear, 2, 1, 3, 8, 9); OrderIs(shell, OldYear, 4, 5);
        Console.WriteLine("A1348_ORDER_PASS native_order_retained=true stable_old_ties=true new_input_order=8,9 within_year=true decay_threshold=true sql=NONE");
    }
    internal static void Run(string database)
    {
        // Program already used DemoMode.ConfigureProcess with a unique random
        // 12-hex profile label. It sets an SQL string but opens no SQL. Clear it
        // before any MainWindow or reader is created. This label is NOT a DB.
        Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1" && DemoMode.Active &&
            DemoMode.DatabaseFromArgs(Environment.GetCommandLineArgs().Skip(1)) == database &&
            DemoMode.IsWithin(DemoMode.ProfileRoot, DemoMode.ApplicationData), "exact private demo profile and desktop required");
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", null);
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_DATABASE", null);
        var store = new WpfSettingsStore();
        Need(DemoMode.IsWithin(DemoMode.ProfileRoot, store.FilePath) && !File.Exists(store.FilePath) && !File.Exists(store.FilePath + ".bak"),
            "profile not new/private; refusing reused or user preferences");
        var today = DateOnly.FromDateTime(DateTime.UtcNow).DayNumber;
        NavigationUse[] seeded = [new(ProfileA, NavigationMode.Kp, 4, 2, today), new(ProfileA, NavigationMode.Kp, 5, 3, today - 14),
            new(ProfileA, NavigationMode.Contracts, 5, 4, today), new(ProfileB, NavigationMode.Kp, 3,16,today)];
        var preferences = new WpfSettings { NavigationMode = "kp", Scale = 1.15m, ConfirmDeletion = false,
            ShowHelpHints = false, NavigationActivity = seeded };
        store.Save(preferences);
        MainWindow? shell = null;
        try
        {
            shell = Mount(ServerA, CatalogA, ProfileA, reordered: false);
            OrderIs(shell, CurrentYear, 1, 2, 3); OrderIs(shell, OldYear, 4, 5); // old raw E,D: E3 decays to1, D2 leads
            SnapshotSelection(shell);
            var quick = StartVisit(shell, 1, NavigationMode.Kp);
            Need(quick is not null && Stopwatch.GetElapsedTime(Stamp(quick)) < TimeSpan.FromSeconds(45), "quick visit did not start");
            EndVisit(shell); Need(Points(shell, NavigationMode.Kp, 1) == 0, "short click scored");
            for (var n = 1; n <= 2; n++)
            {
                var visit = StartVisit(shell, 2, NavigationMode.Kp);
                // Repeated same-page publication must retain the actual start.
                Invoke(shell, "BeginNavigationVisit", 2, NavigationMode.Kp, Control<FrameworkElement>(shell, "ObjectPage"));
                Need(ReferenceEquals(Field("_navigationVisit").GetValue(shell), visit), "duplicate visible owner restarted dwell");
                Dwell(shell, visit, 2, NavigationMode.Kp, 46);
                Need(Points(shell, NavigationMode.Kp, 2) == n - 1, "score published before completed visit");
                EndVisit(shell); Need(Points(shell, NavigationMode.Kp, 2) == n, "45-second visit score not +1");
                Refresh(shell); OrderIs(shell, CurrentYear, 1, 2, 3);
                Mode(shell, NavigationMode.Contracts); OrderIs(shell, CurrentYear, 1, 2, 3); OrderIs(shell, OldYear, 5, 4);
                ContractsShape(shell, 2);
                Mode(shell, NavigationMode.Kp);
                if (n == 1) OrderIs(shell, CurrentYear, 1, 2, 3); else OrderIs(shell, CurrentYear, 2, 1, 3);
                OpenFolder(shell, 2, CurrentYear); Need(ChildIds(Document(shell, 201)).SequenceEqual([202, 203, 204]), "rank changed stage hierarchy");
            }
            FreshSource(shell);
            Mode(shell, NavigationMode.Archive); OrderIs(shell, OldYear, 6, 7);
            OpenFolder(shell, 6, OldYear); var archive = StartVisit(shell, 6, NavigationMode.Archive);
            Need(archive is null && Points(shell, NavigationMode.Archive, 6) == 0, "archive acquired a relevance visit");
            EndVisit(shell); Refresh(shell); OrderIs(shell, OldYear, 6, 7);
            Mode(shell, NavigationMode.Contracts);
            // Its previously published 1,2,3 remain ahead of newly arrived 8,9.
            OrderIs(shell, CurrentYear, 1, 2, 3, 8, 9); ContractsShape(shell, 3);
            var longVisit = StartVisit(shell, 3, NavigationMode.Contracts);
            Dwell(shell, longVisit, 3, NavigationMode.Contracts, 301);
            Need(Points(shell, NavigationMode.Contracts, 3) == 0 && Points(shell, NavigationMode.Kp, 2) == 2,
                "long visit published prematurely or crossed mode");
            Refresh(shell); OrderIs(shell, CurrentYear, 1, 2, 3, 8, 9); ContractsShape(shell, 3);
            Need(ReferenceEquals(Field("_navigationVisit").GetValue(shell), longVisit), "refresh retired the active long visit");
            // OnClosed itself completes this ≥5min visit and saves the real local store.
            shell.Close(); Need(Points(shell, NavigationMode.Contracts, 3) == 3, "close did not complete long visit +3"); shell = null;
            var loaded = store.Load(); var saved = loaded.Settings; var activity = saved.NavigationActivity!;
            Need(!loaded.Recovered && activity.Length == seeded.Length + 2 &&
                activity.Any(u => u.Profile == ProfileA && u.Mode == NavigationMode.Kp && u.ObjectId == 2 && u.Points == 2) &&
                activity.Any(u => u.Profile == ProfileA && u.Mode == NavigationMode.Contracts && u.ObjectId == 3 && u.Points == 3) &&
                activity.Contains(seeded[3]) && activity.All(u => u.Mode != NavigationMode.Archive) &&
                saved.Scale == preferences.Scale && saved.ConfirmDeletion == preferences.ConfirmDeletion &&
                saved.ShowHelpHints == preferences.ShowHelpHints && saved.NavigationMode == "contracts" &&
                File.Exists(store.FilePath + ".bak") && !Directory.EnumerateFiles(Path.GetDirectoryName(store.FilePath)!, ".settings.json.*.tmp").Any(),
                "real atomic close-save lost exact activity/profile/other settings");
            Console.WriteLine("A1348_CLOSE_PASS kp_points=2 contracts_points=3 short=0 archive=0 foreign_preserved=true actual_store=true atomic_backup=true sql=NONE");
            shell = Mount(ServerA, CatalogA, ProfileA, reordered: true);
            Need(Get<NavigationMode?>(shell, "_shownMode") == NavigationMode.Contracts && Points(shell, NavigationMode.Contracts, 3) == 3,
                "reopen lost contracts mode or long visit");
            OrderIs(shell, CurrentYear, 3, 8, 2, 9, 1); ContractsShape(shell, 3);
            Mode(shell, NavigationMode.Kp); OrderIs(shell, CurrentYear, 2, 8, 9, 1, 3); OrderIs(shell, OldYear, 4, 5);
            shell.Close(); shell = null;
            shell = Mount(ServerB, CatalogB, ProfileB, reordered: true);
            Need(History(shell).Length == 1 && Points(shell, NavigationMode.Kp, 3) == 16 && Points(shell, NavigationMode.Kp, 2) == 0,
                "other database inherited activity");
            if (Get<NavigationMode?>(shell, "_shownMode") != NavigationMode.Kp) Mode(shell, NavigationMode.Kp);
            OrderIs(shell, CurrentYear, 3, 8, 2, 9, 1); NoSql(shell);
            // Direct policy boundaries (no synthetic clock edits to any live visit).
            var cap = NavigationRelevance.Complete([new(ProfileA, NavigationMode.Kp, 2,15,today)], ProfileA, NavigationMode.Kp,2,TimeSpan.FromMinutes(5),today);
            Need(cap.Single().Points == 16 && ReferenceEquals(cap, NavigationRelevance.Complete(cap, ProfileA, NavigationMode.Archive,2,TimeSpan.FromMinutes(5),today)),
                "cap/Archive canonical boundary failed");
            Console.WriteLine("A1348_REOPEN_PASS mode_reentry=true exact_local_db_hash=true other_database_isolated=true cap16=true sql=NONE");
        }
        finally { if (shell is not null) { NoSql(shell); shell.Close(); } }
    }
}
