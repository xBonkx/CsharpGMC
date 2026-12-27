using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// The actual global and locked-document history menu routes on supplied A.
// Read-only native entries are compared in memory, never printed.
internal static class RuntimeFinalQaDocumentHistoryChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private const int ObjectId=4,DocumentId=4;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_DOCUMENT_HISTORY: "+why);
    }
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T P<T>(object target,string name)=>(T)target.GetType().GetProperty(name,Members)!.GetValue(target)!;
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual "+name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(35)).GetAwaiter().GetResult();

    private sealed record Presented(string When,string Who,string What,string Action,string Details)
    {
        internal string SearchLine=>string.Join(" ",When,Who,What,Action,Details);
    }
    private sealed record NativeHistory(SqlServerHistory.HistorySnapshot Snapshot,SqlWriteFeedCursor Cursor,Presented[] Rows);
    private static NativeHistory Native(string cs,string nonce,SqlWriteFeedCursor floor,long? document,long? obj)
    {
        var result=Await(Task.Run(()=>SqlServerHistory.ReadOwnedSchema32OnWorker(cs,nonce,document,obj,floor)));
        Need(result.Cursor.IsCompletedContinuationOf(floor),"native history cursor not a complete continuation");
        var scope=result.Snapshot.Scope;
        Need(document.HasValue==(scope is not null),"native history scope absent or unexpected");
        var prefixes=scope is null?Array.Empty<string>():new[]
        {
            $"{scope.Title} / ", $"{scope.Title}: ", $"{scope.ObjectName} / {scope.Title} / "
        };
        var rows=result.Snapshot.Entries.Select(e=>new Presented(HistoryPresentation.FormatTimestamp(e.Ts),
            e.User,HistoryPresentation.EntityLabel(e.Entity),HistoryPresentation.ActionLabel(e.Action),
            HistoryPresentation.ShortDetails(e.Details,prefixes))).ToArray();
        return new(result.Snapshot,result.Cursor,rows);
    }
    private static Presented ViewRow(object row)=>new(P<string>(row,"When"),P<string>(row,"Who"),
        P<string>(row,"What"),P<string>(row,"Action"),P<string>(row,"Details"));
    private static IEnumerable<object> All(HistoryWindow window)=>F<IEnumerable>(window,"_all").Cast<object>();

    private static bool Ready(HistoryWindow window,NativeHistory expected)
    {
        if(!window.IsLoaded||!F<bool>(window,"_historyLoaded")||F<CancellationTokenSource?>(window,"_loadCancellation") is not null||
            F<SqlWriteFeedCursor?>(window,"_acceptedHistoryCursor") is not { } cursor)return false;
        Need(!F<bool>(window,"_contextRevoked")&&cursor.IsCompletedContinuationOf(expected.Cursor)&&
            F<bool>(window,"_globalHistory")== (expected.Snapshot.Scope is null),"actual history owner differs");
        Need(All(window).Select(ViewRow).SequenceEqual(expected.Rows),"actual history native materialization differs");
        var grid=Named<DataGrid>(window,"HistoryGrid");
        Need(grid.IsReadOnly&&!grid.CanUserAddRows&&!grid.CanUserDeleteRows,"actual history is unexpectedly writable");
        var title=expected.Snapshot.Scope is null?"\u0416\u0443\u0440\u043d\u0430\u043b \u0438\u0437\u043c\u0435\u043d\u0435\u043d\u0438\u0439":
            "\u0418\u0441\u0442\u043e\u0440\u0438\u044f: "+expected.Snapshot.Scope.Title;
        Need(window.Title==title&&Named<TextBlock>(window,"TitleText").Text==title,
            "actual history dialog scope heading differs");
        return true;
    }

    private static bool ProjectionReady(HistoryWindow window,NativeHistory expected,string query)
    {
        if(!Ready(window,expected)||F<GridSearchDebounce>(window,"_searchTimer").IsEnabled)return false;
        var grid=Named<DataGrid>(window,"HistoryGrid");
        if(grid.ItemsSource is null||Named<TextBox>(window,"SearchBox").Text!=query)return false;
        var words=HistoryPresentation.SearchWords(query);
        var selected=words.Length==0?expected.Rows:expected.Rows.Where(row=>HistoryPresentation.MatchesSearchWords(words,row.SearchLine)).ToArray();
        if(grid.Items.Count!=selected.Length)return false;
        Need(grid.Items.Cast<object>().Select(ViewRow).SequenceEqual(selected),"actual current filter rows differ from native projection");
        if((Named<TextBlock>(window,"EmptyText").Visibility==Visibility.Visible)!=(selected.Length==0))return false;
        return Named<TextBlock>(window,"SubtitleText").Text.EndsWith(
            $"\u041f\u043e\u043a\u0430\u0437\u0430\u043d\u043e: {selected.Length} \u0438\u0437 {expected.Rows.Length}",StringComparison.Ordinal);
    }

    private static void Click(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible,"actual history button inaccessible");
        ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();
    }
    private static void F5(HistoryWindow window)
    {
        var source=PresentationSource.FromVisual(window);
        Need(source is not null,"actual isolated history presentation absent");
        var key=new KeyEventArgs(Keyboard.PrimaryDevice,source!,Environment.TickCount,Key.F5)
            {RoutedEvent=Keyboard.PreviewKeyDownEvent,Source=window};
        window.RaiseEvent(key);
        Need(key.Handled,"actual history F5 not admitted");
    }
    private static Button Clear(HistoryWindow dialog)=>RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog)
        .Single(b=>Equals(b.Content,"\u041e\u0447\u0438\u0441\u0442\u0438\u0442\u044c"));
    private static Button Close(HistoryWindow dialog)=>RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(dialog)
        .Single(b=>Equals(b.Content,"\u0417\u0430\u043a\u0440\u044b\u0442\u044c"));

    // Reuse the already verified real focused-node context menu driver,
    // including observed Opened and exact PlacementTarget (not a builder).
    private static MenuItem OpenDocumentHistory(MainWindow shell,TreeView tree,TreeViewItem node)=>
        (MenuItem)typeof(RuntimeArchivedAttachmentMenuChecks).GetMethod("OpenMenu",BindingFlags.Static|BindingFlags.NonPublic)!
            .Invoke(null,[shell,tree,node,"\u0418\u0441\u0442\u043e\u0440\u0438\u044f \u0438\u0437\u043c\u0435\u043d\u0435\u043d\u0438\u0439\u2026"])!;

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;MainWindow? shell=null;
        try
        {
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var cs=lease.ConnectionString;var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var journal=RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce);
            Need(journal==0,"supplied A read-only journal changed");
            var global=Native(cs,nonce,lease.Cursor,null,null);
            var document=Native(cs,nonce,global.Cursor,DocumentId,ObjectId);
            Need(global.Rows.Length==SqlServerHistory.Limit&&document.Rows.Length==33&&document.Snapshot.Scope is not null&&
                document.Cursor.IsSameCompletedCheckpoint(global.Cursor),"exact native global/document history absent");
            var owner=lease.Documents.Single(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&d.Locked&&d.Kind=="main");
            Console.WriteLine($"FINAL_QA_HISTORY_BASELINE global_rows={global.Rows.Length} document=4 object=4 locked=true document_rows={document.Rows.Length} journal=0");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-document-history-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"native history workspace");
            Need(init.GetAwaiter().GetResult(),"supplied A workspace failed");

            using var watchdog=new System.Threading.Timer(_=>
            {
                Console.Error.WriteLine("FINAL_QA_DOCUMENT_HISTORY timeout in private read-only test");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(150),Timeout.InfiniteTimeSpan);
            void Exercise(MenuItem item,NativeHistory expected,string route)
            {
                Exception? failure=null;
                HistoryWindow? seen=null;
                object? prior=null,priorProjection=null;
                var phase=0;
                var missing="GMC-finalqa-no-history-"+Guid.NewGuid().ToString("N");
                var nonempty=expected.Rows.Select(r=>r.Action).FirstOrDefault(s=>HistoryPresentation.SearchWords(s).Length>0);
                var watch=Stopwatch.StartNew();
                var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                timer.Tick+=(_,_) =>
                {
                    var dialog=Application.Current.Windows.OfType<HistoryWindow>().SingleOrDefault(w=>w.Owner==shell&&w.IsLoaded);
                    if(dialog is null)return;
                    try
                    {
                        Need(seen is null||ReferenceEquals(seen,dialog),"unexpected replacement history dialog");
                        seen=dialog;
                        var search=Named<TextBox>(dialog,"SearchBox");
                        var grid=Named<DataGrid>(dialog,"HistoryGrid");
                        if(phase==0)
                        {
                            if(!ProjectionReady(dialog,expected,""))return;
                            Console.WriteLine($"FINAL_QA_HISTORY_TIMING route={route} native_ready_ms={watch.Elapsed.TotalMilliseconds:F2}");
                            priorProjection=grid.ItemsSource;watch.Restart();phase=1;search.Text=nonempty??missing;return;
                        }
                        if(phase==1)
                        {
                            if(ReferenceEquals(priorProjection,grid.ItemsSource)||!ProjectionReady(dialog,expected,nonempty??missing))return;
                            Console.WriteLine($"FINAL_QA_HISTORY_TIMING route={route} filter_ms={watch.Elapsed.TotalMilliseconds:F2}");
                            if(nonempty is not null)
                            {
                                priorProjection=grid.ItemsSource;watch.Restart();phase=2;search.Text=missing;return;
                            }
                            priorProjection=grid.ItemsSource;phase=3;watch.Restart();Click(Clear(dialog));return;
                        }
                        if(phase==2)
                        {
                            if(ReferenceEquals(priorProjection,grid.ItemsSource)||!ProjectionReady(dialog,expected,missing))return;
                            Console.WriteLine($"FINAL_QA_HISTORY_TIMING route={route} empty_filter_ms={watch.Elapsed.TotalMilliseconds:F2}");
                            phase=3;watch.Restart();Click(Clear(dialog));return;
                        }
                        if(phase==3)
                        {
                            if(ReferenceEquals(priorProjection,grid.ItemsSource)||!ProjectionReady(dialog,expected,""))return;
                            Console.WriteLine($"FINAL_QA_HISTORY_TIMING route={route} clear_ms={watch.Elapsed.TotalMilliseconds:F2}");
                            prior=F<object>(dialog,"_all");phase=4;watch.Restart();F5(dialog);return;
                        }
                        if(phase==4)
                        {
                            if(ReferenceEquals(prior,F<object>(dialog,"_all"))||!ProjectionReady(dialog,expected,""))return;
                            Console.WriteLine($"FINAL_QA_HISTORY_TIMING route={route} refresh_native_ms={watch.Elapsed.TotalMilliseconds:F2}");
                            Need(F<SqlWriteFeedCursor?>(dialog,"_acceptedHistoryCursor")?.IsCompletedContinuationOf(expected.Cursor)==true&&
                                !F<bool>(dialog,"_historyNeedsRefresh"),"actual refreshed history authority absent");
                            phase=5;timer.Stop();Click(Close(dialog));
                        }
                    }
                    catch(Exception ex){failure=ex;timer.Stop();dialog.Close();}
                };
                timer.Start();
                try{item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));}
                finally{timer.Stop();}
                if(failure is not null)throw failure;
                Need(phase==5&&seen is not null&&!Application.Current.Windows.OfType<HistoryWindow>().Any(w=>w.Owner==shell),
                    "actual scoped history audit incomplete");
                Console.WriteLine($"FINAL_QA_HISTORY_ROUTE route={route} exact_scope=true rows={expected.Rows.Length} read_only=true filter_clear_empty=true f5_actual=true clean_close=true");
            }

            var top=Named<MenuItem>(shell,"MainMenuItem");top.IsSubmenuOpen=true;
            var globalItem=top.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"\u0416\u0443\u0440\u043d\u0430\u043b \u0438\u0437\u043c\u0435\u043d\u0435\u043d\u0438\u0439\u2026"));
            Need(top.IsEnabled&&globalItem.IsEnabled&&top.Items.OfType<MenuItem>().Any(i=>ReferenceEquals(i,globalItem)),
                "actual global history menu unavailable");
            Exercise(globalItem,global,"global");top.IsSubmenuOpen=false;

            Named<RadioButton>(shell,"ContractsMode").IsChecked=true;
            var tree=Named<TreeView>(shell,"NavigationTree");
            var node=RuntimeArchivedAttachmentMenuChecks.Expand(tree.Items)
                .Single(n=>n.Tag is DocRow {Id:DocumentId,ObjectId:ObjectId,Locked:true});
            node.IsSelected=true;
            var host=Named<ContentControl>(shell,"PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView editor&&shell.IsCurrentEstimatePage(DocumentId,ObjectId,editor)&&
                editor.CanOpenOwnedFiles(cs,nonce)&&editor.MatchesDocumentIdentity(owner),"actual locked contract ready for history menu");
            TreeViewItem CurrentNode()=>RuntimeArchivedAttachmentMenuChecks.Expand(tree.Items)
                .Single(n=>n.Tag is DocRow {Id:DocumentId,ObjectId:ObjectId,Locked:true});
            Exercise(OpenDocumentHistory(shell,tree,CurrentNode()),document,"document");
            var stale=OpenDocumentHistory(shell,tree,CurrentNode());
            Program.PumpUntil(()=>host.Content is EstimateView editor&&editor.CanTransferDocument,"settled source before stale menu");
            Named<RadioButton>(shell,"KpMode").IsChecked=true;
            Program.PumpUntil(()=>P<NavigationMode>(shell,"CurrentMode")==NavigationMode.Kp&&F<bool>(shell,"_ready"),
                "actual mode after captured document menu");
            bool wrongModal=false;
            var staleTimer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            staleTimer.Tick+=(_,_) =>
            {
                var dialog=Application.Current.Windows.OfType<HistoryWindow>().SingleOrDefault(w=>w.Owner==shell);
                if(dialog is not null){wrongModal=true;staleTimer.Stop();dialog.Close();}
            };
            staleTimer.Start();
            try{stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,stale));}
            finally{staleTimer.Stop();}
            Need(!wrongModal&&!Application.Current.Windows.OfType<HistoryWindow>().Any(w=>w.Owner==shell),
                "expired document history context menu opened a wrong modal");

            var afterGlobal=Native(cs,nonce,global.Cursor,null,null);
            var afterDoc=Native(cs,nonce,document.Cursor,DocumentId,ObjectId);
            Need(afterGlobal.Snapshot.Entries.SequenceEqual(global.Snapshot.Entries)&&
                Equals(afterDoc.Snapshot.Scope,document.Snapshot.Scope)&&afterDoc.Snapshot.Entries.SequenceEqual(document.Snapshot.Entries)&&
                RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==journal&&!File.Exists(guard.ReportPath),
                "actual read-only history audit changed original native entries/journal");
            Console.WriteLine("FINAL_QA_DOCUMENT_HISTORY_RESULT actual_global_menu=true actual_document_menu=true exact_locked_owner=4 global_and_doc_filter_clear_empty=true both_f5=true clean_close=true stale_document_menu_refused=true journal=0->0 native_unchanged=true meta_rev=0 external_shell_or_file_open=false timing=dispatcher_sample");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            if(shell is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
