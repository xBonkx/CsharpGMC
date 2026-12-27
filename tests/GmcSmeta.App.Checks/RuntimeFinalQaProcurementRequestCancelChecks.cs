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

// Native mounted supplier-request button: pending filter refusal and actual Close.
// Never invoke Make, exporter, marking delegate or an external file.
internal static class RuntimeFinalQaProcurementRequestCancelChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private const int ObjectId=5,DocumentId=5,ExpectedRows=426;
    private const long FirstPosition=2767,SecondPosition=2768;
    private const string PendingMessage="\u0421\u043d\u0430\u0447\u0430\u043b\u0430 \u0437\u0430\u0432\u0435\u0440\u0448\u0438\u0442\u0435 \u0432\u0432\u043e\u0434 \u0438 \u043e\u0431\u043d\u043e\u0432\u0438\u0442\u0435 \u0437\u0430\u043a\u0443\u043f\u043a\u0438.";
    private const string PreparingMessage="\u041f\u043e\u0434\u0433\u043e\u0442\u043e\u0432\u043a\u0430 \u0437\u0430\u044f\u0432\u043a\u0438 \u043f\u043e\u0441\u0442\u0430\u0432\u0449\u0438\u043a\u0443\u2026";
    private const string CancelledMessage="\u0424\u043e\u0440\u043c\u0438\u0440\u043e\u0432\u0430\u043d\u0438\u0435 \u0437\u0430\u044f\u0432\u043a\u0438 \u043e\u0442\u043c\u0435\u043d\u0435\u043d\u043e.";
    private const string RequestCaption="\u0417\u0430\u044f\u0432\u043a\u0430 \u043f\u043e\u0441\u0442\u0430\u0432\u0449\u0438\u043a\u0443";
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_PROCUREMENT_REQUEST_CANCEL: "+why);
    }
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T P<T>(object target,string name)=>(T)target.GetType().GetProperty(name,Members)!.GetValue(target)!;
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual "+name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(35)).GetAwaiter().GetResult();

    private static ProcurementRequestPlanner.ReportSnapshot Native(string cs,string nonce,SqlWriteFeedCursor floor)
    {
        var report=Await(Task.Run(()=>ProcurementRequestPlanner.ReadOwnedReportOnWorker(cs,nonce,DocumentId,
            ProcurementRequestPlanner.ReportKind.Supplier,floor)));
        Need(report.ExportOwner is {ContractId:DocumentId,ObjectId:ObjectId,CompanyId:2,
                Kind:ProcurementRequestPlanner.ReportKind.Supplier} &&
            ProcurementRequestPlanner.SupplierWorkbookOwnerCurrent(report,ObjectId,floor)&&
            report.ReadCursor is {IsPartial:false} cursor&&cursor.IsCompletedContinuationOf(floor)&&
            report.Rows.Count==ExpectedRows&&report.Rows.All(r=>!r.Work&&!r.OutOfKp)&&
            report.Rows.Select(r=>r.PositionId).Distinct().Count()==ExpectedRows&&
            report.Rows.Single(r=>r.PositionId==FirstPosition) is {ParentPositionId:null,ProcurementId:>0}&&
            report.Rows.Single(r=>r.PositionId==SecondPosition) is {ParentPositionId:null,ProcurementId:null}&&
            report.RequestBasis is null,"exact native report/owner/selected rows not admitted");
        return report;
    }
    private static bool SameRow(SqlServerProcurement.BuyRow a,SqlServerProcurement.BuyRow b)=>
        a.Flags.SequenceEqual(b.Flags)&&(a with {Flags=b.Flags})==b;
    private static bool SameReport(ProcurementRequestPlanner.ReportSnapshot a,ProcurementRequestPlanner.ReportSnapshot b)=>
        a.ExportOwner==b.ExportOwner&&a.Document==b.Document&&a.Number==b.Number&&a.Rows.Count==b.Rows.Count&&
        a.Rows.Zip(b.Rows).All(pair=>SameRow(pair.First,pair.Second))&&a.Children.SetEquals(b.Children)&&
        a.ReadKinds is { } kinds&&b.ReadKinds is { } other&&kinds.SetEquals(other)&&
        a.ReadCursor?.IsCompletedContinuationOf(b.ReadCursor)==true&&a.RequestBasis is null&&b.RequestBasis is null;
    private static long[] Ids(IEnumerable<long> seq)=>seq.OrderBy(id=>id).ToArray();
    private static long[] Visible(ProcurementPane pane)=>Ids(Named<DataGrid>(pane,"BuyGrid").Items.OfType<ProcurementPreviewRow>().Select(r=>r.PositionId));
    private static bool Ready(ProcurementPane pane,ProcurementRequestPlanner.ReportSnapshot native,string query)
    {
        if(!pane.IsLoaded||!pane.IsVisible||!pane.IsEnabled||!P<bool>(pane,"ScopedBuyReportReady")||
            F<bool>(pane,"_controlExportBusy")||
            F<SqlServerProcurement.ScopedBuySnapshot?>(pane,"_scopedBuySnapshot") is not { } basis||
            Named<TextBox>(pane,"ProcurementSearchBox").Text!=query)return false;
        Need(F<int>(pane,"_contractId")==DocumentId&&basis.ContractId==DocumentId&&
            basis.Cursor.IsCompletedContinuationOf(native.ReadCursor)&&basis.Snapshot.Rows.Count==ExpectedRows&&
            basis.Snapshot.Rows.Select(r=>r.PositionId).SequenceEqual(native.Rows.Select(r=>r.PositionId)),
            "actual complete procurement scope differs from native report");
        return query.Length==0?Visible(pane).SequenceEqual(Ids(native.Rows.Select(r=>r.PositionId))):
            Visible(pane).Length==0;
    }
    private static void Select(ProcurementPane pane,long id)
    {
        var grid=Named<DataGrid>(pane,"BuyGrid");
        var row=grid.Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==id);
        grid.ScrollIntoView(row);grid.UpdateLayout();
        var column=grid.Columns.Where(c=>c.Visibility==Visibility.Visible&&c.IsReadOnly).OrderBy(c=>c.DisplayIndex).First();
        Need(GridSelectionScope.SelectSingleCell(grid,new DataGridCellInfo(row,column)),"actual procurement cell selection not admitted");
    }
    private static Button ButtonByCaption(FrameworkElement owner,string caption)=>RuntimeArchivedAttachmentMenuChecks.Descendants<Button>(owner)
        .Single(b=>Equals(b.Content,caption));
    private static void Click(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible,"actual button inaccessible");
        ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();
    }
    private static MenuItem OpenMenu(MainWindow shell,TreeView tree,TreeViewItem node)=>
        (MenuItem)typeof(RuntimeArchivedAttachmentMenuChecks).GetMethod("OpenMenu",BindingFlags.Static|BindingFlags.NonPublic)!
            .Invoke(null,[shell,tree,node,"\u0417\u0430\u043a\u0443\u043f\u043a\u0438 (\u043a\u043e\u043d\u0442\u0440\u043e\u043b\u044c \u043e\u0431\u043e\u0440\u0443\u0434\u043e\u0432\u0430\u043d\u0438\u044f)\u2026"])!;

    internal static int Run(string manifestPath,bool requireFixed)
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
            var owner=lease.Documents.Single(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&
                d.Kind=="main"&&d.Locked&&d.CompanyId==2&&d.BaseContractId is null&&
                !d.IsStage&&!d.StageRest&&!d.IsKpArchived&&d.LegalIdentity?.AgreementId==3);
            Need(lease.Objects.Single(o=>o.Id==ObjectId).Archived==false,"exact active object preflight differs");
            var native=Native(cs,nonce,lease.Cursor);
            Console.WriteLine($"FINAL_QA_REQUEST_BASELINE object={ObjectId} document={DocumentId} locked=true rows={native.Rows.Count} journal=0 expect_fixed={requireFixed}");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-procurement-request-cancel-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"native request workspace");
            Need(init.GetAwaiter().GetResult(),"supplied A workspace failed");

            using var watchdog=new System.Threading.Timer(_=>
            {
                Console.Error.WriteLine("FINAL_QA_PROCUREMENT_REQUEST_CANCEL timeout in private read-only test");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(150),Timeout.InfiniteTimeSpan);
            Named<RadioButton>(shell,"ContractsMode").IsChecked=true;
            var tree=Named<TreeView>(shell,"NavigationTree");
            TreeViewItem CurrentNode()=>RuntimeArchivedAttachmentMenuChecks.Expand(tree.Items)
                .Single(n=>n.Tag is DocRow {Id:DocumentId,ObjectId:ObjectId});
            CurrentNode().IsSelected=true;
            var host=Named<ContentControl>(shell,"PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView editor&&shell.IsCurrentEstimatePage(DocumentId,ObjectId,editor)&&
                editor.CanOpenOwnedFiles(cs,nonce)&&editor.MatchesDocumentIdentity(owner),"actual contract ready for request menu");

            Exception? failure=null;
            ProcurementWindow? seen=null;
            ProcurementRequestDialog? requestDialog=null;
            ProcurementPane? capturedPane=null;
            Button? capturedRequestButton=null;
            var pendingUnchanged=false;var pendingReason=false;var cancelStuck=false;var cancelledStatus=false;
            var phase=0;
            var watch=Stopwatch.StartNew();
            var missing="GMC-finalqa-no-request-"+Guid.NewGuid().ToString("N");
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
                    var footer=Named<TextBlock>(pane,"FooterText");
                    var request=ButtonByCaption(pane,RequestCaption);
                    if(phase==0)
                    {
                        if(!Ready(pane,native,""))return;
                        capturedPane=pane;capturedRequestButton=request;
                        Console.WriteLine($"FINAL_QA_REQUEST_TIMING menu_native_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        Select(pane,FirstPosition);
                        search.Text=missing;
                        Need(F<bool>(pane,"_categoryRefreshPending")&&!P<bool>(pane,"ScopedBuyReportReady")&&
                            request.IsEnabled&&request.IsVisible&&!F<bool>(pane,"_controlExportBusy"),
                            "actual pending filter/available button control absent");
                        var before=footer.Text;
                        // Actual routed Click on the enabled control in the same
                        // Dispatcher turn as the real TextChanged/debounce; no sleep
                        // or mutation of private admission flags.
                        request.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,request));
                        pendingUnchanged=footer.Text==before;
                        pendingReason=footer.Text==PendingMessage;
                        Need(!F<bool>(pane,"_controlExportBusy")&&
                            !Application.Current.Windows.OfType<ProcurementRequestDialog>().Any(w=>w.Owner==dialog),
                            "pending-filter request admitted a report");
                        Console.WriteLine($"FINAL_QA_REQUEST_PENDING click_enabled=true report_refused=true status_unchanged={pendingUnchanged} explicit_reason={pendingReason}");
                        phase=1;return;
                    }
                    if(phase==1)
                    {
                        if(!Ready(pane,native,missing))return;
                        phase=2;watch.Restart();Click(ButtonByCaption(pane,"\u041e\u0447\u0438\u0441\u0442\u0438\u0442\u044c"));return;
                    }
                    if(phase==2)
                    {
                        if(!Ready(pane,native,""))return;
                        Select(pane,FirstPosition);
                        phase=3;watch.Restart();Click(request);return;
                    }
                    if(phase==3)
                    {
                        var child=Application.Current.Windows.OfType<ProcurementRequestDialog>()
                            .SingleOrDefault(w=>w.Owner==dialog&&w.IsLoaded);
                        if(child is null)return;
                        requestDialog=child;
                        Need(child.Title==RequestCaption&&child.ScopedPublication is { } publication&&
                            publication.Connection==cs&&publication.Nonce==nonce&&
                            publication.OwnerCurrent()&&publication.ReadFloor() is { } liveFloor&&
                            ProcurementRequestPlanner.SupplierWorkbookOwnerCurrent(publication.Report,ObjectId,liveFloor)&&
                            SameReport(publication.Report,native)&&
                            ReferenceEquals(F<IReadOnlyList<SqlServerProcurement.BuyRow>>(child,"_source"),publication.Report.Rows)&&
                            F<ProcurementRequestPlanner.DocumentInfo>(child,"_document")==native.Document&&
                            F<IReadOnlySet<long>>(child,"_children").SetEquals(native.Children),
                            "actual supplier preview report/owner/current floor differs from exact native projection");
                        Need(F<bool>(pane,"_controlExportBusy")&&footer.Text==PreparingMessage&&
                            !child.FileSaved&&child.MarkedIds.Count==0&&child.PreparedMarking is null&&
                            F<CancellationTokenSource?>(child,"_ownedSave") is null,
                            "actual supplier preview unexpectedly started file/marking");
                        Console.WriteLine($"FINAL_QA_REQUEST_DIALOG actual_modal=true exact_report_rows={native.Rows.Count} owner_current=true no_file=true ready_ms={watch.Elapsed.TotalMilliseconds:F2}");
                        phase=4;Click(ButtonByCaption(child,"\u0417\u0430\u043a\u0440\u044b\u0442\u044c"));return;
                    }
                    if(phase==4)
                    {
                        if(F<bool>(pane,"_controlExportBusy")||
                            Application.Current.Windows.OfType<ProcurementRequestDialog>().Any(w=>w.Owner==dialog))return;
                        Need(requestDialog is not null&&!requestDialog.FileSaved&&requestDialog.MarkedIds.Count==0&&
                            requestDialog.PreparedMarking is null&&!pane.HasPendingScopedBuyOutcome,
                            "Cancel prepared a file or reserved write");
                        cancelStuck=footer.Text==PreparingMessage;
                        cancelledStatus=footer.Text==CancelledMessage;
                        Console.WriteLine($"FINAL_QA_REQUEST_CANCEL actual_close=true busy=false preparing_stuck={cancelStuck} cancelled_status={cancelledStatus}");
                        phase=5;timer.Stop();dialog.Close();
                    }
                }
                catch(Exception ex)
                {
                    failure=ex;timer.Stop();requestDialog?.Close();dialog.Close();
                }
            };
            timer.Start();
            try
            {
                var menu=OpenMenu(shell,tree,CurrentNode());watch.Restart();
                menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,menu));
                Program.PumpUntil(()=>phase==5||failure is not null,"actual procurement request modal/cancel audit");
            }
            finally{timer.Stop();}
            if(failure is not null)throw failure;
            Need(phase==5&&seen is not null&&capturedPane is not null&&capturedRequestButton is not null&&
                !Application.Current.Windows.OfType<ProcurementWindow>().Any(w=>w.Owner==shell),
                "actual procurement parent clean Close incomplete");
            Program.PumpUntil(()=>!capturedPane!.IsLoaded,"retired procurement request owner");
            // Force the retained control's real event after Unloaded. It is
            // not a user-visible enabled action and must never revive the report.
            capturedRequestButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,capturedRequestButton));
            Need(!F<bool>(capturedPane!,"_controlExportBusy")&&
                !Application.Current.Windows.OfType<ProcurementRequestDialog>().Any(),
                "retired request owner revived a modal/report");

            var after=Native(cs,nonce,native.ReadCursor!);
            Need(SameReport(after,native)&&RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==journal&&
                !File.Exists(guard.ReportPath),"actual supplier report/cancel changed native rows/journal");
            Console.WriteLine($"FINAL_QA_REQUEST_RESULT actual_pending_click=true pending_inert={pendingUnchanged} pending_reason={pendingReason} actual_cancel=true cancel_stuck={cancelStuck} cancel_status={cancelledStatus} retired_owner_refused=true journal=0->0 native_unchanged=true meta_rev=0 external_shell_or_file_open=false timing=dispatcher_sample");
            Need(requireFixed?(!pendingUnchanged&&pendingReason&&!cancelStuck&&cancelledStatus):
                (pendingUnchanged&&!pendingReason&&cancelStuck&&!cancelledStatus),
                requireFixed?"fixed pending/Cancel status not observed":"baseline two inert/stuck symptoms did not reproduce");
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
