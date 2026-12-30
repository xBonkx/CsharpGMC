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
    private static string? HistoryInputCase=>Environment.GetEnvironmentVariable("GMC_HISTORY_INPUT_CHECK");
    private static string? HistoryPeerMode=>Environment.GetEnvironmentVariable(TwinHistoryPeerFlag);
    private static bool HistoryPeerSummary=>HistoryPeerMode is "summary" or "summary-plan" or "summary-qty" or "summary-qty-diagnostic" or "summary-qty-fixed";
    private sealed record HistoryPeerTarget(string Db,string Deployment,Guid Guid,Guid Epoch);
    private static HistoryPeerTarget? HistoryPeerFixture()=>HistoryPeerMode switch
    {
        "1"=>new("GmcSmetaPilot_TxMeasure_20261228OwnSaleHistoryPeer5","9629709564004030ab0542057b246ce4",new("dfa52440-2092-44a5-9779-6e8c43580fca"),new("aa0501da-5061-4582-bfc4-03a8950e8e22")),
        "summary"=>new("GmcSmetaPilot_TxMeasure_20261228SummarySalePeerFixed1","afdfea307a9c4a1584b8f2c148da7a49",new("30943c12-8fc5-4ca9-bf27-a5898972e15e"),new("325f3473-98f3-43a6-a488-762065219aec")),
        "materials-regression"=>new("GmcSmetaPilot_TxMeasure_20261228MaterialsSalePeerRegression1","e62065a0e9484068a07687f634e779b5",new("7e0f04c1-19d0-4749-8aed-f8411c1406be"),new("a5d96a9e-f677-498c-826f-9b36eaf5d003")),
        "materials-plan"=>new("GmcSmetaPilot_TxMeasure_20261228MaterialsPlanPeerBaseline1","d8c54346779c405c9518a10225e60773",new("25327822-3ba9-459d-938c-7c095a324348"),new("5c29f266-d697-46b2-b2f2-12019ccb0112")),
        "materials-qty"=>new("GmcSmetaPilot_TxMeasure_20261228MaterialsQtyPeerBaseline1","fbb29ce31ed043e6867f5a9f99c7b7e4",new("b8f005b6-0147-469c-a873-fa3847579ce8"),new("a733cad2-a593-4269-a366-f6841861b05b")),
        "summary-plan"=>new("GmcSmetaPilot_TxMeasure_20261228SummaryPlanPeerFixed1","1b403d311c9c435c8e9fdffbdf3bb038",new("dafd225c-aa99-4de2-8826-6744340cec8a"),new("3f963598-77fa-4441-939d-3e6564713690")),
        "materials-plan-fixed"=>new("GmcSmetaPilot_TxMeasure_20261228MaterialsPlanPeerFixed1","45fe01aabe554574b982d12898e1ff5f",new("a43988f4-78fc-4565-9a4f-ba19226babf3"),new("a35ec845-d846-417c-81b7-5eadca5084f8")),
        "materials-qty-fixed"=>new("GmcSmetaPilot_TxMeasure_20261228MaterialsQtyPeerFixed1","45ce3aae0e544b25bf0a233a499440a4",new("4bdf964c-2c8f-470c-9234-aaa256704a81"),new("763e092b-142d-47d2-9e27-dea6bb4a36da")),
        "summary-qty"=>new("GmcSmetaPilot_TxMeasure_20261228SummaryQtyPeerBaseline1","4a0cb2fd6fee4f87b54f0731e3f2580a",new("1081aeb6-eaae-4f1f-8628-dd0b09173c35"),new("1cdbdf16-49a1-412b-9e5f-faaba9b7527f")),
        "summary-qty-diagnostic"=>new("GmcSmetaPilot_TxMeasure_20261228SummaryQtyPeerBaseline2","4f7342bf6f38403ebe1f2c59baff2081",new("ba56cb43-a02d-421e-9ee3-45d5769e1ec1"),new("63180d9e-1ef5-44b1-a1d0-cab4b391b399")),
        "summary-qty-fixed"=>new("GmcSmetaPilot_TxMeasure_20261228SummaryQtyPeerFixed1","9756a3caa8eb43048bc3e290fffc47b5",new("a21f0920-cb82-4e86-82db-6e98e20e7211"),new("9e7d31c6-5d5e-4363-9fc2-538df5a103d8")),
        _=>null
    };
    private static string HistoryPeerDb=>HistoryPeerFixture()?.Db??"";
    private static string HistoryPeerDeployment=>HistoryPeerFixture()?.Deployment??"";
    private static Guid HistoryPeerGuid=>HistoryPeerFixture()?.Guid??Guid.Empty;
    private static Guid HistoryPeerEpoch=>HistoryPeerFixture()?.Epoch??Guid.Empty;
    private const long HistoryPeerA=57339,HistoryPeerB=57973;
    private static string HistoryPeerDir=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225","twinSaleHistoryPeer-barriers-"+HistoryPeerGuid.ToString("N"));
    internal static bool TwinHistoryPeerRequested=>HistoryPeerFixture() is not null;

    internal static void RequireTwinHistoryPeerTarget(SqlConnectionStringBuilder target,Guid guid,string deployment,Guid epoch,int document)
    {
        string? Env(string k)=>Environment.GetEnvironmentVariable(k);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",TwinHistoryPeerFlag};
        var role=Env("GMC_ORDINARY_WPF_ROLE");
        if(!TwinHistoryPeerRequested||HistoryPeerGuid==Guid.Empty||HistoryPeerEpoch==Guid.Empty||
            HistoryInputCase is not (null or "enter" or "three" or "conflict" or "escape" or "series" or "hold") ||
            role is not ("a" or "b") && !(role=="c" && HistoryInputCase=="three") ||
            Env("GMC_INPUT_DISPOSABLE_COPY")!="YES"||Env("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1"||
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
        bool summary=HistoryInputCase is not null && first ? !HistoryPeerSummary : HistoryPeerSummary,refusalBaseline=HistoryPeerMode=="summary-qty-diagnostic";string tab=summary?"Summary":"Materials",mode=summary?"summary":"materials";
        string cursorField=summary?"_scopedSummaryCursor":"_scopedMaterialsCursor",basisField=summary?"_summaryFeedBasis":"_materialsFeedBasis",seenField=summary?"_summaryFeedObserved":"_materialsFeedObserved";
        string bField=HistoryPeerMode switch{"materials-plan" or "materials-plan-fixed" or "summary-plan"=>"purchase_price","materials-qty" or "materials-qty-fixed" or "summary-qty" or "summary-qty-diagnostic" or "summary-qty-fixed"=>"qty",_=>"price"};
        double bBefore=bField switch{"purchase_price"=>858,"qty"=>1,_=>1716},bAfter=bField switch{"purchase_price"=>861,"qty"=>1.25,_=>1720};
        string Field(long id)=>id==HistoryPeerA?"price":bField;
        long own=first?HistoryPeerA:HistoryPeerB;string ownField=Field(own);
        double before=first?152:bBefore,after=first?153.25:bAfter;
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
            Console.WriteLine($"TWIN_HISTORY_PEER_DIAGNOSTIC role={role} phase={phase} server_conflict={S("_serverConflict")} save_error={Category(S("_saveError") as string)} status={Category(status)} pending={Pending()} queue_pending={queue?.PendingCount} queue_blocked={queue?.Blocked} queue_error={Category(queue?.LastError)} queue_saved={failure?.Saved} queue_unknown={failure?.UnknownCommit} queue_isolated={failure?.IsolatedConflict} result_state={result?.State} result_error_type={result?.ErrorType} result_sql_number={result?.SqlErrorNumber} result_has_conflict={result?.Conflict is not null} unresolved_type={unresolved?.GetType().Name} unresolved_command={Describe(pendingCommand)} accepted={string.Join("|",commands.Select(Describe))} recovery={string.Join("|",recovery.Select(x=>$"{x.Edit.Field}:{x.UnknownCommit}:{Category(x.Error)}"))} parent={(S("_scopedCursor") as SqlWriteFeedCursor)?.Version} cost={(S(cursorField) as SqlWriteFeedCursor)?.Version}");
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
        SqlWriteTarget Target(long id)=>new(SqlWriteEntity.Position,id,Field(id));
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
            Need(page.FindName(tab+"ModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual target cost tab unavailable");
            ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
            bool Mounted()=>Equals(S("_visibleEstimateMode"),mode)&&(summary?
                Equals(S("_summaryMode"),"kp")&&Equals(S("_summarySort"),"kp")&&S("ScopedSummaryUnfiltered") is true&&
                S("SummaryDisplayOwnerCurrent") is true&&S("_costSummaryData") is CostSummaryData:
                Equals(S("_materialsMode"),"kp")&&S("_materialsData") is CostMaterialsData);
            Wait("actual "+tab+" mounted at pristine checkpoint",()=>Idle()&&Mounted()&&
                S("_scopedCursor") is SqlWriteFeedCursor parent&&parent.IsSameCompletedCheckpoint(opening.Cursor)&&
                S(cursorField) is SqlWriteFeedCursor cost&&cost.IsCompletedContinuationOf(parent));
            var grid=(DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
            Console.WriteLine($"TWIN_HISTORY_PEER_GRID role={role} tab={tab} field={ownField} mode={S("_visibleEstimateMode")} ready={Idle()} grid_visible={grid.IsVisible} grid_enabled={grid.IsEnabled} rows={grid.Items.Count} columns={string.Join("|",grid.Columns.Select(c=>$"{c.Header}:{c.SortMemberPath}:{c.Visibility}:ro={c.IsReadOnly}:sort_native={RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)}:header_native={RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")}"))}");
            var candidates=grid.Columns.Where(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
                (RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)==ownField||
                 RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")==ownField)).ToArray();
            Need(grid.IsLoaded&&grid.IsVisible&&grid.IsEnabled&&candidates.Length==1,"one actual visible editable selected column required");
            var column=candidates.Single();
            object Row(long id)=>grid.Items.Cast<object>().Single(r=>PhysicalId(r)==id);
            string[] Frame(object row)=>row switch
            {
                EstimateView.MaterialsRow material=>MaterialPaint(material).Append(material.PendingAmountText).ToArray(),
                EstimateView.SummaryRow sum=>SummaryPaint(sum).Append(sum.PreviewSalePriceText).ToArray(),
                _=>[]
            };
            string[] SummaryFrame(CostSummaryRow row)=>[SumText(row.MCost),SumText(row.MSell),
                SumText(row.MCost+row.WCost),SumText(row.MSell+row.WSell),SummaryMoneyDisplay.Margin(row.MCost,row.MSell).Text,SummaryMoneyDisplay.Unit(row.UPrice,false,isPrice:true).Text];
            var beforeFrames=new Dictionary<long,string[]>();var afterFrames=new Dictionary<long,string[]>();
            foreach(long id in ids)
            {
                double old=id==HistoryPeerA?152:bBefore,next=id==HistoryPeerA?153.25:bAfter;
                if(summary)
                {
                    var data=(CostSummaryData)S("_costSummaryData")!;
                    var native=data.Rows.Single(p=>p.Id==id);
                    Need(native is {Kids:false,Work:false,Fact:false,FactPrice:null,NativeProcurementId:>0}&&
                        native.Qty==Money.FromDouble((double)raw[(id,"qty")]!)&&native.UPrice==Money.FromDouble((double)raw[(id,"price")]!)&&
                        native.Plan==Money.FromDouble((double)raw[(id,"purchase_price")]!)&&native.UCost==native.Plan&&
                        Row(id) is EstimateView.SummaryRow {Kind:"pos",IsWork:false,IsTransport:false,HasKids:false,MemberIds:[var physical]}&&physical==id,
                        "actual independent Summary root missing");
                    var change=new SqlWriteChange(Target(id),SqlWriteValue.From(old),SqlWriteValue.From(next));
                    var post=SqlServerCostSummary.PreparedMoneyRows(data with{Rows=[native]},[id],[change]).GetValueOrDefault(id);
                    Need(post is not null,"canonical Summary selected scalar money projection refused");
                    beforeFrames[id]=SummaryFrame(native);afterFrames[id]=SummaryFrame(post!);
                }
                else
                {
                    var data=(CostMaterialsData)S("_materialsData")!;
                    var native=data.Positions.Single(p=>p.Id==id);
                    Need(native is {ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:>0}&&
                        Row(id) is EstimateView.MaterialsRow material&&ReferenceEquals(material.Source,native),"actual Materials source missing");
                    beforeFrames[id]=Frame(MaterialOracle(native));
                    var post=Field(id) switch{"purchase_price"=>native with{Plan=Money.FromDouble(next)},"qty"=>native with{Qty=Money.FromDouble(next)},_=>native with{Price=Money.FromDouble(next)}};
                    afterFrames[id]=Frame(MaterialOracle(post));
                }
            }
            bool Paint(double a,double b)=>ids.All(id=>Frame(Row(id)).SequenceEqual((id==HistoryPeerA?a==153.25:b==bAfter)?afterFrames[id]:beforeFrames[id])&&
                MatchesText(Field(id),Displayed(Row(id),Field(id)),(id==HistoryPeerA?a:b).ToString(CultureInfo.InvariantCulture)));
            bool RowsCurrent(double a,double b)
            {
                decimal Desired(long id)=>Money.FromDouble(id==HistoryPeerA?a:b);
                if(summary)
                {
                    return S("_costSummaryData") is CostSummaryData {Origin:{ContractId:20066,IntegratedSecurity:true} origin} data&&origin.Database==HistoryPeerDb&&ids.All(id=>
                        data.Rows.SingleOrDefault(p=>p.Id==id) is {Kids:false,Work:false,Fact:false,NativeProcurementId:>0} source&&
                        source.Qty==(Field(id)=="qty"?Desired(id):Money.FromDouble((double)raw[(id,"qty")]!))&&
                        source.UPrice==(Field(id)=="price"?Desired(id):Money.FromDouble((double)raw[(id,"price")]!))&&
                        source.Plan==(Field(id)=="purchase_price"?Desired(id):Money.FromDouble((double)raw[(id,"purchase_price")]!))&&source.UCost==source.Plan&&
                        Row(id) is EstimateView.SummaryRow {Kind:"pos",IsWork:false,IsTransport:false,HasKids:false,MemberIds:[var physical]} row&&
                        physical==id&&row.SystemId==source.SystemId&&row.Name==source.Name&&row.Unit==source.Unit&&
                        MatchesText("qty",row.QtyText,source.Qty.ToString(CultureInfo.InvariantCulture))&&
                        MatchesText("price",row.PriceUnitText,source.UPrice.ToString(CultureInfo.InvariantCulture))&&
                        MatchesText("purchase_price",row.CostUnitText,source.Plan?.ToString(CultureInfo.InvariantCulture)??"")&&
                        grid.ItemsSource is System.Collections.IEnumerable mounted&&mounted.Cast<object>().Any(item=>ReferenceEquals(item,row)));
                }
                return S("_materialsData") is CostMaterialsData {Locked:false} materialData&&ids.All(id=>
                    materialData.Positions.SingleOrDefault(p=>p.Id==id) is {} source&&Row(id) is EstimateView.MaterialsRow row&&ReferenceEquals(source,row.Source));
            }
            void Image(long journal,int clients,double a,double b,bool observed,bool held=false)
            {
                var now=Read(); // J2 is deliberately read under the held native root: snapshot only.
                var actual=held?null:ReadNative(cs,nonce,document,ids,includeNotes:true,includeCatalog:true);
                SqlWriteValue Expected(SqlWriteTarget t,SqlWriteValue original)=>t==Target(HistoryPeerA)?SqlWriteValue.From(a):t==Target(HistoryPeerB)?SqlWriteValue.From(b):original;
                bool journalOk=now.Journal==journal&&now.Clients==clients;
                bool graphOk=now.Graph.Graph.OwnerId==graph.OwnerId&&now.Graph.Graph.Cells.Count==graph.Cells.Count&&
                    graph.Cells.All(p=>now.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(Expected(p.Key,p.Value)));
                bool rawOk=held||actual is not null&&actual.Count==raw.Count&&raw.All(p=>actual.TryGetValue(p.Key,out var value)&&
                    Expected(new(SqlWriteEntity.Position,p.Key.Id,p.Key.Field),SqlWriteValue.From(p.Value)).MatchesNative(value));
                bool procOk=held||SameClickProcurement(procurement,ClickCommitProcurement(cs,nonce,document,ids));
                var parent=S("_scopedCursor") as SqlWriteFeedCursor;
                var cost=S(cursorField) as SqlWriteFeedCursor;
                var seen=S(seenField) as SqlWriteFeedCursor;
                bool parentOk=parent is {IsPartial:false}&&parent.ProtocolEpoch==HistoryPeerEpoch&&cost?.IsCompletedContinuationOf(parent)==true;
                bool costOk=cost?.IsSameCompletedCheckpoint(now.Cursor)==true&&ReferenceEquals(cost,S(basisField))&&seen?.IsCompletedContinuationOf(cost)==true;
                bool ownerOk=Mounted()&&(!summary||ReferenceEquals(parent,S("_scopedSummaryOwner")))&&
                    Equals(S("_contractId"),document)&&Equals(S("_objectId"),10016)&&Equals(S("_scopedReadNonce"),nonce)&&Equals(S("_scopedSession"),session)&&
                    grid.IsLoaded&&grid.IsVisible&&grid.IsEnabled&&RowsCurrent(a,b);
                bool paintOk=Paint(a,b);
                Console.WriteLine($"TWIN_HISTORY_PEER_IMAGE role={role} expected_j={journal} actual_j={now.Journal} expected_clients={clients} actual_clients={now.Clients} journal_ok={journalOk} graph_ok={graphOk} raw_ok={rawOk} procurement_ok={procOk} held_snapshot={held} native_cursor={now.Cursor.Version} parent_cursor={parent?.Version} cost_cursor={cost?.Version} seen={seen?.Version} parent_ok={parentOk} cost_ok={costOk} owner_ok={ownerOk} paint_ok={paintOk} observed={observed}");
                Need(journalOk&&graphOk&&rawOk&&procOk&&(!observed||parentOk&&costOk&&ownerOk&&paintOk),
                    "exact native graph/peer/receipt/UI frame differs at J"+journal);
                Console.WriteLine($"TWIN_HISTORY_PEER_NATIVE role={role} journal={journal} clients={clients} A={a} B_field={bField} B={b} graph_exact={graph.Cells.Count} observed={observed}");
            }
            Console.WriteLine($"TWIN_HISTORY_PEER_INITIAL_PAINT role={role} A={string.Join("|",Frame(Row(HistoryPeerA)))} B={string.Join("|",Frame(Row(HistoryPeerB)))}");
            Need(Paint(152,bBefore),"initial canonical mounted cost-tab price and dependent money frame differs");
            var window=Window.GetWindow(page)!;
            void Observe(double a,double b,string phase)
            {window.Activate();Wait(phase,()=>Idle()&&Paint(a,b));}
            Mark("ready",session.ToString("N"));var peerSession=Guid.ParseExact(From("ready"),"N");Need(peerSession!=session&&peerSession!=Guid.Empty,"distinct peer session required");
            bool three=HistoryInputCase=="three";
            if(three)Wait("three separate sessions",()=>new[]{"a","b","c"}.All(r=>File.Exists(PathFor(r,"ready"))));
            var ownOps=new HashSet<Guid>();
            Guid Confirm(bool undo,double old,double target)
            {
                var step=History(!undo).Single();var cmd=step.Command;
                var scalar=cmd.Intent.Changes.Single(c=>c.Target==Target(own));
                Need(SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&!step.Result.AlreadyRecorded&&ownOps.Add(cmd.Intent.OperationId)&&
                    scalar.Expected.Equals(SqlWriteValue.From(old))&&scalar.Desired.Equals(SqlWriteValue.From(target))&&step.Result.Receipt is {} receipt&&
                    receipt.Changes.SequenceEqual(cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))&&
                    (cmd.Adapter is SqlFinancialGraphCommand||ownField!="price"&&cmd.Adapter is SqlPurchasePriceKeyCommand)&&
                    (ownField=="price"?cmd.Intent.Changes.Count==2:cmd.Intent.Changes.Count is 1 or 2)&&cmd.Intent.Changes.All(c=>c.Target==Target(own)||
                        c.Target==new SqlWriteTarget(SqlWriteEntity.Position,own,"formulas")&&c.Expected.MatchesNative("{}")&&c.Desired.Equals(c.Expected)||
                        ownField!="price"&&c.Target==new SqlWriteTarget(SqlWriteEntity.Position,own,"formula_"+ownField)&&
                        c.Expected.Equals(SqlFormulaKeyEvidence.Read(SqlWriteValue.From("{}"),ownField))&&c.Desired.Equals(c.Expected)),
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
            bool GestureOwn()
            {
                window.Activate();var sample=new Sample(new(1,ownField,own,true)){Input=after.ToString(CultureInfo.InvariantCulture)};
                var originals=S(summary?"_scopedSummaryNumbers":"_scopedMaterialsCells");
                var numbers=originals is null?null:Member(originals,"Numbers") as IReadOnlyDictionary<(long,string),SqlScopedNumericCell>;
                var financial=S(summary?"_scopedSummaryFinancial":"_scopedMaterialsFinancial");
                var series=financial is null?null:Member(financial,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
                var nativeOriginal=financial is null?null:Member(financial,"Original") as SqlFinancialGraphOriginal;
                Console.WriteLine($"TWIN_HISTORY_PEER_ADMISSION_BASIS role={role} field={ownField} scalar_original={numbers?.ContainsKey((own,ownField))==true} financial_operand={series?.Operands.ContainsKey(own)==true} independent_no_proc_qty={nativeOriginal is not null&&SqlFinancialGraphCommand.SupportsDirectCompanyQuantity(nativeOriginal,own)} basis_cursor={(financial is null?null:Member(financial,"Cursor") as SqlWriteFeedCursor)?.Version} parent={(S("_scopedCursor") as SqlWriteFeedCursor)?.Version} cost={(S(cursorField) as SqlWriteFeedCursor)?.Version}");
                object targetRow=Row(own);int beginCount=0;DataGridBeginningEditEventArgs? begun=null;
                void ObserveBeginning(object? _,DataGridBeginningEditEventArgs e)
                {
                    if(ReferenceEquals(e.Row.Item,targetRow)&&ReferenceEquals(e.Column,column)){beginCount++;begun=e;}
                }
                bool moved;
                grid.BeginningEdit+=ObserveBeginning;
                try{moved=Gesture(grid,targetRow,column,sample,()=>
                {
                    var editor=S(summary?"_scopedSummaryInlineEdit":"_scopedMaterialsEditor");
                    object? E(string name)=>editor is null?null:Member(editor,name);
                    Console.WriteLine($"TWIN_HISTORY_PEER_EDITOR role={role} exact_editor={editor?.GetType().Name} root={E("FinancialRoot")?.GetType().Name} financial_sale={E(summary?"SingleSaleBasis":"FinancialSale")?.GetType().Name} financial_plan={E(summary?"SinglePlanOriginal":"FinancialPlan")?.GetType().Name} company_qty={E("CompanyQuantityBasis")?.GetType().Name} owner_cursor={(S("_scopedCursor") as SqlWriteFeedCursor)?.Version} cost_cursor={(S(cursorField) as SqlWriteFeedCursor)?.Version}");
                },enterStarting:()=>{});}
                finally{grid.BeginningEdit-=ObserveBeginning;}
                Console.WriteLine($"TWIN_HISTORY_PEER_GESTURE role={role} field={ownField} admitted={moved} begin_observed={beginCount} canceled={begun?.Cancel} ready={sample.Ready} reason={sample.Reason} commits={sample.CommitEvents} enter_ms={sample.EnterMs:F2} immediate={MatchesText(ownField,Displayed(Row(own),ownField),sample.Input)}");
                Diagnostic("after_actual_gesture");
                if(!moved&&refusalBaseline&&!first)
                {
                    Need(sample.CommitEvents==0&&!sample.Ready&&!Unsafe()&&!Pending()&&Idle()&&History().Length==0&&History(false).Length==0&&
                        GridEditInteraction.EditingCellContent(grid) is null&&MatchesText(ownField,Displayed(Row(own),ownField),before.ToString(CultureInfo.InvariantCulture)),
                        "refusal not an exact pre-admission/no-write terminal");
                    return false;
                }
                Need(moved&&sample.CommitEvents==1&&MatchesText(ownField,Displayed(Row(own),ownField),sample.Input),"one actual native selected field gesture refused");
                return true;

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
            const long tail=57957,third=58123;
            bool conflict=HistoryInputCase=="conflict",escape=HistoryInputCase=="escape";
            bool series=HistoryInputCase=="series",holdEditor=HistoryInputCase=="hold";
            void Type(long id,string field,string text,bool during)
            {
                var target=Row(id);
                var col=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
                    (RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)==field||
                     RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")==field));
                var sample=new Sample(new(1,field,id,true)){Input=text};
                bool checking=false;
                bool accepted=Gesture(grid,target,col,sample,()=>
                {
                    checking=S("_scopedConfirmedReadback") is not null && Pending();
                    if(holdEditor){var start=Environment.TickCount64;Program.PumpUntil(()=>Environment.TickCount64-start>=2300,"hold editor");}
                },enterStarting:()=>Need(!during || checking && (holdEditor || Pending()),"editor waited for readback"));
                Console.WriteLine($"HISTORY_INPUT role={role} tab={tab} field={field} checking={checking} accepted={accepted} reason={sample.Reason} enter_ms={sample.EnterMs:F2} buffered={S("HasHistoryInput")}");
                Need(accepted && MatchesText(field,Displayed(target,field),text) &&
                    (!during || S("HasHistoryInput") is true),"physical editor or immediate paint missing");
            }
            void CheckGraph(bool typed)
            {
                var now=Read();
                long expected=3+(three?1:0)+(typed?1:0)+(series?1:0);
                SqlWriteValue Expected(SqlWriteTarget t,SqlWriteValue original)=>
                    t==Target(HistoryPeerB)?SqlWriteValue.From(bAfter):
                    typed&&t==new SqlWriteTarget(SqlWriteEntity.Position,tail,"qty")?SqlWriteValue.From(7d):
                    (three||series)&&t==new SqlWriteTarget(SqlWriteEntity.Position,third,"price")?SqlWriteValue.From(6691d):original;
                Need(now.Journal==expected && now.Clients==(three?3:2) && now.Graph.Graph.Cells.Count==graph.Cells.Count &&
                    graph.Cells.All(p=>now.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(Expected(p.Key,p.Value))),
                    "native graph, receipt count or session ownership differs");
                Console.WriteLine($"HISTORY_GRAPH role={role} journal={now.Journal} sessions={now.Clients} exact={graph.Cells.Count}");
            }
            if(role=="c")
            {
                _=From("third");
                Observe(153.25,bAfter,"C sees both users");
                Type(third,"price","6691",false);
                Wait("third own commit",()=>Idle()&&History().Length==1);
                Mark("third",session.ToString("N"));
                _=From("done");CheckGraph(true);return 0;
            }
            if(first)
            {
                Need(GestureOwn(),"A own sale gesture refused");var forward=ConfirmOwnForward();Image(1,1,153.25,bBefore,true);Mark("forward",forward.ToString("N"));_=From("observed");
                var start=Counts();bool refused=false;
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
                        if(refusalBaseline)
                            Wait("B native receipt or exact pre-admission refusal",()=>File.Exists(PathFor(other,"forward"))||File.Exists(PathFor(other,"refused")));
                        refused=refusalBaseline&&File.Exists(PathFor(other,"refused"));
                        if(refused)
                        {
                            Need(!File.Exists(PathFor(other,"forward"))&&From("refused")=="pre_admission_no_write"&&Pending()&&History(false).Length==0,
                                "B refusal must precede A inverse terminal");
                            Image(1,1,153.25,bBefore,false,held:true);
                        }
                        else
                        {
                            VerifyPeer("forward");
                            Need(Pending()&&History(false).Length==0,"A inverse settled before held B receipt");
                            Image(2,2,153.25,bAfter,false,held:true);
                            if(three)
                            {
                                Mark("third",session.ToString("N"));
                                Wait("C wrote before A released",()=>File.Exists(PathFor("c","third")));
                            }
                            Console.WriteLine("TWIN_HISTORY_PEER_HELD A_pending=true B_native_confirmed=true");
                        }
                    }
                    finally{tx.Rollback();}
                }
                if(HistoryInputCase is not null)
                {
                    window.Activate();
                    Wait("inverse receipt under verification",()=>S("_scopedConfirmedReadback") is not null&&Pending());
                    Console.WriteLine($"HISTORY_READY active={S("_historyInput") is not null} owner={S("_visibleEstimateMode")}");
                    if(escape)
                    {
                        var target=Row(tail);
                        grid.ScrollIntoView(target,column);grid.UpdateLayout();
                        grid.CurrentCell=new DataGridCellInfo(target,column);
                        Need(grid.BeginEdit(),"escape editor");
                        var box=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))!;
                        box.Text="15";
                        grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
                    }
                    else Type(conflict?HistoryPeerB:tail,"qty","7",true);
                    if(series)Type(third,"price","6691",true);
                    if(conflict)
                    {
                        Program.PumpUntil(()=>page.HasCellRecovery,"foreign edit retained");
                        var ledger=(CellEditRecoveryLedger)S("_cellRecovery")!;
                        var report=ledger.Snapshot();
                        Need(History().Length==0 && report is [{UnknownCommit:false,
                            Edit:{PositionIds:[HistoryPeerB],Field:"qty",Input:"7"}}],"missing conflict recovery");
                        Console.WriteLine("HISTORY_CONFLICT exact_input=True unknown_commit=False");
                        ledger.Acknowledge(report);
                    }
                    else
                    {
                        Wait("checked input finished",()=>Idle()&&S("_historyInput") is null&&History().Length==(escape?0:series?2:1));
                        if(!escape)Need(MatchesText("qty",Displayed(Row(tail),"qty"),"7")&&
                            SqlWriteReceipt.IsConfirmed(session,History()[0].Command.Intent,History()[0].Result),"tail not confirmed");
                    }
                    CheckGraph(!conflict&&!escape);
                    Mark("done","ok");return 0;
                }
                Wait("actual A inverse settled",()=>Idle()&&History().Length==0&&History(false).Length==1);
                var aInverse=Confirm(true,after,before);
                if(refused)
                {
                    Image(2,1,152,bBefore,true);
                    Need(ownOps.Count==2&&!Unsafe(),"baseline A own exact restore missing");
                    Mark("inverse",aInverse.ToString("N"));_=From("refusal-restored");
                    Mark("done","baseline exact known refusal J2");
                    Console.WriteLine("TWIN_HISTORY_PEER_BLOCKED role=a no_B_receipt=true native_journal=2 exact_restore=true");
                    return 1; // RED baseline, not a feature PASS.
                }
                Image(3,2,152,bAfter,true);
                var end=Counts();var delta=end.Zip(start,(e,s)=>e-s).ToArray();
                Console.WriteLine($"TWIN_HISTORY_PEER_READBACK role=a sparse_exact={delta[0]} sparse_refused={delta[1]} full_exact={delta[2]}");
                Need(delta[0]==0&&delta[1]>0&&delta[2]>0,"mixed peer receipt not proved by actual full history fallback");
                Mark("inverse",aInverse.ToString("N"));VerifyPeer("inverse");
                Observe(152,bBefore,"A sees only B own inverse");Image(4,2,152,bBefore,true);
            }
            else
            {
                VerifyPeer("forward");Observe(153.25,bBefore,"B sees A own write naturally");Image(1,1,153.25,bBefore,true);
                Mark("observed",session.ToString("N"));_=From("held");
                if(!GestureOwn())
                {
                    Need(refusalBaseline,"unexpected refusal outside baseline");
                    Image(1,1,153.25,bBefore,true,held:true);
                    Mark("refused","pre_admission_no_write");
                    VerifyPeer("inverse");
                    Observe(152,bBefore,"B observes A own inverse after exact refusal");
                    Image(2,1,152,bBefore,true);
                    Need(ownOps.Count==0&&History().Length==0&&History(false).Length==0&&!Unsafe(),"baseline B must have no own receipts");
                    Mark("refusal-restored","exact J2");Mark("done","baseline exact known refusal J2");
                    Console.WriteLine("TWIN_HISTORY_PEER_BLOCKED role=b no_B_receipt=true native_journal=2 exact_restore=true");
                    return 1;
                }
                var durable=WaitDurableOwnForward();Image(2,2,153.25,bAfter,false,held:true);
                Console.WriteLine($"TWIN_HISTORY_PEER_B_DURABLE op={durable:N} pending={Pending()} history={History().Length}");
                Mark("forward",durable.ToString("N"));
                if(HistoryInputCase is not null)
                {
                    _=From("done");CheckGraph(!conflict&&!escape);return 0;
                }
                VerifyPeer("inverse");var forward=ConfirmOwnForward();Need(forward==durable,"B confirmed own receipt differs from exact durable operation");
                Observe(152,bAfter,"B sees A own inverse naturally");Image(3,2,152,bAfter,true);
                UndoSettled();Wait("actual B inverse settled",()=>Idle()&&History().Length==0&&History(false).Length==1);
                var inverse=Confirm(true,after,before);Image(4,2,152,bBefore,true);Mark("inverse",inverse.ToString("N"));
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
