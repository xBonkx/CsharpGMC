using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Genuine WPF windows, actual RadioButton UIA selection, the production SQL
// reader and private settings. Read-only navigation, never an editor commit.
internal static class RuntimeLiveTabLatencyChecks
{
    const string Database = "GmcSmetaPilot_Test_Dot_SummarySameSrcSnapshot_20261229A";
    const string Server = "WIN-PJILKU9M5U1";
    const string Deployment = "9cd3c95c4cd04c14b5f13bf76c5a60dc";
    static readonly Guid DatabaseGuid = Guid.Parse("5fa4bc35-ec0e-4738-b7ea-2f3315f01185");
    static readonly Guid Epoch = Guid.Parse("360c9671-c169-46f9-9eb4-11e62483bb81");
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static object? Member(object target,string key) => target.GetType().GetField(key,Members)?.GetValue(target) ?? target.GetType().GetProperty(key,Members)?.GetValue(target);
    static void Need(bool condition,string cause){if(!condition)throw new InvalidOperationException(cause);}
    static void Select(RadioButton radio)
    {
        Need(radio.IsVisible && radio.IsEnabled,"real radio button is not available");
        ((ISelectionItemProvider)new RadioButtonAutomationPeer(radio).GetPattern(PatternInterface.SelectionItem)!).Select();
    }
    internal static int Run()
    {
        Application? app=null; MainWindow? main=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        using var timeout=new System.Threading.Timer(_=>{Console.Error.WriteLine("Actual tab latency timeout");Environment.Exit(1);},null,TimeSpan.FromSeconds(110),Timeout.InfiniteTimeSpan);
        try
        {
            Need(Environment.MachineName==Server && Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES","exact owned copy required");
            const string wire="Server=localhost;Initial Catalog="+Database+";Integrated Security=True;Encrypt=True;TrustServerCertificate=False;Connect Timeout=10";
            var target=new SqlRuntimeInstallTarget(wire,Server,Database,DatabaseGuid);
            using(var sql=new SqlConnection(wire)){sql.Open();target.RequireIdentity(sql);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(wire,Deployment,Epoch,default).GetAwaiter().GetResult();
            using var guard=SqlStrictMetaRevGuard.BeginOwned(wire,Deployment);
            int[] documents=[20066,13,27];
            (long Journal,Dictionary<int,SqlLinkedFinancialGraph.Snapshot> Graphs) Frame()
            {
                using var conn=new SqlConnection(wire);conn.Open();using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);target.RequireIdentity(conn,tx);
                using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn,tx); long j=(long)cmd.ExecuteScalar();
                var graphs=documents.ToDictionary(id=>id,id=>SqlLinkedFinancialGraph.Read(conn,tx,id));tx.Rollback();return(j,graphs);
            }
            var before=Frame();Need(before.Journal==12,"reviewed original journal only");
            var profile=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"gmc-live-tab-latency-"+Guid.NewGuid().ToString("N"))).FullName;
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=true,Width=1320,Height=850,Left=24,Top=48,WindowStartupLocation=WindowStartupLocation.Manual};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            main.InitializeWorkspaceNavigation();main.Show();
            var init=main.InitializeWorkspaceAsync(offerRetry:false);Program.PumpUntil(()=>init.IsCompleted,"actual shell ready");Need(init.GetAwaiter().GetResult(),"actual startup failed");
            Select((RadioButton)main.FindName("KpMode"));
            var host=(ContentControl)main.FindName("PageHost");
            foreach(var id in documents)
            {
                var doc=lease.Documents.Single(d=>d.Id==id);Need(doc.Kind=="kp"&&!doc.Locked,"real KP fixture required");
                main.RetentionOpen(id);Program.PumpUntil(()=>host.Content is EstimateView page&&page.IsLoaded&&page.CanTransferDocument&&Member(page,"_estimate") is EstimateDocument image&&image.ContractId==id,"native opening ready");
                var mounted=(EstimateView)host.Content;var floor=mounted.ScopedCursor;Need(floor is {IsPartial:false},"complete owner cursor");
                Console.WriteLine($"LIVE_TAB_OPEN owner={id} weight={mounted.CacheRowWeight}");
                var panels=new[]{("MaterialsModeTab","materials","MaterialsPanel","MaterialsGrid"),("SummaryModeTab","summary","SummaryPanel","SummaryGrid"),("TotalsModeTab","totals","TotalsPanel","TotalsGrid"),("EstimateModeTab","estimate","EstimateTablePanel","EstimateGrid")};
                Dictionary<string,int> rowCounts=[];
                for(int round=0;round<3;round++) foreach(var (button,mode,panel,gridName) in panels)
                {
                    var clock=Stopwatch.StartNew();Select((RadioButton)mounted.FindName(button));var immediate=clock.Elapsed.TotalMilliseconds;
                    Program.PumpUntil(()=>ReferenceEquals(host.Content,mounted)&&Equals(Member(mounted,"_visibleEstimateMode"),mode)&&mounted.FindName(panel) is FrameworkElement {IsVisible:true}&&mounted.CanTransferDocument,"actual "+mode+" ready");
                    var grid=Member(mounted,gridName) as DataGrid;Need(grid is {IsVisible:true}&&grid.Items.Count>0,"actual rows mounted "+mode);
                    Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.Render);
                    Need(mounted.ScopedCursor is {} observed&&floor!.IsSameCompletedCheckpoint(observed)&&!mounted.HasUnsettledCacheWrites&&GridEditInteraction.EditingCellContent(grid!) is null,"owner or dirty state changed");
                    if(rowCounts.TryGetValue(mode,out var expected))Need(grid!.Items.Count==expected,"warm tab row count changed");else rowCounts.Add(mode,grid!.Items.Count);
                    Console.WriteLine($"LIVE_TAB owner={id} round={round+1} mode={mode} click_ms={immediate:F2} ready_ms={clock.Elapsed.TotalMilliseconds:F2} rows={grid.Items.Count}");
                }
            }
            var after=Frame();Need(after.Journal==before.Journal&&documents.All(id=>SqlLinkedFinancialGraph.Same(before.Graphs[id],after.Graphs[id])),"native graph or journal changed");
            Console.WriteLine("PASS 36 actual WPF tab selections native graphs and J12 unchanged");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{main?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
