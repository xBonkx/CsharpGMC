using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Isolation;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A direct KP stage is not a KS owner. Select its genuine file in the KP tree,
// independently of the MAIN -> annex -> act visit on this same test fixture.
internal static class OwnedFixedStageOpeningChecks
{
    private const int Roots = 2500;
    private static object? F(object owner,string field) => owner.GetType()
        .GetField(field,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(owner);
    private static void Need(bool ok,string reason)
    { if(!ok) throw new InvalidOperationException(reason); }

    private static string[] Footer(EstimateView page) => new[]{"MaterialsText","TotalText","VatText","TotalCaption","TotalsSummary"}
        .Select(name=>((TextBlock)page.FindName(name)).Text).ToArray();
    private static void VerifyFooter(string[] actual,EstimateDocument native,bool preview)
    {
        var labels=EstimateView.FormatEstimateMoneyLabels(native,false);
        var suffix=preview?" (загрузка)":"";
        Need(actual.SequenceEqual(new[]{labels.Materials,labels.Total,labels.Vat,labels.Caption+suffix,labels.Compact+suffix}),
            preview?"first footer differs from native stage":"confirmed footer differs from native owner");
    }
    private static bool SameRow(EstimateRow a,EstimateRow b) => a.Id==b.Id && a.Kind==b.Kind && a.SystemId==b.SystemId &&
        a.ParentSystemId==b.ParentSystemId && a.ParentPositionId==b.ParentPositionId && a.IsSub==b.IsSub &&
        a.Num==b.Num && a.Name==b.Name && a.Unit==b.Unit && a.Qty==b.Qty && a.Price==b.Price && a.Amount==b.Amount &&
        a.WorkPrice==b.WorkPrice && a.PurchasePrice==b.PurchasePrice && a.OutOfKp==b.OutOfKp && a.Note==b.Note;
    private static void SameRows(IEnumerable<EditableEstimateRow> actual,IEnumerable<EstimateRow> expected)
    {
        var a=actual.ToArray();var b=expected.ToArray();
        Need(a.Length==b.Length && a.Zip(b).All(pair=>!pair.First.IsVirtual && !pair.First.IsPendingInsert &&
            !pair.First.IsGroup && SameRow(pair.First.Source,pair.Second)),"visible rows differ from independent native stage rows");
    }
    private static bool Ready(EstimateView page,DocRow doc,SqlWriteFeedCursor floor) =>
        page.MatchesDocumentMetadata(doc) && !page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites &&
        !page.HasCellRecovery && page.CanReuseCacheRevision(page.ServerRevision) && F(page,"_initialEstimateOpening") is null &&
        page.ScopedCursor?.IsSameCompletedCheckpoint(floor)==true && F(page,"_scopedFeedCursor") is SqlWriteFeedCursor observed &&
        observed.IsSameCompletedCheckpoint(floor) && F(page,"_estimate") is EstimateDocument image && image.ContractId==doc.Id;

    internal static int Run(string path,string mode)
    {
        var step="manifest";
        Application? app=null;MainWindow? window=null;
        OwnedKsOpeningChecks.PrefixProbe<EditableEstimateRow>? probe=null;
        string? failure=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        var oldTrace=Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR");
        try
        {
            Need(mode is "complete" or "switch" or "cancel" or "materials","unknown mode");
            bool completeMode=mode is "complete" or "materials";
            using var manifest=JsonDocument.Parse(File.ReadAllText(path));
            var root=manifest.RootElement;
            string S(string key)=>root.GetProperty(key).GetString()??"";
            var nonce=S("Nonce");var instance=S("Instance");var server=S("ServerIdentity");var database=S("Database");
            var epoch=Guid.ParseExact(S("Epoch"),"N");var guid=Guid.Parse(S("DatabaseGuid"));
            Need(S("Status")=="PASS" && S("FixtureProfile")=="strict-ks-linked-fixed-child-opening-v1" &&
                Regex.IsMatch(instance,@"\AGmcSqlConcur_[0-9a-f]{8}\z") && SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) &&
                database=="GmcSmetaPilot_SqlConcur_"+nonce[..12] && server.Length>0 && guid!=Guid.Empty &&
                epoch!=Guid.Empty && S("Epoch")==epoch.ToString("N"),"fresh fixed-child fixture required");
            var ids=root.GetProperty("KsOpening");int id=ids.GetProperty("FixedChild").GetInt32(),
                parent=ids.GetProperty("Document").GetInt32(),overview=ids.GetProperty("Overview").GetInt32();
            var agreement=ids.GetProperty("Agreement").GetInt64();
            Need(ids.GetProperty("Roots").GetInt32()==Roots && agreement>0 && new[]{id,parent,overview}.Distinct().Count()==3 &&
                Math.Min(id,Math.Min(parent,overview))>0,"invalid fixed-stage owner chain");
            var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\"+instance,InitialCatalog=database,IntegratedSecurity=true,
                Encrypt=false,Pooling=false,Enlist=false,ConnectRetryCount=0}.ConnectionString;
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            Environment.SetEnvironmentVariable(SqlStrictMetaRevGuard.Switch,"1");
            Environment.SetEnvironmentVariable("GMC_S01_DIAGNOSTIC_CASE_ID",Guid.NewGuid().ToString("N"));
            EstimateUiSettings.CheckProfileDirectory=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
                "gmc-fixed-stage-opening-"+Guid.NewGuid().ToString("N"))).FullName;
            // Existing SQL/worker/publish phase diagnostics; no artificial delay or timer.
            // Keep each visit separate beside the verified fixture.
            var trace=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,
                "fixed-stage-"+mode+"-"+Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR",trace);
            Console.WriteLine($"FIXED_STAGE_TRACE mode={mode} pid={Environment.ProcessId} directory={Path.GetFileName(trace)}");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(cs,nonce,epoch,timeout.Token).GetAwaiter().GetResult();
            var stage=lease.Documents.Single(d=>d.Id==id);var annex=lease.Documents.Single(d=>d.Id==parent);
            Need(stage is {Kind:"kp",StageRest:false,StageNo:1,BaseContractId:null,Locked:false,IsKpArchived:false,Positions:Roots} &&
                stage.IsStage && stage.StageOf==parent && stage.LegalIdentity?.AgreementId==agreement &&
                annex is {Kind:"dop",IsStage:false,Positions:Roots} && annex.LegalIdentity?.AgreementId==agreement && annex.BaseContractId==overview &&
                lease.Documents.Single(d=>d.Id==overview) is {Kind:"main",BaseContractId:null} main &&
                main.LegalIdentity?.AgreementId==agreement && main.ObjectId==annex.ObjectId && stage.ObjectId==main.ObjectId &&
                !lease.Objects.Single(o=>o.Id==stage.ObjectId).Archived && lease.Cursor.ProtocolEpoch==epoch,
                "wrong stage, parent, legal owner or workspace");
            var alternate=lease.Documents.Single(d=>d.Number=="R66 isolated draft 0" && d.Kind=="kp" && !d.IsStage);
            Need(alternate.ObjectId!=stage.ObjectId && !alternate.IsKpArchived && !alternate.Locked,"wrong switch target");

            // No table content or monetary oracle read before first paint. Assert the exact server/zero
            // journal before and after the visit. The full independent SQL oracle is outside the timings.
            EstimateDocument? NativeRead(int? doc) => SqlFeedSnapshot.RunOwnedSchema32OnWorker<EstimateDocument?>(cs,nonce,(conn,tx,ct)=>
            {
                var current=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:lease.Cursor);
                Need(!current.HistoryLost && current.Cursor.IsSameCompletedCheckpoint(lease.Cursor),"owned checkpoint moved");
                using(var cmd=new SqlCommand("""
                    SELECT CONVERT(nvarchar(128),@@SERVERNAME),database_guid,(SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations)
                    FROM sys.database_recovery_status WHERE database_id=DB_ID();
                    """,conn,tx))
                using(var r=cmd.ExecuteReader())
                    Need(r.Read() && r.GetString(0)==server && r.GetGuid(1)==guid && r.GetInt64(2)==0 && !r.Read() && !r.NextResult(),
                        "wrong DB GUID, server or nonzero journal");
                if(doc is null)return null;
                if(doc==id)
                {
                    using var cmd=new SqlCommand("""
                        SELECT COUNT_BIG(*),COUNT(DISTINCT p.stage_src),COUNT(DISTINCT s.stage_sys_src),SUM(p.qty*p.price)
                        FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                        JOIN dbo.positions orig ON orig.id=p.stage_src JOIN dbo.systems src ON src.id=orig.system_id AND src.id=s.stage_sys_src
                        WHERE s.contract_id=@child AND src.contract_id=@parent AND p.parent_id IS NULL AND orig.parent_id IS NULL
                            AND p.qty=1 AND orig.qty=10 AND p.price=orig.price AND p.out_of_kp=0 AND orig.out_of_kp=0;
                        """,conn,tx);
                    cmd.Parameters.Add("@child",SqlDbType.BigInt).Value=id;cmd.Parameters.Add("@parent",SqlDbType.BigInt).Value=parent;
                    using var r=cmd.ExecuteReader();
                    Need(r.Read() && r.GetInt64(0)==Roots && r.GetInt32(1)==Roots && r.GetInt32(2)==2 &&
                        Convert.ToDecimal(r.GetValue(3))==53437.50m && !r.Read() && !r.NextResult(),"native copy lineage or sale amount changed");
                }
                return EstimateReader.LoadSqlAsync(conn,doc.Value,ct,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
            },default);
            step="startup";
            NativeRead(null);
            IsolatedProfile.ConfigureOwnedProcess(lease);
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();
            Exception? uiError=null;
            app.DispatcherUnhandledException+=(_,e)=>{uiError=e.Exception;e.Handled=true;};
            window=new MainWindow(lease){Width=1440,Height=900,WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false};
            window.InitializeWorkspaceNavigation();window.Show();
            var init=window.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted||uiError is not null,"owned stage workspace");
            Need(init.IsCompletedSuccessfully && init.Result && uiError is null,"workspace failed");
            ((RadioButton)window.FindName("KpMode")).IsChecked=true;
            var tree=(TreeView)window.FindName("NavigationTree");var host=(ContentControl)window.FindName("PageHost");
            TreeViewItem FindFile(DocRow owner)
            {
                var (year,obj)=tree.Items.OfType<TreeViewItem>().SelectMany(y=>y.Items.OfType<TreeViewItem>()
                    .Where(i=>i.Tag is ObjectRow o && o.Id==owner.ObjectId).Select(i=>(y,i))).Single();
                year.IsExpanded=true;obj.IsExpanded=true;
                Program.PumpUntil(()=>obj.Items.OfType<TreeViewItem>().Any(n=>n.Tag is DocRow d && d.Id==owner.Id),"visible owned KP node");
                var node=obj.Items.OfType<TreeViewItem>().Single(n=>n.Tag is DocRow d && d.Id==owner.Id);
                Need(node.IsEnabled && node.Visibility==Visibility.Visible,"direct file absent from KP tree");
                return node;
            }
            var ownerNode=FindFile(stage);var nextNode=FindFile(alternate);
            var yearNode=tree.Items.OfType<TreeViewItem>().Single(y=>y.Items.OfType<TreeViewItem>().Any(n=>n.Tag is ObjectRow o && o.Id==stage.ObjectId));
            Need(host.Content is not EstimateView,"not a cold open");
            var timer=new Stopwatch();
            EstimateView? firstPage=null;DataGrid? grid=null;CancellationToken cancelled=default;
            ObservableCollection<EditableEstimateRow>? source=null;EditableEstimateRow[] firstRows=[];
            int mounted=0,visible=0;double firstMs=0;string[] firstFooter=[];
            var descriptor=DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty,typeof(ContentControl))!;
            void PageChanged(object? sender,EventArgs args)
            {
                if(firstPage is not null || host.Content is not EstimateView page || !page.MatchesDocumentIdentity(stage))return;
                firstPage=page;grid=(DataGrid)page.FindName("EstimateGrid");
                probe=new(grid,()=>F(page,"_estimate") is null);
            }
            bool Failed()=>uiError is not null || failure is not null || firstPage is not null && F(firstPage,"_saveError") is not null;
            void Render(object? sender,EventArgs e)
            {
                if(source is not null || failure is not null || firstPage is not {} page || !ReferenceEquals(host.Content,page) ||
                    grid is not {IsVisible:true,ItemsSource:ObservableCollection<EditableEstimateRow> live})return;
                var screen=GridViewportOffsets.VisibleItems(grid).OfType<EditableEstimateRow>().ToArray();
                if(!screen.Any(r=>!r.IsSystem))return;
                try
                {
                    source=live;mounted=source.Count;visible=screen.Length;firstMs=timer.Elapsed.TotalMilliseconds;
                    firstRows=source.ToArray();firstFooter=Footer(page);
                    Need(ReferenceEquals(tree.SelectedItem,ownerNode) && window.IsCurrentEstimatePage(stage.Id,stage.ObjectId,page) &&
                        ReferenceEquals(probe?.Source,source) && page.CanLeaveCleanOpening && page.ScopedNonce==nonce &&
                        F(page,"_initialEstimateOpening") is {} opening && F(opening,"Cursor") is SqlWriteFeedCursor cursor &&
                        cursor.IsSameCompletedCheckpoint(lease.Cursor) && F(opening,"Document") is EstimateDocument dto && dto.ContractId==id &&
                        mounted==visible+4 && mounted<Roots && grid.IsReadOnly && !grid.CanUserSortColumns && !grid.AllowDrop,
                        $"first paint not exact guarded prefix: visible={visible}, mounted={mounted}");
                    cancelled=((CancellationTokenSource)F(page,"_reloadCancellation")!).Token;
                    grid.CurrentCell=new DataGridCellInfo(screen.First(r=>!r.IsSystem),grid.Columns.Single(c=>c.SortMemberPath=="name"));
                    Need(!grid.BeginEdit() && GridEditInteraction.EditingCellContent(grid) is null,"admitted early stage edit");
                    Console.WriteLine($"FIXED_STAGE_PREFIX mode={mode} first_visible={visible} first_mounted={mounted} elapsed_ms={firstMs:F1} readonly={grid.IsReadOnly} early_edit_refused=true");
                    if(mode=="switch")nextNode.IsSelected=true;
                    if(mode=="cancel")yearNode.IsSelected=true;
                }
                catch(Exception ex){failure=ex is InvalidOperationException?ex.Message:"first rendering observer failed";}
            }
            // Capture only a bounded set of exceptions on the synthetic visit.
            // Report type + static method names, not exception messages, query values or file paths.
            var errors=new ConcurrentQueue<Exception>();
            void Thrown(object? sender,FirstChanceExceptionEventArgs args)
            {
                if(args.Exception is OperationCanceledException)return;
                errors.Enqueue(args.Exception);
                if(errors.Count>12)errors.TryDequeue(out _);
            }
            step="tree_open";
            AppDomain.CurrentDomain.FirstChanceException+=Thrown;
            descriptor.AddValueChanged(host,PageChanged);CompositionTarget.Rendering+=Render;
            try
            {
                timer.Start();ownerNode.IsSelected=true;
                Program.PumpUntil(()=>source is not null || Failed() || firstPage is {} v && Ready(v,stage,lease.Cursor),
                    "direct fixed-stage first render");
                Need(!Failed() && source is not null && firstPage is not null && grid is not null && probe is not null,
                    failure??"first render was not observed on an incomplete stage");
                var old=firstPage!;
                step=mode;
                // Observe the terminal state even if the readiness gate times out. This
                // only reads the pending/settled VM, never forces layout or completion.
                void Observe(string phase)
                {
                    var current=host.Content as EstimateView;
                    var status=(TextBlock)window.FindName("StatusText");
                    var statusError=status.Foreground is SolidColorBrush brush && brush.Color==Color.FromRgb(0xC5,0x30,0x30);
                    var currentDoc=current is null?null:F(current,"_doc") as DocRow;
                    var oldDoc=F(old,"_doc") as DocRow;
                    var cursor=old.ScopedCursor;
                    var observed=F(old,"_scopedFeedCursor") as SqlWriteFeedCursor;
                    Console.WriteLine($"FIXED_STAGE_STATE mode={mode} phase={phase} elapsed_ms={timer.Elapsed.TotalMilliseconds:F1} "+
                        $"on_old={ReferenceEquals(current,old)} tree_old={ReferenceEquals(tree.SelectedItem,ownerNode)} tree_next={ReferenceEquals(tree.SelectedItem,nextNode)} "+
                        $"selected_doc={currentDoc?.Id} old_metadata={old.MatchesDocumentMetadata(stage)} old_identity={old.MatchesDocumentIdentity(stage)} "+
                        $"ready={Ready(old,stage,lease.Cursor)} loaded={old.IsLoaded} releasing={old.CanReleaseCachedView} read_or_write={old.CacheReadOrWriteInProgress} "+
                        $"refreshing={F(old,"_refreshing")} reload_token={F(old,"_reloadCancellation") is CancellationTokenSource} unsettled={old.HasUnsettledCacheWrites} "+
                        $"recovery={old.HasCellRecovery} server_conflict={F(old,"_serverConflict")} "+
                        $"published_revision={F(old,"_publishedEstimateRevision") is string {Length:>0}} revision_present={old.ServerRevision.Length>0} "+
                        $"readback_pending={F(old,"_estimateReadbackPublicationPending")} edit_layout_blocked={GridEditInteraction.HasLayoutBlockingEdit(grid!)} "+
                        $"native_present={F(old,"_estimate") is EstimateDocument} cold_opening={F(old,"_initialEstimateOpening") is not null} nested={old.HasNestedCacheActivity} "+
                        $"native_cursor={cursor is not null} cursor_exact={cursor?.IsSameCompletedCheckpoint(lease.Cursor)} "+
                        $"observed_cursor_exact={observed?.IsSameCompletedCheckpoint(lease.Cursor)} source_same={ReferenceEquals(grid!.ItemsSource,source)} "+
                        $"source_count={source?.Count} grid_count={grid.Items.Count} adds={probe!.Additions} max_background={probe.MaxPortion} "+
                        $"observer_error={probe.Error is not null} status_error={statusError} ui_error_type={uiError?.GetType().Name ?? "none"}");
                    if(statusError)
                    {
                        // Only the isolated, synthetic owner may reach this harness.
                        // Report recognized app error categories, never raw provider/SQL values.
                        string message=status.Text;
                        string category=message.StartsWith("Ошибка обновления:")?"reload_error":
                            message.StartsWith("Ошибка записи:")?"write_error":"other";
                        Console.WriteLine($"FIXED_STAGE_STATUS mode={mode} error={category}");
                        foreach(var thrown in errors)
                        {
                            var frames=new StackTrace(thrown,false).GetFrames()
                                .Select(f=>f.GetMethod()).Where(m=>m?.DeclaringType?.FullName?.StartsWith("GmcSmeta.",StringComparison.Ordinal)==true)
                                .Take(4).Select(m=>m!.DeclaringType!.FullName+"."+m.Name);
                            var number=thrown is SqlException sql?sql.Number.ToString():"none";
                            Console.WriteLine($"FIXED_STAGE_EXCEPTION type={thrown.GetType().Name} sql_number={number} app_frames={string.Join("|",frames)}");
                        }
                    }
                    if(oldDoc is not null && old.MatchesDocumentIdentity(stage) && !old.MatchesDocumentMetadata(stage))
                    {
                        // Field names only. Distinguish stale shell-only metadata from missing publication.
                        var differs=typeof(DocRow).GetProperties().Where(p=>p.CanRead && p.Name is not
                            ("Materials" or "Smr" or "Total" or "Positions") &&
                            !Equals(p.GetValue(oldDoc),p.GetValue(stage))).Select(p=>p.Name);
                        Console.WriteLine($"FIXED_STAGE_METADATA_DIFFERENCES {string.Join(",",differs)}");
                    }
                }
                Observe("after_prefix");
                try
                {
                    if(completeMode)
                        Program.PumpUntil(()=>Failed() || Ready(old,stage,lease.Cursor),"complete stage native ready");
                    else
                        Program.PumpUntil(()=>Failed() || old.CanReleaseCachedView && (mode=="cancel"
                            ? host.Content is null && ReferenceEquals(tree.SelectedItem,yearNode)
                            : host.Content is EstimateView other && ReferenceEquals(tree.SelectedItem,nextNode) && Ready(other,alternate,lease.Cursor)),
                            "native stage source detached and destination ready");
                }
                finally{Observe("terminal_wait_end");}
                timer.Stop();
                Need(!Failed() && probe!.Error is null,failure??probe?.Error??"stage visit error");
                var native=NativeRead(id)!;
                Need(native.ContractId==id && native.Totals.Id==id && native.Totals.Positions==Roots &&
                    native.PositionsInOrder.Count==Roots && native.Rows.Count==Roots+2 &&
                    native.NativePositionOrders?.Count==Roots && native.NativePositionOrders.Values.All(p=>p.StageSource is >0),
                    "incomplete independent native stage");
                SameRows(firstRows,native.Rows.Take(mounted));VerifyFooter(firstFooter,native,true);
                if(completeMode)
                {
                    var full=(EstimateDocument)F(old,"_estimate")!;
                    Need(ReferenceEquals(host.Content,old) && ReferenceEquals(tree.SelectedItem,ownerNode) &&
                        ReferenceEquals(grid!.ItemsSource,source) && full.Totals==native.Totals && full.Statistics==native.Statistics &&
                        probe!.Additions==native.Rows.Count-mounted && probe.MaxPortion is >0 and <=64,
                        "terminal stage source, money or tail differs");
                    SameRows(grid!.Items.OfType<EditableEstimateRow>(),native.Rows);VerifyFooter(Footer(old),native,false);
                }
                else
                {
                    Need(cancelled.IsCancellationRequested && source!.Count==mounted && !old.IsLoaded && old.CanReleaseCachedView &&
                        F(old,"_estimate") is null && F(old,"_initialEstimateOpening") is null && string.IsNullOrEmpty(old.ServerRevision),
                        "late stage source/rows/confirmation after leaving");
                    if(mode=="switch")
                    {
                        var replacement=(EstimateView)host.Content;
                        var expected=NativeRead(alternate.Id)!;
                        Need(replacement.MatchesDocumentMetadata(alternate) && !ReferenceEquals(old,replacement),"replacement owner changed");
                        SameRows(((DataGrid)replacement.FindName("EstimateGrid")).Items.OfType<EditableEstimateRow>(),expected.Rows);
                        VerifyFooter(Footer(replacement),expected,false);
                    }
                }
                NativeRead(null);
                Need(!File.Exists(guard.ReportPath),"strict guard blocked forbidden operation");
                if(mode=="materials")
                {
                    step="materials";
                    OwnedFixedStageMaterialsChecks.Run(old,stage,lease.Cursor,()=>uiError is not null,
                        ()=>SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs,nonce,(conn,tx,ct)=>
                        {
                            var current=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:lease.Cursor);
                            Need(!current.HistoryLost && current.Cursor.IsSameCompletedCheckpoint(lease.Cursor),
                                "native Materials oracle moved from the exact stage checkpoint");
                            return SqlServerCostSummary.MaterialsDataInSnapshot(conn,tx,id,ct,captureProcurementIdentity:true);
                        },default));
                    NativeRead(null);
                    Need(!File.Exists(guard.ReportPath),"strict guard blocked a Materials operation");
                }
                Console.WriteLine($"FIXED_STAGE_OPENING mode={mode} child={id} parent={parent} rows={Roots} first_visible={visible} " +
                    $"first_mounted={mounted} max_background={probe!.MaxPortion} first_ms={firstMs:F1} ready_or_left_ms={timer.Elapsed.TotalMilliseconds:F1} " +
                    $"journal=0 same_owner_checkpoint=true pass=True");
            }
            finally
            {
                AppDomain.CurrentDomain.FirstChanceException-=Thrown;
                CompositionTarget.Rendering-=Render;descriptor.RemoveValueChanged(host,PageChanged);
            }
            return 0;
        }
        catch(Exception ex)
        {
            // The seeded DB contains no user business data. Keep SQL/provider and machine details out of diagnostics.
            var reason=ex is InvalidOperationException && ex is not SqlWriteDependencyException?ex.Message:ex.GetType().Name;
            Console.Error.WriteLine($"FIXED_STAGE_OPENING_FAIL mode={mode} step={step} error={reason}");return 1;
        }
        finally{probe?.Dispose();window?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;
            Environment.SetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR",oldTrace);}
    }
}
