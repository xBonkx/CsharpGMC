using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    internal const string TwinHistoryPeerFlag="GMC_INPUT_TWIN_HISTORY_PEER";
    private const string HistoryPeerDb="GmcSmetaPilot_TxMeasure_20261228OwnSaleHistoryPeer5";
    private const string HistoryPeerDeployment="9629709564004030ab0542057b246ce4";
    private static readonly Guid HistoryPeerGuid=new("dfa52440-2092-44a5-9779-6e8c43580fca"),HistoryPeerEpoch=new("aa0501da-5061-4582-bfc4-03a8950e8e22");
    private const long HistoryPeerA=57339,HistoryPeerB=57973;
    private static string HistoryPeerDir=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225","twinSaleHistoryPeer-barriers-"+HistoryPeerGuid.ToString("N"));
    internal static bool TwinHistoryPeerRequested=>Environment.GetEnvironmentVariable(TwinHistoryPeerFlag)=="1";

    internal static void RequireTwinHistoryPeerTarget(SqlConnectionStringBuilder target,Guid guid,string deployment,Guid epoch,int document)
    {
        string? Env(string k)=>Environment.GetEnvironmentVariable(k);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",TwinHistoryPeerFlag};
        var role=Env("GMC_ORDINARY_WPF_ROLE");
        if(!TwinHistoryPeerRequested||role is not ("a" or "b")||Env("GMC_INPUT_DISPOSABLE_COPY")!="YES"||Env("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1"||
            target.InitialCatalog!=HistoryPeerDb||target.DataSource!="localhost"||!target.IntegratedSecurity||target.TrustServerCertificate||
            guid!=HistoryPeerGuid||deployment!=HistoryPeerDeployment||epoch!=HistoryPeerEpoch||document!=20066||!StartupTrace.Enabled||
            (Directory.Exists(HistoryPeerDir)&&Directory.EnumerateFiles(HistoryPeerDir,role+"-*").Any())||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&!string.IsNullOrEmpty(Env(k))))
            throw new InvalidOperationException("TWIN_HISTORY_PEER exact fresh isolated role/fixture required; no replay");
    }

    internal static int RunTwinHistoryPeer(EstimateView page,string cs,string nonce,int document)
    {
        string Env(string k)=>Environment.GetEnvironmentVariable(k)??"";
        RequireTwinHistoryPeerTarget(new(cs),Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),document);
        var role=Env("GMC_ORDINARY_WPF_ROLE");bool first=role=="a";var other=first?"b":"a";
        long own=first?HistoryPeerA:HistoryPeerB;double before=first?152:1716,after=first?153.25:1720;
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TWIN_HISTORY_PEER "+role+" "+why+" no_replay=true");}
        Need(SqlRuntimeAdmission.Active&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"owned admission missing");
        Directory.CreateDirectory(HistoryPeerDir);
        // Consume this exact role before any gesture. A restart is not a retry.
        using(var marker=new FileStream(Path.Combine(HistoryPeerDir,role+"-started"),FileMode.CreateNew,FileAccess.Write))
            marker.Write(System.Text.Encoding.UTF8.GetBytes(DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture)));
        string PathFor(string owner,string phase)=>Path.Combine(HistoryPeerDir,owner+"-"+phase);
        void Mark(string phase,string payload)
        {
            string path=PathFor(role,phase),tmp=path+"."+Environment.ProcessId+".tmp";
            using(var output=new StreamWriter(new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)))output.WriteLine(payload);
            File.Move(tmp,path);
        }
        object? S(string key)=>Member(page,key);
        bool Unsafe()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||
            S("_scopedQueue") is ContractCellSaveQueue q&&q.Blocked||page.HasCellRecovery;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Pending()=>page.HasUnsettledCacheWrites||S("_scopedWritePending") is true||S("_saveAwaitingReadback") is true||S("_inputReadback") is not null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        // Read-only evidence. Never print recovery text/labels or connection data;
        // report typed SQL result and fixed diagnostic categories instead.
        string Category(string? error)
        {
            if(string.IsNullOrEmpty(error))return "none";
            string[] keys=["timeout","timed out","deadlock","lock request","1205","1222","-2","истекло время","превышено время","взаимоблок","блокиров","конфликт","не подтвержден","не подтверждён","сверка","Dependency","SqlException","InvalidOperationException"];
            var matching=keys.Where(k=>error.Contains(k,StringComparison.OrdinalIgnoreCase)).ToArray();
            return matching.Length==0?$"other_length_{error.Length}":string.Join("|",matching);
        }
        void Diagnostic(string phase)
        {
            var queue=S("_scopedQueue") as ContractCellSaveQueue;
            var failure=queue?.FirstFailure;
            var result=failure?.ScopedResult;
            var unresolved=S("_scopedUnresolved");
            var pendingCommand=unresolved is null?null:Member(unresolved,"Command") as SqlWritePreparedCommand;
            var burst=S("_scopedCellBurst");
            var accepted=burst is null?null:Member(burst,"Accepted") as System.Collections.IEnumerable;
            var commands=accepted?.Cast<object>().Select(e=>Member(e,"Command") as SqlWritePreparedCommand).Where(c=>c is not null).ToArray()??[];
            string Describe(SqlWritePreparedCommand? command)=>command is null?"none":
                $"{command.Adapter.GetType().Name}/{command.Adapter.Kind}/{command.Intent.OperationId:N}/"+string.Join(",",command.Intent.Changes.Select(c=>$"{c.Target.Entity}:{c.Target.Field}"))+
                $"/domain_scope={command.DomainScope.Requests.Count}/execution_scope={command.ExecutionScope.Requests.Count}/exclusive={command.DomainScope.Requests.Count(x=>x.Mode==SqlWriteLockMode.Exclusive)}/"+
                $"scope_a={ScopeCount(command,HistoryPeerA)}/scope_b={ScopeCount(command,HistoryPeerB)}";
            int ScopeCount(SqlWritePreparedCommand command,long id)
            {
                string address="/Position/"+id.ToString("D20",CultureInfo.InvariantCulture)+"/";
                return command.DomainScope.Requests.Count(x=>x.Key.Resource.Contains(address,StringComparison.Ordinal));
            }
            var recovery=(S("_cellRecovery") as CellEditRecoveryLedger)?.Snapshot()??[];
            var status=(Window.GetWindow(page)?.FindName("StatusText") as TextBlock)?.Text;
            Console.WriteLine($"TWIN_HISTORY_PEER_DIAGNOSTIC role={role} phase={phase} server_conflict={S("_serverConflict")} save_error={Category(S("_saveError") as string)} status={Category(status)} pending={Pending()} queue_pending={queue?.PendingCount} queue_blocked={queue?.Blocked} queue_error={Category(queue?.LastError)} queue_saved={failure?.Saved} queue_unknown={failure?.UnknownCommit} queue_isolated={failure?.IsolatedConflict} result_state={result?.State} result_error_type={result?.ErrorType} result_sql_number={result?.SqlErrorNumber} result_has_conflict={result?.Conflict is not null} unresolved_type={unresolved?.GetType().Name} unresolved_command={Describe(pendingCommand)} accepted={string.Join("|",commands.Select(Describe))} recovery={string.Join("|",recovery.Select(x=>$"{x.Edit.Field}:{x.UnknownCommit}:{Category(x.Error)}"))} parent={(S("_scopedCursor") as SqlWriteFeedCursor)?.Version} cost={(S("_scopedMaterialsCursor") as SqlWriteFeedCursor)?.Version}");
        }
        void Wait(string phase,Func<bool> until,int seconds=25)
        {
            var clock=Stopwatch.StartNew();
            bool Failed()=>Unsafe()||File.Exists(PathFor(other,"failed"));
            Program.PumpUntil(()=>Failed()||until()||clock.Elapsed>TimeSpan.FromSeconds(seconds),phase);
            if(Failed()||!until())Diagnostic(phase);
            Need(!Failed()&&until(),phase+" unsafe="+Unsafe()+" pending="+Pending()+" undo="+History().Length);
        }
        string From(string phase)
        {
            string path=PathFor(other,phase);
            Wait("peer "+phase,()=>File.Exists(path));
            return File.ReadAllText(path).Trim();
        }
        long[] ids=[HistoryPeerA,HistoryPeerB];
        SqlWriteTarget Target(long id)=>new(SqlWriteEntity.Position,id,"price");
        (SqlFinancialGraphOriginal Graph,SqlWriteFeedCursor Cursor,long Journal,int Clients) Read()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var cursor=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default).Cursor;
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(cursor.ProtocolEpoch==HistoryPeerEpoch&&!cursor.IsPartial&&graph.Identity is {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                graph.Identity.ProtocolEpoch==HistoryPeerEpoch&&!graph.Graph.HasOtherContract,"native owner changed");
            using var count=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id) FROM dbo.gmc_write_operations",conn,tx);
            using var r=count.ExecuteReader();Need(r.Read(),"journal absent");long j=r.GetInt64(0);int clients=r.GetInt32(3);
            Need(r.GetInt64(1)==j&&r.GetInt32(2)==j,"nonconfirmed or repeated receipt in journal");r.Close();tx.Commit();
            return(graph,cursor,j,clients);
        }
        try
        {
            _=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,HistoryPeerDb,HistoryPeerGuid,HistoryPeerEpoch,document:20066,objectId:10016,positions:1248);
            Wait("pristine owner idle",Idle);
            var session=(Guid)S("_scopedSession")!;
            var opening=Read();var graph=opening.Graph.Graph;
            var raw=ReadNative(cs,nonce,document,ids,includeNotes:true,includeCatalog:true);
            var procurement=ClickCommitProcurement(cs,nonce,document,ids);
            Need(session!=Guid.Empty&&opening.Journal==0&&opening.Clients==0&&History().Length==0&&History(false).Length==0&&
                S("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal identity&&identity.Rows.Count==1248&&
                ids.All(id=>identity.Rows[id] is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&!identity.HasChildren(id)&&Equals(raw[(id,"formulas")],"{}"))&&
                SqlWriteValue.From(raw[(HistoryPeerA,"price")]).MatchesNative(152d)&&SqlWriteValue.From(raw[(HistoryPeerB,"price")]).MatchesNative(1716d)&&
                SqlWriteValue.From(raw[(HistoryPeerA,"qty")]).MatchesNative(2d)&&SqlWriteValue.From(raw[(HistoryPeerB,"qty")]).MatchesNative(1d)&&
                SqlWriteValue.From(raw[(HistoryPeerA,"purchase_price")]).MatchesNative(52d)&&SqlWriteValue.From(raw[(HistoryPeerB,"purchase_price")]).MatchesNative(858d)&&procurement.Length==2,
                "pristine exact independent price preimages missing");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var check=new SqlCommand("""
                SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.procurement pr ON pr.position_id=p.id
                WHERE sy.contract_id=20066 AND ((p.id=57339 AND p.system_id=32564 AND pr.id=4290 AND pr.supplier_id=35)
                    OR (p.id=57973 AND p.system_id=32560 AND pr.id=4255 AND pr.supplier_id=3))
                AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0 AND pr.cost_price IS NULL
                AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.act_lines ch WHERE ch.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines ch WHERE ch.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.movements ch WHERE ch.position_id=p.id);
                """,conn))
                Need(Convert.ToInt32(check.ExecuteScalar(),CultureInfo.InvariantCulture)==2,"exact independent retained procurement missing");
            Need(page.FindName("MaterialsModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual Materials unavailable");
            ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
            Wait("actual Materials mounted at pristine checkpoint",()=>Idle()&&Equals(S("_visibleEstimateMode"),"materials")&&
                Equals(S("_materialsMode"),"kp")&&S("_materialsData") is CostMaterialsData&&S("_scopedCursor") is SqlWriteFeedCursor parent&&parent.IsSameCompletedCheckpoint(opening.Cursor)&&
                S("_scopedMaterialsCursor") is SqlWriteFeedCursor material&&material.IsCompletedContinuationOf(parent));
            var grid=(DataGrid)((FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child).FindName("MaterialsGrid");
            Console.WriteLine($"TWIN_HISTORY_PEER_GRID role={role} mode={S("_visibleEstimateMode")} material_mode={S("_materialsMode")} ready={Idle()} grid_visible={grid.IsVisible} grid_enabled={grid.IsEnabled} rows={grid.Items.Count} columns={string.Join("|",grid.Columns.Select(c=>$"{c.Header}:{c.SortMemberPath}:{c.Visibility}:ro={c.IsReadOnly}:sort_native={RuntimeInputBurstChecks.NativeField("Materials",c.SortMemberPath)}:header_native={RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")}"))}");
            var candidates=grid.Columns.Where(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
                (RuntimeInputBurstChecks.NativeField("Materials",c.SortMemberPath)=="price"||
                 RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")=="price")).ToArray();
            Need(grid.IsLoaded&&grid.IsVisible&&grid.IsEnabled&&candidates.Length==1,"one actual visible editable sale column required");
            var column=candidates.Single();
            EstimateView.MaterialsRow Row(long id)=>(EstimateView.MaterialsRow)grid.Items.Cast<object>().Single(r=>PhysicalId(r)==id);
            var data=(CostMaterialsData)S("_materialsData")!;
            var basis=ids.ToDictionary(id=>id,id=>data.Positions.Single(p=>p.Id==id));
            Need(ids.All(id=>basis[id] is {ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:>0}&&Row(id).Source==basis[id]),"actual Materials source missing");
            string[] Frame(EstimateView.MaterialsRow row)=>MaterialPaint(row).Append(row.PendingAmountText).ToArray();
            bool Paint(double a,double b)=>ids.All(id=>Frame(Row(id)).SequenceEqual(Frame(MaterialOracle(basis[id] with{Price=Money.FromDouble(id==HistoryPeerA?a:b)}))));
            void Image(long journal,int clients,double a,double b,bool observed)
            {
                var now=Read(); // J2 is deliberately read under the held native root: snapshot only.
                var actual=journal==2?null:ReadNative(cs,nonce,document,ids,includeNotes:true,includeCatalog:true);
                SqlWriteValue Expected(SqlWriteTarget t,SqlWriteValue original)=>t==Target(HistoryPeerA)?SqlWriteValue.From(a):t==Target(HistoryPeerB)?SqlWriteValue.From(b):original;
                bool journalOk=now.Journal==journal&&now.Clients==clients;
                bool graphOk=now.Graph.Graph.OwnerId==graph.OwnerId&&now.Graph.Graph.Cells.Count==graph.Cells.Count&&
                    graph.Cells.All(p=>now.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(Expected(p.Key,p.Value)));
                bool rawOk=journal==2||actual is not null&&actual.Count==raw.Count&&raw.All(p=>actual.TryGetValue(p.Key,out var value)&&
                    Expected(new(SqlWriteEntity.Position,p.Key.Id,p.Key.Field),SqlWriteValue.From(p.Value)).MatchesNative(value));
                bool procOk=journal==2||SameClickProcurement(procurement,ClickCommitProcurement(cs,nonce,document,ids));
                var parent=S("_scopedCursor") as SqlWriteFeedCursor;
                var cost=S("_scopedMaterialsCursor") as SqlWriteFeedCursor;
                var seen=S("_materialsFeedObserved") as SqlWriteFeedCursor;
                bool parentOk=parent is {IsPartial:false}&&parent.ProtocolEpoch==HistoryPeerEpoch&&cost?.IsCompletedContinuationOf(parent)==true;
                bool costOk=cost?.IsSameCompletedCheckpoint(now.Cursor)==true&&ReferenceEquals(cost,S("_materialsFeedBasis"))&&seen?.IsCompletedContinuationOf(cost)==true;
                var currentData=S("_materialsData") as CostMaterialsData;
                bool ownerOk=Equals(S("_visibleEstimateMode"),"materials")&&Equals(S("_materialsMode"),"kp")&&
                    Equals(S("_contractId"),document)&&Equals(S("_objectId"),10016)&&Equals(S("_scopedReadNonce"),nonce)&&Equals(S("_scopedSession"),session)&&
                    grid.IsLoaded&&grid.IsVisible&&grid.IsEnabled&&currentData is {Locked:false}&&ids.All(id=>
                        currentData.Positions.SingleOrDefault(p=>p.Id==id) is {} source&&ReferenceEquals(source,Row(id).Source));
                bool paintOk=Paint(a,b);
                Console.WriteLine($"TWIN_HISTORY_PEER_IMAGE role={role} expected_j={journal} actual_j={now.Journal} expected_clients={clients} actual_clients={now.Clients} journal_ok={journalOk} graph_ok={graphOk} raw_ok={rawOk} procurement_ok={procOk} held_snapshot={journal==2} native_cursor={now.Cursor.Version} parent_cursor={parent?.Version} cost_cursor={cost?.Version} seen={seen?.Version} parent_ok={parentOk} cost_ok={costOk} owner_ok={ownerOk} paint_ok={paintOk} observed={observed}");
                Need(journalOk&&graphOk&&rawOk&&procOk&&(!observed||parentOk&&costOk&&ownerOk&&paintOk),
                    "exact native graph/peer/receipt/UI frame differs at J"+journal);
                Console.WriteLine($"TWIN_HISTORY_PEER_NATIVE role={role} journal={journal} clients={clients} A={a} B={b} graph_exact={graph.Cells.Count} observed={observed}");
            }
            Console.WriteLine($"TWIN_HISTORY_PEER_INITIAL_PAINT role={role} A={string.Join("|",Frame(Row(HistoryPeerA)))} B={string.Join("|",Frame(Row(HistoryPeerB)))}");
            Need(Paint(152,1716),"initial canonical mounted Materials price and dependent money frame differs");
            var window=Window.GetWindow(page)!;
            void Observe(double a,double b,string phase)
            {window.Activate();Wait(phase,()=>Idle()&&Paint(a,b));}
            Mark("ready",session.ToString("N"));var peerSession=Guid.ParseExact(From("ready"),"N");Need(peerSession!=session&&peerSession!=Guid.Empty,"distinct peer session required");
            var ownOps=new HashSet<Guid>();
            Guid Confirm(bool undo,double old,double target)
            {
                var step=History(!undo).Single();var cmd=step.Command;
                var scalar=cmd.Intent.Changes.Single(c=>c.Target==Target(own));
                Need(SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&!step.Result.AlreadyRecorded&&ownOps.Add(cmd.Intent.OperationId)&&
                    scalar.Expected.Equals(SqlWriteValue.From(old))&&scalar.Desired.Equals(SqlWriteValue.From(target))&&step.Result.Receipt is {} receipt&&
                    receipt.Changes.SequenceEqual(cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))&&
                    cmd.Adapter is SqlFinancialGraphCommand&&cmd.Intent.Changes.Count==2&&cmd.Intent.Changes.All(c=>c.Target==Target(own)||
                        c.Target==new SqlWriteTarget(SqlWriteEntity.Position,own,"formulas")&&c.Expected.MatchesNative("{}")&&c.Desired.Equals(c.Expected)),
                    "exact own price receipt/inverse missing");
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,cmd.Intent,step.Result);
                if(!undo)
                {
                    void Denied(Guid owner,SqlWriteExecutionResult result)
                    {
                        bool denied=false;
                        try
                        {
                            if(cmd.Adapter is SqlFinancialGraphCommand financial)_=financial.CreateInverse(owner,result,Guid.NewGuid());
                            else if(cmd.Adapter is SqlPurchasePriceKeyCommand price)_=price.CreateInverse(owner,result,Guid.NewGuid());
                            else throw new NotSupportedException("unexpected receipt adapter");
                        }
                        catch(InvalidOperationException){denied=true;}
                        Need(denied,"foreign or unknown inverse accepted");
                    }
                    Denied(peerSession,step.Result);Denied(session,new(SqlWriteExecutionState.Unconfirmed));
                }
                return cmd.Intent.OperationId;
            }
            void VerifyPeer(string phase)
            {
                Guid op=Guid.ParseExact(From(phase),"N");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
                using var q=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE outcome=1 AND operation_id=@op AND client_session_id=@session",conn);
                q.Parameters.AddWithValue("@op",op);q.Parameters.AddWithValue("@session",peerSession);
                Need(Convert.ToInt64(q.ExecuteScalar())==1,"exact peer receipt missing "+phase);
            }
            void GestureOwn()
            {
                window.Activate();var sample=new Sample(new(1,"price",own,true)){Input=after.ToString(CultureInfo.InvariantCulture)};
                bool moved=Gesture(grid,Row(own),column,sample,()=>
                {
                    var editor=S("_scopedMaterialsEditor");
                    object? E(string name)=>editor is null?null:Member(editor,name);
                    Console.WriteLine($"TWIN_HISTORY_PEER_EDITOR role={role} exact_editor={editor?.GetType().Name} root={E("FinancialRoot")?.GetType().Name} financial_sale={E("FinancialSale")?.GetType().Name} financial_plan={E("FinancialPlan")?.GetType().Name} company_qty={E("CompanyQuantityBasis")?.GetType().Name} owner_cursor={(S("_scopedCursor") as SqlWriteFeedCursor)?.Version} cost_cursor={(S("_scopedMaterialsCursor") as SqlWriteFeedCursor)?.Version}");
                },enterStarting:()=>{});
                Console.WriteLine($"TWIN_HISTORY_PEER_GESTURE role={role} admitted={moved} commits={sample.CommitEvents} enter_ms={sample.EnterMs:F2} immediate={MatchesText("price",Displayed(Row(own),"price"),sample.Input)}");
                Diagnostic("after_actual_gesture");
                Need(moved&&sample.CommitEvents==1&&MatchesText("price",Displayed(Row(own),"price"),sample.Input),"one actual native sale gesture refused");

            }
            Guid ConfirmOwnForward()
            {
                Wait("exact own forward history",()=>Idle()&&History().Length==1&&History(false).Length==0);
                return Confirm(false,before,after);
            }
            Guid WaitDurableOwnForward()
            {
                Guid operation=Guid.Empty;
                var clock=Stopwatch.StartNew();long nextRead=0;
                // This is a test-only snapshot observation of the durable journal,
                // independent of the application's timers and publication. Do not
                // wait for its UI readback while the other root is deliberately held.
                Wait("native own B receipt while A remains held",()=>
                {
                    if(operation!=Guid.Empty)return true;
                    if(clock.ElapsedMilliseconds<nextRead)return false;
                    nextRead=clock.ElapsedMilliseconds+100;
                    using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
                    using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                    using var q=new SqlCommand("""
                        SELECT operation_id,outcome,receipt_version,DATALENGTH(request_hash),DATALENGTH(receipt),DATALENGTH(notification)
                        FROM dbo.gmc_write_operations WHERE client_session_id=@session;
                        """,conn,tx){CommandTimeout=2};
                    q.Parameters.AddWithValue("@session",session);
                    using var reader=q.ExecuteReader();
                    if(reader.Read())
                    {
                        operation=reader.GetGuid(0);
                        Need(operation!=Guid.Empty&&reader.GetByte(1)==1&&reader.GetInt32(2)==SqlWriteReceiptCodec.Version&&
                            reader.GetInt32(3)==32&&reader.GetInt64(4)>0&&reader.GetInt64(5)>0&&!reader.Read(),
                            "B native terminal journal does not contain one applied receipt");
                    }
                    reader.Close();tx.Commit();
                    return operation!=Guid.Empty;
                });
                return operation;
            }
            Button UndoButton()=>(Button)page.FindName("UndoButton");
            void UndoSettled()
            {
                Wait("actual own Undo ready",()=>Idle()&&UndoButton().IsVisible&&UndoButton().IsEnabled&&History().Length==1&&History(false).Length==0);
                CostTabToolbarChecks.Click(UndoButton());
            }
            int[] Counts()
            {
                var traces=Directory.GetFiles(Env("GMC_SMETA_STARTUP_TRACE_DIR"),$"startup-{Environment.ProcessId}-*.csv").SelectMany(File.ReadLines).ToArray();
                return new[]{"estimate_scoped_financial_root_history_sparse_exact","estimate_scoped_financial_root_history_sparse_refused","estimate_scoped_financial_root_history_full_exact"}
                    .Select(key=>traces.Count(s=>s.Contains(","+key+",",StringComparison.Ordinal))).ToArray();
            }
            if(first)
            {
                GestureOwn();var forward=ConfirmOwnForward();Image(1,1,153.25,1716,true);Mark("forward",forward.ToString("N"));_=From("observed");
                var start=Counts();
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
                using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    try
                    {
                        using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE p.id=@id AND p.system_id=@system AND p.parent_id IS NULL AND p.stage_src IS NULL",conn,tx);
                        hold.Parameters.AddWithValue("@id",HistoryPeerA);hold.Parameters.AddWithValue("@system",32564);
                        Need(Convert.ToInt64(hold.ExecuteScalar())==HistoryPeerA,"exact existing A root hold refused");
                        UndoSettled();
                        using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",conn,tx){CommandTimeout=2};
                        Wait("actual inverse pending/blocked by exact A root",()=>Pending()&&Convert.ToInt32(inspect.ExecuteScalar())>0);
                        Mark("held","pending=true native_root="+HistoryPeerA);
                        VerifyPeer("forward");
                        Need(Pending()&&History(false).Length==0,"A inverse settled before held B receipt");
                        Image(2,2,153.25,1720,false);
                        Console.WriteLine("TWIN_HISTORY_PEER_HELD A_pending=true B_native_confirmed=true");
                    }
                    finally{tx.Rollback();}
                }
                Wait("actual A inverse settled",()=>Idle()&&History().Length==0&&History(false).Length==1);
                var aInverse=Confirm(true,after,before);Image(3,2,152,1720,true);
                var end=Counts();var delta=end.Zip(start,(e,s)=>e-s).ToArray();
                Console.WriteLine($"TWIN_HISTORY_PEER_READBACK role=a sparse_exact={delta[0]} sparse_refused={delta[1]} full_exact={delta[2]}");
                Need(delta[0]==0&&delta[1]>0&&delta[2]>0,"mixed peer receipt not proved by actual full history fallback");
                Mark("inverse",aInverse.ToString("N"));VerifyPeer("inverse");
                Observe(152,1716,"A sees only B own inverse");Image(4,2,152,1716,true);
            }
            else
            {
                VerifyPeer("forward");Observe(153.25,1716,"B sees A own write naturally");Image(1,1,153.25,1716,true);
                Mark("observed",session.ToString("N"));_=From("held");
                GestureOwn();var durable=WaitDurableOwnForward();Image(2,2,153.25,1720,false);
                Console.WriteLine($"TWIN_HISTORY_PEER_B_DURABLE op={durable:N} pending={Pending()} history={History().Length}");
                Mark("forward",durable.ToString("N"));
                VerifyPeer("inverse");var forward=ConfirmOwnForward();Need(forward==durable,"B confirmed own receipt differs from exact durable operation");
                Observe(152,1720,"B sees A own inverse naturally");Image(3,2,152,1720,true);
                UndoSettled();Wait("actual B inverse settled",()=>Idle()&&History().Length==0&&History(false).Length==1);
                var inverse=Confirm(true,after,before);Image(4,2,152,1716,true);Mark("inverse",inverse.ToString("N"));
            }
            Need(ownOps.Count==2&&History().Length==0&&History(false).Length==1&&!Unsafe(),"own terminal history differs");
            Mark("done","exact native J4");Console.WriteLine($"TWIN_HISTORY_PEER_PASS role={role} own_receipts=2 native_journal=4 exact_restore=true");return 0;
        }
        catch(Exception e)
        {
            Mark("failed",e.Message);throw;
        }
    }
}
