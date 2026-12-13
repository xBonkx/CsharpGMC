using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

internal static partial class Probe
{
    static bool capturing;
    static readonly HashSet<string> captured = new();
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static object? Get(object? obj, string name) => obj?.GetType().GetProperty(name, All)?.GetValue(obj)
        ?? obj?.GetType().GetField(name, All)?.GetValue(obj);

    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName, "Run-Background.ps1"))) root=root.Parent;
        if(root is null) throw new Exception("Laboratory root missing");
        // The control product DLLs are used by default. A lab candidate is named explicitly by a
        // path relative to the laboratory root (GMC_F61_PROBE_APP); control files are never replaced.
        var appOverride=Environment.GetEnvironmentVariable("GMC_F61_PROBE_APP");
        var appPath=Path.GetFullPath(Path.Combine(root.FullName, string.IsNullOrWhiteSpace(appOverride)
            ? Path.Combine("Manual","app-1.35.30") : appOverride));
        if(!appPath.StartsWith(root.FullName+Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new Exception("Probe app path must be inside the laboratory");
        Console.WriteLine("F61_PROBE_APP "+appPath);
        AssemblyLoadContext.Default.Resolving += (_, name) => {
            var file=Path.Combine(appPath,name.Name+".dll");
            return File.Exists(file) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(file) : null;
        };
        AppDomain.CurrentDomain.FirstChanceException += (_, e) => {
            if(capturing || e.Exception.GetType() != typeof(Exception)) return;
            var message=e.Exception.Message;
            if(!message.Contains("Exact Undo") && !message.Contains("Failed queue restores") &&
               !message.Contains("Summary queue") && !message.Contains("Rejected write retains")) return;
            if(!captured.Add(message)) return;
            capturing=true;
            try {
                foreach(Window window in Application.Current?.Windows ?? new WindowCollection()) {
                    if(window.GetType().Name!="MainWindow") continue;
                    var page=(window.FindName("PageHost") as ContentControl)?.Content;
                    var undo=window.GetType().GetProperty("Undo",All)?.GetValue(null);
                    var doc=Get(page,"_contractId");
                    var trans=(Get(Get(page,"_costTotalsData"),"Lines") as IEnumerable)?.Cast<object>().FirstOrDefault(x=>Convert.ToString(Get(x,"Key"))=="trans");
                    var payload=new Dictionary<string,object?> {
                        ["Assertion"]=message,["Document"]=doc,
                        ["CanUndo"]=undo?.GetType().GetMethod("CanUndo",All)?.Invoke(undo,new[]{doc}),
                        ["CanRedo"]=undo?.GetType().GetMethod("CanRedo",All)?.Invoke(undo,new[]{doc}),
                        ["TransportCost"]=Get(trans,"Cost"),["TransportSell"]=Get(trans,"Sell")
                    };
                    foreach(var name in new[]{"_pendingWrites","_refreshing","_saveAwaitingReadback","_serverConflict","_saveError","_materialsRevision","_summaryRevision"}) payload[name]=Get(page,name);
                    var ledger=Get(page,"_cellRecovery"); payload["RecoveryCount"]=Get(ledger,"Count");
                    Console.WriteLine("F61_PROBE "+JsonSerializer.Serialize(payload));
                }
            } catch(Exception failure) {Console.WriteLine("F61_PROBE_CAPTURE_ERROR "+failure.GetType().Name+": "+failure.Message);}
            finally {capturing=false;}
        };
        var checks=AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(appPath,"GmcSmeta.App.Checks.dll"));
        if(args.Length>=2 && args[0]=="--retained-fixture") return RetainedFixture(root,args[1],args.Length>2?args[2]:null);
        if(args.SequenceEqual(new[]{"--summary-undo-probe"})) return SummaryUndo(checks);
        if(args.SequenceEqual(new[]{"--readback-pair-probe"})) return ReadbackPair(checks);
        if(args.SequenceEqual(new[]{"--startup-probe"})) return StartupProbe(checks);
        if(args.SequenceEqual(new[]{"--first-materials-probe"})) return StartupProbe(checks, firstMaterials: true);
        if(args.SequenceEqual(new[]{"--first-totals-probe"})) return StartupProbe(checks, firstMaterials: true, costTab: "totals");
        if(args.SequenceEqual(new[]{"--materials-admission-probe"})) return StartupProbe(checks, true, "materials", admission: true);
        if(args.SequenceEqual(new[]{"--summary-admission-probe"})) return StartupProbe(checks, true, "summary", admission: true);
        if(args.SequenceEqual(new[]{"--materials-background-probe"})) return StartupProbe(checks, true, "materials", background: true);
        if(args.SequenceEqual(new[]{"--summary-background-probe"})) return StartupProbe(checks, true, "summary", background: true);
        if(args.SequenceEqual(new[]{"--materials-cache-probe"})) return MaterialsCacheProbe();
        if(args.SequenceEqual(new[]{"--settings-json-probe"})) return SettingsJsonProbe(root, checks);
        try {return (int)(checks.GetType("Program")!.GetMethod("Main",All)!.Invoke(null,new object[]{args}) ?? 1);}
        catch(TargetInvocationException ex){Console.WriteLine(ex.InnerException);return 1;}
    }

    static int SummaryUndo(Assembly checks)
    {
        object? Call(object target,string method,params object?[] values) => target.GetType().GetMethods(All)
            .Single(m=>m.Name==method && m.GetParameters().Length==values.Length).Invoke(target,values);
        void Pump(Func<bool> done,string label) {
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while(!done()) {
                if(watch.Elapsed.TotalSeconds>45) throw new TimeoutException(label);
                var frame=new System.Windows.Threading.DispatcherFrame();
                var timer=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(10)};
                timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();
                System.Windows.Threading.Dispatcher.PushFrame(frame);
            }
        }
        void Require(bool ok,string label) {if(!ok)throw new Exception(label);Console.WriteLine("PASS: "+label);}
        var cs=Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_CONNECTION") ?? throw new Exception("Owned fixture required");
        var nonce=Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_NONCE") ?? "";
        var app=(Application)checks.GetType("Program")!.GetMethod("CreateApplication",All)!.Invoke(null,null)!;
        var product=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="GMC-Smeta-Next");
        var sql=Assembly.Load("Microsoft.Data.SqlClient");
        using var connection=(System.Data.Common.DbConnection)Activator.CreateInstance(sql.GetType("Microsoft.Data.SqlClient.SqlConnection")!,cs)!;
        connection.Open();
        using(var guard=connection.CreateCommand()) {
            guard.CommandText="SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME";
            var parameter=guard.CreateParameter();parameter.ParameterName="@token";parameter.Value=nonce;guard.Parameters.Add(parameter);
            Require(nonce.Length==32 && connection.Database=="GmcSmetaPilot_E2E_"+nonce[..12] && Convert.ToInt32(guard.ExecuteScalar())==1,"Summary fixture provenance");
        }
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
        var host=(Window)Activator.CreateInstance(product.GetType("GmcSmeta.App.MainWindow")!)!;
        host.WindowState=WindowState.Normal;host.ShowActivated=false;host.ShowInTaskbar=false;
        object? page=null;
        bool Idle()=>page is not null && Equals(Get(page,"_pendingWrites"),0) && Equals(Get(page,"_refreshing"),false) && Equals(Get(page,"_saveAwaitingReadback"),false);
        try {
            Call(host,"InitializeWorkspaceNavigation");
            var startup=(Task<bool>)Call(host,"InitializeWorkspaceAsync",false)!;
            Pump(()=>startup.IsCompleted,"workspace");Require(startup.GetAwaiter().GetResult(),"Summary workspace initialized");host.Show();
            host.GetType().GetMethod("OpenEstimate",All,null,new[]{typeof(int),typeof(int?),typeof(bool),typeof(bool)},null)!.Invoke(host,new object?[]{1,null,false,false});
            Pump(()=> {page=(host.FindName("PageHost") as ContentControl)?.Content;return page?.GetType().Name=="EstimateView" && Get(page,"_estimate") is not null && Idle();},"estimate loaded");
            ((RadioButton)((FrameworkElement)page!).FindName("SummaryModeTab")).IsChecked=true;
            bool Ready()=>Idle() && Equals(Get(page,"SummarySnapshotReady"),true) && Equals(Get(page,"_summaryCellWorkerActive"),false);
            Pump(Ready,"summary ready");
            var core=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="GmcSmeta.Core");
            var snapshotMethod=core.GetType("GmcSmeta.Core.Db.SqlServerUndo")!.GetMethods(All).Single(m=>m.Name=="Snapshot");
            Console.WriteLine("Snapshot API: "+snapshotMethod);
            object Snapshot() {
                var parameters=snapshotMethod.GetParameters();
                var arguments=parameters.Select(p=>p.HasDefaultValue?p.DefaultValue:null).ToArray();
                arguments[0]=connection;arguments[1]=null;arguments[2]=1;
                return snapshotMethod.Invoke(null,arguments)!;
            }
            var before=Snapshot();
            var summaryPanel=((Border)((FrameworkElement)page!).FindName("SummaryPanel")).Child as FrameworkElement;
            var grid=(DataGrid)summaryPanel!.FindName("SummaryGrid");var source=grid.ItemsSource;
            var resetCount=0;
            if(source is System.Collections.Specialized.INotifyCollectionChanged observed) observed.CollectionChanged+=(_,eventArgs)=>{if(eventArgs.Action==System.Collections.Specialized.NotifyCollectionChangedAction.Reset)resetCount++;};
            Task Queue(string field,string input)=>(Task)Call(page!,"SummaryCommitAsync",field,new List<long>{1},input,Get(page,"_summaryRevision"))!;
            var tasks=new[]{Queue("m_ucost","410"),Queue("m_uprice","900"),Queue("qty","3")};
            Pump(()=>tasks.All(t=>t.IsCompleted) && Ready(),"summary queue");foreach(var task in tasks)task.GetAwaiter().GetResult();
            using(var verify=connection.CreateCommand()) {
                verify.CommandText="SELECT qty,price,purchase_price FROM dbo.positions WHERE id=1";using var reader=verify.ExecuteReader();reader.Read();
                Require(Convert.ToDecimal(reader.GetValue(0))==3 && Convert.ToDecimal(reader.GetValue(1))==900 && Convert.ToDecimal(reader.GetValue(2))==410,"Summary three queued changes match SQL");
            }
            Require(ReferenceEquals(source,grid.ItemsSource) && resetCount==0,"Summary preserves bound table without Reset");
            var after=Snapshot();Require(!after.Equals(before),"Summary SQL snapshot changed");
            var undo=host.GetType().GetProperty("Undo",All)!.GetValue(null)!;
            bool Can(string method)=>(bool)Call(undo,method,1)!;
            var undoButton=(Button)((FrameworkElement)page!).FindName("UndoButton");
            var redoButton=(Button)((FrameworkElement)page!).FindName("RedoButton");
            Require(Can("CanUndo") && undoButton.IsEnabled,"Summary exposes Undo");
            undoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(()=>Ready() && Can("CanRedo"),"summary Undo");
            var undone=Snapshot();Require(!undone.Equals(after),"Summary Undo changes SQL snapshot");
            using(var verifyUndo=connection.CreateCommand()) {
                verifyUndo.CommandText="SELECT qty,price,purchase_price FROM dbo.positions WHERE id=1";using var reader=verifyUndo.ExecuteReader();reader.Read();
                Require(Convert.ToDecimal(reader.GetValue(0))==2 && Convert.ToDecimal(reader.GetValue(1))==900 && Convert.ToDecimal(reader.GetValue(2))==410,"Summary Undo reverses latest quantity only and preserves earlier price edits");
            }
            redoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(()=>Ready() && Can("CanUndo"),"summary Redo");Require(Snapshot().Equals(after),"Summary exact Redo restores whole SQL snapshot");
            Console.WriteLine("PASS: SUMMARY_NORMAL_UNDO_REDO_COMPLETE");
            var beforeFailure=Snapshot();
            page!.GetType().GetField("_lastPresentedCellRecovery",All)!.SetValue(page,long.MaxValue);
            void Execute(string text){using var command=connection.CreateCommand();command.CommandText=text;command.CommandTimeout=10;command.ExecuteNonQuery();}
            Execute("CREATE TRIGGER dbo.f61_probe_summary_fault ON dbo.meta AFTER UPDATE AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE [key]=N'rev') THROW 51037,'Synthetic summary rollback',1; END");
            try {
                var rejected=Queue("m_uprice","777,25");Pump(()=>rejected.IsCompleted,"summary rejected write");rejected.GetAwaiter().GetResult();
                var ledger=Get(page,"_cellRecovery")!;
                var entries=(IEnumerable)Call(ledger,"Snapshot")!;
                Require(entries.Cast<object>().Any(entry=>Convert.ToString(Get(Get(entry,"Edit"),"Input"))=="777,25"),"Summary rejected input retained exactly");
                Call(ledger,"AcknowledgeThrough",Get(ledger,"LatestSequence"));
                Require(Snapshot().Equals(beforeFailure),"Summary SQL rollback leaves whole snapshot unchanged");
            } finally {Execute("DROP TRIGGER dbo.f61_probe_summary_fault");}
            Pump(Ready,"summary readback after rollback");
            Console.WriteLine("F61_SUMMARY_FAILURE_STATE "+JsonSerializer.Serialize(new{CanUndo=Can("CanUndo"),CanRedo=Can("CanRedo"),SqlSnapshotUnchanged=Snapshot().Equals(beforeFailure),PendingWrites=Get(page,"_pendingWrites"),SaveError=Get(page,"_saveError")}));
            Require(Can("CanUndo"),"Summary prior Undo survives SQL rollback");
            Console.WriteLine("PASS: SUMMARY_UNDO_PROBE_COMPLETE");return 0;
        } catch(Exception failure) {Console.WriteLine(failure);return 1;}
        finally {
            if(page is not null) {
                Pump(Idle,"drain summary owned writer");
                Call(page,"DetachSaveCloseGuard",true);
            }
            host.Close();app.Shutdown();
        }
    }

    // Two processes on one owned fixture. "a" is a real WPF client writing through the ordinary
    // Materials or Summary queue; "b" is a colleague. The window "after the client's COMMIT, before
    // its readback ends" is narrow, so for the "after" scenarios b waits until the client's
    // transaction holds the writer lock and commits right behind it, with the product's lock order:
    // meta.rev first, then the change and a new revision in the same transaction. Nothing bypasses
    // the client's queue. Order "first": the colleague commits before the client's transaction
    // (a stale original value).
    private static string PairTab => Environment.GetEnvironmentVariable("GMC_F61_RP_TAB")=="Materials" ? "Materials" : "Summary";

    private static (string Name, string Order, string Column, long Row, string Value, long Own)[] PairScenarios()
    {
        var first=PairTab=="Summary"?10:60;long other=PairTab=="Summary"?2000:2001;
        return [
            ("independent_other_row","after","qty",other,"7",first),
            ("independent_same_row_other_field","after","price",first+10,"25",first+10),
            ("dependent_rename","after","name",first+20,"F61 renamed by colleague",first+20),
            ("own_cell_overwritten","after","purchase_price",first+30,"415",first+30),
            ("real_conflict_before_commit","first","purchase_price",first+40,"415",first+40),
        ];
    }

    static void PairRequire(bool ok,string label) {if(!ok)throw new Exception("PAIR ASSERTION: "+label);Console.WriteLine("PASS: "+label);}
    static void PairAdd(System.Data.IDbCommand command,string name,object value) {
        var parameter=command.CreateParameter();parameter.ParameterName=name;parameter.Value=value;command.Parameters.Add(parameter);}

    static int ReadbackPair(Assembly checks)
    {
        string Env(string key) => Environment.GetEnvironmentVariable("GMC_F61_RP_"+key)
            ?? throw new Exception("Owned pair fixture required: "+key);
        var role=Env("ROLE");var cs=Env("CONNECTION");var nonce=Env("NONCE");var sync=Env("SYNC");var expect=Env("EXPECT");
        var sql=Assembly.Load("Microsoft.Data.SqlClient");
        using var connection=(System.Data.IDbConnection)Activator.CreateInstance(sql.GetType("Microsoft.Data.SqlClient.SqlConnection")!,cs)!;
        connection.Open();
        PairRequire(nonce.Length==32 && connection.Database=="GmcSmetaPilot_E2E_"+nonce[..12] && role is "a" or "b" &&
            expect is "candidate" or "control" && Directory.Exists(sync),"Pair fixture provenance");
        using(var guard=connection.CreateCommand()) {
            guard.CommandText="SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME";
            PairAdd(guard,"@token",nonce);
            PairRequire(Convert.ToInt32(guard.ExecuteScalar())==1,"Pair fixture ownership");
        }
        return role=="a" ? PairClient(checks,connection,sync,expect,cs) : PairColleague(connection,sync);
    }

    static System.Data.IDbCommand PairCommand(System.Data.IDbConnection connection,string text) {
        var command=connection.CreateCommand();command.CommandText=text;command.CommandTimeout=10;return command;}

    static int PairColleague(System.Data.IDbConnection connection,string sync)
    {
        var tab=PairTab;
        string Rev() {using var command=PairCommand(connection,"SELECT [value] FROM dbo.meta WHERE [key]=N'rev'");
            return Convert.ToString(command.ExecuteScalar(),System.Globalization.CultureInfo.InvariantCulture);}
        void Stopped(string label) {if(File.Exists(Path.Combine(sync,"STOP"))) throw new Exception("Client stopped: "+label);}
        foreach(var (index,scenario) in PairScenarios().Select((s,i)=>(i,s)))
        {
            var wait=System.Diagnostics.Stopwatch.StartNew();
            while(!File.Exists(Path.Combine(sync,"a-armed-"+index))) {
                if(wait.Elapsed.TotalSeconds>60) throw new TimeoutException("client armed "+scenario.Name);Stopped("armed");Thread.Sleep(2);}
            // While the revision is still this one, the lock was free: the client has not committed.
            var before=Rev();
            File.WriteAllText(Path.Combine(sync,"b-armed-"+index),"ok");
            double blockedMs=0;var watch=System.Diagnostics.Stopwatch.StartNew();
            while(true)
            {
                if(watch.Elapsed.TotalSeconds>60) throw new TimeoutException("writer lock "+scenario.Name);
                Stopped("writer lock");
                using var transaction=connection.BeginTransaction(System.Data.IsolationLevel.Serializable);
                using(var command=connection.CreateCommand())
                {
                    command.Transaction=transaction;command.CommandTimeout=30;
                    command.CommandText="SELECT [value] FROM dbo.meta WITH (UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'";
                    var started=System.Diagnostics.Stopwatch.GetTimestamp();
                    var current=Convert.ToString(command.ExecuteScalar(),System.Globalization.CultureInfo.InvariantCulture);
                    blockedMs=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    if(scenario.Order=="after" && current==before) {transaction.Rollback();Thread.Sleep(3);continue;}
                    // "after": the lock was held by the client until its COMMIT, so its revision is already in.
                    PairRequire(scenario.Order=="first" ? current==before : current!=before,
                        "Colleague commits "+(scenario.Order=="first"?"before":"right behind")+" the client ("+tab+" "+scenario.Name+")");
                    command.CommandText=scenario.Column=="name"
                        ? "UPDATE dbo.positions SET name=@v WHERE id=@id"
                        : $"UPDATE dbo.positions SET [{scenario.Column}]=@v, formulas=N'{{}}' WHERE id=@id";
                    PairAdd(command,"@id",scenario.Row);
                    PairAdd(command,"@v",scenario.Column=="name" ? scenario.Value
                        : double.Parse(scenario.Value,System.Globalization.CultureInfo.InvariantCulture));
                    PairRequire(command.ExecuteNonQuery()==1,"Colleague changed exactly one row ("+tab+" "+scenario.Name+")");
                    command.CommandText="INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
                        "SELECT @ts,@user,N'position',@id,N'update',@details,s.contract_id,c.object_id " +
                        "FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id JOIN dbo.contracts c ON c.id=s.contract_id WHERE p.id=@id";
                    PairAdd(command,"@ts",DateTime.Now);PairAdd(command,"@user",Environment.UserName);
                    PairAdd(command,"@details","F61 colleague probe: "+scenario.Column+" = "+scenario.Value);
                    command.ExecuteNonQuery();
                    command.CommandText="UPDATE dbo.meta SET [value]=@rev WHERE [key]=N'rev'";
                    PairAdd(command,"@rev","F61.Probe colleague#"+Environment.ProcessId+"|"+Guid.NewGuid().ToString("N")+"|"+DateTime.Now.ToString("HH:mm:ss"));
                    PairRequire(command.ExecuteNonQuery()==1,"Colleague bumped the revision ("+tab+" "+scenario.Name+")");
                    transaction.Commit();
                }
                File.WriteAllText(Path.Combine(sync,"b-result-"+index+".json"),JsonSerializer.Serialize(new {
                    Tab=tab,Scenario=scenario.Name,Order=scenario.Order,BlockedMs=Math.Round(blockedMs,1),
                    RevisionChanged=before!=Rev(),ElapsedMs=Math.Round(watch.Elapsed.TotalMilliseconds,1)}));
                File.WriteAllText(Path.Combine(sync,"b-done-"+index),"ok");
                break;
            }
        }
        Console.WriteLine("PASS: READBACK_PAIR_B_COMPLETE");return 0;
    }

    static int PairClient(Assembly checks,System.Data.IDbConnection connection,string sync,string expect,string cs)
    {
        var tab=PairTab;
        object? Call(object target,string method,params object?[] values) => target.GetType().GetMethods(All)
            .Single(m=>m.Name==method && m.GetParameters().Length==values.Length).Invoke(target,values);
        void Pump(Func<bool> done,string label) {
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while(!done()) {
                if(watch.Elapsed.TotalSeconds>60) throw new TimeoutException(label);
                var frame=new System.Windows.Threading.DispatcherFrame();
                var timer=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(10)};
                timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();
                System.Windows.Threading.Dispatcher.PushFrame(frame);
            }
        }
        (decimal Purchase, decimal Price, decimal Qty, string Name) Position(long id) {
            using var command=PairCommand(connection,"SELECT purchase_price,price,qty,name FROM dbo.positions WHERE id=@id");
            PairAdd(command,"@id",id);using var reader=command.ExecuteReader();
            PairRequire(reader.Read(),"Position "+id+" exists");
            return (reader.IsDBNull(0)?0:Convert.ToDecimal(reader.GetValue(0)),reader.IsDBNull(1)?0:Convert.ToDecimal(reader.GetValue(1)),
                reader.IsDBNull(2)?0:Convert.ToDecimal(reader.GetValue(2)),Convert.ToString(reader.GetValue(3)));
        }
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
        var app=(Application)checks.GetType("Program")!.GetMethod("CreateApplication",All)!.Invoke(null,null)!;
        var product=AssemblyLoadContext.Default.Assemblies.Single(a=>a.GetName().Name=="GMC-Smeta-Next");
        var host=(Window)Activator.CreateInstance(product.GetType("GmcSmeta.App.MainWindow")!)!;
        host.WindowState=WindowState.Normal;host.ShowActivated=false;host.ShowInTaskbar=false;
        object? page=null;
        var RevisionField=tab=="Summary"?"_summaryRevision":"_materialsRevision";
        // A drain in progress: the Summary worker flag, or the cost tab that owns the save.
        bool Worker()=>tab=="Summary" ? Equals(Get(page,"_summaryCellWorkerActive"),true)
            : Get(page,"_costTabSavingMode") is not null;
        bool Idle()=>page is not null && !Worker() && Equals(Get(page,"_pendingWrites"),0) && Equals(Get(page,"_refreshing"),false) &&
            Equals(Get(page,"_saveAwaitingReadback"),false);
        object? UndoManager()=>host.GetType().GetProperty("Undo",All)?.GetValue(null);
        bool Can(string method)=>UndoManager() is {} manager && (bool)Call(manager,method,1)!;
        string? SaveError()=>Get(page,"_saveError") as string;
        bool Conflict()=>Equals(Get(page,"_serverConflict"),true);
        (decimal? Cost, decimal? Price, decimal? Qty) Shown(long id) {
            var data=Get(page,"_costSummaryData");
            foreach(var row in ((IEnumerable)Get(data,"Rows")!).Cast<object>())
                if(Convert.ToInt64(Get(row,"Id"))==id)
                    return (Get(row,"UCost") as decimal?,Get(row,"UPrice") as decimal?,Get(row,"Qty") as decimal?);
            return (null,null,null);
        }
        bool LedgerHas(string input) {
            var ledger=Get(page,"_cellRecovery");
            return ((IEnumerable)Call(ledger,"Snapshot")!).Cast<object>().Any(entry=>Convert.ToString(Get(Get(entry,"Edit"),"Input"))==input);
        }
        var results=new List<object>();
        try {
            Call(host,"InitializeWorkspaceNavigation");
            var startup=(Task<bool>)Call(host,"InitializeWorkspaceAsync",false)!;
            Pump(()=>startup.IsCompleted,"workspace");PairRequire(startup.GetAwaiter().GetResult(),"Pair workspace initialized");host.Show();
            host.GetType().GetMethod("OpenEstimate",All,null,new[]{typeof(int),typeof(int?),typeof(bool),typeof(bool)},null)!
                .Invoke(host,new object?[]{1,null,false,false});
            Pump(()=> {page=(host.FindName("PageHost") as ContentControl)?.Content;
                return page?.GetType().Name=="EstimateView" && Get(page,"_estimate") is not null && Idle();},"estimate loaded");
            void Tab() {
                if(page is not null && !Equals(Get(page,"_visibleEstimateMode"),tab.ToLowerInvariant()))
                    ((RadioButton)((FrameworkElement)page).FindName(tab+"ModeTab")).IsChecked=true;
                // After a stop path the page reloads; the tab is usable again once its own revision is back.
                Pump(()=>Idle() && Equals(Get(page,tab+"SnapshotReady"),true) &&
                    !string.IsNullOrEmpty(Get(page,RevisionField) as string),tab+" ready "+results.Count);
                ((System.Windows.Threading.DispatcherTimer)Get(page,"_reloadTimer")!).Stop();
                page!.GetType().GetField("_lastPresentedCellRecovery",All)!.SetValue(page,long.MaxValue);
            }
            foreach(var (index,scenario) in PairScenarios().Select((s,i)=>(i,s)))
            {
                Tab();
                var original=Position(scenario.Own);long otherId=tab=="Summary"?2000:2001;
                File.WriteAllText(Path.Combine(sync,"a-armed-"+index),"ok");
                Pump(()=>File.Exists(Path.Combine(sync,scenario.Order=="after"?"b-armed-"+index:"b-done-"+index)),"colleague "+scenario.Name);
                var started=System.Diagnostics.Stopwatch.GetTimestamp();
                var task=tab=="Summary"
                    ? (Task)Call(page!,"QueueSummaryCellAsync","m_ucost",new List<long>{scenario.Own},"410",Get(page,"_summaryRevision"))!
                    : (Task)Call(page!,"QueueMaterialsCells","Закуп за ед.",new long[]{scenario.Own},"410")!;
                Pump(()=>task.IsCompleted,"queue receipt "+scenario.Name);
                task.GetAwaiter().GetResult();
                // The drain has finished its own state changes (record, forget or publish).
                Pump(()=>!Worker(),"queue drain "+scenario.Name);
                var settled=new { SaveError=SaveError(),Conflict=Conflict(),CanUndo=Can("CanUndo") };
                Pump(()=>Idle(),"queue readback "+scenario.Name);
                var idleMs=Math.Round(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,1);
                ((System.Windows.Threading.DispatcherTimer)Get(page,"_reloadTimer")!).Stop();

                var expectAccepted=expect=="candidate" && index<2;
                var accepted=settled.SaveError is null && !settled.Conflict;
                var label="RP "+tab+" "+scenario.Name+" ["+expect+"]";
                PairRequire(expectAccepted ? accepted : settled.SaveError is not null && settled.Conflict,
                    label+": "+(expectAccepted ? "accepted without an error" : "stop path with an error"));
                PairRequire(settled.CanUndo==expectAccepted,label+": Undo "+(expectAccepted?"kept":"not offered")+" after the write");
                var own=Position(scenario.Own);var other=Position(otherId);
                switch(index) {
                    case 0: PairRequire(own.Purchase==410 && other.Qty==7,label+": both writes persist in SQL");break;
                    case 1: PairRequire(own.Purchase==410 && own.Price==25,label+": both writes persist in SQL");break;
                    case 2: PairRequire(own.Purchase==410 && own.Name=="F61 renamed by colleague",label+": both writes persist, nothing merged silently");break;
                    case 3: PairRequire(own.Purchase==415,label+": the colleague's later value stays");break;
                    case 4: PairRequire(own.Purchase==415 && LedgerHas("410"),label+": stale write rejected, input stays recoverable");break;
                }
                if(expectAccepted)
                {
                    if(tab=="Summary")
                    {
                        var shown=Shown(scenario.Own);var otherShown=Shown(otherId);
                        PairRequire(shown.Cost==410 && (index!=0 || otherShown.Qty==7) && (index!=1 || shown.Price==25),
                            label+": screen shows our value and the colleague's value");
                    }
                    var button=(Button)((FrameworkElement)page!).FindName("UndoButton");
                    PairRequire(button.IsEnabled,label+": Undo button is enabled");
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(()=>Idle() && Can("CanRedo"),"Undo after colleague "+scenario.Name);
                    ((System.Windows.Threading.DispatcherTimer)Get(page,"_reloadTimer")!).Stop();
                    var undone=Position(scenario.Own);var colleague=Position(otherId);
                    PairRequire(undone.Purchase==original.Purchase && (index!=1 || undone.Price==25),label+": Undo restored only our cell");
                    PairRequire(index!=0 || colleague.Qty==7,label+": Undo kept the colleague's cell");
                    results.Add(new { Scenario=scenario.Name,Accepted=accepted,IdleMs=idleMs,Undo="own cell restored, colleague's cell intact" });
                    continue;
                }
                if(index==4) {var ledger=Get(page,"_cellRecovery");Call(ledger,"AcknowledgeThrough",Get(ledger,"LatestSequence"));}
                results.Add(new { Scenario=scenario.Name,Accepted=accepted,IdleMs=idleMs,Error=settled.SaveError });
            }
        } catch(Exception failure) {Console.WriteLine("READBACK_PAIR_A_FAILED "+failure);return 1;}
        finally {
            File.WriteAllText(Path.Combine(sync,"STOP"),"ok");
            if(page is not null) {
                try { Pump(Idle,"drain pair owned writer");Call(page,"DetachSaveCloseGuard",true); } catch(Exception drain) {Console.WriteLine("READBACK_PAIR_A_DRAIN "+drain);}
            }
            Console.WriteLine("READBACK_PAIR_A_SUMMARY "+JsonSerializer.Serialize(new { Tab=tab,Expect=expect,Scenarios=results }));
            host.Close();app.Shutdown();
        }
        Console.WriteLine("PASS: READBACK_PAIR_A_COMPLETE");return 0;
    }
}
