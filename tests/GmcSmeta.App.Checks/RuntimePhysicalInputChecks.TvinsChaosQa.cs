using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Normal, naturally paced WPF input; never hold SQL, suspend a reader,
// force ACK, set private model state, click the user's desktop or retry COMMIT.
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaTvinsChaosFlag="GMC_INPUT_FINALQA_TVINS_CHAOS";
    private const string ChaosDb="GmcSmetaPilot_Test_Dot_FinalQA_ContextTvinsChaos_20261227A";
    private static readonly Guid ChaosGuid=new("700db9ea-f469-4b28-af02-7795a429cadb");
    private static readonly Guid ChaosEpoch=new("97b90c9f-821d-42eb-8083-415107a87da2");
    private const string ChaosDeployment="c3d288bd384d4b4e9219d59e6a9fcc7d";
    private const string ChaosEvidence=@"C:\Users\user\GMC_S01_Dot_20261225\finalqa-tvins-chaos-A";

    private static int RunFinalQaTvinsChaos(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",FinalQaTvinsChaosFlag};
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TVINS_CHAOS "+why);}
        Need(Env(FinalQaTvinsChaosFlag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==20066&&Env("GMC_COST_DOCUMENT")=="20066"&&Env("GMC_COST_DEPLOYMENT")==ChaosDeployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==ChaosGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==ChaosEpoch&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==ChaosDb&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active&&StartupTrace.Enabled,
            "exact_fresh_trace_fixture");
        object? State(string key)=>Member(page,key);
        object? Burst()=>State("_scopedCellBurst");
        int Count(object? items)=>items switch {System.Collections.ICollection c=>c.Count,System.Collections.IEnumerable e=>e.Cast<object>().Count(),_=>0};
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        bool Pending()=>page.HasUnsettledCacheWrites||State("_saveAwaitingReadback") is true||State("_scopedCellBurst") is not null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)State(stack)!).ToArray();
        string TabState()
        {
            var tabs=new (string Mode,string Radio,string Panel)[]{
                ("estimate","EstimateModeTab","EstimateTablePanel"),("materials","MaterialsModeTab","MaterialsPanel"),
                ("summary","SummaryModeTab","SummaryPanel"),("totals","TotalsModeTab","TotalsPanel")};
            return string.Join('|',tabs.Select(t=>$"{t.Mode}:checked={(page.FindName(t.Radio) as RadioButton)?.IsChecked==true}:visible={(page.FindName(t.Panel) as FrameworkElement)?.IsVisible==true}"));
        }
        void Dump(string phase)
        {
            var cursor=State("_scopedCursor") as SqlWriteFeedCursor;
            var observed=State("_scopedFeedCursor") as SqlWriteFeedCursor;
            var burst=Burst();var grid=page.FindName("EstimateGrid") as DataGrid;
            Console.WriteLine($"CHAOS_STATE {phase} mode={State("_visibleEstimateMode")} pending={Pending()} refresh={State("_refreshing")} reader={State("_reloadCancellation") is not null} timer={Member(State("_reloadTimer")!,"IsEnabled")} readback={State("_saveAwaitingReadback")} error={State("_saveError") is not null} conflict={State("_serverConflict")} unknown={State("_scopedUnresolved") is not null} publication={State("_estimateReadbackPublicationPending")} pending_writes={State("_pendingWrites")} queue_pending={State("ScopedQueuePending")} read_lease={State("_inputReadback") is not null} receipt_map={Count(State("_scopedCellReadbacks"))} burst={burst is not null} accepted={Count(burst is null?null:Member(burst,"Accepted"))} next={(burst is null?null:Member(burst,"Next"))} burst_pending={Count(burst is null?null:Member(burst,"Pending"))} history={History().Length} cursor={cursor?.Version}/{observed?.Version} published_equal={Equals(State("_publishedEstimateRevision"),State("_serverRevision"))} editor={grid is not null&&GridEditInteraction.EditingCellContent(grid) is not null} row_pending={grid is not null&&GridEditInteraction.HasPendingEdit(grid)} tabs={TabState()} utc={DateTime.UtcNow:O}");
        }
        bool Wait(Func<bool> done,int ms,string name)
        {
            var timer=Stopwatch.StartNew();
            Program.PumpUntil(()=>Unsafe()||done()||timer.ElapsedMilliseconds>=ms,name);
            return !Unsafe()&&done();
        }
        void Dwell(int ms)
        {
            if(ms<=0)return;
            var timer=Stopwatch.StartNew();
            Program.PumpUntil(()=>Unsafe()||timer.ElapsedMilliseconds>=ms,"natural user think/type interval");
        }
        (SqlFinancialGraphOriginal Original,SqlWriteFeedCursor Cursor,long Journal,long Applied,int Unique,int Clients,bool Durable)
            Read(IReadOnlyList<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>? owns=null)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var original=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(checkpoint.Cursor.ProtocolEpoch==ChaosEpoch&&!checkpoint.Cursor.IsPartial&&
                original.Identity is {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                original.Identity.ProtocolEpoch==ChaosEpoch&&!original.Graph.HasOtherContract,"exact_native_TVINS");
            long journal,applied;int unique,clients;
            using(var q=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id) FROM dbo.gmc_write_operations",conn,tx))
            using(var r=q.ExecuteReader())
            {Need(r.Read(),"native_journal");journal=r.GetInt64(0);applied=r.GetInt64(1);unique=r.GetInt32(2);clients=r.GetInt32(3);}
            bool durable=true;
            foreach(var step in owns??Array.Empty<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>())
            {
                using var q=new SqlCommand("""
                    SELECT client_session_id,request_hash,receipt_version,outcome,DATALENGTH(receipt) AS receipt_length,
                        CASE WHEN DATALENGTH(receipt) BETWEEN 1 AND @max THEN receipt END AS receipt_payload,DATALENGTH(notification) AS notification_length,
                        CASE WHEN DATALENGTH(notification) BETWEEN 1 AND @max THEN HASHBYTES('SHA2_256',notification) END AS notification_hash
                    FROM dbo.gmc_write_operations WHERE operation_id=@op
                    """,conn,tx);
                q.Parameters.Add("@max",SqlDbType.Int).Value=SqlWriteReceiptCodec.MaxPayloadBytes;
                q.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=step.Command.Intent.OperationId;
                SqlWriteJournalResult recorded;
                using(var r=q.ExecuteReader(CommandBehavior.SequentialAccess))
                    recorded=SqlWriteReceiptStore.ReadLookup(r,step.Command.Intent);
                durable&=recorded.State==SqlWriteJournalState.Recorded&&recorded.Receipt is {} exact&&
                    step.Result.Receipt is {} receipt&&exact.Changes.SequenceEqual(receipt.Changes);
            }
            tx.Commit();return (original,checkpoint.Cursor,journal,applied,unique,clients,durable);
        }
        Need(Wait(Idle,30000,"normal_mainwindow_opening"),"opening_idle");
        var doc=State("_estimate") as EstimateDocument;
        var basis=State("_scopedEstimateFinancial");
        var original=Member(basis!,"Original") as SqlFinancialGraphOriginal;
        var identity=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        var session=State("_scopedSession") is Guid sid?sid:Guid.Empty;
        var opening=Read();
        Need(doc is {ContractId:20066,Locked:false,MoneyFromStages:false,SmrMode:"sum",Rows.Count:1338}&&
            original is not null&&identity is not null&&floor is not null&&session!=Guid.Empty&&
            ReferenceEquals(floor,State("_scopedIdentityCursor"))&&floor.IsSameCompletedCheckpoint(opening.Cursor)&&
            identity.Owner==original.Identity&&original.Identity==opening.Original.Identity&&identity.Nonce==nonce&&
            SqlLinkedFinancialGraph.Same(opening.Original.Graph,original.Graph)&&opening.Journal==0&&History().Length==0&&
            Equals(State("_visibleEstimateMode"),"estimate"),"mounted_owner_exact");
        long[] ids=[57958,58123,57967,57173,57338,57545,58122,81191,57957];
        double[] prices=[115059,6690,2380,12391.4,1176,15704,11277,18180,115059];
        var raw=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:true);
        var procurement=ClickCommitProcurement(connection,nonce,document,ids);
        Need(procurement.Length==ids.Length&&ids.Select((id,i)=>identity!.Rows.TryGetValue(id,out var native)&&
            native is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&!identity.HasChildren(id)&&
            SqlWriteValue.From(prices[i]).MatchesNative(raw[(id,"price")])&&
            Equals(raw[(id,"formulas")],"{}")).All(v=>v),"nine_actual_B1_B2_raw");
        // Consume once before any real routed editor gesture. The rest is an
        // observational plan, never modify the original or reuse a spent copy.
        Directory.CreateDirectory(ChaosEvidence);
        using(var consumed=new FileStream(Path.Combine(ChaosEvidence,ChaosGuid.ToString("N")+".consumed"),
            FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {using var writer=new StreamWriter(consumed,leaveOpen:true);writer.WriteLine($"session={session:D}");writer.Flush();consumed.Flush(true);}
        var projected=ids.Select((id,i)=>(id,prices[i])).ToDictionary(p=>p.id,p=>p.Item2);
        var planned=new List<(long Id,double Old,double Next)>();
        int noops=0,drafts=0,blocked=0,tabAttempts=0,tabRefused=0,noopsDuringPending=0;
        bool bad=false,painted=true;
        DataGrid? Grid(string mode)=>page.FindName(mode switch{"estimate"=>"EstimateGrid","materials"=>"MaterialsGrid","summary"=>"SummaryGrid",_=>"TotalsGrid"}) as DataGrid;
        string Tab(string mode)=>mode switch{"estimate"=>"Estimate","materials"=>"Materials",_=>"Summary"};
        object? Row(DataGrid grid,long id)
        {
            var rows=grid.Items.Cast<object>().Where(r=>PhysicalId(r)==id).Take(2).ToArray();
            return rows.Length==1?rows[0]:null;
        }
        DataGridColumn? Col(DataGrid grid,string mode)
        {
            var columns=grid.Columns.Where(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
                (RuntimeInputBurstChecks.NativeField(Tab(mode),c.SortMemberPath)=="price"||
                 RuntimeInputBurstChecks.NativeField(Tab(mode),c.Header?.ToString()??"")=="price")).Take(2).ToArray();
            return columns.Length==1?columns[0]:null;
        }
        bool Attempt(string phase,long id,string input,int thinkMs,bool cancel=false)
        {
            if(Unsafe())return false;
            var mode=State("_visibleEstimateMode") as string??"";
            var grid=Grid(mode);var row=grid is null?null:Row(grid,id);var col=grid is null?null:Col(grid,mode);
            if(grid is null||row is null||col is null||!grid.IsLoaded||!grid.IsVisible||!grid.IsEnabled)
            {blocked++;Console.WriteLine($"CHAOS_OFFER {phase} unavailable mode={mode} row={row is not null} col={col is not null}");Dump(phase+"_unavailable");return false;}
            var cell=ScopedEnterHarness.VisibleCell(grid,row,col);
            if(cell is null){grid.ScrollIntoView(row,col);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,col);}
            if(cell is null){blocked++;Dump(phase+"_not_realized");return false;}
            var pendingBefore=Pending();var timer=Stopwatch.StartNew();GridEditingChecks.Click(cell,1);
            if(!ReferenceEquals(grid.CurrentCell.Item,row)||!ReferenceEquals(grid.CurrentCell.Column,col)||!cell.IsKeyboardFocusWithin||
                GridEditInteraction.EditingCellContent(grid) is not null)
            {blocked++;Dump(phase+"_selection_or_existing_editor");return false;}
            DataGridBeginningEditEventArgs? begun=null;
            void ObserveBegin(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col))begun=e;}
            grid.BeginningEdit+=ObserveBegin;TextCompositionEventArgs first;
            try{first=GridEditingChecks.TypeAtCell(cell,input[..1]);}finally{grid.BeginningEdit-=ObserveBegin;}
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            bool ready=first.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input[..1];
            Console.WriteLine($"CHAOS_FIRST {phase} mode={mode} id={id} ready={ready} native_begin_seen={begun is not null} canceled={begun?.Cancel} first_ms={timer.Elapsed.TotalMilliseconds:F2} pending_before={pendingBefore} reader_now={State("_reloadCancellation") is not null}");
            if(!ready){blocked++;Dump(phase+"_first_refused");return false;}
            // Real user typing interval between first key and Enter. Let the
            // already-running native reader/collector and WPF dispatcher progress naturally.
            Dwell(thinkMs/2);
            if(Unsafe()||!ReferenceEquals(editor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)))||
                !ReferenceEquals(grid.CurrentCell.Item,row)||!ReferenceEquals(grid.CurrentCell.Column,col))
            {bad=true;Dump(phase+"_editor_owner_lost_while_typing");return false;}
            if(input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,input[1..]));
            Dwell(thinkMs-thinkMs/2);
            if(Unsafe()||!ReferenceEquals(editor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)))||
                !ReferenceEquals(grid.CurrentCell.Item,row)||!ReferenceEquals(grid.CurrentCell.Column,col)||
                !MatchesText("price",editor!.Text,input))
            {bad=true;Dump(phase+"_composition_owner_lost");return false;}
            int commits=0;bool rejected=false;
            void Observe(object? _,DataGridCellEditEndingEventArgs e)
            {
                if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col)&&e.EditAction==DataGridEditAction.Commit)
                {commits++;rejected|=e.Cancel;}
            }
            grid.CellEditEnding+=Observe;timer.Restart();
            try
            {
                if(cancel)
                {
                    var src=PresentationSource.FromVisual(editor!)!;
                    var key=new KeyEventArgs(Keyboard.PrimaryDevice,src,Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                    editor!.RaiseEvent(key);
                    if(!key.Handled){key.RoutedEvent=Keyboard.KeyDownEvent;editor.RaiseEvent(key);}
                }
                else ScopedEnterHarness.Enter(grid);
            }
            finally{grid.CellEditEnding-=Observe;}
            bool closed=GridEditInteraction.EditingCellContent(grid) is null;
            if(cancel)
            {
                bool exact=commits==0&&closed;
                if(exact)drafts++;else bad=true;
                Console.WriteLine($"CHAOS_ESC {phase} exact={exact} commit_events={commits} row_pending={GridEditInteraction.HasPendingEdit(grid)}");
                Dump(phase+"_esc");
                return exact;
            }
            bool accepted=commits==1&&!rejected&&closed&&!Unsafe();
            bool visible=MatchesText("price",Displayed(row,"price"),input);
            var desired=double.Parse(input,CultureInfo.InvariantCulture);
            bool same=BitConverter.DoubleToInt64Bits(projected[id])==BitConverter.DoubleToInt64Bits(desired);
            if(accepted)
            {
                if(same){noops++;if(pendingBefore)noopsDuringPending++;}
                else {planned.Add((id,projected[id],desired));projected[id]=desired;}
                painted&=visible;
            }
            else{blocked++;bad|=commits>1;}
            Console.WriteLine($"CHAOS_ENTER {phase} accepted={accepted} same_value={same} painted={visible} commits={commits} rejected={rejected} enter_ms={timer.Elapsed.TotalMilliseconds:F2}");
            Dump(phase+"_enter");
            return accepted;
        }
        bool Switch(string mode,string phase)
        {
            if(Unsafe())return false;
            var tab=(RadioButton)page.FindName(mode switch{"estimate"=>"EstimateModeTab","materials"=>"MaterialsModeTab","summary"=>"SummaryModeTab",_=>"TotalsModeTab"});
            var before=State("_visibleEstimateMode") as string;
            tabAttempts++;
            Console.WriteLine($"CHAOS_TAB_BEFORE {phase} mode={before} tabs={TabState()}");
            if(!tab.IsLoaded||!tab.IsVisible||!tab.IsEnabled){tabRefused++;Dump(phase+"_tab_disabled");return false;}
            var args=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                {RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent,Source=tab};
            tab.RaiseEvent(args);
            if(!args.Handled)tab.IsChecked=true; // existing actual Checked handler
            bool changed=Equals(State("_visibleEstimateMode"),mode);
            if(!changed)tabRefused++;
            Console.WriteLine($"CHAOS_TAB {phase} from={before} target={mode} preview_refused={args.Handled} changed={changed} pending={Pending()} actual_mode={State("_visibleEstimateMode")} tabs={TabState()}");
            Dump(phase+"_tab");
            return changed;
        }
        bool VerifyForward(out bool durableHistory)
        {
            var h=History();var native=Read(h);
            var allowedTargets=projected.ToDictionary(p=>new SqlWriteTarget(SqlWriteEntity.Position,p.Key,"price"),p=>SqlWriteValue.From(p.Value));
            bool graph=native.Original.Graph.OwnerId==opening.Original.Graph.OwnerId&&native.Original.Graph.Cells.Count==opening.Original.Graph.Cells.Count&&
                opening.Original.Graph.Cells.All(p=>native.Original.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(allowedTargets.GetValueOrDefault(p.Key,p.Value)));
            var targetRaw=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:true);
            bool side=raw.Count==targetRaw.Count&&raw.All(p=>targetRaw.TryGetValue(p.Key,out var v)&&
                (p.Key.Field=="price"?SqlWriteValue.From(projected[p.Key.Id]).MatchesNative(v):SqlWriteValue.From(p.Value).MatchesNative(v)))&&
                SameClickProcurement(procurement,ClickCommitProcurement(connection,nonce,document,ids));
            // The independently known admitted values must be exactly the actual
            // ordered native own receipts, not only the final shown prices.
            bool ReceiptMatches((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,(long Id,double Old,double Next) expected)=>
                SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result)&&!step.Result.AlreadyRecorded&&
                step.Command.Intent.Changes.Count(c=>c.Target.Field=="price")==1&&
                step.Command.Intent.Changes.Single(c=>c.Target.Field=="price") is {} change&&
                change.Target==new SqlWriteTarget(SqlWriteEntity.Position,expected.Id,"price")&&change.Expected.MatchesNative(expected.Old)&&change.Desired.MatchesNative(expected.Next)&&
                step.Command.Intent.Changes.All(c=>c.Target.Field=="price"||c.Target.Field=="formulas"&&c.Expected.Equals(c.Desired));
            durableHistory=h.Length==planned.Count&&native.Durable&&(h.Zip(planned).All(p=>ReceiptMatches(p.First,p.Second))||
                h.Reverse().Zip(planned).All(p=>ReceiptMatches(p.First,p.Second)));
            bool all=graph&&side&&native.Journal==planned.Count&&native.Applied==planned.Count&&native.Unique==planned.Count&&native.Clients==(planned.Count==0?0:1);
            Console.WriteLine($"CHAOS_NATIVE planned={planned.Count} journal={native.Journal} applied={native.Applied} distinct={native.Unique} clients={native.Clients} graph={graph} raw_and_procurement={side} own_history={durableHistory} cursor={native.Cursor.Version}");
            return all;
        }
        Dump("opening");
        int[] dwell=[300,330,290,145,155,177,215,198];
        int[] gap=[210,160,240,270,220,130,150,0];
        bool firstRound=true;
        // Exact pattern of the user's live trace: first two unchanged, five
        // real writes, final same-value edit; editor remains open naturally
        // during the intervals (not just one synchronous test Gesture).
        for(int i=0;i<8;i++)
        {
            string literal=(i<2||i==7?projected[ids[i]]:120+i).ToString("G17",CultureInfo.InvariantCulture);
            if(!Attempt("trace_like_"+i,ids[i],literal,dwell[i])){firstRound=false;break;}
            Dwell(gap[i]);
        }
        if(firstRound&&!Unsafe())
        {
            // B2 selected, typed draft and actual Esc (no committed value).
            if(!Attempt("B2_draft_escape",ids[^1],"987",135,cancel:true))firstRound=false;
            if(!Unsafe())
            {
                Switch("materials","quick_materials");Dwell(70);
                Switch("summary","quick_summary");Dwell(110);
                Switch("estimate","quick_estimate");
            }
        }
        bool firstSettled=Wait(Idle,12000,"natural first round settle");Dump("first_round_terminal");
        if(firstRound&&firstSettled&&!Unsafe()&&!bad&&blocked==0)
        {
            if(!Equals(State("_visibleEstimateMode"),"estimate"))Switch("estimate","return_estimate");
            if(Wait(()=>Idle()&&Equals(State("_visibleEstimateMode"),"estimate"),4000,"actual estimate return"))
            {
                // A tighter burst, same-root second edit/no-op, then click
                // between tabs as soon as the real queue owns its last write.
                var sequence=new (long Id,string Text,int Dwell,int Gap)[]{
                    (ids[0],"209",30,0),(ids[1],"217",75,10),(ids[0],"209",140,0),(ids[2],"233",35,0)};
                foreach(var (entry,i) in sequence.Select((v,i)=>(v,i)))
                {
                    if(!Attempt("fast_"+i,entry.Id,entry.Text,entry.Dwell))break;
                    Dwell(entry.Gap);
                }
                if(!Unsafe()&&!bad&&blocked==0)
                {
                    Switch("materials","fast_materials");Dwell(85);
                    Switch("summary","fast_summary");Dwell(75);
                    Switch("estimate","fast_estimate");
                }
            }
        }
        bool settled=Wait(Idle,15000,"normal final settlement");Dump("before_any_F5");
        bool nativeExact=VerifyForward(out bool historyExact);
        bool stuck=!settled&&State("_scopedUnresolved") is null&&nativeExact&&planned.Count>0;
        bool f5Recovered=false;
        if(stuck&&State("_pendingWrites") is 0&&State("_scopedWritePending") is false&&
            State("_scopedUnresolved") is null&&new[]{"estimate","materials","summary","totals"}.All(m=>Grid(m) is not {} g||GridEditInteraction.EditingCellContent(g) is null)&&
            Window.GetWindow(page) is MainWindow main&&PresentationSource.FromVisual(main) is {} source)
        {
            // User's real existing F5 path, read-only, ONLY after the original
            // native receipts were independently confirmed; never retry input.
            var f5=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.F5){RoutedEvent=Keyboard.PreviewKeyDownEvent};
            main.RaiseEvent(f5);
            var recoveryClock=Stopwatch.StartNew();
            if(f5.Handled)Program.PumpUntil(()=>Idle()&&!Unsafe()||recoveryClock.ElapsedMilliseconds>=20000,"exact F5 manual readback");
            f5Recovered=f5.Handled&&Idle()&&!Unsafe();Dump("after_actual_F5");
            nativeExact&=VerifyForward(out historyExact);
        }
        Console.WriteLine($"CHAOS_TERMINAL first_round={firstRound} settled_before_F5={settled} stuck={stuck} f5_recovered={f5Recovered} blocked={blocked} noops={noops} noops_during_pending={noopsDuringPending} drafts={drafts} tab_attempts={tabAttempts} tab_refused={tabRefused} native_exact={nativeExact} exact_history={historyExact} painted={painted} bad={bad} no_replay=true");
        // Do not conceal a reproduced bug or issue additional native writes. If
        // all forward writes settled, the exact own history is left available
        // in this consumed disposable fixture; no inverse is needed to diagnose it.
        return settled&&nativeExact&&historyExact&&painted&&!bad&&blocked==0?0:1;
    }
}
