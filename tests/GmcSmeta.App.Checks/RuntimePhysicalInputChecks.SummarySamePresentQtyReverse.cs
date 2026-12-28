using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Actual reverse TVINS Summary Same: distinct positive singleton qty then
// complete merged price with positive procurement. No production/native writes
// before exact independent pin/full raw owner/role proof. No replay.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string SummarySamePresentQtyReverseFlag="GMC_INPUT_SUMMARY_SAME_PRESENT_QTY_REVERSE";
    internal const string SummarySamePresentQtyReverseManifest="GMC_INPUT_SUMMARY_SAME_PRESENT_QTY_REVERSE_MANIFEST";
    private const int SummaryPresentQtyReverseDoc=20066;
    // Prior exact own SmrTransferB read-only/refused route, separately
    // reviewed for this new reverse scenario with untouched J0/CT0.
    private const string SummaryPresentQtyReverseDb="GmcSmetaPilot_Test_Dot_FinalQA_SmrTransfer_20261227B";
    private static readonly Guid SummaryPresentQtyReverseGuid=Guid.Parse("9ed0de00-9d81-4a2f-85de-aee54a09a7ed");
    private const string SummaryPresentQtyReverseDeployment="91ad115302244598b6b4d6c027d088de";
    private static readonly Guid SummaryPresentQtyReverseEpoch=Guid.Parse("7738c34e-06ff-4806-a040-47fc7f6f2814");
    private static readonly long[] SummaryPresentQtyReverseA=[81191,81192];
    private const long SummaryPresentQtyReverseB=71171;
    private const double SummaryPresentQtyReverseSaleBefore=18180d,SummaryPresentQtyReverseSaleAfter=18191d;
    private sealed record PresentQtyReverseReviewed(long Id,long System,long Catalog,long Procurement,long Supplier,
        string KeySha,double Qty,double Sale,double Plan,double? WorkCost,double? WorkSell,double? WorkPrice);
    // Verified full native original doc20066 raw SHA
    // 3B36C98ED26729EEF1D53D53A2B1010615AFF38F0E562CE4EBDC86BF766E18E5;
    // separately verified SmrTransfer B J0/CT0, 40/72711 and 17/6268 untouched.
    private static readonly PresentQtyReverseReviewed[] PresentReverseReviewed=[
        new(81191,32559,65205,4618,30,"E64E9102F35AD5B53FDF401B2AADB545352BCE05F4EB9C3337B8BEA8E5B09095",1d,18180d,10448d,3600d,null,null),
        new(81192,32560,65205,4619,30,"E64E9102F35AD5B53FDF401B2AADB545352BCE05F4EB9C3337B8BEA8E5B09095",1d,18180d,10448d,3600d,null,null),
        new(71171,32594,55175,4604,12,"E0DF85D3C398D108BAA18D5084D6B3D2AF0553C5C276135A64A2C02C5F6C80AC",1d,5496d,3297.6d,null,null,null)
    ];
    private sealed record SummaryPresentQtyReverseFixture(string Database,string DataSource,Guid DatabaseGuid,string Deployment,Guid Epoch)
    {
        internal string Marker=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225","summary-same-present-group-qty-reverse-"+DatabaseGuid.ToString("N")+".consumed");
    }
    private sealed record SummaryPresentQtyReverseNative(SqlLinkedFinancialGraph.Snapshot Graph,SqlWriteFeedCursor Cursor,long Journal,string Digest);
    private static void SummaryPresentQtyReverseNeed(bool ok,string why)
    {if(!ok)throw new InvalidOperationException("SUMMARY_SAME_PRESENT_QTY_REVERSE "+why+"; no replay");}
    private static SummaryPresentQtyReverseFixture SummaryPresentQtyReverseTarget(string connection,int document)
    {
        string E(string name)=>Environment.GetEnvironmentVariable(name)??"";
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225");
        var path=Path.Combine(root,"summarySamePresentGroupQtyReverseSmrTransferB-reviewed-manifest.json");
        var requested=E(SummarySamePresentQtyReverseManifest);
        var expected=new SummaryPresentQtyReverseFixture(SummaryPresentQtyReverseDb,"localhost",SummaryPresentQtyReverseGuid,SummaryPresentQtyReverseDeployment,SummaryPresentQtyReverseEpoch);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){SummarySamePresentQtyReverseFlag,SummarySamePresentQtyReverseManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES"};
        SummaryPresentQtyReverseNeed(expected.Database.Length>0&&expected.DatabaseGuid!=Guid.Empty&&expected.Epoch!=Guid.Empty&&
            expected.Deployment.Length==32&&PresentReverseReviewed.Length==3&&
            E(SummarySamePresentQtyReverseFlag)=="1"&&E("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&E("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            E("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&document==SummaryPresentQtyReverseDoc&&E("GMC_COST_DOCUMENT")=="20066"&&
            Path.IsPathFullyQualified(requested)&&string.Equals(Path.GetFullPath(requested),path,StringComparison.OrdinalIgnoreCase)&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&E(k)!=""),
            "only exact independently pinned fixture and selector");
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));string Pin(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var f=new SummaryPresentQtyReverseFixture(Pin("Database"),Pin("DataSource"),Guid.Parse(Pin("DatabaseGuid")),Pin("Deployment"),Guid.Parse(Pin("Epoch")));
        var cs=new SqlConnectionStringBuilder(connection);
        SummaryPresentQtyReverseNeed(f==expected&&f.Database==cs.InitialCatalog&&f.DataSource=="localhost"&&f.DataSource==cs.DataSource&&
            f.DatabaseGuid==Guid.Parse(E("GMC_INPUT_DATABASE_GUID"))&&f.Epoch==Guid.Parse(E("GMC_COST_EPOCH"))&&
            f.Deployment==E("GMC_COST_DEPLOYMENT")&&!File.Exists(f.Marker),"exact unused dedicated manifest");
        return f;
    }
    internal static void RequireSummarySamePresentQtyReverseTarget(string connection,int document)=>_ = SummaryPresentQtyReverseTarget(connection,document);
    internal static int RunSummarySamePresentQtyReverse(EstimateView page,string connection,string nonce,int document)
    {
        var fixture=SummaryPresentQtyReverseTarget(connection,document);
        SummaryPresentQtyReverseNeed(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active&&StartupTrace.LiveInputEnabled,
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
            if(Failed()||!done())Console.WriteLine("SUMMARY_SAME_PRESENT_QTY_REVERSE_WAIT_FAILURE "+operation.Replace(' ','_')+" "+ReadyBits());
            SummaryPresentQtyReverseNeed(!Failed()&&done(),operation+" settled owner is not proved");
        }
        SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
        var edited=SummaryPresentQtyReverseA.ToDictionary(id=>id,_=>"price");edited.Add(SummaryPresentQtyReverseB,"qty");
        SummaryPresentQtyReverseNative Native(bool allRaw=false)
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
            SummaryPresentQtyReverseNeed(check.ExecuteScalar() is true,"actual SQL pin");
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,tx,default);
            SummaryPresentQtyReverseNeed(!cp.Cursor.IsPartial&&!cp.HistoryLost&&cp.Cursor.ProtocolEpoch==fixture.Epoch,"native owned checkpoint");
            var graph=SqlLinkedFinancialGraph.Read(c,tx,document);
            using var journal=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",c,tx);
            long j=Convert.ToInt64(journal.ExecuteScalar());
            using var raw=new SqlCommand("""
                SELECT c.* FROM dbo.contracts c WHERE c.id=@doc;
                SELECT sy.* FROM dbo.systems sy WHERE sy.contract_id=@doc ORDER BY sy.id;
                SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id;
                SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
                    JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY pr.id;
                SELECT sup.* FROM dbo.suppliers sup WHERE sup.id IN (12,30) ORDER BY sup.id;
                """,c,tx);
            raw.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
            using var reader=raw.ExecuteReader();int[] counts=new int[5];
            string digest=SqlWriteFingerprint.ComputeEvidence(w=>
            {
                for(int table=0;table<5;table++)
                {
                    w.Write(table);w.Write(reader.FieldCount);
                    while(reader.Read())
                    {
                        counts[table]++;w.Write(true);
                        string? omit=!allRaw&&table==2?edited.GetValueOrDefault(Convert.ToInt64(reader["id"])):null;
                        for(int k=0;k<reader.FieldCount;k++)
                        {string field=reader.GetName(k);w.Write(field);bool skip=field==omit;w.Write(skip);if(!skip)SqlNativeValueWitness.WriteEvidence(w,reader,k);}
                    }
                    w.Write(false);if(table<4)SummaryPresentQtyReverseNeed(reader.NextResult(),"raw collateral packet");
                }
                SummaryPresentQtyReverseNeed(!reader.NextResult(),"no extra collateral result");
            });
            reader.Close();SummaryPresentQtyReverseNeed(counts.SequenceEqual([1,90,1248,430,2]),"exact native full owner/raw position/procurement/selected supplier counts");
            tx.Commit();return new(graph,cp.Cursor,j,digest);
        }
        Wait(Idle,"idle original page");
        SqlFinancialGraphOriginal opening;SqlEstimateIdentityOriginal nativeIdentity;
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
            opening=SqlFinancialGraphOriginal.Capture(c,tx,document,nonce,estimateCells:true);
            SummaryPresentQtyReverseNeed(opening.Identity is {ContractId:20066,ObjectId:10016,CompanyId:2,Kind:"kp",Form:"" or "kp",Locked:false,BaseContractId:null,StageOf:null,AgreementId:null}&&
                opening.Identity.ProtocolEpoch==fixture.Epoch&&!opening.Graph.HasOtherContract,"exact reviewed ordinary company owner");
            nativeIdentity=SqlEstimateIdentityOriginal.Capture(c,tx,nonce,opening.Identity,default,estimateCells:true);tx.Commit();
        }
        var initial=Native();var initialAll=Native(allRaw:true);var session=(Guid)S("_scopedSession")!;
        SummaryPresentQtyReverseNeed(initial.Journal==0&&initialAll.Journal==0&&initial.Cursor.Version==0&&SqlLinkedFinancialGraph.Same(initial.Graph,opening.Graph)&&session!=Guid.Empty&&
            History().Length==0&&History("_scopedRedo").Length==0&&S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(initial.Cursor)&&
            nativeIdentity.Rows.Count==1248&&initial.Digest=="6E5122A36F3EE975FF713A689BB6D451B4800AD3BB6357AF2992DCCD0E493A79"&&
            initialAll.Digest=="645B5B8ACC3CDD222055BC8ED8F8689BCBDBCA852CD2EB76B8E37639D507E3BE",
            "fresh J0 native graph and exact reviewed raw preimage");
        SummaryPresentQtyReverseNeed(page.FindName("SummaryModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual Summary toolbar");
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;Wait(Ready,"Summary default mounted");
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=CostTabToolbarChecks.Named<DataGrid>(panel,"SummaryGrid");
        SummaryPresentQtyReverseNeed(Equals(S("_summaryMode"),"kp")&&Equals(S("_summarySort"),"kp"),"exact native default order");
        CostTabToolbarChecks.Choose(CostTabToolbarChecks.Named<Button>(panel,"SummaryGroupButton"),"\u041e\u0434\u0438\u043d\u0430\u043a\u043e\u0432\u044b\u0435 \u0432\u043c\u0435\u0441\u0442\u0435");
        Wait(()=>Ready()&&Equals(S("_summaryMode"),"same")&&S("ScopedSummaryUnfiltered") is true,"actual complete Same projection");
        var owned=(CostSummaryData)S("_costSummaryData")!;
        EstimateView.SummaryRow[] Rows()=>grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.Kind=="pos").ToArray();
        var topOrder=owned.Rows.Select(r=>r.Id).ToArray();
        var partition=owned.Rows.GroupBy(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit)).Select(g=>g.Select(r=>r.Id).ToArray()).ToArray();
        string Sha(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        string Ids(IEnumerable<long> ids)=>string.Join(",",ids.Select(id=>id.ToString(CultureInfo.InvariantCulture)));
        SummaryPresentQtyReverseNeed(Sha(Ids(topOrder))=="BA15EB682E60F05A977D89D2AC84D51D9231334B08B171878E41FD9663A2ACAF"&&
            Sha(string.Join(";",partition.Select(Ids)))=="EB7A4367653C4AE97769ED118F4251A03DEF943D972C7E77438E0BB64CB94530",
            "exact reviewed native top/group order digests");
        bool Partition()=>Rows().Length==partition.Length&&Rows().Select((r,i)=>r.MemberIds.SequenceEqual(partition[i])&&
            r.PositionId==(r.MemberIds.Length==1?r.MemberIds[0]:0)&&r.IsMerged==(r.MemberIds.Length>1)).All(x=>x)&&
            !grid.Items.OfType<EstimateView.SummaryRow>().Any(r=>r.Kind=="system");
        var keys=owned.Rows.ToLookup(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit));
        var nativeKeys=nativeIdentity.Rows.Values.Where(r=>r.Parent is null&&r.Outside!=true).ToLookup(r=>MaterialsMerge.IdentityKey(r.Name.Value as string,r.Unit.Value as string));
        SummaryPresentQtyReverseNeed(topOrder.Length==431&&topOrder.Distinct().Count()==431&&keys.Count==169&&nativeKeys.Count==169&&Partition()&&
            keys.All(g=>nativeKeys[g.Key].Select(r=>r.Id).Order().SequenceEqual(g.Select(r=>r.Id).Order()))&&
            Rows().All(r=>keys[MaterialsMerge.IdentityKey(r.Name,r.Unit)].Select(p=>p.Id).SequenceEqual(r.MemberIds)),"exact mounted full 431 tops/169 Same keys and native partition");
        // Terminal sparse publication need not retain the opening view/amount
        // reference, but it MUST retain the actual complete view, native owner,
        // checkpoint and history. No pending editor/read, no fake undo.
        bool TerminalReady(int left,int redo)=>Idle()&&!Failed()&&S("SummarySnapshotReady") is true&&Equals(S("_visibleEstimateMode"),"summary")&&
            Equals(S("_summaryMode"),"same")&&Equals(S("_summarySort"),"kp")&&S("ScopedSummaryUnfiltered") is true&&
            M(S("_summaryProjection"),"IsPending") is false&&M(S("_summarySearchProjection"),"IsPending") is false&&S("_summaryDeferredRows") is null&&
            GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid)&&
            S("_costSummaryData") is CostSummaryData current&&current.Rows.Select(r=>r.Id).SequenceEqual(topOrder)&&Partition()&&
            S("_scopedCursor") is SqlWriteFeedCursor terminalFloor&&S("_scopedSummaryCursor") is SqlWriteFeedCursor terminalSummary&&
            terminalFloor.IsSameCompletedCheckpoint(terminalSummary)&&ReferenceEquals(terminalFloor,S("_scopedSummaryOwner"))&&ReferenceEquals(terminalFloor,S("_scopedIdentityCursor"))&&
            History().Length==left&&History("_scopedRedo").Length==redo;

        var a=Rows()[7];var b=Rows()[97];
        SummaryPresentQtyReverseNeed(topOrder[7]==SummaryPresentQtyReverseA[0]&&topOrder[17]==SummaryPresentQtyReverseA[1]&&topOrder[185]==SummaryPresentQtyReverseB&&
            a is {IsMerged:true,PositionId:0,SupplierMixed:false}&&a.MemberIds.SequenceEqual(SummaryPresentQtyReverseA)&&
            b is {IsMerged:false,SupplierMixed:false}&&b.PositionId==SummaryPresentQtyReverseB&&b.MemberIds.SequenceEqual([SummaryPresentQtyReverseB])&&
            MaterialsMerge.IdentityKey(a.Name,a.Unit)!=MaterialsMerge.IdentityKey(b.Name,b.Unit),"exact reviewed complete A group8, B singleton98");
        string KeySha(string name,string unit)
        {
            var (n,u)=MaterialsMerge.IdentityKey(name,unit);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(n.Length.ToString(CultureInfo.InvariantCulture)+":"+n+u)));
        }
        var parent=M(S("_scopedEstimateFinancial"),"Original") as SqlFinancialGraphOriginal;
        var tab=M(S("_scopedSummaryFinancial"),"Original") as SqlFinancialGraphOriginal;
        var parentRoots=M(S("_scopedEstimateFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var roots=M(S("_scopedSummaryFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var identity=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var numbers=M(S("_scopedSummaryNumbers"),"Numbers") as IReadOnlyDictionary<(long,string),SqlScopedNumericCell>;
        var suppliers=S("_scopedSummarySuppliers") as IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>;
        SummaryPresentQtyReverseNeed(parent is {EstimateCells:true}&&tab is {EstimateCells:false}&&parent.Identity==opening.Identity&&tab.Identity==opening.Identity&&
            !parent.Graph.HasOtherContract&&!tab.Graph.HasOtherContract&&parentRoots is not null&&roots is not null&&identity is not null&&identity.Owner==opening.Identity&&
            numbers is not null&&suppliers is not null&&identity.Rows.Count==1248&&SqlLinkedFinancialGraph.Same(parent.Graph,opening.Graph)&&
            S("_scopedSummaryCursor") is SqlWriteFeedCursor cursor&&cursor.IsSameCompletedCheckpoint(initial.Cursor)&&S("_scopedCursor") is SqlWriteFeedCursor parentCursor&&
            cursor.IsSameCompletedCheckpoint(parentCursor)&&ReferenceEquals(parentCursor,S("_scopedIdentityCursor")),"both actual native root publications and positive supplier witnesses");
        SqlWriteValue Raw(long id,string field)=>opening.Graph.Cells[Target(id,field)];
        var reviewed=PresentReverseReviewed.ToDictionary(r=>r.Id);var physical=owned.Rows.ToDictionary(r=>r.Id);
        SummaryPresentQtyReverseNeed(reviewed.Keys.Order().SequenceEqual(SummaryPresentQtyReverseA.Append(SummaryPresentQtyReverseB).Order()),"exact three reviewed native roles");
        // Positive procurement identity and fact/source are natively read in
        // the same completed Snapshot, not inferred from supplier caption.
        var procurement=new Dictionary<long,(long Id,long Supplier,string Source,string Name)>();
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
            using var q=new SqlCommand("""
                SELECT p.id,pr.id,pr.supplier_id,pr.source,sup.name,pr.cost_price
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.procurement pr ON pr.position_id=p.id
                JOIN dbo.suppliers sup ON sup.id=pr.supplier_id
                WHERE sy.contract_id=@doc AND p.id IN (81191,81192,71171) ORDER BY p.id;
                """,c,tx);
            q.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
            using var r=q.ExecuteReader();
            while(r.Read())
            {
                SummaryPresentQtyReverseNeed(r.IsDBNull(5)&&!r.IsDBNull(3)&&!r.IsDBNull(4),"positive procurement actual fact SQL NULL/name/source");
                SummaryPresentQtyReverseNeed(procurement.TryAdd(Convert.ToInt64(r.GetValue(0)),(Convert.ToInt64(r.GetValue(1)),Convert.ToInt64(r.GetValue(2)),r.GetString(3),r.GetString(4))),"one actual procurement per selected row");
            }
            r.Close();tx.Commit();
        }
        SummaryPresentQtyReverseNeed(procurement.Count==3,"exact positive opening procurement packet");
        foreach(var record in PresentReverseReviewed)
        {
            var id=record.Id;var raw=nativeIdentity.Rows[id];var r=physical[id];bool group=SummaryPresentQtyReverseA.Contains(id);var field=group?"price":"qty";
            var nameHex=group?"27043004410442043E0442043D044B04390420003F04400435043E0431044004300437043E0432043004420435043B044C0420004E003500350032005400340042002D0031003500300025003B00200035002C0035006B0057002C0020003300380030005600":
                "1C043E043D044204300436043D0430044F0420003E043F043E0440043004200056004F002D003900300030002D003200";
            string Hex(object? value)=>value is string text?Convert.ToHexString(Encoding.Unicode.GetBytes(text)):"";
            SummaryPresentQtyReverseNeed(procurement.TryGetValue(id,out var pr)&&pr.Id==record.Procurement&&pr.Supplier==record.Supplier&&
                pr.Source=="buy"&&Hex(pr.Name)==(group?"18041F0418042104":"1D0435043204300442043E043C04")&&
                Hex(raw.Name.Value)==nameHex&&Hex(raw.Unit.Value)=="48044204"&&
                suppliers!.TryGetValue(id,out var witness)&&witness is {IsProcurementAbsent:false,NativeInvoiceFact:null}&&
                witness.ProcurementId==record.Procurement&&witness.SupplierId==record.Supplier&&
                witness.Source==pr.Source&&witness.SupplierName==pr.Name&&witness.ObjectId==opening.Identity.ObjectId&&
                witness.SystemId==record.System&&witness.CatalogId==record.Catalog&&witness.Form==opening.Identity.Form&&
                witness.MatchesPublishedRow(r)&&raw.Name.MatchesNative(witness.PositionName)&&raw.Unit.MatchesNative(witness.Unit)&&
                raw==identity!.Rows[id]&&raw is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&raw.System==record.System&&
                raw.Catalog.MatchesNative(record.Catalog)&&raw.Manual.Value is null&&raw.Quantity.MatchesNative(record.Qty)&&raw.Formulas.Value is "{}"&&
                Area.EmptyExtra(raw.Extra.Value as string)&&Area.AutoArea(r.Name,r.Unit).Value is null&&!EstimateStatistics.IsWorkName(r.Name)&&!identity.HasChildren(id)&&
                r is {Work:false,Kids:false,Fact:false,FactPrice:null,ProcurementIdentityKnown:true,NativeComponents:{Complete:true,Count:0}}&&
                r.NativeProcurementId==record.Procurement&&r.NativeCostValues is {SupplierKnown:true} costs&&costs.SupplierId==record.Supplier&&
                r.SystemId==raw.System&&raw.Name.MatchesNative(r.Name)&&raw.Unit.MatchesNative(r.Unit)&&KeySha(r.Name,r.Unit)==record.KeySha&&
                r.Qty==Money.FromDouble(record.Qty)&&Raw(id,"price").MatchesNative(record.Sale)&&Raw(id,"purchase_price").MatchesNative(record.Plan)&&
                Raw(id,"work_cost").MatchesNative(record.WorkCost)&&Raw(id,"work_sell").MatchesNative(record.WorkSell)&&Raw(id,"work_price").MatchesNative(record.WorkPrice)&&
                roots!.Operands.TryGetValue(id,out var operand)&&parentRoots!.Operands.TryGetValue(id,out var parentOperand)&&
                SqlFinancialGraphCommand.SameFinancialRootOperands(parentOperand,operand,requireWorkPrice:false)&&
                operand.ProcurementId==record.Procurement&&operand.Fact.Value is null&&operand.Quantity?.Equals(Raw(id,"qty"))==true&&
                parent!.IndependentCompanyQuantities?.Contains(id)==false&&tab!.IndependentCompanyQuantities?.Contains(id)==false&&
                operand.Sale.Price.Equals(Raw(id,"price"))&&operand.Plan.Price.Equals(Raw(id,"purchase_price"))&&operand.Plan.Formulas.Equals(Raw(id,"formulas"))&&
                r.NativeSaleValues is {} sale&&sale.MatchesSaleBefore("qty",Raw(id,"qty"))&&sale.MatchesSaleBefore("price",Raw(id,"price"))&&
                costs.MatchesBefore("purchase_price",operand.Plan.Price)&&costs.MatchesBefore("cost_price",SqlWriteValue.From(null))&&
                roots.CanReserve(tab!,id,field)&&parentRoots.CanReserve(parent!,id,field)&&
                (!group||numbers!.TryGetValue((id,"price"),out var n)&&n.GroupMaterialPriceOnly&&n.Value.Equals(Raw(id,"price"))&&
                    n.Identity.NumericOwner==opening.Identity&&SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialOriginal(n)),
                "reviewed exact positive procurement/fact NULL and native role "+id);
        }
        SummaryPresentQtyReverseNeed(a.SupplierRaw==procurement[SummaryPresentQtyReverseA[0]].Name&&a.SupplierRaw==procurement[SummaryPresentQtyReverseA[1]].Name&&
            b.SupplierRaw==procurement[SummaryPresentQtyReverseB].Name,"exact visible supplier names, not selection by caption");
        var colA=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&c.SortMemberPath=="m_uprice");
        var colB=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&c.SortMemberPath=="qty");
        var changeA=SummaryPresentQtyReverseA.Select(id=>new SqlWriteChange(Target(id,"price"),Raw(id,"price"),SqlWriteValue.From(SummaryPresentQtyReverseSaleAfter))).ToArray();
        var changeB=new SqlWriteChange(Target(SummaryPresentQtyReverseB,"qty"),Raw(SummaryPresentQtyReverseB,"qty"),SqlWriteValue.From(2d));
        SummaryPresentQtyReverseNeed(roots!.TryProject(tab!,SummaryPresentQtyReverseB,"qty","2",null,out var ticket)&&ticket is not null&&
            ticket.Previous is null&&ticket.Change==changeB&&roots.OwnsReservation(tab!,ticket,null)&&
            ticket.Before.ProcurementId==reviewed[SummaryPresentQtyReverseB].Procurement&&ticket.Before.Fact.Value is null&&
            ticket.Before.Plan.Formulas.Equals(ticket.After.Plan.Formulas),"pure sealed native singleton qty eligibility, not actual UI admission");
        decimal? Amount(string text)
        {
            if(text=="")return 0m;
            return decimal.TryParse(text.Replace(" ","").Replace(" ","").Replace(" ","").Replace(',','.'),NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var amount)?amount:null;
        }
        (decimal MC,decimal MS,decimal WC,decimal WS)? DisplayMoney(EstimateView.SummaryRow row)
        {
            var shown=row.ShownMoney.Value;
            return Amount(shown.MCostText) is {} mc&&Amount(shown.MSellText) is {} ms&&Amount(shown.WCostText) is {} wc&&Amount(shown.WSellText) is {} ws?(mc,ms,wc,ws):null;
        }
        string Quad((decimal MC,decimal MS,decimal WC,decimal WS)? q)=>q is {} v?FormattableString.Invariant($"({v.MC:F2},{v.MS:F2},{v.WC:F2},{v.WS:F2})"):"unreadable";
        (decimal MC,decimal MS,decimal WC,decimal WS) Sum(IEnumerable<CostSummaryRow> rows)=>(rows.Sum(r=>r.MCost),rows.Sum(r=>r.MSell),rows.Sum(r=>r.WCost),rows.Sum(r=>r.WSell));
        var oldA=Sum(SummaryPresentQtyReverseA.Select(id=>physical[id]));var oldB=Sum([physical[SummaryPresentQtyReverseB]]);
        var postA=SqlServerCostSummary.PreparedMoneyRows(owned,SummaryPresentQtyReverseA,changeA);
        var postB=SqlServerCostSummary.PreparedMoneyRows(owned,[SummaryPresentQtyReverseB],[changeB]);
        SummaryPresentQtyReverseNeed(postA.Count==2&&postB.Count==1,"canonical independent quantity/group prices");
        var newA=Sum(postA.Values);var newB=Sum(postB.Values);
        // Independently known literal integer quantities and exact rates:
        // A 2*1*(18191-18180)=22; B +1 native client 5496, plan 3297.60.
        SummaryPresentQtyReverseNeed(oldA==(20896m,36360m,7200m,0m)&&newA==(20896m,36382m,7200m,0m)&&
            oldB==(3297.6m,5496m,0m,0m)&&newB==(6595.2m,10992m,0m,0m),"exact native monetary operands and independent expected arithmetic");
        EstimateView.SummaryRow Footer()=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow);
        var footer=DisplayMoney(Footer());SummaryPresentQtyReverseNeed(footer is not null,"mounted native footer");
        bool ExactMoney(int accepted,bool report=false)
        {
            if(!Partition())return false;
            var rows=Rows();var shownA=DisplayMoney(rows[7]);var shownB=DisplayMoney(rows[97]);var shownFooter=DisplayMoney(Footer());
            var expectedA=accepted>=2?newA:oldA;var expectedB=accepted>=1?newB:oldB;
            var total=footer!.Value;var expectedFooter=(total.MC+(accepted>=1?3297.6m:0m),
                total.MS+(accepted>=2?22m:0m)+(accepted>=1?5496m:0m),total.WC,total.WS);
            if(report)Console.WriteLine($"SUMMARY_SAME_PRESENT_QTY_REVERSE_MONEY A={shownA==expectedA} expected={Quad(expectedA)} actual={Quad(shownA)} B={shownB==expectedB} expected={Quad(expectedB)} actual={Quad(shownB)} footer={shownFooter==expectedFooter} expected={Quad(expectedFooter)} actual={Quad(shownFooter)}");
            return shownA==expectedA&&shownB==expectedB&&shownFooter==expectedFooter;
        }
        SummaryPresentQtyReverseNeed(ExactMoney(0),"reviewed original mounted money");
        var pre=Native(allRaw:true);SummaryPresentQtyReverseNeed(pre.Journal==0&&pre.Digest==initialAll.Digest&&SqlLinkedFinancialGraph.Same(pre.Graph,initial.Graph),"actual grouping no native write");
        Console.WriteLine($"SUMMARY_SAME_PRESENT_QTY_REVERSE_OPENING J0 cells={initial.Graph.Cells.Count} raw_all_sha={initialAll.Digest} collateral_sha={initial.Digest} group=2 positive_proc=3 fact_null=3");
        var first=new Sample(new Slot(1,"qty",SummaryPresentQtyReverseB,true)){Input="2"};
        var second=new Sample(new Slot(2,"price",SummaryPresentQtyReverseA[0],true)){Input="18191"};
        object? firstBurst=null;SqlFinancialGraphCommand.FinancialRootSeries.Reservation? firstTicket=null;
        SqlWritePreparedCommand? firstWriter=null;
        object[] Slots()=>M(M(S("_scopedCellBurst"),"GroupLane"),"Reservations") is System.Collections.IEnumerable slots?slots.Cast<object>().ToArray():[];
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation[] ScalarSlots()=>
            M(S("_scopedCellBurst"),"FinancialReservations") is IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> scalar?
                scalar.ToArray():[];
        object[] Accepted()=>M(S("_scopedCellBurst"),"Accepted") is System.Collections.IEnumerable accepted?accepted.Cast<object>().ToArray():[];
        int ReservationCount()=>M(S("_scopedCellBurst"),"GroupLane") is null?ScalarSlots().Length:Slots().Length;
        bool ExactQuantity(SqlFinancialGraphCommand.FinancialRootSeries.Reservation t)=>
            t.Position==SummaryPresentQtyReverseB&&t.Field=="qty"&&t.Previous is null&&t.Change==changeB&&
            t.Before.ProcurementId==reviewed[SummaryPresentQtyReverseB].Procurement&&t.After.ProcurementId==t.Before.ProcurementId&&
            t.Before.Fact.Value is null&&t.After.Fact.Value is null&&t.Before.Plan.Formulas.Equals(t.After.Plan.Formulas)&&roots!.OwnsReservation(tab!,t,null);
        bool ExactPrefix(int count)
        {
            if(count==0)return ReservationCount()==0&&S("_scopedCellBurst") is null;
            var burst=S("_scopedCellBurst");
            if(burst is null||firstBurst is not null&&!ReferenceEquals(burst,firstBurst))return false;
            if(count==1)return M(burst,"GroupLane") is null&&ReferenceEquals(M(burst,"FinancialRootBasis"),S("_scopedSummaryFinancial"))&&
                ScalarSlots() is [var scalar]&&ExactQuantity(scalar)&&(firstTicket is null||ReferenceEquals(scalar,firstTicket));
            if(count!=2||M(burst,"GroupLane") is not {} lane||!ReferenceEquals(M(lane,"CompanyBasis"),S("_scopedSummaryFinancial"))||
                !ReferenceEquals(M(lane,"RetainedSameSuppliers"),suppliers)||Slots() is not [var prior,var grouped]||
                M(prior,"MemberIds") is not long[] bid||!bid.SequenceEqual([SummaryPresentQtyReverseB])||M(prior,"Key") is not null||
                !Equals(M(prior,"Field"),"qty")||M(prior,"FinancialReservation") is not SqlFinancialGraphCommand.FinancialRootSeries.Reservation retained||
                !ExactQuantity(retained)||!ReferenceEquals(retained,firstTicket)||!ReferenceEquals(M(prior,"Prepared"),firstWriter)||
                M(grouped,"MemberIds") is not long[] ids||!ids.SequenceEqual(SummaryPresentQtyReverseA)||
                !Equals(M(grouped,"Field"),"price")||M(M(grouped,"Key"),"Mode") is not SqlCostGroupMode.Same||M(grouped,"FinancialReservation") is not null)return false;
            return true;
        }
        void CaptureFirst()
        {
            SummaryPresentQtyReverseNeed(ExactPrefix(1),"first actual independent typed scalar");
            firstBurst=S("_scopedCellBurst");firstTicket=ScalarSlots().Single();
        }
        bool ActualFirstWriter()
        {
            if(firstTicket is null||Accepted() is not [var entry]||M(entry,"Command") is not SqlWritePreparedCommand scalar||
                scalar.Adapter is not SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} writer||
                !roots!.OwnsCommand(writer,tab!,SummaryPresentQtyReverseB,"qty",firstTicket)||
                scalar.Intent.Changes.Count!=2||!scalar.Intent.Changes.Contains(changeB)||
                scalar.Intent.Changes.Count(c=>c.Target==Target(SummaryPresentQtyReverseB,"formulas")&&
                    c.Expected.Equals(Raw(SummaryPresentQtyReverseB,"formulas"))&&c.Desired.Equals(c.Expected))!=1)return false;
            if(firstWriter is not null&&!ReferenceEquals(firstWriter,scalar))return false;
            firstWriter=scalar;return true;
        }
        bool ActualPreparedPair()
        {
            return ExactPrefix(2)&&Accepted() is [var firstEntry,var secondEntry]&&ReferenceEquals(M(firstEntry,"Command"),firstWriter)&&
                Slots() is [_,var slot]&&M(slot,"Prepared") is SqlWritePreparedCommand aw&&ReferenceEquals(M(secondEntry,"Command"),aw)&&
                M(slot,"FullMembership") is long[] full&&full.SequenceEqual(SummaryPresentQtyReverseA)&&
                aw.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true} writer&&writer.MatchesOwnedGroupComposition(SummaryPresentQtyReverseA)&&
                aw.Intent.Changes.Count==4&&aw.Intent.Changes.Where(c=>c.Target.Field=="price").OrderBy(c=>c.Target.Id).SequenceEqual(changeA.OrderBy(c=>c.Target.Id))&&
                aw.Intent.Changes.Where(c=>c.Target.Field=="formula_price").All(c=>c.Expected.Value is null&&c.Desired.Value is null);
        }
        (bool Ready,bool InitiallyVisible,double Ms,double ScrollMs,double LayoutMs,double DispatchMs,int Requests) Locate(EstimateView.SummaryRow row,DataGridColumn col)
        {
            var timer=Stopwatch.StartNew();var items=grid.ItemsSource;
            bool Own()=>ReferenceEquals(items,grid.ItemsSource)&&grid.Items.Contains(row)&&col.Visibility==Visibility.Visible;
            bool initialVisible=Own()&&ScopedEnterHarness.VisibleCell(grid,row,col) is not null;
            if(initialVisible)return (true,true,timer.Elapsed.TotalMilliseconds,0,0,0,0);
            double scroll=0,layout=0,dispatch=0;int attempts=0;
            for(int i=0;i<3&&timer.ElapsedMilliseconds<=250&&Own()&&!Failed();i++)
            {
                attempts++;long begun=Stopwatch.GetTimestamp();
                if(i>0&&grid.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow actual&&ReferenceEquals(actual.Item,row))actual.BringIntoView();
                grid.ScrollIntoView(row,col);scroll+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                begun=Stopwatch.GetTimestamp();grid.UpdateLayout();layout+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                if(Own()&&ScopedEnterHarness.VisibleCell(grid,row,col) is not null)return (true,false,timer.Elapsed.TotalMilliseconds,scroll,layout,dispatch,attempts);
                if(i==2||timer.ElapsedMilliseconds>250)break;
                begun=Stopwatch.GetTimestamp();var frame=new DispatcherFrame();var tick=new DispatcherTimer(DispatcherPriority.Input,grid.Dispatcher){Interval=TimeSpan.FromMilliseconds(16)};
                tick.Tick+=(_,_)=>{tick.Stop();frame.Continue=false;};tick.Start();try{Dispatcher.PushFrame(frame);}finally{tick.Stop();}
                dispatch+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                if(Own()&&ScopedEnterHarness.VisibleCell(grid,row,col) is not null)return (true,false,timer.Elapsed.TotalMilliseconds,scroll,layout,dispatch,attempts);
            }
            return (false,false,timer.Elapsed.TotalMilliseconds,scroll,layout,dispatch,attempts);
        }
        if(!Locate(b,colB).Ready){Console.WriteLine("SUMMARY_SAME_PRESENT_QTY_REVERSE_NOT_EXERCISED idle B viewport absent J0");return 3;}
        var idleCell=ScopedEnterHarness.VisibleCell(grid,b,colB);
        SummaryPresentQtyReverseNeed(idleCell is not null,"exact idle B actual viewport");
        using(var marker=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {JsonSerializer.Serialize(marker,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,Document=document,Session=session,Group=SummaryPresentQtyReverseA,Singleton=SummaryPresentQtyReverseB});marker.Flush(true);}
        var idleItems=grid.ItemsSource;GridEditingChecks.Click(idleCell!,1);
        bool IdleCellCurrent()=>ReferenceEquals(grid.ItemsSource,idleItems)&&ReferenceEquals(grid.CurrentCell.Item,b)&&ReferenceEquals(grid.CurrentCell.Column,colB)&&ReferenceEquals(idleCell!.DataContext,b);
        SummaryPresentQtyReverseNeed(IdleCellCurrent()&&idleCell!.IsKeyboardFocusWithin&&!idleCell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null,"idle B actual focused cell");
        DataGridBeginningEditEventArgs? begunIdle=null;
        void ObserveIdle(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,b)&&ReferenceEquals(e.Column,colB))begunIdle=e;}
        grid.BeginningEdit+=ObserveIdle;TextCompositionEventArgs typed;
        try{typed=GridEditingChecks.TypeAtCell(idleCell,"2");}finally{grid.BeginningEdit-=ObserveIdle;}
        var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
        bool idleAdmitted=begunIdle is {Cancel:false}&&typed.Handled&&editor is {Text:"2",IsKeyboardFocusWithin:true,IsReadOnly:false}&&IdleCellCurrent();
        bool idleDenied=begunIdle is {Cancel:true}&&editor is null&&!idleCell.IsEditing&&IdleCellCurrent();
        if(idleAdmitted)
        {
            var visual=PresentationSource.FromVisual(editor!)??throw new InvalidOperationException("idle editor not mounted");
            var escape=new KeyEventArgs(Keyboard.PrimaryDevice,visual,Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
            editor!.RaiseEvent(escape);if(!escape.Handled){escape.RoutedEvent=Keyboard.KeyDownEvent;editor.RaiseEvent(escape);}
        }
        var idleNative=Native(allRaw:true);
        if(!idleAdmitted&&!idleDenied&&IdleCellCurrent()&&!idleCell.IsEditing&&editor is null&&!Failed()&&
            ExactPrefix(0)&&History().Length==0&&idleNative.Journal==0&&idleNative.Digest==initialAll.Digest&&SqlLinkedFinancialGraph.Same(idleNative.Graph,initial.Graph))
        {Console.WriteLine("SUMMARY_SAME_PRESENT_QTY_REVERSE_NOT_EXERCISED idle B no exact BeginningEdit outcome J0");return 3;}
        SummaryPresentQtyReverseNeed((idleAdmitted||idleDenied)&&!idleCell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null&&
            MatchesText("qty",Displayed(b,"qty"),"1")&&!Failed()&&ExactPrefix(0)&&History().Length==0&&idleNative.Journal==0&&
            idleNative.Digest==initialAll.Digest&&SqlLinkedFinancialGraph.Same(idleNative.Graph,initial.Graph),"idle B actual first-symbol outcome and Escape/J0");
        Console.WriteLine($"SUMMARY_SAME_PRESENT_QTY_REVERSE_IDLE mounted=True begin_seen={begunIdle is not null} canceled={begunIdle?.Cancel} admitted={idleAdmitted} returned_to_original=True J=0");
        bool firstCommitted=false,secondCommitted=false,blocked=false,preAckMoney=false,secondLocated=false;
        int accepted=0;long firstReturned=0,firstEnter=0,secondStarted=0,secondReady=0,release=0;double explicitFence=0;
        if(!idleAdmitted){Console.WriteLine("SUMMARY_SAME_PRESENT_QTY_REVERSE_NOT_EXERCISED idle B denied J0");return 3;}
        var navB=Locate(b,colB);if(!navB.Ready){Console.WriteLine("SUMMARY_SAME_PRESENT_QTY_REVERSE_NOT_EXERCISED B viewport absent J0");return 3;}
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
                using var hold=new SqlCommand("""
                    SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)
                    JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.id=@id AND p.system_id=@sys AND sy.contract_id=@doc
                    AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
                    AND EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id AND pr.id=@pr
                        AND pr.supplier_id=@supplier AND pr.cost_price IS NULL);
                    """,c,tx){CommandTimeout=3};
                hold.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
                var sys=hold.Parameters.Add("@sys",SqlDbType.BigInt);var idParam=hold.Parameters.Add("@id",SqlDbType.BigInt);
                var proc=hold.Parameters.Add("@pr",SqlDbType.BigInt);var supplier=hold.Parameters.Add("@supplier",SqlDbType.BigInt);
                var holdRole=reviewed[SummaryPresentQtyReverseB];
                idParam.Value=holdRole.Id;sys.Value=holdRole.System;proc.Value=holdRole.Procurement;supplier.Value=holdRole.Supplier;
                SummaryPresentQtyReverseNeed(Convert.ToInt64(hold.ExecuteScalar())==holdRole.Id,"exact B actual positive procurement native row lock");
                firstCommitted=Gesture(grid,b,colB,first,editorReady:()=>{},requireVisible:true,enterStarting:()=>firstEnter=Stopwatch.GetTimestamp());firstReturned=Stopwatch.GetTimestamp();
                if(!firstCommitted&&ExactPrefix(0))
                {
                    var untouched=Native(allRaw:true);
                    SummaryPresentQtyReverseNeed(!Failed()&&Idle()&&S("_scopedWritePending") is false&&History().Length==0&&untouched.Digest==initialAll.Digest&&untouched.Journal==0,"first unadmitted before any write");
                    Console.WriteLine($"SUMMARY_SAME_PRESENT_QTY_REVERSE_NOT_EXERCISED first_reason={first.Reason} idle_B_denied={idleDenied} J=0");return 3;
                }
                SummaryPresentQtyReverseNeed(firstCommitted&&ExactPrefix(1)&&History().Length==0,"actual first independent B qty reservation");CaptureFirst();
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",c,tx){CommandTimeout=2};
                var fence=Stopwatch.StartNew();Program.PumpUntil(()=>Failed()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||fence.ElapsedMilliseconds>5000,"real B native SQL held");
                explicitFence=fence.Elapsed.TotalMilliseconds;
                SummaryPresentQtyReverseNeed(blocked&&!Failed()&&ExactPrefix(1)&&History().Length==0&&ActualFirstWriter(),"actual held prior typed B exact native writer");
                secondStarted=Stopwatch.GetTimestamp();var navA=Locate(a,colA);secondLocated=navA.Ready;
                if(secondLocated)secondCommitted=Gesture(grid,a,colA,second,editorReady:()=>secondReady=Stopwatch.GetTimestamp(),requireVisible:true);
                accepted=ReservationCount();
                SummaryPresentQtyReverseNeed(accepted is 1 or 2&&ExactPrefix(accepted)&&(secondCommitted==(accepted==2))&&History().Length==0,"exact known entered prefix");
                var paint=Stopwatch.StartNew();
                Program.PumpUntil(()=>Failed()||((preAckMoney=ExactMoney(accepted))&&(accepted!=2||ActualPreparedPair()))||paint.ElapsedMilliseconds>2500,
                    "actual held reverse typed and group money/real prepared pair");
                preAckMoney&=ExactMoney(accepted,report:true);
                Console.WriteLine($"SUMMARY_SAME_PRESENT_QTY_REVERSE_HELD_MONEY exact={preAckMoney} elapsed_ms={paint.Elapsed.TotalMilliseconds:F2} second_locator={secondLocated} nav_ms={navA.Ms:F2} scroll_ms={navA.ScrollMs:F2} layout_ms={navA.LayoutMs:F2} dispatch_ms={navA.DispatchMs:F2} requests={navA.Requests}");
                if(accepted==2){SummaryPresentQtyReverseNeed(ActualPreparedPair(),"exact original scalar ticket/writer retained and actual complete group prepared before native ACK");
                    Console.WriteLine("SUMMARY_SAME_PRESENT_QTY_REVERSE_PROMOTION same_burst=True retained_ticket=True retained_writer=True exact_group_writer=True supplier_witness=True");}
                var preAck=Native(allRaw:true);
                SummaryPresentQtyReverseNeed(ExactPrefix(accepted)&&History().Length==0&&Convert.ToInt32(inspect.ExecuteScalar())>0&&
                    preAck.Journal==0&&SqlLinkedFinancialGraph.Same(preAck.Graph,initial.Graph)&&preAck.Digest==initialAll.Digest&&!Failed(),"exact held native J0 and known reservation prefix");
            }
            finally{release=Stopwatch.GetTimestamp();tx.Rollback();}
        }
        double Ms(long a0,long a1)=>a0>0&&a1>=a0?Stopwatch.GetElapsedTime(a0,a1).TotalMilliseconds:double.NaN;
        foreach(var sample in new[]{first,second})Console.WriteLine($"SUMMARY_SAME_PRESENT_QTY_REVERSE_PHASE index={sample.Slot.Index} field={sample.Slot.Field} reason={sample.Reason} ready={sample.Ready} committed={sample.Committed} click_ms={sample.ClickMs:F2} first_symbol_ms={sample.FirstSymbolMs:F2} enter_ms={sample.EnterMs:F2}");
        Console.WriteLine($"SUMMARY_SAME_PRESENT_QTY_REVERSE_PREACK actual_sql_wait={blocked} accepted={accepted} J=0 explicit_fence_ms={explicitFence:F2} second_editor_gesture_with_scroll_ms={Ms(secondStarted,secondReady):F2} first_enter_to_second_with_fence_ms={Ms(firstEnter,secondReady):F2}");
        Wait(()=>TerminalReady(accepted,0),"exact admitted forward prefix");long settled=Stopwatch.GetTimestamp();
        SqlLinkedFinancialGraph.Snapshot Expected(int count)
        {
            var graph=initial.Graph;
            if(count>=1)graph=graph.ProjectCell(changeB);
            if(count>=2)foreach(var change in changeA)graph=graph.ProjectCell(change);
            return graph;
        }
        var seen=new HashSet<Guid>();
        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) h,int i,bool inverse)
        {
            var intent=h.Command.Intent;var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,h.Result);
            bool group=i==1;SqlWriteChange[] changes=group?changeA:[changeB];
            var expected=changes.OrderBy(c=>c.Target.Id).SelectMany(change=>
            {
                var id=change.Target.Id;var map=Raw(id,"formulas");var formula=group?SqlFormulaKeyEvidence.Read(map,"price"):map;
                return new[]{new SqlWriteAppliedChange(Target(id,group?"formula_price":"formulas"),formula,formula),
                    new SqlWriteAppliedChange(change.Target,inverse?change.Desired:change.Expected,inverse?change.Expected:change.Desired)};
            }).ToArray();
            SummaryPresentQtyReverseNeed(seen.Add(intent.OperationId)&&!h.Result.AlreadyRecorded&&receipt.GeneratedIdentity is null&&(intent.AtomicGroupId is not null)==group&&
                (group?h.Command.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true} writer&&writer.MatchesOwnedGroupComposition(SummaryPresentQtyReverseA):
                    h.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true})&&receipt.Changes.SequenceEqual(expected),"actual exact own operation receipt");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,intent,h.Result);tx.Commit();
        }
        bool MountedPositiveSuppliers()
        {
            if(S("_costSummaryData") is not CostSummaryData current||S("_scopedSummarySuppliers") is not IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> now)return false;
            var byId=current.Rows.ToDictionary(r=>r.Id);return PresentReverseReviewed.All(role=>byId.TryGetValue(role.Id,out var row)&&now.TryGetValue(role.Id,out var witness)&&
                witness.MatchesPublishedRow(row)&&witness.ProcurementId==role.Procurement&&witness.SupplierId==role.Supplier&&
                witness.Source==procurement[role.Id].Source&&witness.SupplierName==procurement[role.Id].Name&&witness.NativeInvoiceFact is null);
        }
        bool allMountedExact=true;
        void Readback(int left,int journal)
        {
            var native=Native();var ui=Rows();
            SummaryPresentQtyReverseNeed(native.Journal==journal&&native.Digest==initial.Digest&&SqlLinkedFinancialGraph.Same(Expected(left),native.Graph)&&
                S("_scopedCursor") is SqlWriteFeedCursor shown&&shown.IsSameCompletedCheckpoint(native.Cursor)&&Partition(),
                "full graph/collateral and exact completed mounted owner");
            bool mounted=MountedPositiveSuppliers()&&MatchesText("price",Displayed(ui[7],"price"),left>=2?"18191":"18180")&&
                MatchesText("qty",Displayed(ui[97],"qty"),left>=1?"2":"1")&&ExactMoney(left);
            allMountedExact&=mounted;
            if(!mounted)ExactMoney(left,report:true);
            // Exact native receipt + full native graph permits the known own
            // toolbar Undo even if the display was wrong. Never claim PASS then.
            Console.WriteLine($"SUMMARY_SAME_PRESENT_QTY_REVERSE_NATIVE remaining={left} J={journal} cells={native.Graph.Cells.Count} collateral=True mounted_exact={mounted} positive_proc=3 fact_null=3");
        }
        var forward=History();for(int i=0;i<accepted;i++)VerifyReceipt(forward[i],i,false);Readback(accepted,accepted);
        for(int i=accepted-1;i>=0;i--)
        {
            SummaryPresentQtyReverseNeed(!Failed()&&GridEditInteraction.EditingCellContent(grid) is null&&page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"actual own undo available");
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            int left=i;Wait(()=>TerminalReady(left,accepted-left),"actual own toolbar Undo");
            VerifyReceipt(History("_scopedRedo")[^1],i,true);Readback(i,2*accepted-i);
        }
        var restored=Native(allRaw:true);SummaryPresentQtyReverseNeed(restored.Journal==2*accepted&&restored.Digest==initialAll.Digest&&SqlLinkedFinancialGraph.Same(restored.Graph,initial.Graph),"actual exact raw and financial restoration");
        string result=idleAdmitted&&firstCommitted&&secondCommitted&&accepted==2&&preAckMoney&&allMountedExact?"PASS":
            idleDenied||accepted==1&&secondLocated&&second.Reason=="native_begin_canceled"?"RED_NATIVE_ADMISSION":"RED_OR_NOT_EXERCISED";
        Console.WriteLine($"{result} SUMMARY_SAME_PRESENT_QTY_REVERSE idle_B_admitted={idleAdmitted} idle_B_denied={idleDenied} first={firstCommitted} second_locator={secondLocated} second={secondCommitted} accepted={accepted} J={restored.Journal} own_undo={accepted} full_raw_restored=True all_mounted_exact={allMountedExact} preack_money={preAckMoney} settle_after_release_ms={Ms(release,settled):F2} second_reason={second.Reason}");
        return result=="PASS"?0:1;
    }
}