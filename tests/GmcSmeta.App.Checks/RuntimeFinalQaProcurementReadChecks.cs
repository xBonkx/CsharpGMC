using System.Collections;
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

namespace GmcSmeta.App.Checks;

// Native mounted procurement menu, selected movement history, search and Refresh.
// Read-only operation: no receipt/edit/import/report or external file invocation.
internal static class RuntimeFinalQaProcurementReadChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private const int ObjectId=5,DocumentId=5;
    private const long FirstPosition=2767,SecondPosition=2768;
    private const int FirstMovements=2,SecondMovements=0,ExpectedRows=426;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_PROCUREMENT_READ: "+why);
    }
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T P<T>(object target,string name)=>(T)target.GetType().GetProperty(name,Members)!.GetValue(target)!;
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual "+name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(35)).GetAwaiter().GetResult();

    private sealed record NativeBasis(SqlServerProcurement.ScopedBuySnapshot Buy,
        IReadOnlyList<SqlServerProcurement.MovementHistoryRow> First,
        IReadOnlyList<SqlServerProcurement.MovementHistoryRow> Second);
    private static NativeBasis Native(string cs,string nonce,SqlWriteFeedCursor floor)
    {
        var buy=Await(SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,DocumentId,displayed:floor));
        Need(buy.Cursor.IsCompletedContinuationOf(floor)&&buy.ContractId==DocumentId,
            "native procurement scope/complete cursor differs");
        Need(buy.Snapshot.Rows.Count==ExpectedRows&&buy.Snapshot.Rows.Select(r=>r.PositionId).Distinct().Count()==ExpectedRows&&
            buy.Snapshot.Rows.All(r=>!r.Work&&!r.OutOfKp),"exact preflight procurement scope count/classification differs");
        var first=buy.Snapshot.Rows.Single(r=>r.PositionId==FirstPosition&&!r.Work);
        var second=buy.Snapshot.Rows.Single(r=>r.PositionId==SecondPosition&&!r.Work);
        Need(first.ParentPositionId is null&&second.ParentPositionId is null&&first.ProcurementId is >0&&second.ProcurementId is null,
            "exact chosen existing/missing procurement identity differs");
        var a=Await(SqlServerProcurement.ReadMovementHistoryOwnedSchema32Async(cs,nonce,DocumentId,first,buy.Cursor));
        var b=Await(SqlServerProcurement.ReadMovementHistoryOwnedSchema32Async(cs,nonce,DocumentId,second,buy.Cursor));
        Need(a.Cursor.IsCompletedContinuationOf(buy.Cursor)&&b.Cursor.IsCompletedContinuationOf(a.Cursor)&&
            a.Rows.Count==FirstMovements&&b.Rows.Count==SecondMovements&&
            a.Rows.All(r=>r.PositionId==FirstPosition)&&b.Rows.All(r=>r.PositionId==SecondPosition),
            "exact native selected movement evidence differs");
        return new(buy,a.Rows,b.Rows);
    }
    private static bool SameRow(SqlServerProcurement.BuyRow? actual,SqlServerProcurement.BuyRow expected)=>
        actual is not null&&actual.Flags.SequenceEqual(expected.Flags)&&
        (actual with {Flags=expected.Flags})==expected;
    private static bool SameRows(IReadOnlyList<SqlServerProcurement.BuyRow> actual,
        IReadOnlyList<SqlServerProcurement.BuyRow> expected)=>actual.Count==expected.Count&&
        actual.Zip(expected).All(pair=>SameRow(pair.First,pair.Second));
    private static long[] Ids(IEnumerable<long> seq)=>seq.OrderBy(id=>id).ToArray();
    private static long[] AllIds(NativeBasis native)=>Ids(native.Buy.Snapshot.Rows.Where(r=>!r.Work).Select(r=>r.PositionId));
    private static long[] Visible(ProcurementPane pane)=>Ids(Named<DataGrid>(pane,"BuyGrid").Items.OfType<ProcurementPreviewRow>().Select(r=>r.PositionId));
    private static bool Ready(ProcurementPane pane,NativeBasis native)
    {
        if(!pane.IsLoaded||!pane.IsVisible||!pane.IsEnabled||F<bool>(pane,"_needsReloadAfterAttach")||
            F<bool>(pane,"_batchBusy")||F<CancellationTokenSource?>(pane,"_ordinaryReloadCancellation") is not null||
            F<SqlServerProcurement.ScopedBuySnapshot?>(pane,"_scopedBuySnapshot") is not { } basis||
            P<bool>(pane,"_buyFilterPending")||F<bool>(pane,"_categoryRefreshPending"))return false;
        Need(F<int>(pane,"_contractId")==DocumentId&&basis.ContractId==DocumentId&&
            basis.Cursor.IsCompletedContinuationOf(native.Buy.Cursor)&&
            SameRows(basis.Snapshot.Rows,native.Buy.Snapshot.Rows)&&
            basis.Snapshot.Systems.SequenceEqual(native.Buy.Snapshot.Systems),"actual complete native procurement scope differs");
        var all=F<List<ProcurementPreviewRow>>(pane,"_allRows");
        var expected=native.Buy.Snapshot.Rows.Where(r=>!r.Work).ToArray();
        Need(all.Count==expected.Length&&all.Zip(expected).All(pair=>SameRow(pair.First.SnapshotRow,pair.Second)),
            "actual displayed physical procurement rows differ");
        return true;
    }
    private static void Select(ProcurementPane pane,long id)
    {
        var grid=Named<DataGrid>(pane,"BuyGrid");
        var row=grid.Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==id);
        grid.ScrollIntoView(row);grid.UpdateLayout();
        var column=grid.Columns.Where(c=>c.Visibility==Visibility.Visible&&c.IsReadOnly).OrderBy(c=>c.DisplayIndex).First();
        Need(GridSelectionScope.SelectSingleCell(grid,new DataGridCellInfo(row,column)),"actual procurement cell selection not admitted");
    }
    private static bool Selected(ProcurementPane pane,long id)=>
        GridSelectionScope.Rows(Named<DataGrid>(pane,"BuyGrid")).OfType<ProcurementPreviewRow>().Select(r=>r.PositionId).SequenceEqual(new[]{id});
    private static bool HistoryReady(ProcurementPane pane,NativeBasis native,long id)
    {
        if(!Ready(pane,native)||!Selected(pane,id)||F<CancellationTokenSource?>(pane,"_historyCancellation") is not null||
            F<ProcurementPreviewRow?>(pane,"_publishedMovementHistoryRow") is not { } published||published.PositionId!=id)return false;
        Need(ReferenceEquals(published,GridSelectionScope.Primary(Named<DataGrid>(pane,"BuyGrid")))&&
            F<SqlWriteFeedCursor?>(pane,"_movementHistoryObservedCursor")?.IsCompletedContinuationOf(native.Buy.Cursor)==true,
            "actual movement history does not belong to selected native row");
        var history=Named<DataGrid>(pane,"MovementHistoryGrid");
        Need(history.IsReadOnly&&!history.CanUserAddRows&&!history.CanUserDeleteRows&&
            history.Items.OfType<SqlServerProcurement.MovementHistoryRow>().SequenceEqual(id==FirstPosition?native.First:native.Second),
            "actual selected native history rows differ");
        Need(!Named<Button>(pane,"MovementEditButton").IsEnabled&&!Named<Button>(pane,"MovementDeleteButton").IsEnabled,
            "foreign receipt edit/Undo unexpectedly enabled on pristine journal");
        return true;
    }
    private static void Click(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible,"actual procurement button inaccessible");
        ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();
    }
    private static Button ButtonByCaption(ProcurementPane pane,string caption)=>RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(pane)
        .Single(b=>Equals(b.Content,caption));
    private static MenuItem OpenMenu(MainWindow shell,TreeView tree,TreeViewItem node)=>
        (MenuItem)typeof(RuntimeArchivedAttachmentMenuChecks).GetMethod("OpenMenu",BindingFlags.Static|BindingFlags.NonPublic)!
            .Invoke(null,[shell,tree,node,"\u0417\u0430\u043a\u0443\u043f\u043a\u0438 (\u043a\u043e\u043d\u0442\u0440\u043e\u043b\u044c \u043e\u0431\u043e\u0440\u0443\u0434\u043e\u0432\u0430\u043d\u0438\u044f)\u2026"])!;

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;MainWindow? shell=null;
        try
        {
            Need(ObjectId>0&&DocumentId>0&&FirstPosition>0&&SecondPosition>0&&FirstPosition!=SecondPosition&&
                FirstMovements>=0&&SecondMovements>=0,"missing exact supplied native procurement candidate");
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var cs=lease.ConnectionString;var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var journal=RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce);
            Need(journal==0,"supplied A read-only journal changed");
            var owner=lease.Documents.Single(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&
                d.Kind=="main"&&d.Locked&&d.CompanyId==2&&d.BaseContractId is null&&
                !d.IsStage&&!d.StageRest&&!d.IsKpArchived&&d.LegalIdentity?.AgreementId==3);
            Need(lease.Objects.Single(o=>o.Id==ObjectId).Archived==false,"exact active object preflight differs");
            var native=Native(cs,nonce,lease.Cursor);
            Need(AllIds(native).Length==ExpectedRows,"exact native procurement rows absent");
            Console.WriteLine($"FINAL_QA_PROCUREMENT_BASELINE object={ObjectId} document={DocumentId} locked={owner.Locked} all_rows={native.Buy.Snapshot.Rows.Count} buying_rows={AllIds(native).Length} first={FirstPosition} first_movements={FirstMovements} second={SecondPosition} second_movements={SecondMovements} journal=0");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-procurement-read-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"native procurement workspace");
            Need(init.GetAwaiter().GetResult(),"supplied A workspace failed");

            using var watchdog=new System.Threading.Timer(_=>
            {
                Console.Error.WriteLine("FINAL_QA_PROCUREMENT_READ timeout in private read-only test");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(150),Timeout.InfiniteTimeSpan);
            Named<RadioButton>(shell,"ContractsMode").IsChecked=true;
            var tree=Named<TreeView>(shell,"NavigationTree");
            TreeViewItem CurrentNode()=>RuntimeArchivedAttachmentMenuChecks.Expand(tree.Items)
                .Single(n=>n.Tag is DocRow {Id:DocumentId,ObjectId:ObjectId});
            CurrentNode().IsSelected=true;
            var host=Named<ContentControl>(shell,"PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView editor&&shell.IsCurrentEstimatePage(DocumentId,ObjectId,editor)&&
                editor.CanOpenOwnedFiles(cs,nonce)&&editor.MatchesDocumentIdentity(owner),"actual contract ready for procurement menu");

            ContextMenu? opened=null;Button? watchedButton=null;
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,
                new RoutedEventHandler((sender,_)=>{if(sender is ContextMenu menu&&watchedButton is not null&&
                    ReferenceEquals(menu.PlacementTarget,watchedButton))opened=menu;}),true);
            Exception? failure=null;
            ProcurementWindow? seen=null;
            SqlServerProcurement.ScopedBuySnapshot? prior=null;
            var phase=0;
            var watch=Stopwatch.StartNew();
            var missing="GMC-finalqa-no-buy-position-"+Guid.NewGuid().ToString("N");
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_) =>
            {
                var dialog=Application.Current.Windows.OfType<ProcurementWindow>().SingleOrDefault(w=>w.Owner==shell&&w.IsLoaded);
                if(dialog is null)return;
                try
                {
                    Need(seen is null||ReferenceEquals(seen,dialog),"unexpected replacement procurement dialog");
                    seen=dialog;
                    var pane=(ProcurementPane)Named<ContentControl>(dialog,"InlinePaneHost").Content;
                    var search=Named<TextBox>(pane,"ProcurementSearchBox");
                    var historyGrid=Named<DataGrid>(pane,"MovementHistoryGrid");
                    if(phase==0)
                    {
                        if(!Ready(pane,native))return;
                        Need(Visible(pane).SequenceEqual(AllIds(native)),"initial full actual view differs");
                        Console.WriteLine($"FINAL_QA_PROCUREMENT_TIMING menu_native_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        Select(pane,FirstPosition);
                        phase=1;watch.Restart();Named<Expander>(pane,"MovementHistoryExpander").IsExpanded=true;return;
                    }
                    if(phase==1)
                    {
                        if(!HistoryReady(pane,native,FirstPosition))return;
                        Console.WriteLine($"FINAL_QA_PROCUREMENT_TIMING first_movement_history_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        // Real consecutive selection events: only the last owner may publish.
                        Select(pane,SecondPosition);Select(pane,FirstPosition);Select(pane,SecondPosition);
                        phase=2;watch.Restart();return;
                    }
                    if(phase==2)
                    {
                        if(!HistoryReady(pane,native,SecondPosition))return;
                        Console.WriteLine($"FINAL_QA_PROCUREMENT_TIMING final_chaotic_selection_history_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        phase=3;watch.Restart();search.Text=missing;return;
                    }
                    if(phase==3)
                    {
                        if(!Ready(pane,native)||Visible(pane).Length!=0||
                            F<CancellationTokenSource?>(pane,"_historyCancellation") is not null) return;
                        Need(!GridSelectionScope.HasSelection(Named<DataGrid>(pane,"BuyGrid"))&&
                            F<ProcurementPreviewRow?>(pane,"_publishedMovementHistoryRow") is null&&historyGrid.ItemsSource is null&&
                            !Named<Button>(pane,"MovementDeleteButton").IsEnabled&&!Named<Button>(pane,"MovementEditButton").IsEnabled,
                            "hidden procurement row kept stale history/selection/action");
                        Console.WriteLine($"FINAL_QA_PROCUREMENT_TIMING empty_filter_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        phase=4;watch.Restart();Click(ButtonByCaption(pane,"\u041e\u0447\u0438\u0441\u0442\u0438\u0442\u044c"));return;
                    }
                    if(phase==4)
                    {
                        if(!Ready(pane,native)||search.Text.Length!=0||!Visible(pane).SequenceEqual(AllIds(native)))return;
                        Console.WriteLine($"FINAL_QA_PROCUREMENT_TIMING clear_filter_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        phase=5;watch.Restart();Select(pane,FirstPosition);return;
                    }
                    if(phase==5)
                    {
                        if(!HistoryReady(pane,native,FirstPosition))return;
                        watchedButton=ButtonByCaption(pane,"\u0415\u0449\u0451");opened=null;
                        phase=6;Click(watchedButton);return;
                    }
                    if(phase==6)
                    {
                        if(opened is null||!opened.IsOpen)return;
                        var menu=opened;var refresh=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"\u041e\u0431\u043d\u043e\u0432\u0438\u0442\u044c"));
                        Need(refresh.IsEnabled&&!menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"\u041e\u0442\u043c\u0435\u043d\u0438\u0442\u044c \u043c\u043e\u044e \u043f\u0440\u0430\u0432\u043a\u0443 \u0437\u0430\u043a\u0443\u043f\u043e\u043a")).IsEnabled&&
                            !menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"\u041f\u043e\u0432\u0442\u043e\u0440\u0438\u0442\u044c \u043c\u043e\u044e \u043f\u0440\u0430\u0432\u043a\u0443 \u0437\u0430\u043a\u0443\u043f\u043e\u043a")).IsEnabled,
                            "actual pristine journal refresh/Undo/Redo menu paint differs");
                        menu.IsOpen=false;watchedButton=null;opened=null;
                        prior=F<SqlServerProcurement.ScopedBuySnapshot>(pane,"_scopedBuySnapshot");
                        phase=7;watch.Restart();refresh.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,refresh));return;
                    }
                    if(phase==7)
                    {
                        if(ReferenceEquals(prior,F<SqlServerProcurement.ScopedBuySnapshot?>(pane,"_scopedBuySnapshot"))||
                            !Ready(pane,native))return;
                        Need(Selected(pane,FirstPosition),"actual Refresh lost selected native row still in view");
                        if(!HistoryReady(pane,native,FirstPosition))return;
                        Console.WriteLine($"FINAL_QA_PROCUREMENT_TIMING refresh_native_history_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        Need(!F<bool>(pane,"_batchBusy")&&!pane.HasPendingScopedBuyOutcome,
                            "read-only procurement action reserved writer");
                        phase=8;timer.Stop();dialog.Close();
                    }
                }
                catch(Exception ex){failure=ex;timer.Stop();dialog.Close();}
            };
            timer.Start();
            try
            {
                var menu=OpenMenu(shell,tree,CurrentNode());watch.Restart();
                menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,menu));
                Program.PumpUntil(()=>phase==8||failure is not null,"actual procurement modal read-only audit");
            }
            finally{timer.Stop();}
            if(failure is not null)throw failure;
            Need(phase==8&&seen is not null&&!Application.Current.Windows.OfType<ProcurementWindow>().Any(w=>w.Owner==shell),
                "actual procurement clean Close incomplete");
            var stale=OpenMenu(shell,tree,CurrentNode());
            Program.PumpUntil(()=>host.Content is EstimateView editor&&editor.CanTransferDocument,"settled source before stale menu");
            Named<RadioButton>(shell,"KpMode").IsChecked=true;
            Program.PumpUntil(()=>P<NavigationMode>(shell,"CurrentMode")==NavigationMode.Kp&&F<bool>(shell,"_ready"),
                "actual mode after captured procurement menu");
            stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,stale));
            Need(!F<bool>(shell,"_ownedTreeWorkspaceOpening")&&!Application.Current.Windows.OfType<ProcurementWindow>().Any(w=>w.Owner==shell),
                "expired procurement menu opened a wrong owner");
            var after=Native(cs,nonce,native.Buy.Cursor);
            Need(SameRows(after.Buy.Snapshot.Rows,native.Buy.Snapshot.Rows)&&
                after.Buy.Snapshot.Systems.SequenceEqual(native.Buy.Snapshot.Systems)&&after.First.SequenceEqual(native.First)&&
                after.Second.SequenceEqual(native.Second)&&RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==journal&&
                !File.Exists(guard.ReportPath),"actual read-only procurement audit changed native rows/journal");
            Console.WriteLine("FINAL_QA_PROCUREMENT_READ_RESULT actual_tree_menu=true actual_selected_history=true chaotic_last_owner=true empty_clear=true actual_more_refresh=true selection_retained=true own_history_disabled=true stale_menu_refused=true journal=0->0 native_unchanged=true meta_rev=0 external_shell_or_file_open=false timing=dispatcher_sample");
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
