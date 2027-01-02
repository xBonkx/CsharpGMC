using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Isolation;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native SQL + WPF rendering on a dedicated committed, nonce-owned strict fixture.
// No timing injection, synthetic rows, SQL writes, or bypass of the editable admission.
internal static class OwnedKsOpeningChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic;
    private static object? M(ActsEditorView owner,string name)=>typeof(ActsEditorView).GetField(name,Members)?.GetValue(owner);
    private static void Need(bool condition,string why)
    {
        if (!condition) throw new InvalidOperationException("KS_OPENING_2500: "+why);
    }

    private sealed record Native(List<SqlServerActs.ActInfo> Acts, ContractTotals Totals,
        TagRules Rules, SqlServerActs.ActSheetData Sheet, SqlServerActs.ActDetails Details);

    internal static int Run(string path,bool linked=false,bool systems=false,bool fixedChild=false)
    {
        var preflight=Environment.GetEnvironmentVariable("GMC_KS_OPENING_FOCUS_PREFLIGHT");
        if(path=="--focus-preflight" || !string.IsNullOrEmpty(preflight))
        {
            if(path!="--focus-preflight" || preflight!="1" || linked || systems || fixedChild ||
                Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1" ||
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")) ||
                !IsolatedPreflightDesktop())
            {
                Console.Error.WriteLine("KS_FOCUS_PRECHECK_ONLY RED: explicit isolated unsigned preflight, without a SQL connection, required");
                return 2;
            }
            return RunFocusPreflight();
        }
        Application? app=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            Need(!systems || linked,"section allocation requires a linked visit");
            Need(!fixedChild || linked && !systems,"fixed child requires the linked percent route");
            string label=fixedChild?"KS_LINKED_FIXED_CHILD_OPENING_2500":systems?"KS_LINKED_SYSTEMS_OPENING_2500":linked?"KS_LINKED_OPENING_2500":"KS_OPENING_2500";
            string smrMode=systems?"systems":linked?"percent":"sum";
            using var manifest=JsonDocument.Parse(File.ReadAllText(path));
            var root=manifest.RootElement;
            string Get(string name)=>root.GetProperty(name).GetString()??"";
            var nonce=Get("Nonce"); var instance=Get("Instance"); var epochText=Get("Epoch"); var dg=Guid.Parse(Get("DatabaseGuid"));
            Need(Get("Status")=="PASS" && Get("FixtureProfile")== (fixedChild ? "strict-ks-linked-fixed-child-opening-v1" : systems ? "strict-ks-linked-systems-opening-v1" : linked ? "strict-ks-linked-opening-v1" : "strict-ks-opening-v1") &&
                Regex.IsMatch(instance,@"\AGmcSqlConcur_[0-9a-f]{8}\z") &&
                Guid.TryParseExact(nonce,"N",out var ng) && ng!=Guid.Empty && ng.ToString("N")==nonce &&
                Guid.TryParseExact(epochText,"N",out var eg) && eg!=Guid.Empty && eg.ToString("N")==epochText &&
                Get("Database")=="GmcSmetaPilot_SqlConcur_"+nonce[..12] && Get("ServerIdentity").Length>0 &&
                dg!=Guid.Empty,
                "fresh dedicated manifest required");
            var target=root.GetProperty("KsOpening");
            var document=target.GetProperty("Document").GetInt32();
            int? overview=target.TryGetProperty("Overview",out var ov) && ov.ValueKind==JsonValueKind.Number ? ov.GetInt32() : null;
            Need(linked ? overview is >0 && overview!=document : overview is null,"wrong standalone/linked fixture identity");
            int? child=target.TryGetProperty("FixedChild",out var ch) && ch.ValueKind==JsonValueKind.Number ? ch.GetInt32() : null;
            Need(fixedChild ? child is >0 && child!=overview && child!=document : child is null,"wrong fixed stage identity");
            var agreement=target.GetProperty("Agreement").GetInt64();
            var draft=target.GetProperty("Draft").GetInt64();
            var signed=target.GetProperty("Signed").GetInt64();
            const int roots=2500;
            Need(document>0 && agreement>0 && draft>0 && signed>0 && draft!=signed && target.GetProperty("Roots").GetInt32()==roots,
                "exact document/agreement/act identity required");
            var epoch=Guid.ParseExact(epochText,"N");
            var cs=new SqlConnectionStringBuilder { DataSource=@"(localdb)\"+instance,InitialCatalog=Get("Database"),
                IntegratedSecurity=true,Encrypt=false,Pooling=false,Enlist=false,ConnectRetryCount=0 }.ConnectionString;
            var output=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,
                "ks-opening-wpf-"+Guid.NewGuid().ToString("N"))).FullName;
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",cs);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            Environment.SetEnvironmentVariable(SqlStrictMetaRevGuard.Switch,"1");
            Environment.SetEnvironmentVariable("GMC_S01_DIAGNOSTIC_CASE_ID",Guid.NewGuid().ToString("N"));
            Environment.SetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR",output);
            EstimateUiSettings.CheckProfileDirectory=output;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            using var startupTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(cs,nonce,epoch,startupTimeout.Token)
                .GetAwaiter().GetResult();
            var doc=lease.Documents.Single(d=>d.Id==document);
            Need(doc.Kind==(linked?"dop":"main") && doc.Number==(linked?"S01-KS-OPENING-2500-DOP":"S01-KS-OPENING-2500") &&
                doc.Positions==roots && !doc.Locked && !doc.IsStage && !doc.StageRest && doc.BaseContractId==overview &&
                doc.LegalIdentity?.AgreementId==agreement && lease.Objects.Single(o=>o.Id==doc.ObjectId).Archived==false &&
                lease.Documents.Count(d=>d.ObjectId==doc.ObjectId)==(fixedChild?3:linked?2:1) && lease.Cursor.ProtocolEpoch==epoch,
                "exact native document and legal owner missing");
            if (linked)
                Need(lease.Documents.Single(d=>d.Id==overview) is {Kind:"main", Number:"S01-KS-OPENING-2500", BaseContractId:null} main &&
                    main.ObjectId==doc.ObjectId && main.LegalIdentity?.AgreementId==agreement,"wrong legal overview document");
            if (fixedChild)
                Need(lease.Documents.Single(d=>d.Id==child) is {Kind:"kp",StageRest:false,StageNo:1,BaseContractId:null} stage &&
                    stage.StageOf==document && stage.ObjectId==doc.ObjectId && stage.LegalIdentity?.AgreementId==agreement &&
                    stage.Positions==roots,"expected a real fixed child of the selected act owner");
            IsolatedProfile.ConfigureOwnedProcess(lease);
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();
            GridEditInteraction.Install();

            void ExactCheckpoint(SqlConnection conn,SqlTransaction tx,CancellationToken ct,SqlWriteFeedCursor floor)
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:floor);
                Need(checkpoint.Cursor.IsSameCompletedCheckpoint(floor) && !checkpoint.HistoryLost,"oracle checkpoint changed");
                using var identity=new SqlCommand("SELECT CONVERT(nvarchar(128),@@SERVERNAME), (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations), database_guid FROM sys.database_recovery_status WHERE database_id=DB_ID()",conn,tx);
                using var reader=identity.ExecuteReader();
                Need(reader.Read() && reader.GetString(0)==Get("ServerIdentity") && reader.GetInt64(1)==0 && reader.GetGuid(2)==dg && !reader.Read(),
                    "separate fixture identity or zero-write journal changed");
            }
            void CheckHeaders()=>_ = SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs,nonce,(conn,tx,ct)=>
            {
                ExactCheckpoint(conn,tx,ct,lease.Cursor);
                if(fixedChild)
                {
                    // Verify the exact fixed stage edges and distinct parent roots both before and after the visits.
                    // Identical row names/prices do not imply identity: only the annex's native rows own the acts.
                    using var shape=new SqlCommand("""
                        SELECT (SELECT COUNT(*) FROM dbo.contracts WHERE id=@child AND stage_of=@doc
                            AND kind=N'kp' AND stage_no=1 AND stage_rest=0 AND stage_sum=53437.50),
                            (SELECT COUNT(*) FROM dbo.acts WHERE contract_id=@child),
                            COUNT(*),COUNT(DISTINCT p.stage_src)
                        FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                        JOIN dbo.positions src ON src.id=p.stage_src
                        JOIN dbo.systems orig ON orig.id=src.system_id AND orig.id=sy.stage_sys_src
                        WHERE sy.contract_id=@child AND orig.contract_id=@doc AND p.parent_id IS NULL AND src.parent_id IS NULL
                            AND p.qty=1 AND src.qty=10 AND p.price=src.price AND p.out_of_kp=0 AND src.out_of_kp=0;
                        """,conn,tx);
                    shape.Parameters.Add("@doc",System.Data.SqlDbType.BigInt).Value=document;
                    shape.Parameters.Add("@child",System.Data.SqlDbType.BigInt).Value=child!.Value;
                    using var witness=shape.ExecuteReader();
                    Need(witness.Read() && witness.GetInt32(0)==1 && witness.GetInt32(1)==0 &&
                        witness.GetInt32(2)==roots && witness.GetInt32(3)==roots && !witness.Read(),
                        "fixed child copies or act ownership changed");
                }
                using var query=new SqlCommand("SELECT id,number,signed FROM dbo.acts WHERE contract_id=@doc ORDER BY id",conn,tx);
                query.Parameters.Add("@doc",System.Data.SqlDbType.BigInt).Value=document;
                using var reader=query.ExecuteReader();
                Need(reader.Read() && SqlInteger.ReadInt64(reader,0)==signed && reader.GetString(1)=="1" && reader.GetBoolean(2) &&
                    reader.Read() && SqlInteger.ReadInt64(reader,0)==draft && reader.GetString(1)=="2" && !reader.GetBoolean(2) &&
                    !reader.Read(),"exact draft and signed peer identity missing");
                return true;
            },default);
            // A linked visitor comes from a real legal overview. Read that
            // selection exactly as the production route does; do not pre-read the act sheet.
            CheckHeaders();
            var members=linked ? SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs,nonce,(conn,tx,ct)=>
            {
                ExactCheckpoint(conn,tx,ct,lease.Cursor);
                var scope=SqlServerKsContractScope.Read(conn,overview!.Value,32,ct,tx,requireOverview:true);
                Need(scope.LegalAgreementId==agreement && scope.Documents.Count==2 && scope.Documents.Any(d=>d.Id==overview) &&
                    (!fixedChild || scope.Documents.All(d=>d.Id!=child)) &&
                    scope.Documents.Any(d=>d.Id==document && d.Kind=="dop" && d.BaseContractId==overview && d.SmrMode==smrMode) &&
                    scope.Acts.Count==2 && scope.Acts.All(a=>a.ContractId==document && a.SourceName.Length>0) &&
                    scope.Acts.Single(a=>a.Id==draft) is {Signed:false,Materials:106875m} &&
                    scope.Acts.Single(a=>a.Id==signed) is {Signed:true,Materials:53437.5m},
                    "native linked selected act, legal owner or signed peer missing");
                return scope.Acts.ToDictionary(a=>a.Id);
            },default) : null;
            Task BindLinked(ActsEditorView targetView,SqlServerActs.ActInfo member)=>
                targetView.BindOwnedLinkedSchema32ReadOnlyAsync(cs,nonce,overview!.Value,agreement,member,lease.Cursor);
            Native Read(long actId,SqlWriteFeedCursor floor)=>SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs,nonce,(conn,tx,ct)=>
            {
                ExactCheckpoint(conn,tx,ct,floor);
                // Same independent native read as RuntimeKsOpeningTagsChecks, not prepared UI rows.
                var closed=new Dictionary<long,decimal>();
                var acts=SqlServerActs.ActsOfVersion(conn,document,tx,32,ct,closed);
                var (totals,rules)=Totals.ReadOneWithRules(conn,document,ct,tx,32);
                Need(totals is not null && totals.Id==document && totals.Positions==roots,"native contract total missing");
                var (sheet,details)=SqlServerActs.ReadExactSheet(conn,tx,actId,document,rules,totals!.Form,closed,ct);
                Need(acts.Count==2 && acts.Single(a=>a.Id==draft) is { Signed:false, Number:"2" } &&
                    acts.Single(a=>a.Id==signed) is { Signed:true, Number:"1" } &&
                    sheet.NativeOwner==((long)document,actId) && sheet.Positions.Count==roots && sheet.Systems.Count==2 &&
                    sheet.Form=="" && sheet.Positions.All(r=>!r.OutOfKp && r.LineId is not null &&
                        r.QtyByKp==10m && r.LineQty==(actId==draft?2m:1m)) &&
                    details.Signed==(actId==signed) && !details.ContractLocked && details.SmrMode==smrMode,
                    "exact unsigned/signed ordinary roots changed");
                if(systems)
                {
                    Need(totals!.Smr==500m && details.SmrBySystem &&
                        details.Smr==(details.Signed?30m:120m) && details.Transport==(details.Signed?7m:20m) &&
                        acts.Single(a=>a.Id==actId) is {SmrBySystem:true} act &&
                        act.SectionAmountsJson==details.SectionAmountsJson && act.Smr==details.Smr && act.Transport==details.Transport,
                        "native linked systems header/contract aggregate differs");
                    var allocation=KsActAllocation.ReadManual(details.SectionAmountsJson,exact:true);
                    long sectionA=sheet.Systems.Single(s=>s.Label=="KS opening section A").SystemId;
                    long sectionB=sheet.Systems.Single(s=>s.Label=="KS opening section B").SystemId;
                    Need(allocation is not null && allocation.Smr.Count==2 && allocation.Transport.Count==2 &&
                        allocation.Smr.GetValueOrDefault(sectionA)==(details.Signed?19m:75m) &&
                        allocation.Smr.GetValueOrDefault(sectionB)==(details.Signed?11m:45m) &&
                        allocation.Transport.GetValueOrDefault(sectionA)==(details.Signed?3m:12m) &&
                        allocation.Transport.GetValueOrDefault(sectionB)==(details.Signed?4m:8m),
                        "exact native allocations escaped their act/section owners");
                }
                return new Native(acts,totals!,rules,sheet,details);
            },default);
            string? verifiedDraftFooter=null;
            foreach(string mode in linked ? new[]{"complete","signed","replace","cancel"} : new[]{"complete","replace","cancel"})
            {
                var view=new ActsEditorView();
                var host=new Window{Content=view, Width=1100,Height=730,ShowInTaskbar=false,ShowActivated=true};
                host.Show();
                try
                {
                    view.ShowActSelector(!linked);
                    if (linked) view.ShowListToggle(false);
                    long initial=mode=="signed"?signed:draft;
                    var grid=(DataGrid)view.FindName("ActGrid");
                    var quantity=grid.Columns.Single(c=>Equals(c.Header,"В этом акте"));
                    var clock=Stopwatch.StartNew();
                    using var probe=new PrefixProbe<KsRowVm>(grid,()=>view.ScopedReadCursor is null);
                    Task? bind=null,replacementBind=null;
                    ActsEditorView? replacement=null;
                    ObservableCollection<KsRowVm>? firstSource=null;
                    KsRowVm[] firstRows=[];
                    int firstMounted=0,stoppedCount=0;
                    double firstMs=0;
                    Exception? observedFailure=null;
                    bool interrupted=false;
                    string? earlyFooter=null;
                    PrefixInput? firstInput=null;
                    void Render(object? sender,EventArgs e)
                    {
                        if (firstSource is not null || !grid.IsVisible || grid.ItemsSource is not ObservableCollection<KsRowVm> source) return;
                        var visible=GridViewportOffsets.VisibleItems(grid).OfType<KsRowVm>().ToArray();
                        if (!visible.Any(row=>!row.IsSection)) return;
                        firstSource=source; firstRows=visible; firstMounted=source.Count; firstMs=clock.Elapsed.TotalMilliseconds;
                        try
                        {
                            Need(ReferenceEquals(source,probe.Source) && bind is {IsCompleted:false} && firstMounted==visible.Length+4 &&
                                firstMounted<roots && grid.IsReadOnly && !grid.CanUserSortColumns && view.FindName("PropsButton") is Button {IsEnabled:false} &&
                                view.ScopedReadCursor is null,
                                $"first actual mutable-owner viewport: mounted {firstMounted}, visible {visible.Length}, completed={bind?.IsCompleted}");
                            var section=visible.FirstOrDefault(row=>row.IsSection);
                            Need(section is not null && section.Amount==Money.Format((initial==signed?21875m:43750m)+(systems?(initial==signed?22m:87m):0m)),"first visible section sum differs");
                            var line=(TextBlock)view.FindName("TotLine");
                            earlyFooter=CompactFooter(view);
                            Need(line.IsVisible && !line.IsEnabled && earlyFooter.Length>0 &&
                                view.FindName("PnrInput") is TextBox {IsEnabled:false} &&
                                view.FindName("SignedCheck") is CheckBox {IsEnabled:false},
                                "full checked footer not visible or its write actions admitted early");
                            // Subsequent visits use the same unmodified completed checkpoint.
                            if(initial==draft && verifiedDraftFooter is not null)
                                Need(earlyFooter==verifiedDraftFooter,"replacement/cancel visit showed a different native draft footer");
                            // The other visits still exercise the actual denied BeginEdit
                            // on the same guarded prefix. In the complete unsigned visit
                            // do not first try to open an editor: the keyboard gesture
                            // must start on an untouched, read-only mounted table.
                            if(linked || mode!="complete")
                            {
                                var row=visible.First(r=>!r.IsSection);
                                grid.CurrentCell=new DataGridCellInfo(row,quantity);
                                Need(!grid.BeginEdit() && GridEditInteraction.EditingCellContent(grid) is null,"early editor admitted");
                            }
                            if(!linked && mode=="complete")
                            {
                                Need(host.IsActive && Keyboard.Modifiers==ModifierKeys.None,
                                    "isolated native opening window must own keyboard input");
                                firstInput=MovePrefixSelection(grid,visible);
                                // The actual visible prefix's PreviewKeyDown handler must see
                                // the gesture, not a reflected write to the opening state.
                                var opening=M(view,"_openingGrid");
                                Need(opening?.GetType().GetField("Interacted",Members)?.GetValue(opening) is true &&
                                    source.Count==firstMounted && grid.IsReadOnly && bind is {IsCompleted:false},
                                    "local navigation did not interact with the still-incomplete native prefix");
                            }
                            if(mode=="replace")
                            {
                                stoppedCount=source.Count;
                                if(linked)
                                {
                                    // Each linked visit owns a distinct editor. Rebinding the same
                                    // read-only instance, or calling its hidden selector, is not navigation.
                                    view.Visibility=Visibility.Collapsed;
                                    var next=new ActsEditorView();
                                    replacement=next;
                                    next.ShowActSelector(false); next.ShowListToggle(false);
                                    RoutedEventHandler? mounted=null;
                                    mounted=(_,_)=>{next.Loaded-=mounted; replacementBind=BindLinked(next,members![signed]);};
                                    next.Loaded+=mounted;
                                    host.Content=next;
                                }
                                else
                                {
                                    view.SelectAct(signed);
                                    Need(view.SelectedActId==signed,"new exact act selection refused during cold prefix");
                                }
                                Need(!line.IsVisible && CompactFooter(view).Length==0,"old compact footer survived replacement");
                                interrupted=true;
                            }
                            else if(mode=="cancel")
                            {
                                stoppedCount=source.Count;
                                view.Visibility=Visibility.Collapsed;
                                interrupted=true;
                            }
                        }
                        catch(Exception ex){observedFailure=ex;}
                    }
                    CompositionTarget.Rendering+=Render;
                    try
                    {
                        bind=linked ? BindLinked(view,members![initial]) :
                            view.BindOwnedSchema32EditableAsync(cs,nonce,document,doc.Title,initial,lease.Cursor,agreement);
                        Program.PumpUntil(()=>observedFailure is not null || (firstSource is not null && bind.IsCompleted),
                            "real KS first frame "+mode);
                        if(observedFailure is not null) throw observedFailure;
                        bind.GetAwaiter().GetResult();
                        Need(firstSource is not null,"no real rendered first frame");
                        var readyMs=clock.Elapsed.TotalMilliseconds;
                        if(mode=="replace")
                        {
                            var current=replacement??view;
                            var currentGrid=(DataGrid)current.FindName("ActGrid");
                            Program.PumpUntil(()=>(!linked || replacementBind is {IsCompleted:true}) &&
                                !current.HasCacheActivity && current.SelectedActId==signed &&
                                current.ScopedReadCursor is {IsPartial:false},"replacement signed act");
                            replacementBind?.GetAwaiter().GetResult();
                            if(linked) Need(view.ScopedReadCursor is null && grid.ItemsSource is null &&
                                ReferenceEquals(host.Content,current),"retired linked owner retained its grid/cursor");
                            readyMs=clock.Elapsed.TotalMilliseconds;
                            Need(interrupted && firstSource!.Count==stoppedCount && !ReferenceEquals(grid.ItemsSource,firstSource),
                                "canceled prefix continued or was retained under new signed owner");
                            var expectedSigned=Read(signed,lease.Cursor);
                            Need(expectedSigned.Acts.Single(a=>a.Id==signed).Materials==53437.5m,
                                "native signed materials differ from seeded amounts");
                            VerifyFinal(current,currentGrid,expectedSigned,signed,lease.Cursor,editable:false);
                            Need(!BeginQuantity(currentGrid,currentGrid.Columns.Single(c=>Equals(c.Header,quantity.Header))),
                                "signed replacement admitted quantity edit");
                        }
                        else if(mode=="cancel")
                        {
                            Need(interrupted && firstSource!.Count==stoppedCount && grid.ItemsSource is null &&
                                view.ScopedReadCursor is null && !((TextBlock)view.FindName("TotLine")).IsVisible &&
                                CompactFooter(view).Length==0,"hidden owner published or continued its canceled prefix/footer");
                        }
                        else
                        {
                            Need(ReferenceEquals(firstSource,grid.ItemsSource) && firstRows.All(row=>firstSource!.Contains(row)),
                                "first native row/collection identity was lost");
                            Need(probe.Additions==roots+2-firstMounted && probe.MaxPortion is >0 and <=64 && probe.Error is null,
                                $"background tail not proven: appended {probe.Additions}, max portion {probe.MaxPortion}, {probe.Error}");
                            if(!linked)
                            {
                                Need(firstInput is not null,"no actual first-frame selection/focus witness");
                                VerifyPrefixInput(grid,firstInput!,"after native publication");
                            }
                            var expected=Read(initial,lease.Cursor);
                            Need(expected.Acts.Single(a=>a.Id==initial).Materials==(initial==draft?106875m:53437.5m),
                                "native materials differ from seeded amounts");
                            Need(earlyFooter is not null,"first actual footer missing");
                            VerifyCompactFooter(earlyFooter!,expected,initial);
                            VerifyFinal(view,grid,expected,initial,lease.Cursor,editable:!linked);
                            var finalFooter=CompactFooter(view);
                            if(initial==draft) verifiedDraftFooter=finalFooter;
                            Need(earlyFooter==finalFooter,"first and confirmed native footer text differs");
                            if(!linked)
                            {
                                // Normal queued layout/focus work must also leave this exact selection
                                // alone. Do not select, refocus or open another editor before checking.
                                grid.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                                Need(ReferenceEquals(grid.ItemsSource,firstSource) && view.SelectedActId==initial &&
                                    view.ScopedReadCursor?.IsSameCompletedCheckpoint(lease.Cursor)==true,
                                    "native publication owner changed before the final focus check");
                                VerifyPrefixInput(grid,firstInput!,"after native publication/dispatcher idle");
                                Console.WriteLine($"{label} native_prefix_input=down position={firstInput!.Row.PositionId} " +
                                    $"column={firstInput.Column.Header} selected_cells=1 same_focused_element=True pass=True");
                            }
                            Need(BeginQuantity(grid,quantity)==!linked,"completed editor has wrong linked/unsigned admission");
                            grid.CancelEdit(DataGridEditingUnit.Cell);
                            grid.CancelEdit(DataGridEditingUnit.Row);
                            Need(GridEditInteraction.EditingCellContent(grid) is null,"unchanged quantity edit was not canceled");
                        }
                        Need(probe.Error is null,probe.Error??"prefix append evidence");
                        Console.WriteLine($"{label} mode={mode} document={document} overview={overview} actual_first_ms={firstMs:F1} " +
                            $"first_mounted={firstMounted} first_visible={firstRows.Length} appended={probe.Additions} max_dispatcher_portion={probe.MaxPortion} " +
                            $"first_footer_visible={earlyFooter is not null} ready_or_stopped_ms={readyMs:F1} pass=True");
                    }
                    finally { CompositionTarget.Rendering-=Render; }
                }
                finally{host.Close();}
            }
            foreach(var staleMode in !linked ? Array.Empty<string>() : fixedChild ? new[]{"stale_member","stage_as_owner"} : new[]{"stale_member"})
            {
                // A stale amount under real, still-valid IDs may not leak a
                // single row or previous owner's totals before the refusal.
                var view=new ActsEditorView();
                var host=new Window{Content=view, Width=1100,Height=730,ShowInTaskbar=false};
                try
                {
                    host.Show(); view.ShowActSelector(false); view.ShowListToggle(false);
                    var grid=(DataGrid)view.FindName("ActGrid");
                    using var probe=new PrefixProbe<KsRowVm>(grid,()=>view.ScopedReadCursor is null);
                    var selected=members![draft];
                    var stale=selected with{Total=selected.Total+1m};
                    if(staleMode=="stage_as_owner")
                        // Same act, legal card, checkpoint and amounts; only its selected document is replaced
                        // with the actual fixed child from the same object. It must not publish the annex act.
                        stale=selected with{ContractId=child!.Value};
                    else if(systems)
                    {
                        // Exchange just the section SMR shares. IDs, signature, aggregate work and
                        // every displayed total stay valid; only the supplied selection is stale.
                        var map=System.Text.Json.Nodes.JsonNode.Parse(selected.SectionAmountsJson)!.AsObject();
                        var shares=map["smr"]!.AsObject();
                        var ids=shares.Select(p=>p.Key).ToArray();
                        Need(ids.Length==2,"two section identities required");
                        decimal first=shares[ids[0]]!.GetValue<decimal>(),second=shares[ids[1]]!.GetValue<decimal>();
                        Need(first!=second,"distinct native shares required");
                        shares[ids[0]]=second; shares[ids[1]]=first;
                        stale=selected with{SectionAmountsJson=map.ToJsonString()};
                    }
                    Need(stale!=selected,"stale-member control did not change");
                    var read=BindLinked(view,stale);
                    Program.PumpUntil(()=>read.IsCompleted,"reject stale native linked member");
                    read.GetAwaiter().GetResult();
                    Need(probe.Source is null && grid.ItemsSource is null && view.ScopedReadCursor is null &&
                        view.FindName("EditorRoot") is UIElement {IsVisible:false} &&
                        !((TextBlock)view.FindName("TotLine")).IsVisible && CompactFooter(view).Length==0 &&
                        view.FindName("RetryActButton") is Button {IsVisible:true},
                        "stale linked overview did not fail closed before presentation");
                    Console.WriteLine($"{label} mode={staleMode} mounted=0 pass=True");
                }
                finally{host.Close();}
            }
            CheckHeaders(); // exact completed checkpoint, native headers and zero journal after all visits
            Need(!File.Exists(guard.ReportPath) || !File.ReadLines(guard.ReportPath).Any(),"strict SQL barrier recorded an error");
            if(fixedChild)
                Console.WriteLine($"{label} fixed_child={child} distinct_source_roots={roots} act_owner={document} journal=0 pass=True");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder name,uint length,out uint needed);
    [DllImport("user32.dll",SetLastError=true)] private static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll")]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(IntPtr desktop);

    private static bool IsolatedPreflightDesktop()
    {
        // Use the stock private-launcher's real desktop, never activate/switch
        // the user's input desktop on behalf of this environment diagnostic.
        static string? Name(IntPtr handle)
        {
            var name=new StringBuilder(256);
            return handle!=IntPtr.Zero && GetUserObjectInformation(handle,2,name,(uint)(name.Capacity*sizeof(char)),out _)
                ? name.ToString() : null;
        }
        var thread=Name(GetThreadDesktop(GetCurrentThreadId()));
        if(thread is null || !Regex.IsMatch(thread,@"\AGmcIsolatedQa_[0-9a-f]{32}\z",RegexOptions.CultureInvariant))return false;
        var input=OpenInputDesktop(0,false,1); // DESKTOP_READOBJECTS
        if(input==IntPtr.Zero)return false;
        try
        {
            var current=Name(input);
            return current is not null && !string.Equals(thread,current,StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseDesktop(input); }
    }

    // Environment witness only: the exact real WPF control and gesture, with
    // three inert rows and a held formatter. No connection, lease, journal,
    // fabricated native owner, or acceptance result is produced here.
    private static int RunFocusPreflight()
    {
        Application? app=null;
        Window? host=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        var oldContext=SynchronizationContext.Current;
        var completion=new TaskCompletionSource<IReadOnlyList<KsRowVm>>(TaskCreationOptions.RunContinuationsAsynchronously);
        IReadOnlyList<KsRowVm> rows=Array.Empty<KsRowVm>();
        bool current=true;
        try
        {
            var profile=Path.Combine(Path.GetTempPath(),"gmc-ks-focus-precheck-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();
            GridEditInteraction.Install();

            var positions=Enumerable.Range(1,3).Select(i=>new SqlServerActs.ActSheetRow(
                i,1,i.ToString(CultureInfo.InvariantCulture),"Inert focus probe "+i,"шт",
                8m,12.31m,0m,false,"",i,2m,"",12.31m,0m,1m,0m,false)).ToArray();
            var sheet=new SqlServerActs.ActSheetData([new(1,"Probe",false,0)],positions,
                new Dictionary<long,string>(),new Dictionary<long,string>(),false,"");
            rows=ActsEditorView.PrepareActGridRows(sheet,null,false,default);
            Need(rows.Count==4 && rows.Count(r=>!r.IsSection)==3,"exact inert preflight rows");

            var view=new ActsEditorView();
            host=new Window{Content=view, Width=1100,Height=730,ShowInTaskbar=false,ShowActivated=true};
            host.Show();
            view.ShowActSelector(true);
            var grid=(DataGrid)view.FindName("ActGrid");
            ((Grid)view.FindName("EditorRoot")).IsEnabled=false;
            var paint=view.OfferActGridAsync(1,sheet,null,rows,()=>current,()=>current,()=>completion.Task,
                revision:"focus-preflight-only");
            Program.PumpUntil(()=>paint.IsCompleted || (grid.IsVisible && grid.ItemsSource is ObservableCollection<KsRowVm> &&
                GridViewportOffsets.VisibleItems(grid).OfType<KsRowVm>().Count(r=>!r.IsSection)>=2),
                "preflight actual mounted held ActGrid");
            Need(!paint.IsCompleted && host.IsActive && Keyboard.Modifiers==ModifierKeys.None &&
                grid.IsReadOnly && !grid.CanUserSortColumns && view.ScopedReadCursor is null,
                $"preflight focus unavailable: active={host.IsActive}, completed={paint.IsCompleted}, readOnly={grid.IsReadOnly}");
            var source=grid.ItemsSource;
            var input=MovePrefixSelection(grid,GridViewportOffsets.VisibleItems(grid).OfType<KsRowVm>().ToArray());
            var opening=M(view,"_openingGrid");
            Need(opening?.GetType().GetField("Interacted",Members)?.GetValue(opening) is true &&
                !paint.IsCompleted && grid.IsReadOnly && ReferenceEquals(grid.ItemsSource,source),
                "preflight real key did not interact with the held read-only table");
            VerifyPrefixInput(grid,input,"held DB-free preflight");
            current=false;
            completion.TrySetResult(rows);
            Program.PumpUntil(()=>paint.IsCompleted,"withdraw unaccepted preflight prefix");
            Need(paint.GetAwaiter().GetResult() is null && grid.ItemsSource is null &&
                view.ScopedReadCursor is null,"preflight prefix failed to withdraw");
            Console.WriteLine("KS_FOCUS_PRECHECK_ONLY READY actual_held_grid=True routed_down=True actual_keyboard_focus=True selected_cells=1 native_sql=False acceptance=False");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine("KS_FOCUS_PRECHECK_ONLY RED native_sql=False acceptance=False: "+ex);
            return 1;
        }
        finally
        {
            current=false;
            completion.TrySetResult(rows);
            host?.Close();
            app?.Shutdown();
            SynchronizationContext.SetSynchronizationContext(oldContext);
            EstimateUiSettings.CheckProfileDirectory=oldProfile;
        }
    }

    private sealed record PrefixInput(KsRowVm Row,DataGridColumn Column,IInputElement Focus);

    private static DataGridCell? MountedPrefixCell(DataGrid grid,KsRowVm row,DataGridColumn column)
    {
        if(grid.ItemContainerGenerator.ContainerFromItem(row) is not DataGridRow {IsVisible:true} container)
            return null;
        for(DependencyObject? element=column.GetCellContent(container);
            element is not null && !ReferenceEquals(element,container);
            element=VisualTreeHelper.GetParent(element))
            if(element is DataGridCell {IsVisible:true} cell &&
                ReferenceEquals(cell.Column,column) && ReferenceEquals(cell.DataContext,row))
                return cell;
        return null;
    }

    private static PrefixInput MovePrefixSelection(DataGrid grid,IReadOnlyList<KsRowVm> visible)
    {
        var rows=visible.Where(r=>!r.IsSection && r.PositionId>0).OrderBy(r=>grid.Items.IndexOf(r)).Take(2).ToArray();
        Need(rows.Length==2 && !ReferenceEquals(rows[0],rows[1]) && grid.Items.IndexOf(rows[0])>=0 && grid.Items.IndexOf(rows[1])==grid.Items.IndexOf(rows[0])+1,"two adjacent mounted native position rows required");
        var column=grid.Columns.Single(c=>Equals(c.Header,"Наименование"));
        var from=MountedPrefixCell(grid,rows[0],column);
        var to=MountedPrefixCell(grid,rows[1],column);
        Need(from is not null && to is not null && !ReferenceEquals(from,to),
            "native input cells must both already be realized in the first viewport");

        // Establish one real cell as the starting keyboard selection. The
        // subsequent movement is the actual DataGrid's routed Down gesture.
        var start=new DataGridCellInfo(rows[0],column);
        grid.CurrentCell=start;
        grid.SelectedCells.Clear();
        grid.SelectedCells.Add(start);
        Need(from!.Focus() && from.IsKeyboardFocusWithin &&
            ReferenceEquals(grid.CurrentCell.Item,rows[0]) && ReferenceEquals(grid.CurrentCell.Column,column),
            "could not focus the actual mounted starting cell");
        Need(grid.SelectedCells.Count==1 && grid.SelectedCells.Contains(start),"starting selection not exact");
        var presentation=PresentationSource.FromVisual(from);
        Need(presentation is not null,"native cell has no presentation source");
        var key=new KeyEventArgs(Keyboard.PrimaryDevice,presentation!,Environment.TickCount,Key.Down)
            {RoutedEvent=Keyboard.PreviewKeyDownEvent};
        from.RaiseEvent(key);
        if(!key.Handled)
        {
            key.RoutedEvent=Keyboard.KeyDownEvent;
            from.RaiseEvent(key);
        }
        // Never set the target cell/focus directly if the key failed to navigate.
        var focus=Keyboard.FocusedElement;
        Need(focus is not null && to!.IsKeyboardFocusWithin,"local Down did not focus the next mounted cell");
        var result=new PrefixInput(rows[1],column,focus!);
        VerifyPrefixInput(grid,result,"native first frame after Down");
        return result;
    }

    private static void VerifyPrefixInput(DataGrid grid,PrefixInput input,string phase)
    {
        var cell=MountedPrefixCell(grid,input.Row,input.Column);
        Need(cell is not null && cell.IsKeyboardFocusWithin && grid.IsKeyboardFocusWithin &&
            ReferenceEquals(input.Focus,Keyboard.FocusedElement) &&
            ReferenceEquals(grid.CurrentCell.Item,input.Row) && ReferenceEquals(grid.CurrentCell.Column,input.Column) &&
            grid.SelectedCells.Count==1 &&
            ReferenceEquals(grid.SelectedCells[0].Item,input.Row) &&
            ReferenceEquals(grid.SelectedCells[0].Column,input.Column) &&
            GridEditInteraction.EditingCellContent(grid) is null,
            $"exact native selection/focus lost {phase}");
    }

    private static bool BeginQuantity(DataGrid grid,DataGridColumn column)
    {
        var row=grid.Items.OfType<KsRowVm>().First(r=>!r.IsSection);
        grid.ScrollIntoView(row,column); grid.UpdateLayout();
        grid.CurrentCell=new(row,column); grid.Focus();
        bool admitted=grid.BeginEdit();
        Need(admitted==(GridEditInteraction.EditingCellContent(grid) is not null),
            "quantity admission and realized editor disagree");
        return admitted;
    }

    private static string CompactFooter(ActsEditorView view)
    {
        var line=(TextBlock)view.FindName("TotLine");
        return new TextRange(line.ContentStart,line.ContentEnd).Text;
    }

    private static void VerifyCompactFooter(string text,Native native,long actId)
    {
        var act=native.Acts.Single(a=>a.Id==actId);
        var footer=ActsEditorView.ActFooter.For(native.Acts,act,native.Totals);
        Need(new[]{act.Materials,act.Smr,act.Total,footer.Pending,footer.Left}.All(x=>text.Contains(Money.Format(x))) &&
            text.Contains($"{footer.SignedPercent:0}%"),"compact footer differs from native act/contract");
    }

    private static void VerifyFinal(ActsEditorView view,DataGrid grid,Native native,long actId,SqlWriteFeedCursor floor,bool editable)
    {
        var sheet=M(view,"_sheet") as SqlServerActs.ActSheetData;
        var details=M(view,"_details") as SqlServerActs.ActDetails;
        var totals=M(view,"_totals") as ContractTotals;
        static bool Map(IReadOnlyDictionary<long,string> a,IReadOnlyDictionary<long,string> b)=>
            a.Count==b.Count && a.All(x=>b.TryGetValue(x.Key,out var value)&&value==x.Value);
        Need(view.ScopedReadCursor?.IsSameCompletedCheckpoint(floor)==true && view.SelectedActId==actId &&
            string.IsNullOrEmpty(view.ActsSnapshotRevision) && sheet is not null && sheet.NativeOwner==native.Sheet.NativeOwner &&
            sheet.Systems.SequenceEqual(native.Sheet.Systems) && sheet.Positions.SequenceEqual(native.Sheet.Positions) &&
            Map(sheet.RefNumbers,native.Sheet.RefNumbers) && Map(sheet.RefDisplay,native.Sheet.RefDisplay) &&
            sheet.NumManual==native.Sheet.NumManual && sheet.Form==native.Sheet.Form && details==native.Details &&
            totals==native.Totals && view.ActsSnapshot.SequenceEqual(native.Acts),"final authoritative owner/sheet differs");
        var expected=ActsEditorView.PrepareActGridRows(native.Sheet,native.Details,native.Rules.Has(native.Sheet.Form,"round_rows"),default);
        var actual=grid.Items.OfType<KsRowVm>().ToArray();
        static bool Same(KsRowVm a,KsRowVm b)=>a.IsSection==b.IsSection && a.SystemId==b.SystemId && a.PositionId==b.PositionId &&
            a.Num==b.Num && a.Name==b.Name && a.Unit==b.Unit && a.QtyByKp==b.QtyByKp && a.Before==b.Before &&
            a.NowValue==b.NowValue && a.DisplayNow==b.DisplayNow && a.Left==b.Left && a.Issued==b.Issued &&
            a.Price==b.Price && a.DisplayAmount==b.DisplayAmount && a.NameToolTip==b.NameToolTip;
        Need(actual.Length==2502 && actual.Length==expected.Count && actual.Zip(expected).All(p=>Same(p.First,p.Second)),
            "final native positions/section amounts differ");
        var act=native.Acts.Single(a=>a.Id==actId);
        Need(((TextBlock)view.FindName("MatValue")).Text==Money.Format(act.Materials) &&
            ((TextBlock)view.FindName("TotalValue")).Text==Money.Format(act.Total) &&
            ((CheckBox)view.FindName("SignedCheck")).IsChecked==native.Details.Signed &&
            ((TextBox)view.FindName("PnrInput")).IsEnabled==editable,"final footer, signature or charge availability differs");
        if(native.Details.SmrMode=="systems")
        {
            var sections=actual.Where(r=>r.IsSection).ToArray();
            bool signed=native.Details.Signed;
            Need(sections.Length==2 && sections.All(r=>r.InAct) &&
                sections[0].Amount==Money.Format(signed?21897m:43837m) &&
                sections[1].Amount==Money.Format(signed?31577.5m:63178m) &&
                ((CheckBox)view.FindName("SmrBySystemCheck")).IsChecked==true,
                "linked section work/transport did not follow signed/draft allocation on both rows");
        }
        var otherSmr=native.Acts.Where(peer=>peer.Id!=actId).Sum(peer=>peer.Smr);
        Need(otherSmr>0 && ((TextBlock)view.FindName("SmrHint")).Text.Contains(Money.Format(native.Totals.Smr-otherSmr)),
            "remaining SMR does not include the native peer");
        VerifyCompactFooter(CompactFooter(view),native,actId);
    }

    // Count Add notifications inside actual Dispatcher operations, not render
    // deltas (several <=64 batches may fit between two composition frames).
    internal sealed class PrefixProbe<T> : IDisposable where T : class
    {
        private readonly DataGrid grid;
        private readonly Func<bool> unadmitted;
        private readonly bool requireGridReadOnly;
        private readonly DependencyPropertyDescriptor descriptor;
        private readonly DispatcherHooks hooks;
        private readonly List<DispatcherOperation> active=new();
        private readonly Dictionary<DispatcherOperation,int> portions=new();
        internal ObservableCollection<T>? Source { get; private set; }
        internal int Additions { get; private set; }
        internal int MaxPortion { get; private set; }
        internal string? Error { get; private set; }

        internal PrefixProbe(DataGrid grid,Func<bool> unadmitted,bool requireGridReadOnly=true)
        {
            this.grid=grid;
            this.unadmitted=unadmitted;
            this.requireGridReadOnly=requireGridReadOnly;
            descriptor=DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty,typeof(DataGrid))!;
            descriptor.AddValueChanged(grid,SourceChanged);
            hooks=grid.Dispatcher.Hooks;
            hooks.OperationStarted+=Started;
            hooks.OperationCompleted+=Finished;
            hooks.OperationAborted+=Finished;
        }
        private void Started(object? sender,DispatcherHookEventArgs e)
        { if(grid.Dispatcher.CheckAccess()) active.Add(e.Operation); }
        private void Finished(object? sender,DispatcherHookEventArgs e)
        { if(grid.Dispatcher.CheckAccess()) active.Remove(e.Operation); }
        private void SourceChanged(object? sender,EventArgs e)
        {
            if(Source is null && grid.ItemsSource is ObservableCollection<T> source)
            {
                Source=source;
                source.CollectionChanged+=Changed;
            }
        }
        private void Changed(object? sender,NotifyCollectionChangedEventArgs e)
        {
            if(e.Action!=NotifyCollectionChangedAction.Add) return; // measured viewport may trim its first candidate prefix
            int added=e.NewItems?.Count??0;
            Additions+=added;
            if(!ReferenceEquals(grid.ItemsSource,Source) || requireGridReadOnly && !grid.IsReadOnly || grid.CanUserSortColumns || !unadmitted() || added<=0 ||
                active.LastOrDefault() is not { Priority:DispatcherPriority.Background } operation)
            {
                Error??="tail joined foreign/unprotected source or was not a background operation";
                return;
            }
            int count=portions.GetValueOrDefault(operation)+added;
            portions[operation]=count;
            MaxPortion=Math.Max(MaxPortion,count);
            if(count>64) Error??="more than 64 rows in one Dispatcher background portion";
        }
        public void Dispose()
        {
            if(Source is { } source) source.CollectionChanged-=Changed;
            descriptor.RemoveValueChanged(grid,SourceChanged);
            hooks.OperationStarted-=Started;
            hooks.OperationCompleted-=Finished;
            hooks.OperationAborted-=Finished;
        }
    }
}
