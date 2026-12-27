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

// Read-only ordinary KP specification revision history, using its actual
// MoreActions menu and exact owned modal. Never invoke export or a writer.
internal static class RuntimeFinalQaSpecHistoryChecks
{
    private const int Document=39,ObjectId=13,Positions=16;
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41"),Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static object? M(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_SPEC_HISTORY: "+why);}
    private static void Click(Button b)
    {Need(b.IsEnabled&&b.IsVisible,"actual button inaccessible "+b.Name);((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();}
    private static void Click(MenuItem i)
    {Need(i.IsEnabled&&i.IsVisible,"actual report menu inaccessible");((IInvokeProvider)new MenuItemAutomationPeer(i).GetPattern(PatternInterface.Invoke)!).Invoke();}

    internal static int Run(string manifestPath)
    {
        Application? app=null;MainWindow? shell=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            string cs=lease.ConnectionString,nonce=lease.Nonce;using var meta=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var owner=lease.Documents.Single(d=>d.Id==Document&&d.ObjectId==ObjectId);
            Need(owner is {Kind:"kp",CompanyId:2,Positions:Positions,Locked:false,IsStage:false,StageRest:false,IsKpArchived:false},"exact ordinary native KP owner differs");
            RuntimeKpPhaseMenuChecks.Native Native()=>RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,
                includeNumberAdmission:true,document:Document,objectId:ObjectId,positions:Positions);
            var baseline=Native();Need(baseline.Journal==0&&baseline.Cursor.Version==0&&baseline.Cursor.IsSameCompletedCheckpoint(lease.Cursor),"pristine native checkpoint differs");
            (IReadOnlyList<SpecSqlHistory> Rows,SqlWriteFeedCursor Cursor) NativeHistory()=>
                SqlServerSpecUpdate.ReadOwnedHistoryAsync(cs,nonce,Document,baseline.Cursor,default).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            long GlobalHistoryCount()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
                using var tx=conn.BeginTransaction(System.Data.IsolationLevel.Snapshot);
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
                Need(cursor.IsSameCompletedCheckpoint(baseline.Cursor),"global native specification history cursor differs");
                using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.spec_revisions",conn,tx);
                var count=(long)cmd.ExecuteScalar()!;tx.Commit();return count;
            }
            IReadOnlyList<SpecSqlHistory>? originalHistory=null;
            try
            {
            var expected=NativeHistory();originalHistory=expected.Rows;
            // The independently inventoried immutable supplied backup has no
            // saved specification revisions. This is an actual empty-state
            // control, not a positive saved-revision or export test.
            Need(expected.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&expected.Rows.Count==0&&GlobalHistoryCount()==0,
                "exact native empty specification history differs");
            Console.WriteLine($"FINAL_SPEC_HISTORY_NATIVE doc={Document} object={ObjectId} revisions=0 global_revisions=0 cursor={baseline.Cursor.Version} journal={baseline.Journal}");
            string profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-spec-history-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();shell.Activate();var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"actual ordinary specification history workspace");Need(init.GetAwaiter().GetResult(),"actual workspace failed");
            var mode=(RadioButton)shell.FindName("KpMode");if(mode.IsChecked!=true)((ISelectionItemProvider)new RadioButtonAutomationPeer(mode).GetPattern(PatternInterface.SelectionItem)!).Select();
            Program.PumpUntil(()=>mode.IsChecked==true,"actual KP navigation mode");
            var tree=(TreeView)shell.FindName("NavigationTree");var node=RuntimeArchivedAttachmentMenuChecks.Expand(tree.Items).Single(n=>n.Tag is DocRow {Id:Document,ObjectId:ObjectId});
            node.BringIntoView();((ISelectionItemProvider)new TreeViewItemAutomationPeer(node).GetPattern(PatternInterface.SelectionItem)!).Select();
            var host=(ContentControl)shell.FindName("PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView opened&&opened.IsVisible&&opened.MatchesDocumentMetadata(owner)&&
                shell.IsCurrentEstimatePage(Document,ObjectId,opened)&&opened.ScopedNonce==nonce&&opened.ScopedCursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true&&
                !opened.CacheReadOrWriteInProgress&&!opened.NestedCacheAsyncInProgress,"actual ordinary KP fully mounted");
            var page=(EstimateView)host.Content;var more=(Button)page.FindName("MoreActionsButton");
            int modalCount=0;
            // A bounded private-process watchdog never acknowledges an unexpected
            // modal or acts on any other window. The root can re-pin native J0.
            using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("FINAL_SPEC_HISTORY timeout in private read-only process");Console.Error.Flush();Environment.Exit(2);},null,TimeSpan.FromSeconds(120),Timeout.InfiniteTimeSpan);
            void Exercise()
            {
                Need(ReferenceEquals(host.Content,page)&&shell.IsCurrentEstimatePage(Document,ObjectId,page)&&M(page,"_specHistoryOpening") is false,"report owner not current/clean");
                var menu=CostTabToolbarChecks.OpenMenu(more,()=>Click(more));
                var item=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Отчёты по прежним изм. спецификации…"));
                Need(item.IsEnabled,"actual specification history item disabled");
                Exception? failure=null;SpecUpdateHistoryWindow? visited=null;bool closeIssued=false;
                var clock=Stopwatch.StartNew();var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                timer.Tick+=(_,_)=>
                {
                    var dialog=Application.Current.Windows.OfType<SpecUpdateHistoryWindow>().SingleOrDefault(w=>w.Owner==shell);
                    if(dialog is null||!dialog.IsLoaded)
                    {if(clock.Elapsed>TimeSpan.FromSeconds(25)&&!closeIssued){failure=new TimeoutException("exact owned specification history modal did not load");timer.Stop();}return;}
                    try
                    {
                        Need(dialog.Title=="Изменения спецификации — история КП"&&ReferenceEquals(host.Content,page)&&M(page,"_specHistoryOpening") is true,"actual history modal owner differs");
                        var grid=RuntimeArchivedAttachmentMenuChecks.Descendants<DataGrid>(dialog).Single();
                        var details=RuntimeArchivedAttachmentMenuChecks.Descendants<TextBox>(dialog).Single();
                        var export=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog).Single(b=>Equals(b.Content,"Экспорт XLSX…"));
                        var close=RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog).Single(b=>Equals(b.Content,"Закрыть"));
                        Need(grid.IsReadOnly&&!grid.CanUserAddRows&&details.IsReadOnly&&grid.Items.Count==0&&grid.SelectedItem is null&&
                            grid.Items.OfType<SpecSqlHistory>().SequenceEqual(expected.Rows)&&details.Text.Length==0&&export.IsVisible&&!export.IsEnabled&&
                            RuntimeArchivedAttachmentMenuChecks.Descendants<TextBlock>(dialog).Any(t=>t.Text=="Обновлений по спецификации пока нет."),
                            "actual empty native grid/details/intro/export gate differs");
                        visited=dialog;modalCount++;
                        closeIssued=true;timer.Stop();Click(close);
                    }
                    catch(Exception ex){failure=ex;timer.Stop();dialog.Close();}
                };
                timer.Start();try{Click(item);Program.PumpUntil(()=>failure is not null||closeIssued&&M(page,"_specHistoryOpening") is false&&
                    !Application.Current.Windows.OfType<SpecUpdateHistoryWindow>().Any(w=>w.Owner==shell),"actual specification history open/read/Close");}finally{timer.Stop();}
                if(failure is not null)throw failure;
                Need(visited is not null&&closeIssued&&ReferenceEquals(host.Content,page)&&page.IsVisible&&shell.IsCurrentEstimatePage(Document,ObjectId,page)&&
                    M(page,"_specHistoryOpening") is false&&page.ScopedCursor?.IsSameCompletedCheckpoint(baseline.Cursor)==true,"actual Close did not restore original document owner");
            }
            Exercise();Exercise();
            Need(modalCount==2,"actual modal count differs");
            Console.WriteLine($"FINAL_SPEC_HISTORY_ACTUAL_PASS doc={Document} revisions=0 actual_open_close={modalCount} empty_intro=True read_only=True export_disabled=True exact_owner_return=True positive_history_not_exercised=True export_not_clicked=True");return 0;
            }
            finally
            {
                var after=Native();Need(after.Journal==0&&after.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&after.Metadata==baseline.Metadata&&
                    after.Basis.Identity.SameNative(baseline.Basis.Identity)&&after.Basis.Controls==baseline.Basis.Controls&&after.Basis.Row==baseline.Basis.Row&&
                    after.IncomingBase==baseline.IncomingBase&&SqlLinkedFinancialGraph.Same(baseline.Graph,after.Graph)&&!File.Exists(meta.ReportPath),"read-only specification history changed native graph/metadata/journal");
                bool historyUnchanged=false;
                if(originalHistory is not null){var last=NativeHistory();Need(last.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&last.Rows.SequenceEqual(originalHistory)&&GlobalHistoryCount()==0,"native specification history changed");historyUnchanged=true;}
                Console.WriteLine($"FINAL_SPEC_HISTORY_NATIVE_TERMINAL journal={after.Journal} raw_graph_unchanged=True history_unchanged={historyUnchanged} meta_rev_guard=True");
            }
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;
        }
    }
}
