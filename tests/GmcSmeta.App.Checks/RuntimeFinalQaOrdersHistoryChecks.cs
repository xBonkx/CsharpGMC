using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Isolation;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Read-only штатный object-card Orders history selection. Exact standard A
// native inventory pins below match the read-only, untouched original fixture.
// Never invokes the resolver on a selected row, the issuance route, chooser,
// template editor or external process. Existing app templates only; no setup DML.
internal static class RuntimeFinalQaOrdersHistoryChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private const int ObjectId=5,ExpectedPeople=23,ExpectedCompanies=2;
    private static readonly long[] ExpectedHistoryIds=[13,12,11,10,9,8];
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_ORDERS_HISTORY: "+why);
    }
    private static T F<T>(object target,string name)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,name);
    private static T P<T>(object target,string name)=>(T)target.GetType().GetProperty(name,Members)!.GetValue(target)!;
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual "+name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(35)).GetAwaiter().GetResult();

    private sealed record EntryMeta(string Name,long Length,long LastWriteTicks,FileAttributes Attributes);
    private sealed record TemplateMeta(long DirectoryWriteTicks,EntryMeta[] Files,EntryMeta? Settings);

    private static EntryMeta Meta(string file)
    {
        var entry=new FileInfo(file);
        Need(entry.Exists&&(entry.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))==0,
            "existing local template metadata not a regular file");
        return new(entry.Name,entry.Length,entry.LastWriteTimeUtc.Ticks,entry.Attributes);
    }

    private static TemplateMeta ExistingTemplateMetadata()
    {
        // Standard runtime must remain standard, not a Demo route. This
        // preflight guarantees app init only enumerates existing registered
        // defaults; no test-only path override and no template content read.
        Need(!IsolatedProfile.Active,"standard runtime profile required");
        var appData=Path.GetFullPath(IsolatedProfile.ApplicationData);
        var drive=Path.GetPathRoot(appData);
        Need(!string.IsNullOrEmpty(drive)&&!appData.StartsWith(@"\\",StringComparison.Ordinal)&&
            new DriveInfo(drive!).DriveType==DriveType.Fixed,"local application data required");
        var folder=Path.GetFullPath(PeopleDocuments.TemplatesFolder);
        Need(IsolatedProfile.IsUnredirectedProfilePath(drive!,appData)&&
            IsolatedProfile.IsUnredirectedProfilePath(appData,folder)&&Directory.Exists(folder),
            "existing non-reparse order template directory required; no creation allowed");
        var required=typeof(PeopleDocuments).Assembly.GetManifestResourceNames()
            .Where(n=>n.StartsWith("GmcSmeta.App.OrderTemplates.",StringComparison.Ordinal)&&
                n.EndsWith(".docx",StringComparison.OrdinalIgnoreCase))
            .Select(n=>n["GmcSmeta.App.OrderTemplates.".Length..]).ToArray();
        Need(required.Length>0&&required.All(n=>Path.GetFileName(n)==n),"embedded default template list unavailable");
        var files=Directory.EnumerateFiles(folder,"*.docx").Select(p=>
        {
            Need(IsolatedProfile.IsUnredirectedProfilePath(folder,p),"template entry redirected");
            return Meta(p);
        }).OrderBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        Need(required.All(n=>files.Count(f=>f.Name.Equals(n,StringComparison.OrdinalIgnoreCase))==1),
            "some embedded order defaults are absent: refuse before window to avoid file creation");
        var settings=Path.Combine(appData,"GMC-Smeta-Next","orders-off.json");
        Need(IsolatedProfile.IsUnredirectedProfilePath(appData,settings),"order preference path redirected");
        return new(Directory.GetLastWriteTimeUtc(folder).Ticks,files,File.Exists(settings)?Meta(settings):null);
    }
    private static bool SameTemplates(TemplateMeta a,TemplateMeta b)=>a.DirectoryWriteTicks==b.DirectoryWriteTicks&&
        a.Files.SequenceEqual(b.Files)&&Equals(a.Settings,b.Settings);
    private static bool Same(SqlOrderIssueCommand.Snapshot a,SqlOrderIssueCommand.Snapshot b)=>
        a.ObjectId==b.ObjectId&&a.DocumentId==b.DocumentId&&Equals(a.Site,b.Site)&&
        string.Equals(a.SiteState,b.SiteState,StringComparison.Ordinal)&&a.DocumentState==b.DocumentState&&
        a.People.SequenceEqual(b.People)&&a.Companies.SequenceEqual(b.Companies)&&a.History.SequenceEqual(b.History)&&
        a.PersonStates.OrderBy(kv=>kv.Key).SequenceEqual(b.PersonStates.OrderBy(kv=>kv.Key))&&
        a.CompanyStates.OrderBy(kv=>kv.Key).SequenceEqual(b.CompanyStates.OrderBy(kv=>kv.Key))&&
        a.Cursor.IsSameCompletedCheckpoint(b.Cursor);

    internal static int Run(string manifestPath,bool requireFixed)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;MainWindow? shell=null;
        try
        {
            Need(ObjectId>0&&ExpectedPeople>=0&&ExpectedCompanies>=0&&
                ExpectedHistoryIds.All(id=>id>0)&&ExpectedHistoryIds.Distinct().Count()==ExpectedHistoryIds.Length,
                "exact native inventory pins not populated");
            // Fail before even constructing real windows when opening this
            // dialog would have to create default app template files.
            var templateBefore=ExistingTemplateMetadata();
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var cs=lease.ConnectionString;var nonce=lease.Nonce;
            Need(nonce=="f760f0006bf9444e812ea1c1b722ccd9"&&lease.Cursor.ProtocolEpoch==Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f")&&!lease.Cursor.IsPartial,
                "wrong exact A deployment/epoch");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var journal=RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce);
            Need(journal==0&&lease.Objects.Single(o=>o.Id==ObjectId).Archived==false,"supplied A owner/journal not pristine");
            var expected=Await(SqlOrderIssueCommand.CaptureOwnedSchema32Async(cs,nonce,ObjectId,null,lease.Cursor));
            Need(expected.ObjectId==ObjectId&&expected.DocumentId is null&&expected.Site.Id==ObjectId&&
                expected.Site.Folder==""&&expected.Site.LegalAgreementRequired&&expected.Site.AgreementId==3&&
                expected.Site.AgreementCompanyId==2&&expected.DocumentState=="none"&&
                expected.People.Count==ExpectedPeople&&expected.Companies.Count==ExpectedCompanies&&
                expected.History.Select(h=>h.Id).SequenceEqual(ExpectedHistoryIds)&&
                expected.History.All(h=>h.ObjectId==ObjectId&&h.Kind=="order")&&
                expected.Cursor.IsSameCompletedCheckpoint(lease.Cursor),"exact native orders inventory differs");
            Console.WriteLine($"FINAL_QA_ORDERS_BASELINE object={ObjectId} history={expected.History.Count} people={expected.People.Count} companies={expected.Companies.Count} folder_empty=true existing_template_preflight=true journal=0");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-orders-history-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"native order workspace");
            Need(init.GetAwaiter().GetResult(),"supplied A workspace failed");
            Named<RadioButton>(shell,"ContractsMode").IsChecked=true;
            var tree=Named<TreeView>(shell,"NavigationTree");
            var node=RuntimeArchivedAttachmentMenuChecks.Expand(tree.Items)
                .Single(n=>n.Tag is ObjectRow obj&&obj.Id==ObjectId&&!obj.Archived);
            node.IsSelected=true;
            var host=Named<ContentControl>(shell,"PageHost");var entry=Named<Button>(shell,"ObjectOrdersButton");
            Program.PumpUntil(()=>ReferenceEquals(host.Content,shell.FindName("ObjectPage"))&&
                F<ObjectRow?>(shell,"_selectedObject") is { } selected&&selected.Id==ObjectId&&!selected.Archived&&
                F<int?>(shell,"_displayedObjectId")==ObjectId&&!F<bool>(shell,"_objectCardTransitionPending")&&
                entry.IsLoaded&&entry.IsVisible&&entry.IsEnabled,"actual object-card Orders button ready");
            Need(node.IsSelected,"actual object tree selection lost");
            using var watchdog=new System.Threading.Timer(_=>
            {
                Console.Error.WriteLine("FINAL_QA_ORDERS_HISTORY timeout in isolated read-only check");
                Console.Error.Flush();Environment.Exit(1);
            },null,TimeSpan.FromSeconds(145),Timeout.InfiniteTimeSpan);
            Exception? failure=null;OrdersWindow? seen=null;bool finished=false;
            var watch=Stopwatch.StartNew();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>
            {
                var dialog=Application.Current.Windows.OfType<OrdersWindow>().SingleOrDefault(w=>w.Owner==shell&&w.IsLoaded);
                if(dialog is null)return;
                try
                {
                    Need(seen is null||ReferenceEquals(seen,dialog),"unexpected replacement order dialog");
                    seen=dialog;
                    if(F<bool>(dialog,"_initializing")||F<CancellationTokenSource?>(dialog,"_initialCancellation") is not null||
                        F<SqlOrderIssueCommand.Snapshot?>(dialog,"_scopedBasis") is not { } basis)
                    {
                        if(watch.Elapsed>TimeSpan.FromSeconds(35))throw new TimeoutException("native orders initialization");
                        return;
                    }
                    timer.Stop();
                    Need(dialog.ScopedAdmissionCurrent&&F<long>(dialog,"_objectId")==ObjectId&&F<long?>(dialog,"_documentId") is null&&
                        Same(basis,expected)&&Named<FrameworkElement>(dialog,"OrderContent").IsEnabled,
                        "actual order modal owner/native basis differs");
                    var history=Named<ListBox>(dialog,"OrderHistory");
                    var open=Named<Button>(dialog,"OpenHistoryButton");
                    var make=Named<Button>(dialog,"MakeButton");
                    var status=Named<TextBlock>(dialog,"StatusInfo");
                    Need(history.Items.Cast<object>().Select(item=>P<AccessHistory>(item,"History")).SequenceEqual(expected.History)&&
                        history.SelectedIndex==-1&&history.SelectedItem is null,"actual native order history initial selection/rows differ");
                    open.BringIntoView();dialog.UpdateLayout();
                    Need(open.IsVisible&&open.IsEnabled==!requireFixed,"initial unselected action availability differs from expected baseline/fixed behavior");
                    var label=open.Content;var oldStatus=status.Text;var makeBefore=make.IsEnabled;
                    void RefusedNoResolution()
                    {
                        Need(history.SelectedIndex==-1&&history.SelectedItem is null,"unsafe history selection before refusal test");
                        // Baseline button is actually enabled; fixed forced
                        // event is a guarded negative control. Never click a
                        // selected native row, even if it is enabled.
                        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,open));
                        Need(F<CancellationTokenSource?>(dialog,"_historyOpenCancellation") is null&&
                            Equals(open.Content,label)&&status.Text==oldStatus&&make.IsEnabled==makeBefore&&
                            !F<bool>(dialog,"_issuing")&&!F<bool>(dialog,"_folderActionBusy"),"unselected action entered resolver/folder/writer or changed UI");
                    }
                    RefusedNoResolution();
                    bool selectedControl=false;
                    if(history.Items.Count>0)
                    {
                        history.SelectedIndex=0; // real ListBox SelectionChanged
                        Need(ReferenceEquals(history.SelectedItem,history.Items[0])&&open.IsEnabled&&
                            F<CancellationTokenSource?>(dialog,"_historyOpenCancellation") is null,"current native history row should be selectable/open paint only");
                        selectedControl=true;
                        history.SelectedIndex=-1;
                        Need(open.IsEnabled==!requireFixed,"deselected action availability differs from baseline/fixed behavior");
                        RefusedNoResolution();
                    }
                    Need(F<object?>(dialog,"_pendingScopedOrder") is null&&!F<bool>(dialog,"_registrationUncertain"),
                        "read-only history created order pending/recovery");
                    Console.WriteLine($"FINAL_QA_ORDERS_MODAL exact_owner=true native_history={history.Items.Count} initial_no_selection=true initial_enabled={!requireFixed} inert_no_resolver=true selected_positive_paint={selectedControl} deselected_rejected={selectedControl} deselected_enabled={(selectedControl?(!requireFixed).ToString():"not_applicable")} ready_dispatcher_ms={watch.Elapsed.TotalMilliseconds:F2}");
                    finished=true;
                    Named<Button>(dialog,"CloseButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch(Exception ex){failure=ex;timer.Stop();dialog.Close();}
            };
            timer.Start();
            try{entry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,entry));}
            finally{timer.Stop();}
            if(failure is not null)throw failure;
            Need(finished&&seen is not null&&!Application.Current.Windows.OfType<OrdersWindow>().Any(w=>w.Owner==shell),
                "actual order modal did not complete and close");
            var after=Await(SqlOrderIssueCommand.CaptureOwnedSchema32Async(cs,nonce,ObjectId,null,expected.Cursor));
            Need(Same(after,expected)&&RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==journal&&!File.Exists(guard.ReportPath)&&
                SameTemplates(templateBefore,ExistingTemplateMetadata()),"read-only orders/history/template metadata changed");
            Console.WriteLine($"FINAL_QA_ORDERS_HISTORY_RESULT mode={(requireFixed?"fixed":"baseline")} actual_object_orders_button=true exact_native_scope=true initial_selection_action_correct={requireFixed} native_selection_control={ExpectedHistoryIds.Length>0} inert_unselected=true clean_close=true journal=0->0 native_unchanged=true meta_rev=0 existing_templates_metadata_unchanged=true history_resolver_started=false issue_export_or_external_shell=false timing=dispatcher_sample");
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
