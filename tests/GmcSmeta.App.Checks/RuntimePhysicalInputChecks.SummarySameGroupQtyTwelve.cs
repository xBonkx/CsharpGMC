using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real ordinary company Summary Same: complete merged price then every independent singleton qty, before one actual held ACK.
// The actual first SQL writer is
// held. It undoes only positively known exact receipts of this one-shot copy.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string SummarySameGroupQtyTwelveFlag="GMC_INPUT_SUMMARY_SAME_GROUP_QTY_TWELVE";
    internal const string SummarySameGroupQtyTwelveManifest="GMC_INPUT_SUMMARY_SAME_GROUP_QTY_TWELVE_MANIFEST";
    private const string SummarySameGroupQtyTwelveDb="GmcSmetaPilot_Test_Dot_SummarySameGroupQty_20261229D";
    // E is the independently read-only-reverified, previously NOT_EXERCISED
    // own MaterialsViewDeferred copy. Its original 40/72711 rows and doc20070
    // exact raw 13-role packet were unchanged, journal and CT both zero;
    // no earlier write marker. It is not a replay of D or its other scenario.
    private const string SummarySameGroupQtyTwelveDbE="GmcSmetaPilot_Test_Dot_FinalQA_ContextMaterialsViewDeferred_20261229A";
    private const int SummarySameGroupQtyTwelveDoc=20070;
    private static readonly long[] SummaryTwelveTopOrder=[58651,68652,68651,58655,58652,58653,58656,71183,58658,58657,71184,58659,68661];
    private static readonly long[][] SummaryTwelvePartition=[[58651],[68652],[68651],[58655],[58652],[58653],[58656],[71183],[58658,58659],[58657],[71184],[68661]];
    private static readonly long[] SummaryTwelveA=[58658,58659];
    private static readonly long[] SummaryTwelveSingletonOrder=[58657,71184,68661,58651,68652,68651,58655,58652,58653,58656,71183];
    private const int SummaryTwelveCount=12;
    // The independently reviewed original raw roles are pinned before build/run.
    // Original raw 13-role proof SHA CF5AD2F50ADFC98CA76784BCE89E0AE499093398975A352B044132EAEC90AA88.
    private sealed record SummaryTwelveRaw(long Id,long? Catalog,double Qty,double? Sale,double? Plan,double? WorkCost,double? WorkSell,double? WorkPrice,string Name,string Unit);
    private static readonly SummaryTwelveRaw[] SummaryTwelveReviewed=[
        new(58651,44988,4d,182590d,129408d,30000d,39000d,null,"\u041A\u043E\u043D\u0434\u0438\u0446\u0438\u043E\u043D\u0435\u0440\u0020\u043D\u0430\u043F\u043E\u043B\u044C\u043D\u043E\u002D\u043F\u043E\u0442\u043E\u043B\u043E\u0447\u043D\u043E\u0433\u043E\u0020\u0442\u0438\u043F\u0430\u0020\u004B\u0065\u006E\u0074\u0061\u0074\u0073\u0075\u0020\u004B\u0053\u0048\u0047\u0031\u0037\u0036\u0048\u0046\u0041\u004E\u0031\u002F\u004B\u0053\u0055\u0054\u0047\u0031\u0037\u0036\u0048\u0046\u0041\u004E\u0033\u002F\u002D\u0034\u0030\u0020\u0441\u0020\u0437\u0438\u043C\u043D\u0438\u043C\u0020\u043A\u043E\u043C\u043F\u043B\u0435\u043A\u0442\u043E\u043C","\u0448\u0442"),
        new(68652,44990,4d,7350d,5236d,3000d,3900d,null,"\u041F\u043E\u043C\u043F\u0430\u0020\u0045\u0063\u006F\u0020\u0046\u006C\u006F\u0077\u0061\u0074\u0063\u0068\u0020\u0028\u0031\u0033\u0020\u043B\u002F\u0447\u0430\u0441\u0029","\u0448\u0442"),
        new(68651,44989,2d,38940d,30374d,3600d,4680d,null,"\u0411\u043B\u043E\u043A\u0020\u0440\u043E\u0442\u0430\u0446\u0438\u0438\u0020\u0421\u0420\u041A\u0020\u0044\u0049","\u0448\u0442"),
        new(58655,44991,4d,6500d,4500d,2000d,2600d,null,"\u041A\u0440\u043E\u043D\u0448\u0442\u0435\u0439\u043D\u0020\u043A\u043E\u043D\u0434\u0438\u0446\u0438\u043E\u043D\u0435\u0440\u0430\u0020\u004C\u002D\u0031\u0030\u0030\u0030\u0445\u0031\u0032\u0030\u0030","\u0448\u0442"),
        new(58652,1662,30d,1245d,830d,1300d,1690d,null,"\u0424\u0440\u0435\u043E\u043D\u043E\u0432\u043E\u0434","\u043C"),
        new(58653,1648,25d,450d,300d,500d,650d,null,"\u0414\u0440\u0435\u043D\u0430\u0436\u043D\u044B\u0439\u0020\u0442\u0440\u0443\u0431\u043E\u043F\u0440\u043E\u0432\u043E\u0434","\u043C"),
        new(58656,34981,2d,13836.1d,8335d,2600d,3380d,null,"\u041A\u043B\u0430\u043F\u0430\u043D\u0020\u0432\u043E\u0437\u0434\u0443\u0448\u043D\u044B\u0439\u0020\u0038\u0030\u0030\u0445\u0036\u0030\u0030","\u0448\u0442"),
        new(71183,55201,2d,0d,null,null,null,null,"\u0420\u0435\u0448\u0435\u0442\u043A\u0430\u0020\u043D\u0430\u0440\u0443\u0436\u043D\u0430\u044F\u0020\u0038\u0030\u0030\u0445\u0036\u0030\u0030\u0020\u0052\u0041\u004C\u003F\u003F","\u0448\u0442"),
        new(58658,34239,2d,6610d,3990d,1300d,1690d,null,"\u042D\u043B\u0435\u043A\u0442\u0440\u043E\u043F\u0440\u0438\u0432\u043E\u0434","\u0448\u0442"),
        new(58657,34982,2d,8881d,5350d,2600d,3380d,null,"\u041A\u043B\u0430\u043F\u0430\u043D\u0020\u0432\u043E\u0437\u0434\u0443\u0448\u043D\u044B\u0439\u0020\u0036\u0030\u0030\u0445\u0034\u0030\u0030","\u0448\u0442"),
        new(71184,55202,2d,0d,null,null,null,null,"\u0420\u0435\u0448\u0435\u0442\u043A\u0430\u0020\u043D\u0430\u0440\u0443\u0436\u043D\u0430\u044F\u0020\u0036\u0030\u0030\u0445\u0034\u0030\u0030\u0020\u0052\u0041\u004C\u003F\u003F","\u0448\u0442"),
        new(58659,34239,2d,6610d,3990d,1300d,1690d,null,"\u042D\u043B\u0435\u043A\u0442\u0440\u043E\u043F\u0440\u0438\u0432\u043E\u0434","\u0448\u0442"),
        new(68661,151,1d,25000d,15000d,null,null,null,"\u0420\u0430\u0441\u0445\u043E\u0434\u043D\u044B\u0435\u0020\u043C\u0430\u0442\u0435\u0440\u0438\u0430\u043B\u044B","\u043A\u043E\u043C\u043F\u043B\u002E"),
    ];
    private sealed record SummaryTwelveStep(bool Group,long[] Ids,string Field,string Input,double Next,EstimateView.SummaryRow Row,DataGridColumn Column,SqlWriteChange[] Changes);
    private readonly record struct SummaryTwelveQuad(decimal MC,decimal MS,decimal WC,decimal WS)
    {
        public static SummaryTwelveQuad operator +(SummaryTwelveQuad a,SummaryTwelveQuad b)=>new(a.MC+b.MC,a.MS+b.MS,a.WC+b.WC,a.WS+b.WS);
        public static SummaryTwelveQuad operator -(SummaryTwelveQuad a,SummaryTwelveQuad b)=>new(a.MC-b.MC,a.MS-b.MS,a.WC-b.WC,a.WS-b.WS);
    }
    private sealed record SummaryTwelveFixture(string Database,string DataSource,Guid DatabaseGuid,string Deployment,Guid Epoch)
    {
        internal string Marker=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225","summary-same-twelve-"+DatabaseGuid.ToString("N")+".consumed");
    }
    private sealed record SummaryTwelveNative(SqlLinkedFinancialGraph.Snapshot Graph,SqlWriteFeedCursor Cursor,long Journal,string Digest);
    private static void SummaryTwelveNeed(bool ok,string why)
    {if(!ok)throw new InvalidOperationException("SUMMARY_SAME_TWELVE "+why+"; no replay");}
    private static SummaryTwelveFixture SummaryTwelveTarget(string connection,int document)
    {
        string E(string name)=>Environment.GetEnvironmentVariable(name)??"";
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225");
        var dPath=Path.Combine(root,"summarySameGroupQty20261229D-reviewed-manifest.json");
        var ePath=Path.Combine(root,"summarySameGroupQty20261229E-reviewed-manifest.json");
        var selected=E(SummarySameGroupQtyTwelveManifest);
        var path=Path.IsPathFullyQualified(selected)?Path.GetFullPath(selected):"";
        var isD=string.Equals(path,dPath,StringComparison.OrdinalIgnoreCase);
        var isE=string.Equals(path,ePath,StringComparison.OrdinalIgnoreCase);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){SummarySameGroupQtyTwelveFlag,SummarySameGroupQtyTwelveManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES"};
        SummaryTwelveNeed(E(SummarySameGroupQtyTwelveFlag)=="1"&&E("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&E("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            E("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&document==SummarySameGroupQtyTwelveDoc&&E("GMC_COST_DOCUMENT")=="20070"&&
            (isD||isE)&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&E(k)!=""),
            "only exact isolated native diagnostic selector and fixed manifest are valid");
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));string Pin(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var f=new SummaryTwelveFixture(Pin("Database"),Pin("DataSource"),Guid.Parse(Pin("DatabaseGuid")),Pin("Deployment"),Guid.Parse(Pin("Epoch")));
        var cs=new SqlConnectionStringBuilder(connection);
        // Both independently assigned exact pins are closed; D's consumed
        // GUID marker still refuses repeat. No runtime database-name wildcard.
        var expected=isD
            ? new SummaryTwelveFixture(SummarySameGroupQtyTwelveDb,"localhost",
                Guid.Parse("f1a63a92-5f04-471c-ae8c-d51162a86ddc"),"3d9a6ee174d54e2f82e5c477e5d7a27d",Guid.Parse("85328227-5a4f-462b-88c5-bf0a3f49c969"))
            : new SummaryTwelveFixture(SummarySameGroupQtyTwelveDbE,"localhost",
                Guid.Parse("76e29300-3691-4fcb-bd2d-666b153ab7b0"),"6b412ca54ae84d5b9b142a584f1567d2",Guid.Parse("94f4b619-20d3-4491-a0eb-888c8dca1cfa"));
        SummaryTwelveNeed(f==expected&&f.Database==cs.InitialCatalog&&f.DataSource==cs.DataSource&&
            f.DatabaseGuid==Guid.Parse(E("GMC_INPUT_DATABASE_GUID"))&&f.Epoch==Guid.Parse(E("GMC_COST_EPOCH"))&&
            f.Deployment==E("GMC_COST_DEPLOYMENT")&&!File.Exists(f.Marker),"exact unused dedicated manifest");
        return f;
    }
    // The dispatcher requires this before opening a native connection or mounting a page.
    internal static void RequireSummarySameGroupQtyTwelveTarget(string connection,int document)=>_ = SummaryTwelveTarget(connection,document);

    internal static int RunSummarySameGroupQtyTwelve(EstimateView page,string connection,string nonce,int document)
    {
        var fixture=SummaryTwelveTarget(connection,document);
        Console.WriteLine(fixture.Database==SummarySameGroupQtyTwelveDbE
            ?"SUMMARY_SAME_TWELVE_FIXTURE E reviewed_original_no_writes_earlier_distinct_scenario"
            :"SUMMARY_SAME_TWELVE_FIXTURE D reviewed_fresh_original");
        SummaryTwelveNeed(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active&&StartupTrace.LiveInputEnabled,
            "official exact startup lease and actual async-phase trace");
        object? M(object? o,string n)=>o is null?null:Member(o,n);
        object? S(string n)=>M(page,n);
        bool Failed()=>S("_saveError") is not null||S("_scopedUnresolved") is not null||S("_serverConflict") is true||page.HasCellRecovery||M(S("_scopedQueue"),"Blocked") is true;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Ready()=>Idle()&&Equals(S("_visibleEstimateMode"),"summary")&&S("SummarySnapshotReady") is true&&
            M(S("_summaryProjection"),"IsPending") is false&&M(S("_summarySearchProjection"),"IsPending") is false&&
            S("_summaryDeferredRows") is null&&S("_summaryPendingView") is null&&S("_costSummaryData") is CostSummaryData data&&
            S("_summaryAggregateBaseline") is EstimateView.SummaryProjection {Filtered:false} published&&published.Shown==data.Rows.Count&&
            ReferenceEquals(published.AmountSnapshot.Data,data)&&ReferenceEquals(published.AmountSnapshot,S("_summaryPublishedAmounts"));
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            S(stack) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        string ReadyBits()
        {
            var data=S("_costSummaryData") as CostSummaryData;var publication=S("_summaryAggregateBaseline") as EstimateView.SummaryProjection;
            return $"idle={Idle()} old_ready={Ready()} failed={Failed()} readwrite={page.CacheReadOrWriteInProgress} unsettled={page.HasUnsettledCacheWrites} nested={page.NestedCacheAsyncInProgress} "+
                $"visible={S("_visibleEstimateMode")} mode={S("_summaryMode")} sort={S("_summarySort")} snapshot={S("SummarySnapshotReady")} "+
                $"projection={M(S("_summaryProjection"),"IsPending")} search_projection={M(S("_summarySearchProjection"),"IsPending")} deferred={S("_summaryDeferredRows") is not null} pending_view={S("_summaryPendingView") is not null} "+
                $"data_rows={data?.Rows.Count} shown={publication?.Shown} filtered={publication?.Filtered} baseline_data_ref={ReferenceEquals(publication?.AmountSnapshot.Data,data)} published_ref={ReferenceEquals(publication?.AmountSnapshot,S("_summaryPublishedAmounts"))} "+
                $"undo={History().Length} redo={History("_scopedRedo").Length} undo_enabled={(page.FindName("UndoButton") is Button {IsEnabled:true})} conflict={S("_serverConflict")} "+
                $"read_error={S("_saveError") is not null} unresolved={S("_scopedUnresolved") is not null} recovery={page.HasCellRecovery} blocked={M(S("_scopedQueue"),"Blocked")}";
        }
        void Wait(Func<bool> done,string operation)
        {
            var timer=Stopwatch.StartNew();Program.PumpUntil(()=>Failed()||done()||timer.ElapsedMilliseconds>25000,operation);
            if(Failed()||!done())Console.WriteLine("SUMMARY_SAME_TWELVE_WAIT_FAILURE "+operation.Replace(' ','_')+" "+ReadyBits());
            SummaryTwelveNeed(!Failed()&&done(),operation+" settled owner is not proved");
        }
        SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
        var edited=SummaryTwelveTopOrder.ToDictionary(id=>id,id=>SummaryTwelveA.Contains(id)?"price":"qty");
        SummaryTwelveNative Native(bool allRaw=false)
        {
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var tx=c.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
            using var check=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@database AND EXISTS(
                    SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                    AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
                        WHERE r.id=1 AND r.deployment_id=@deployment AND p.epoch=@epoch) THEN 1 ELSE 0 END);
                """,c,tx);
            check.Parameters.Add("@database",SqlDbType.NVarChar,128).Value=fixture.Database;
            check.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=fixture.DatabaseGuid;
            check.Parameters.Add("@deployment",SqlDbType.NVarChar,32).Value=fixture.Deployment;
            check.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=fixture.Epoch;
            SummaryTwelveNeed(check.ExecuteScalar() is true,"actual SQL pin");
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,tx,default);
            SummaryTwelveNeed(!cp.Cursor.IsPartial&&!cp.HistoryLost&&cp.Cursor.ProtocolEpoch==fixture.Epoch,"native owned checkpoint");
            var graph=SqlLinkedFinancialGraph.Read(c,tx,document);
            using var journal=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",c,tx);
            long j=Convert.ToInt64(journal.ExecuteScalar());
            using var raw=new SqlCommand("""
                SELECT c.* FROM dbo.contracts c WHERE c.id=@doc;
                SELECT sy.* FROM dbo.systems sy WHERE sy.contract_id=@doc ORDER BY sy.id;
                SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id;
                SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
                    JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY pr.id;
                """,c,tx);
            raw.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
            using var reader=raw.ExecuteReader();int[] counts=new int[4];
            string digest=SqlWriteFingerprint.ComputeEvidence(w=>
            {
                for(int table=0;table<4;table++)
                {
                    w.Write(table);w.Write(reader.FieldCount);
                    while(reader.Read())
                    {
                        counts[table]++;w.Write(true);
                        string? omit=!allRaw&&table==2?edited.GetValueOrDefault(Convert.ToInt64(reader["id"])):null;
                        for(int k=0;k<reader.FieldCount;k++)
                        {string field=reader.GetName(k);w.Write(field);bool skip=field==omit;w.Write(skip);if(!skip)SqlNativeValueWitness.WriteEvidence(w,reader,k);}
                    }
                    w.Write(false);if(table<3)SummaryTwelveNeed(reader.NextResult(),"raw collateral packet");
                }
                SummaryTwelveNeed(!reader.NextResult(),"no extra collateral result");
            });
            reader.Close();SummaryTwelveNeed(counts.SequenceEqual([1,1,13,0]),"exact native owner/raw row counts and zero procurement");
            tx.Commit();return new(graph,cp.Cursor,j,digest);
        }
        Wait(Idle,"idle original page");
        SqlFinancialGraphOriginal opening;SqlEstimateIdentityOriginal nativeIdentity;
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
            opening=SqlFinancialGraphOriginal.Capture(c,tx,document,nonce,estimateCells:true);
            SummaryTwelveNeed(opening.Identity is {ContractId:20070,ObjectId:10020,CompanyId:2,Kind:"kp",Form:"",Locked:false,BaseContractId:null,StageOf:null,AgreementId:null}&&
                opening.Identity.ProtocolEpoch==fixture.Epoch&&!opening.Graph.HasOtherContract,"exact reviewed ordinary company owner");
            nativeIdentity=SqlEstimateIdentityOriginal.Capture(c,tx,nonce,opening.Identity,default,estimateCells:true);tx.Commit();
        }
        var initial=Native();var initialAll=Native(allRaw:true);var session=(Guid)S("_scopedSession")!;
        SummaryTwelveNeed(initial.Journal==0&&initialAll.Journal==0&&initial.Cursor.Version==0&&SqlLinkedFinancialGraph.Same(initial.Graph,opening.Graph)&&session!=Guid.Empty&&
            History().Length==0&&History("_scopedRedo").Length==0&&S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(initial.Cursor)&&
            nativeIdentity.Rows.Count==13&&nativeIdentity.Rows.Keys.Order().SequenceEqual(SummaryTwelveTopOrder.Order()),"fresh J0 native graph and owner");
        SummaryTwelveNeed(page.FindName("SummaryModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual Summary toolbar");
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;Wait(Ready,"Summary default mounted");
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=CostTabToolbarChecks.Named<DataGrid>(panel,"SummaryGrid");
        SummaryTwelveNeed(Equals(S("_summaryMode"),"kp")&&Equals(S("_summarySort"),"kp"),"exact native default order");
        CostTabToolbarChecks.Choose(CostTabToolbarChecks.Named<Button>(panel,"SummaryGroupButton"),"\u041e\u0434\u0438\u043d\u0430\u043a\u043e\u0432\u044b\u0435 \u0432\u043c\u0435\u0441\u0442\u0435");
        Wait(()=>Ready()&&Equals(S("_summaryMode"),"same")&&S("ScopedSummaryUnfiltered") is true,"actual complete Same projection");
        var owned=(CostSummaryData)S("_costSummaryData")!;
        EstimateView.SummaryRow[] Rows()=>grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.Kind=="pos").ToArray();
        bool Partition()=>Rows().Length==SummaryTwelvePartition.Length&&Rows().Select((r,i)=>r.MemberIds.SequenceEqual(SummaryTwelvePartition[i])&&
            r.PositionId==(r.MemberIds.Length==1?r.MemberIds[0]:0)&&r.IsMerged==(r.MemberIds.Length>1)).All(x=>x)&&
            !grid.Items.OfType<EstimateView.SummaryRow>().Any(r=>r.Kind=="system");
        var keys=owned.Rows.ToLookup(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit));
        var nativeKeys=nativeIdentity.Rows.Values.Where(r=>r.Parent is null&&r.Outside!=true).ToLookup(r=>MaterialsMerge.IdentityKey(r.Name.Value as string,r.Unit.Value as string));
        SummaryTwelveNeed(owned.Rows.Select(r=>r.Id).SequenceEqual(SummaryTwelveTopOrder)&&keys.Count==12&&nativeKeys.Count==12&&Partition()&&
            keys.All(g=>nativeKeys[g.Key].Select(r=>r.Id).Order().SequenceEqual(g.Select(r=>r.Id).Order()))&&
            Rows().All(r=>keys[MaterialsMerge.IdentityKey(r.Name,r.Unit)].Select(p=>p.Id).SequenceEqual(r.MemberIds)),"exact mounted full 13 tops/12 Same keys/one merged selector");
        // Terminal sparse publication need not retain the opening view/amount
        // reference, but it MUST retain the actual complete view, native owner,
        // checkpoint and history. No pending editor/read, no fake undo.
        bool TerminalReady(int left,int redo)=>Idle()&&!Failed()&&S("SummarySnapshotReady") is true&&Equals(S("_visibleEstimateMode"),"summary")&&
            Equals(S("_summaryMode"),"same")&&Equals(S("_summarySort"),"kp")&&S("ScopedSummaryUnfiltered") is true&&
            M(S("_summaryProjection"),"IsPending") is false&&M(S("_summarySearchProjection"),"IsPending") is false&&S("_summaryDeferredRows") is null&&
            GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid)&&
            S("_costSummaryData") is CostSummaryData current&&current.Rows.Select(r=>r.Id).SequenceEqual(SummaryTwelveTopOrder)&&Partition()&&
            S("_scopedCursor") is SqlWriteFeedCursor terminalFloor&&S("_scopedSummaryCursor") is SqlWriteFeedCursor terminalSummary&&
            terminalFloor.IsSameCompletedCheckpoint(terminalSummary)&&ReferenceEquals(terminalFloor,S("_scopedSummaryOwner"))&&ReferenceEquals(terminalFloor,S("_scopedIdentityCursor"))&&
            History().Length==left&&History("_scopedRedo").Length==redo;
        var parent=M(S("_scopedEstimateFinancial"),"Original") as SqlFinancialGraphOriginal;
        var tab=M(S("_scopedSummaryFinancial"),"Original") as SqlFinancialGraphOriginal;
        var parentRoots=M(S("_scopedEstimateFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var roots=M(S("_scopedSummaryFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var identity=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var numbers=M(S("_scopedSummaryNumbers"),"Numbers") as IReadOnlyDictionary<(long,string),SqlScopedNumericCell>;
        SummaryTwelveNeed(parent is {EstimateCells:true}&&tab is {EstimateCells:false}&&parent.Identity==opening.Identity&&tab.Identity==opening.Identity&&
            !parent.Graph.HasOtherContract&&!tab.Graph.HasOtherContract&&parentRoots is not null&&roots is not null&&identity is not null&&identity.Owner==opening.Identity&&
            numbers is not null&&identity.Rows.Count==13&&SqlLinkedFinancialGraph.Same(parent.Graph,opening.Graph)&&
            S("_scopedSummaryCursor") is SqlWriteFeedCursor cursor&&cursor.IsSameCompletedCheckpoint(initial.Cursor)&&S("_scopedCursor") is SqlWriteFeedCursor parentCursor&&
            cursor.IsSameCompletedCheckpoint(parentCursor)&&ReferenceEquals(parentCursor,S("_scopedIdentityCursor")),"both actual parent/tab native root publications");
        SqlWriteValue Raw(long id,string field)=>opening.Graph.Cells[Target(id,field)];
        SummaryTwelveNeed(SummaryTwelveReviewed.Length==13&&SummaryTwelveReviewed.Select(r=>r.Id).SequenceEqual(SummaryTwelveTopOrder),"exact reviewed all 13 raw source rows pinned");
        var physical=owned.Rows.ToDictionary(r=>r.Id);var reviewed=SummaryTwelveReviewed.ToDictionary(r=>r.Id);
        var shownRows=Rows();var groupRow=shownRows.Single(r=>r.IsMerged&&r.MemberIds.SequenceEqual(SummaryTwelveA));
        var qtyRows=SummaryTwelveSingletonOrder.Select(id=>shownRows.Single(r=>!r.IsMerged&&r.PositionId==id&&r.MemberIds.SequenceEqual([id]))).ToArray();
        SummaryTwelveNeed(qtyRows.Length==11&&qtyRows.Select(r=>r.PositionId).Distinct().Count()==11,"all eleven actual physical singleton roles");
        foreach(var record in SummaryTwelveReviewed)
        {
            var id=record.Id;var raw=nativeIdentity.Rows[id];var r=physical[id];bool group=SummaryTwelveA.Contains(id);var field=group?"price":"qty";
            Console.WriteLine($"SUMMARY_SAME_TWELVE_ROLE id={id} field={field} sale_null={record.Sale is null} plan_null={record.Plan is null} work_cost_null={record.WorkCost is null} work_sell_null={record.WorkSell is null} typed_tab={roots!.CanReserve(tab!,id,field)} typed_parent={parentRoots!.CanReserve(parent!,id,field)}");
            SummaryTwelveNeed(raw==identity!.Rows[id]&&raw is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&raw.System==32769&&
                raw.Catalog.MatchesNative(record.Catalog)&&raw.Manual.Value is null&&raw.Quantity.MatchesNative(record.Qty)&&raw.Formulas.Value is "{}"&&
                Area.EmptyExtra(raw.Extra.Value as string)&&Area.AutoArea(r.Name,r.Unit).Value is null&&!EstimateStatistics.IsWorkName(r.Name)&&!identity.HasChildren(id)&&
                r is {Work:false,Kids:false,Fact:false,FactPrice:null,ProcurementIdentityKnown:true,NativeProcurementId:null,NativeCostValues:{SupplierKnown:true,SupplierId:null}}&&
                r.SystemId==raw.System&&raw.Name.MatchesNative(r.Name)&&raw.Unit.MatchesNative(r.Unit)&&raw.Name.MatchesNative(record.Name)&&raw.Unit.MatchesNative(record.Unit)&&
                double.IsFinite(record.Qty)&&record.Qty>=0d&&r.Qty==Money.FromDouble(record.Qty)&&
                Raw(id,"price").MatchesNative(record.Sale)&&Raw(id,"purchase_price").MatchesNative(record.Plan)&&Raw(id,"work_cost").MatchesNative(record.WorkCost)&&
                Raw(id,"work_sell").MatchesNative(record.WorkSell)&&Raw(id,"work_price").MatchesNative(record.WorkPrice)&&
                tab!.IndependentCompanyQuantities?.Contains(id)==true&&parent!.IndependentCompanyQuantities?.Contains(id)==true&&
                roots!.Operands.TryGetValue(id,out var operand)&&parentRoots!.Operands.TryGetValue(id,out var parentOperand)&&
                SqlFinancialGraphCommand.SameFinancialRootOperands(parentOperand,operand,requireWorkPrice:false)&&operand.ProcurementId is null&&operand.Fact.Value is null&&
                operand.Quantity?.Equals(Raw(id,"qty"))==true&&operand.Sale.Price.Equals(Raw(id,"price"))&&operand.Plan.Price.Equals(Raw(id,"purchase_price"))&&
                operand.Plan.Formulas.Equals(Raw(id,"formulas"))&&r.NativeSaleValues is {} sale&&sale.MatchesSaleBefore("qty",Raw(id,"qty"))&&
                sale.MatchesSaleBefore("price",Raw(id,"price"))&&r.NativeCostValues is {} costs&&costs.MatchesBefore("purchase_price",Raw(id,"purchase_price"))&&
                costs.MatchesBefore("cost_price",SqlWriteValue.From(null))&&roots.CanReserve(tab,id,field)&&parentRoots.CanReserve(parent,id,field)&&
                (!group||numbers!.TryGetValue((id,"price"),out var n)&&n.GroupMaterialPriceOnly&&n.Value.Equals(Raw(id,"price"))&&
                    n.Identity.NumericOwner==opening.Identity&&SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialOriginal(n)),"reviewed native numeric role "+id);
        }
        foreach(var row in shownRows)
            SummaryTwelveNeed(SqlSummarySameNumericSelection.CompleteVacantMembers(identity!,owned,row.MemberIds,row.Name,row.Unit) is {} complete&&
                complete.Select(r=>r.Id).SequenceEqual(row.MemberIds.Order()),"complete native/display Same key "+row.PositionId);
        var colPrice=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&c.SortMemberPath=="m_uprice");
        var colQty=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&c.SortMemberPath=="qty");
        var steps=new List<SummaryTwelveStep>{new(true,SummaryTwelveA,"price","6621",6621d,groupRow,colPrice,
            SummaryTwelveA.Select(id=>new SqlWriteChange(Target(id,"price"),Raw(id,"price"),SqlWriteValue.From(6621d))).ToArray())};
        var scopes=new List<SqlWriteScopePlan>();
        foreach(var row in qtyRows)
        {
            long id=row.PositionId;decimal next=Money.FromDouble(reviewed[id].Qty)+1m;var input=next.ToString("0.############################",CultureInfo.InvariantCulture);double nativeNext=(double)next;
            var change=new SqlWriteChange(Target(id,"qty"),Raw(id,"qty"),SqlWriteValue.From(nativeNext));
            // Pure issuing-series eligibility only, no WPF admission bypass or
            // pre-prepared native writer. Actual clicks/Enter own the real tickets.
            if(next<=0m||next>NumberText.MaxNumber||!roots!.TryProject(tab!,id,"qty",input,null,out var ticket)||ticket is null||ticket.Previous is not null||
                ticket.PriceFormulaKey||ticket.Change!=change||roots.ReservationScope(tab!,ticket) is not {} scope||scopes.Any(s=>s.ConflictsWith(scope)))
            {Console.WriteLine($"SUMMARY_SAME_TWELVE_UNSUPPORTED singleton={id} native_typed_qty=false no_test_write=True");return 3;}
            scopes.Add(scope);steps.Add(new(false,[id],"qty",input,nativeNext,row,colQty,[change]));
        }
        SummaryTwelveNeed(steps.Count==SummaryTwelveCount&&steps.SelectMany(s=>s.Ids).Distinct().Count()==13&&steps.Skip(1).All(s=>!s.Group&&s.Field=="qty"),"one group plus eleven disjoint typed quantities");
        SummaryTwelveQuad Canonical(CostSummaryRow r)=>new(r.MCost,r.MSell,r.WCost,r.WSell);
        decimal? Amount(string text)
        {
            if(text=="")return 0m; // only the native formatter's exact zero representation
            return decimal.TryParse(text.Replace(" ","").Replace("\u00a0","").Replace("\u202f","").Replace(',','.'),NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var amount)?amount:null;
        }
        SummaryTwelveQuad? DisplayMoney(EstimateView.SummaryRow row)
        {
            var shown=row.ShownMoney.Value;
            return Amount(shown.MCostText) is {} mc&&Amount(shown.MSellText) is {} ms&&Amount(shown.WCostText) is {} wc&&Amount(shown.WSellText) is {} ws?new(mc,ms,wc,ws):null;
        }
        EstimateView.SummaryRow Footer()=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow);
        var baselineFooter=DisplayMoney(Footer());SummaryTwelveNeed(baselineFooter is not null,"actual mounted zero/amount footer");
        var post=new Dictionary<long,CostSummaryRow>();
        foreach(var step in steps)
        {
            var projected=SqlServerCostSummary.PreparedMoneyRows(owned,step.Ids,step.Changes);
            SummaryTwelveNeed(projected.Count==step.Ids.Length,"exact selected native projected money");
            foreach(var id in step.Ids)
            {
                var before=physical[id];var next=projected[id];var q=step.Group?before.Qty:Money.FromDouble(step.Next);var sale=step.Group?Money.FromDouble(step.Next):before.UPrice;
                var expected=new SummaryTwelveQuad(decimal.Round(q*(before.UCost??0m),2,MidpointRounding.ToEven),
                    decimal.Round(q*sale,2,owned.RoundClientRows?MidpointRounding.AwayFromZero:MidpointRounding.ToEven),
                    decimal.Round(q*(before.UWcost??0m),2,MidpointRounding.ToEven),decimal.Round(q*(before.UWsell??0m),2,MidpointRounding.ToEven));
                SummaryTwelveNeed(Canonical(next)==expected&&next.Qty==q&&next.UPrice==sale&&post.TryAdd(id,next),"independent exact native rate/qty money arithmetic");
            }
        }
        static string Quartet(SummaryTwelveQuad? q)=>q is {} value
            ? FormattableString.Invariant($"({value.MC:F2},{value.MS:F2},{value.WC:F2},{value.WS:F2})")
            : "unreadable";
        bool ExactMoney(int accepted,bool report=false)
        {
            var changed=steps.Take(accepted).SelectMany(s=>s.Ids).ToHashSet();var rows=Rows();if(!Partition())return false;
            SummaryTwelveQuad delta=default;bool ok=true;
            foreach(var row in rows)
            {
                SummaryTwelveQuad expected=default;
                foreach(var id in row.MemberIds)
                {
                    var original=Canonical(physical[id]);var actual=changed.Contains(id)?Canonical(post[id]):original;
                    expected+=actual;delta+=actual-original;
                }
                var displayed=DisplayMoney(row);
                bool match=displayed==expected;
                if(report&&(!match||row.IsMerged))Console.WriteLine($"SUMMARY_SAME_TWELVE_PAINT id={row.MemberIds[0]} members={row.MemberIds.Length} exact={match} expected_mc_ms_wc_ws={Quartet(expected)} actual_mc_ms_wc_ws={Quartet(displayed)}");
                ok&=match;
            }
            var expectedFooter=baselineFooter!.Value+delta;
            var shownFooter=DisplayMoney(Footer());
            bool footer=shownFooter==expectedFooter;
            if(report)Console.WriteLine($"SUMMARY_SAME_TWELVE_PAINT footer=True exact={footer} expected_mc_ms_wc_ws={Quartet(expectedFooter)} actual_mc_ms_wc_ws={Quartet(shownFooter)}");
            return ok&&footer;
        }
        SummaryTwelveNeed(ExactMoney(0),"all original mounted four amounts/footer match exact native data");
        var pre=Native();SummaryTwelveNeed(pre.Journal==0&&SqlLinkedFinancialGraph.Same(pre.Graph,initial.Graph)&&pre.Digest==initial.Digest,"grouping J0 unchanged");
        Console.WriteLine($"SUMMARY_SAME_TWELVE_PLAN input=12 groups=1 singleton=11 physical=13 J=0 cells={initial.Graph.Cells.Count} raw_all_sha={initialAll.Digest} collateral_sha={initial.Digest}");
        (long[] Ids,string Field)[] Reservations()
        {
            var lane=M(S("_scopedCellBurst"),"GroupLane");
            return M(lane,"Reservations") is System.Collections.IEnumerable slots?slots.Cast<object>().Select(r=>((long[])M(r,"MemberIds")!,(string)M(r,"Field")!)).ToArray():[];
        }
        bool ExactPrefix(int count)
        {
            var slots=Reservations();return slots.Length==count&&slots.Select((r,i)=>r.Field==steps[i].Field&&r.Ids.SequenceEqual(steps[i].Ids)).All(x=>x);
        }
        // Observe the actual entered typed tokens, including pending worker
        // preparation tails that cannot have a positive SQL receipt yet.
        bool TypedPrefix(int count)
        {
            var lane=M(S("_scopedCellBurst"),"GroupLane");
            if(count==0)return lane is null;
            if(!ReferenceEquals(M(lane,"CompanyBasis"),S("_scopedSummaryFinancial"))||M(lane,"Reservations") is not System.Collections.IEnumerable enumerable)return false;
            var slots=enumerable.Cast<object>().ToArray();
            if(slots.Length!=count||!ExactPrefix(count)||M(M(slots[0],"Key"),"Mode") is not SqlCostGroupMode.Same||M(slots[0],"FinancialReservation") is not null)return false;
            for(int i=1;i<count;i++)
                if(M(slots[i],"Key") is not null||M(slots[i],"FinancialReservation") is not SqlFinancialGraphCommand.FinancialRootSeries.Reservation t||
                    t.Position!=steps[i].Ids[0]||t.Field!="qty"||t.Input!=steps[i].Input||t.Previous is not null||t.Label is not null||
                    !ReferenceEquals(M(slots[i],"FinancialBasis"),S("_scopedSummaryFinancial"))||!roots!.OwnsReservation(tab!,t,null)||t.Change!=steps[i].Changes[0])return false;
            return true;
        }
        var samples=steps.Select((step,i)=>new Sample(new Slot(i+1,step.Field,step.Ids[0],true)){Input=step.Input}).ToArray();
        var starts=new long[SummaryTwelveCount];var readyAt=new long[SummaryTwelveCount];var enters=new long[SummaryTwelveCount];var returned=new long[SummaryTwelveCount];
        var navInitiallyVisible=new bool[SummaryTwelveCount];var readyViewport=new bool[SummaryTwelveCount];var navScroll=new double[SummaryTwelveCount];
        var navLayout=new double[SummaryTwelveCount];var navDispatch=new double[SummaryTwelveCount];var navTotal=new double[SummaryTwelveCount];
        var vBefore=new double[SummaryTwelveCount];var vAfter=new double[SummaryTwelveCount];var hBefore=new double[SummaryTwelveCount];var hAfter=new double[SummaryTwelveCount];
        var requests=new int[SummaryTwelveCount];var publishedSource=grid.ItemsSource;
        bool ExactViewportOwner(SummaryTwelveStep step)=>ReferenceEquals(grid.ItemsSource,publishedSource)&&grid.Items.Contains(step.Row)&&
            step.Column.Visibility==Visibility.Visible&&step.Row.MemberIds.SequenceEqual(step.Ids)&&
            (step.Group?step.Row.IsMerged&&step.Row.PositionId==0:!step.Row.IsMerged&&step.Row.PositionId==step.Ids[0]);
        bool Locate(int i)
        {
            var step=steps[i];var total=Stopwatch.StartNew();var scroller=GridViewportOffsets.FindScrollViewer(grid);
            vBefore[i]=scroller?.VerticalOffset??double.NaN;hBefore[i]=scroller?.HorizontalOffset??double.NaN;
            try
            {
                if(!ExactViewportOwner(step))return false;
                navInitiallyVisible[i]=ScopedEnterHarness.VisibleCell(grid,step.Row,step.Column) is not null;
                if(navInitiallyVisible[i])return readyViewport[i]=true;
                for(int pass=0;pass<3&&total.ElapsedMilliseconds<=250&&!Failed()&&ExactViewportOwner(step);pass++)
                {
                    requests[i]++;long begun=Stopwatch.GetTimestamp();
                    if(pass>0&&grid.ItemContainerGenerator.ContainerFromItem(step.Row) is DataGridRow actual&&ReferenceEquals(actual.Item,step.Row))actual.BringIntoView();
                    grid.ScrollIntoView(step.Row,step.Column);navScroll[i]+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                    begun=Stopwatch.GetTimestamp();grid.UpdateLayout();navLayout[i]+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                    if(ExactViewportOwner(step)&&ScopedEnterHarness.VisibleCell(grid,step.Row,step.Column) is not null)return readyViewport[i]=true;
                    if(pass==2||total.ElapsedMilliseconds>250)break;
                    begun=Stopwatch.GetTimestamp();var frame=new DispatcherFrame();var timer=new DispatcherTimer(DispatcherPriority.Input,grid.Dispatcher){Interval=TimeSpan.FromMilliseconds(16)};
                    timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();try{Dispatcher.PushFrame(frame);}finally{timer.Stop();}
                    navDispatch[i]+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                    if(ExactViewportOwner(step)&&ScopedEnterHarness.VisibleCell(grid,step.Row,step.Column) is not null)return readyViewport[i]=true;
                }
                return false;
            }
            finally{navTotal[i]=total.Elapsed.TotalMilliseconds;vAfter[i]=scroller?.VerticalOffset??double.NaN;hAfter[i]=scroller?.HorizontalOffset??double.NaN;}
        }
        int attempted=0,accepted=0,locatorFailed=0;bool blocked=false,preAckMoney=false;long fenceStarted=0,fenceEnded=0,release=0;
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
                using var hold=new SqlCommand("""
                    SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)
                    JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.id=@id AND p.system_id=@sys AND sy.contract_id=@doc
                    AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0;
                    """,c,tx){CommandTimeout=3};
                hold.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;hold.Parameters.Add("@sys",SqlDbType.BigInt).Value=32769L;var param=hold.Parameters.Add("@id",SqlDbType.BigInt);
                foreach(var id in SummaryTwelveA){param.Value=id;SummaryTwelveNeed(Convert.ToInt64(hold.ExecuteScalar())==id,"exact first group native held row");}
                using(var marker=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {JsonSerializer.Serialize(marker,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,Document=document,Session=session,Plan=steps.Select(s=>new{s.Group,s.Ids,s.Field}).ToArray()});marker.Flush(true);}
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",c,tx){CommandTimeout=2};
                for(int i=0;i<steps.Count;i++)
                {
                    if(Failed())break;
                    starts[i]=Stopwatch.GetTimestamp();if(!Locate(i)){locatorFailed=i+1;break;}
                    int k=i;attempted++;
                    bool ok=Gesture(grid,steps[k].Row,steps[k].Column,samples[k],()=>readyAt[k]=Stopwatch.GetTimestamp(),requireVisible:true,enterStarting:()=>enters[k]=Stopwatch.GetTimestamp());
                    returned[k]=Stopwatch.GetTimestamp();int n=Reservations().Length;
                    if(!ok){SummaryTwelveNeed(n==accepted&&ExactPrefix(accepted),"refused input did not create an unknown reservation");break;}
                    accepted++;SummaryTwelveNeed(n==accepted&&TypedPrefix(accepted)&&History().Length==0,"exact actual entered typed reservation prefix "+accepted);
                    if(i==0)
                    {
                        // Deliberate first real SQL fence only. Later applications
                        // are all actual Enter gestures, never per-cell idle waits.
                        fenceStarted=Stopwatch.GetTimestamp();var fence=Stopwatch.StartNew();
                        Program.PumpUntil(()=>Failed()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||fence.ElapsedMilliseconds>3000,"first actual native group SQL blocked");
                        fenceEnded=Stopwatch.GetTimestamp();SummaryTwelveNeed(blocked&&!Failed()&&TypedPrefix(1)&&History().Length==0,"real held writer before next editor");
                    }
                }
                if(accepted==0)
                {SummaryTwelveNeed(!Failed()&&Idle()&&S("_scopedCellBurst") is null&&S("_scopedWritePending") is false&&History().Length==0&&Native().Journal==0,"first not admitted and no unknown SQL");Console.WriteLine($"SUMMARY_SAME_TWELVE_NOT_EXERCISED attempts={attempted} locator={locatorFailed} first_reason={samples[0].Reason} J0");return 3;}
                SummaryTwelveNeed(blocked&&!Failed()&&ExactPrefix(accepted)&&TypedPrefix(accepted)&&History().Length==0,"known complete entered prefix while held");
                // Post-input money verification is measured separately, never
                // a wait inserted between consecutive user inputs.
                var paint=Stopwatch.StartNew();Program.PumpUntil(()=>Failed()||(preAckMoney=ExactMoney(accepted))||paint.ElapsedMilliseconds>3000,"actual held entered group and all singleton money");
                // Numeric evidence only AFTER all timed user gestures. Recheck
                // actual merged/footer and any mismatching singleton while J0.
                preAckMoney&=ExactMoney(accepted,report:true);
                Console.WriteLine($"SUMMARY_SAME_TWELVE_HELD_MONEY exact={preAckMoney} elapsed_ms={paint.Elapsed.TotalMilliseconds:F2}");
                var heldNative=Native();SummaryTwelveNeed(Convert.ToInt32(inspect.ExecuteScalar())>0&&heldNative.Journal==0&&SqlLinkedFinancialGraph.Same(heldNative.Graph,initial.Graph)&&
                    heldNative.Digest==initial.Digest&&ExactPrefix(accepted)&&TypedPrefix(accepted)&&History().Length==0&&!Failed(),"real J0 exact known preACK typed reservations and native graph");
            }
            finally{release=Stopwatch.GetTimestamp();tx.Rollback();}
        }
        double Ms(long a0,long a1)=>a0>0&&a1>=a0?Stopwatch.GetElapsedTime(a0,a1).TotalMilliseconds:double.NaN;
        for(int i=0;i<attempted;i++)
        {
            var sample=samples[i];Console.WriteLine($"SUMMARY_SAME_TWELVE_INPUT index={i+1} field={sample.Slot.Field} ready={sample.Ready} committed={sample.Committed} reason={sample.Reason} initial_visible={navInitiallyVisible[i]} viewport_ready={readyViewport[i]} requests={requests[i]} scroll_ms={navScroll[i]:F2} layout_ms={navLayout[i]:F2} dispatcher_ms={navDispatch[i]:F2} nav_total_ms={navTotal[i]:F2} v_before={vBefore[i]:F2} v_after={vAfter[i]:F2} h_before={hBefore[i]:F2} h_after={hAfter[i]:F2} click_ms={sample.ClickMs:F2} first_symbol_ms={sample.FirstSymbolMs:F2} enter_ms={sample.EnterMs:F2} previous_enter_to_editor_ms={(i>0?Ms(enters[i-1],readyAt[i]):double.NaN):F2} previous_return_to_editor_ms={(i>0?Ms(returned[i-1],readyAt[i]):double.NaN):F2}");
        }
        Console.WriteLine($"SUMMARY_SAME_TWELVE_PREACK actual_sql_wait={blocked} attempted={attempted} accepted={accepted} locator_failed={locatorFailed} J=0 explicit_fence_ms={Ms(fenceStarted,fenceEnded):F2}");
        Wait(()=>TerminalReady(accepted,0),"exact admitted forward prefix");long settled=Stopwatch.GetTimestamp();Console.WriteLine("SUMMARY_SAME_TWELVE_TERMINAL "+ReadyBits());
        SqlLinkedFinancialGraph.Snapshot Expected(int count)
        {var image=initial.Graph;foreach(var change in steps.Take(count).SelectMany(s=>s.Changes))image=image.ProjectCell(change);return image;}
        var seen=new HashSet<Guid>();
        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) h,int i,bool inverse)
        {
            var step=steps[i];var intent=h.Command.Intent;var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,h.Result);
            var expected=step.Changes.OrderBy(c=>c.Target.Id).SelectMany(change=>
            {
                var id=change.Target.Id;var map=Raw(id,"formulas");var formula=step.Group?SqlFormulaKeyEvidence.Read(map,step.Field):map;
                return new[]{new SqlWriteAppliedChange(Target(id,step.Group?"formula_price":"formulas"),formula,formula),
                    new SqlWriteAppliedChange(change.Target,inverse?change.Desired:change.Expected,inverse?change.Expected:change.Desired)};
            }).ToArray();
            SummaryTwelveNeed(seen.Add(intent.OperationId)&&!h.Result.AlreadyRecorded&&receipt.GeneratedIdentity is null&&(intent.AtomicGroupId is not null)==step.Group&&
                (step.Group?h.Command.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true} writer&&writer.MatchesOwnedGroupComposition(step.Ids):
                    h.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true})&&receipt.Changes.SequenceEqual(expected),"exact typed own operation receipt");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,intent,h.Result);tx.Commit();
        }
        void Readback(int left,int journal)
        {
            var native=Native();var ui=Rows();bool fields=Partition();
            foreach(var (step,i) in steps.Select((s,i)=>(s,i)))
            {
                var row=ui.Single(r=>r.MemberIds.SequenceEqual(step.Ids));var desired=(i<left?step.Next:(double)step.Changes[0].Expected.Value!).ToString("R",CultureInfo.InvariantCulture);
                fields&=MatchesText(step.Field,Displayed(row,step.Field),desired);
            }
            SummaryTwelveNeed(native.Journal==journal&&native.Digest==initial.Digest&&SqlLinkedFinancialGraph.Same(Expected(left),native.Graph)&&
                S("_scopedCursor") is SqlWriteFeedCursor shown&&shown.IsSameCompletedCheckpoint(native.Cursor)&&fields&&ExactMoney(left),"full expected native graph/raw collateral/mounted Same amounts");
            Console.WriteLine($"SUMMARY_SAME_TWELVE_NATIVE remaining={left} J={journal} cells={native.Graph.Cells.Count} collateral=True");
        }
        var forward=History();for(int i=0;i<accepted;i++)VerifyReceipt(forward[i],i,false);Readback(accepted,accepted);
        for(int i=accepted-1;i>=0;i--)
        {
            SummaryTwelveNeed(!Failed()&&GridEditInteraction.EditingCellContent(grid) is null&&page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"actual own undo available");
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            int left=i;Wait(()=>TerminalReady(left,accepted-left),"exact own toolbar Undo "+(accepted-left));
            VerifyReceipt(History("_scopedRedo")[^1],i,true);Readback(i,2*accepted-i);
        }
        var restored=Native(allRaw:true);SummaryTwelveNeed(restored.Journal==2*accepted&&restored.Digest==initialAll.Digest&&SqlLinkedFinancialGraph.Same(restored.Graph,initial.Graph),"full exact raw and financial restoration");
        string Stat(IEnumerable<double> numbers){var v=numbers.Where(double.IsFinite).Order().ToArray();return v.Length==0?"n=0":$"n={v.Length} p50={v[(int)Math.Ceiling(v.Length*.50)-1]:F2} p95={v[(int)Math.Ceiling(v.Length*.95)-1]:F2} max={v[^1]:F2}";}
        var indices=Enumerable.Range(0,accepted).ToArray();var warm=indices.Skip(2).ToArray(); // first->second deliberate fence excluded
        Console.WriteLine("SUMMARY_SAME_TWELVE_TIMING warm_enter "+Stat(indices.Skip(1).Select(i=>samples[i].EnterMs))+" next_enter_to_editor "+Stat(warm.Select(i=>Ms(enters[i-1],readyAt[i])))+
            " next_return_to_editor "+Stat(warm.Select(i=>Ms(returned[i-1],readyAt[i])))+" visible_next "+Stat(warm.Where(i=>navInitiallyVisible[i]).Select(i=>Ms(enters[i-1],readyAt[i])))+
            " offscreen_next "+Stat(warm.Where(i=>!navInitiallyVisible[i]).Select(i=>Ms(enters[i-1],readyAt[i])))+" vertical_changed="+indices.Count(i=>vAfter[i]!=vBefore[i])+" horizontal_changed="+indices.Count(i=>hAfter[i]!=hBefore[i]));
        string result=accepted==SummaryTwelveCount&&attempted==SummaryTwelveCount&&locatorFailed==0&&preAckMoney?"PASS":accepted<SummaryTwelveCount&&attempted>accepted&&samples[attempted-1].Reason=="native_begin_canceled"?"RED_NATIVE_ADMISSION":"RED_OR_NOT_EXERCISED";
        Console.WriteLine($"{result} SUMMARY_SAME_TWELVE attempted={attempted} accepted={accepted} total=12 J={restored.Journal} own_undo={accepted} full_raw_restored=True preack_money={preAckMoney} settle_after_release_ms={Ms(release,settled):F2}");
        return result=="PASS"?0:1;
    }
}
