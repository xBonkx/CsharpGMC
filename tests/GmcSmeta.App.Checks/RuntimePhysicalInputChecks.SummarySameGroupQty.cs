using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real company Summary Same merged price and distinct true singleton quantity, both orders on separate exact copies.
// This diagnostic proves idle B separately, then the actual first SQL writer is
// held. It undoes only positively known exact receipts of this one-shot copy.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string SummarySameGroupQtyFlag="GMC_INPUT_SUMMARY_SAME_GROUP_QTY";
    internal const string SummarySameGroupQtyManifest="GMC_INPUT_SUMMARY_SAME_GROUP_QTY_MANIFEST";
    private const string SummarySameGroupQtyDb="GmcSmetaPilot_Test_Dot_SummarySameGroupQty_20261229B";
    private const string SummarySameGroupQtyReverseDb="GmcSmetaPilot_Test_Dot_SummarySameGroupQty_20261229C";
    // The independent native scan and original restore pinned this exact C fixture.
    private const string SummarySameGroupQtyReverseGuid="b9598341-2208-4b4b-a86f-63f5b39de7cd";
    private const string SummarySameGroupQtyReverseDeployment="21a80f1bf3db444c9f9336520524d3ba";
    private const string SummarySameGroupQtyReverseEpoch="39e7ff13-7735-4dcc-9dbe-29c5af9474cb";
    private const int SummarySameGroupQtyDoc=20070;
    private static readonly long[] SummarySameQtyTopOrder=[58651,68652,68651,58655,58652,58653,58656,71183,58658,58657,71184,58659,68661];
    private static readonly long[][] SummarySameQtyPartition=[[58651],[68652],[68651],[58655],[58652],[58653],[58656],[71183],[58658,58659],[58657],[71184],[68661]];
    private static readonly long[] SummarySameQtyA=[58658,58659];
    private const long SummarySameQtyB=58657;
    private sealed record SummarySameQtyFixture(string Database,string DataSource,Guid DatabaseGuid,string Deployment,Guid Epoch,bool Reverse)
    {
        internal string Marker=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225","summary-same-group-qty-"+DatabaseGuid.ToString("N")+".consumed");
    }
    private sealed record SummarySameQtyNative(SqlLinkedFinancialGraph.Snapshot Graph,SqlWriteFeedCursor Cursor,long Journal,string Digest);
    private static void SummarySameQtyNeed(bool ok,string why)
    {if(!ok)throw new InvalidOperationException("SUMMARY_SAME_GROUP_QTY "+why+"; no replay");}
    private static SummarySameQtyFixture SummarySameQtyTarget(string connection,int document)
    {
        string E(string name)=>Environment.GetEnvironmentVariable(name)??"";
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225");
        var cs=new SqlConnectionStringBuilder(connection);
        bool reverse=cs.InitialCatalog==SummarySameGroupQtyReverseDb;
        SummarySameQtyNeed(reverse||cs.InitialCatalog==SummarySameGroupQtyDb,"exact forward B or reverse C database only");
        var path=Path.Combine(root,reverse?"summarySameGroupQty20261229C-reviewed-manifest.json":"summarySameGroupQty20261229B-reviewed-manifest.json");
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){SummarySameGroupQtyFlag,SummarySameGroupQtyManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES"};
        SummarySameQtyNeed(E(SummarySameGroupQtyFlag)=="1"&&E("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&E("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            E("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&document==SummarySameGroupQtyDoc&&E("GMC_COST_DOCUMENT")=="20070"&&
            Path.IsPathFullyQualified(E(SummarySameGroupQtyManifest))&&string.Equals(Path.GetFullPath(E(SummarySameGroupQtyManifest)),path,StringComparison.OrdinalIgnoreCase)&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&E(k)!=""),
            "only exact isolated native diagnostic selector and fixed manifest are valid");
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));string Pin(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var f=new SummarySameQtyFixture(Pin("Database"),Pin("DataSource"),Guid.Parse(Pin("DatabaseGuid")),Pin("Deployment"),Guid.Parse(Pin("Epoch")),reverse);
        SummarySameQtyNeed(f.Database==(reverse?SummarySameGroupQtyReverseDb:SummarySameGroupQtyDb)&&f.Database==cs.InitialCatalog&&f.DataSource=="localhost"&&f.DataSource==cs.DataSource&&
            f.DatabaseGuid!=Guid.Empty&&f.DatabaseGuid==Guid.Parse(reverse?SummarySameGroupQtyReverseGuid:"93d00880-6920-4d39-abbc-6689c46b521c")&&f.DatabaseGuid==Guid.Parse(E("GMC_INPUT_DATABASE_GUID"))&&
            f.Epoch!=Guid.Empty&&f.Epoch==Guid.Parse(reverse?SummarySameGroupQtyReverseEpoch:"1fd14eff-8226-49eb-99ef-24887c630de4")&&f.Epoch==Guid.Parse(E("GMC_COST_EPOCH"))&&
            f.Deployment.Length==32&&f.Deployment==(reverse?SummarySameGroupQtyReverseDeployment:"088fa340a5d54a2ba317a506ee982afc")&&f.Deployment==E("GMC_COST_DEPLOYMENT")&&!File.Exists(f.Marker),"exact unused dedicated manifest");
        return f;
    }
    // The dispatcher requires this before opening a native connection or mounting a page.
    internal static void RequireSummarySameGroupQtyTarget(string connection,int document)=>_ = SummarySameQtyTarget(connection,document);

    internal static int RunSummarySameGroupQty(EstimateView page,string connection,string nonce,int document)
    {
        var fixture=SummarySameQtyTarget(connection,document);
        SummarySameQtyNeed(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active&&StartupTrace.LiveInputEnabled,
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
            if(Failed()||!done())Console.WriteLine("SUMMARY_SAME_GROUP_QTY_WAIT_FAILURE "+operation.Replace(' ','_')+" "+ReadyBits());
            SummarySameQtyNeed(!Failed()&&done(),operation+" settled owner is not proved");
        }
        SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
        var edited=SummarySameQtyA.ToDictionary(id=>id,_=>"price");edited.Add(SummarySameQtyB,"qty");
        SummarySameQtyNative Native(bool allRaw=false)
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
            SummarySameQtyNeed(check.ExecuteScalar() is true,"actual SQL pin");
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,tx,default);
            SummarySameQtyNeed(!cp.Cursor.IsPartial&&!cp.HistoryLost&&cp.Cursor.ProtocolEpoch==fixture.Epoch,"native owned checkpoint");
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
                    w.Write(false);if(table<3)SummarySameQtyNeed(reader.NextResult(),"raw collateral packet");
                }
                SummarySameQtyNeed(!reader.NextResult(),"no extra collateral result");
            });
            reader.Close();SummarySameQtyNeed(counts.SequenceEqual([1,1,13,0]),"exact native owner/raw row counts and zero procurement");
            tx.Commit();return new(graph,cp.Cursor,j,digest);
        }
        Wait(Idle,"idle original page");
        SqlFinancialGraphOriginal opening;SqlEstimateIdentityOriginal nativeIdentity;
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
            opening=SqlFinancialGraphOriginal.Capture(c,tx,document,nonce,estimateCells:true);
            SummarySameQtyNeed(opening.Identity is {ContractId:20070,ObjectId:10020,CompanyId:2,Kind:"kp",Form:"",Locked:false,BaseContractId:null,StageOf:null,AgreementId:null}&&
                opening.Identity.ProtocolEpoch==fixture.Epoch&&!opening.Graph.HasOtherContract,"exact reviewed ordinary company owner");
            nativeIdentity=SqlEstimateIdentityOriginal.Capture(c,tx,nonce,opening.Identity,default,estimateCells:true);tx.Commit();
        }
        var initial=Native();var initialAll=Native(allRaw:true);var session=(Guid)S("_scopedSession")!;
        SummarySameQtyNeed(initial.Journal==0&&initialAll.Journal==0&&initial.Cursor.Version==0&&SqlLinkedFinancialGraph.Same(initial.Graph,opening.Graph)&&session!=Guid.Empty&&
            History().Length==0&&History("_scopedRedo").Length==0&&S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(initial.Cursor)&&
            nativeIdentity.Rows.Count==13&&nativeIdentity.Rows.Keys.Order().SequenceEqual(SummarySameQtyTopOrder.Order()),"fresh J0 native graph and owner");
        SummarySameQtyNeed(page.FindName("SummaryModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual Summary toolbar");
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;Wait(Ready,"Summary default mounted");
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=CostTabToolbarChecks.Named<DataGrid>(panel,"SummaryGrid");
        SummarySameQtyNeed(Equals(S("_summaryMode"),"kp")&&Equals(S("_summarySort"),"kp"),"exact native default order");
        CostTabToolbarChecks.Choose(CostTabToolbarChecks.Named<Button>(panel,"SummaryGroupButton"),"\u041e\u0434\u0438\u043d\u0430\u043a\u043e\u0432\u044b\u0435 \u0432\u043c\u0435\u0441\u0442\u0435");
        Wait(()=>Ready()&&Equals(S("_summaryMode"),"same")&&S("ScopedSummaryUnfiltered") is true,"actual complete Same projection");
        var owned=(CostSummaryData)S("_costSummaryData")!;
        EstimateView.SummaryRow[] Rows()=>grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.Kind=="pos").ToArray();
        bool Partition()=>Rows().Length==SummarySameQtyPartition.Length&&Rows().Select((r,i)=>r.MemberIds.SequenceEqual(SummarySameQtyPartition[i])&&
            r.PositionId==(r.MemberIds.Length==1?r.MemberIds[0]:0)&&r.IsMerged==(r.MemberIds.Length>1)).All(x=>x)&&
            !grid.Items.OfType<EstimateView.SummaryRow>().Any(r=>r.Kind=="system");
        var keys=owned.Rows.ToLookup(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit));
        var nativeKeys=nativeIdentity.Rows.Values.Where(r=>r.Parent is null&&r.Outside!=true).ToLookup(r=>MaterialsMerge.IdentityKey(r.Name.Value as string,r.Unit.Value as string));
        SummarySameQtyNeed(owned.Rows.Select(r=>r.Id).SequenceEqual(SummarySameQtyTopOrder)&&keys.Count==12&&nativeKeys.Count==12&&Partition()&&
            keys.All(g=>nativeKeys[g.Key].Select(r=>r.Id).Order().SequenceEqual(g.Select(r=>r.Id).Order()))&&
            Rows().All(r=>keys[MaterialsMerge.IdentityKey(r.Name,r.Unit)].Select(p=>p.Id).SequenceEqual(r.MemberIds)),"exact mounted full 13 tops/12 Same keys/one merged selector");
        // Terminal sparse publication need not retain the opening view/amount
        // reference, but it MUST retain the actual complete view, native owner,
        // checkpoint and history. No pending editor/read, no fake undo.
        bool TerminalReady(int left,int redo)=>Idle()&&!Failed()&&S("SummarySnapshotReady") is true&&Equals(S("_visibleEstimateMode"),"summary")&&
            Equals(S("_summaryMode"),"same")&&Equals(S("_summarySort"),"kp")&&S("ScopedSummaryUnfiltered") is true&&
            M(S("_summaryProjection"),"IsPending") is false&&M(S("_summarySearchProjection"),"IsPending") is false&&S("_summaryDeferredRows") is null&&
            GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid)&&
            S("_costSummaryData") is CostSummaryData current&&current.Rows.Select(r=>r.Id).SequenceEqual(SummarySameQtyTopOrder)&&Partition()&&
            S("_scopedCursor") is SqlWriteFeedCursor terminalFloor&&S("_scopedSummaryCursor") is SqlWriteFeedCursor terminalSummary&&
            terminalFloor.IsSameCompletedCheckpoint(terminalSummary)&&ReferenceEquals(terminalFloor,S("_scopedSummaryOwner"))&&ReferenceEquals(terminalFloor,S("_scopedIdentityCursor"))&&
            History().Length==left&&History("_scopedRedo").Length==redo;
        var a=Rows()[8];var b=Rows()[9];
        decimal? Amount(string text)=>decimal.TryParse(text.Replace(" ","").Replace("\u00a0","").Replace("\u202f","").Replace(',','.'),
            NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var amount)?amount:null;
        (decimal? MC,decimal? MS,decimal? WC,decimal? WS) MoneyQuad(EstimateView.SummaryRow row)
        {
            var shown=row.ShownMoney.Value;return (Amount(shown.MCostText),Amount(shown.MSellText),Amount(shown.WCostText),Amount(shown.WSellText));
        }
        EstimateView.SummaryRow Footer()=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow);
        var initialFooter=MoneyQuad(Footer());
        SummarySameQtyNeed(initialFooter.MC.HasValue&&initialFooter.MS.HasValue&&initialFooter.WC.HasValue&&initialFooter.WS.HasValue,"exact original mounted footer amounts");
        bool GroupDone(int count)=>count>(fixture.Reverse?1:0);
        bool QtyDone(int count)=>count>(fixture.Reverse?0:1);
        bool ExactMoney(int accepted)
        {
            var rows=Rows();if(!Partition())return false;
            var wantedA=(15960m,GroupDone(accepted)?26484m:26440m,5200m,6760m);
            var wantedB=QtyDone(accepted)?(16050m,26643m,7800m,10140m):(10700m,17762m,5200m,6760m);
            return MoneyQuad(rows[8])==wantedA&&MoneyQuad(rows[9])==wantedB&&MoneyQuad(Footer())==
                (initialFooter.MC+(QtyDone(accepted)?5350m:0m),initialFooter.MS+(GroupDone(accepted)?44m:0m)+(QtyDone(accepted)?8881m:0m),
                    initialFooter.WC+(QtyDone(accepted)?2600m:0m),initialFooter.WS+(QtyDone(accepted)?3380m:0m));
        }
        SummarySameQtyNeed(ExactMoney(0),"reviewed original group/singleton/footer rendering");
        SummarySameQtyNeed(a.MemberIds.SequenceEqual(SummarySameQtyA)&&b.MemberIds.SequenceEqual([SummarySameQtyB])&&b.PositionId==SummarySameQtyB&&
            MaterialsMerge.IdentityKey(a.Name,a.Unit)!=MaterialsMerge.IdentityKey(b.Name,b.Unit),"reviewed adjacent independent A+B");
        var parent=M(S("_scopedEstimateFinancial"),"Original") as SqlFinancialGraphOriginal;
        var tab=M(S("_scopedSummaryFinancial"),"Original") as SqlFinancialGraphOriginal;
        var parentRoots=M(S("_scopedEstimateFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var roots=M(S("_scopedSummaryFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var identity=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var numbers=M(S("_scopedSummaryNumbers"),"Numbers") as IReadOnlyDictionary<(long,string),SqlScopedNumericCell>;
        SummarySameQtyNeed(parent is {EstimateCells:true}&&tab is {EstimateCells:false}&&parent.Identity==opening.Identity&&tab.Identity==opening.Identity&&
            !parent.Graph.HasOtherContract&&!tab.Graph.HasOtherContract&&parentRoots is not null&&roots is not null&&identity is not null&&identity.Owner==opening.Identity&&
            numbers is not null&&identity.Rows.Count==13&&SqlLinkedFinancialGraph.Same(parent.Graph,opening.Graph)&&
            S("_scopedSummaryCursor") is SqlWriteFeedCursor cursor&&cursor.IsSameCompletedCheckpoint(initial.Cursor)&&S("_scopedCursor") is SqlWriteFeedCursor parentCursor&&
            cursor.IsSameCompletedCheckpoint(parentCursor)&&ReferenceEquals(parentCursor,S("_scopedIdentityCursor")),"both actual parent/tab native root publications");
        SqlWriteValue Raw(long id,string field)=>opening.Graph.Cells[Target(id,field)];
        foreach(var id in SummarySameQtyA.Append(SummarySameQtyB))
        {
            var raw=nativeIdentity.Rows[id];var r=owned.Rows.Single(x=>x.Id==id);bool group=SummarySameQtyA.Contains(id);
            SummarySameQtyNeed(raw==identity!.Rows[id]&&raw is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&raw.System==32769&&
                raw.Catalog.MatchesNative(group?34239L:34982L)&&raw.Manual.Value is null&&raw.Quantity.MatchesNative(2d)&&raw.Formulas.Value is "{}"&&
                Area.EmptyExtra(raw.Extra.Value as string)&&Area.AutoArea(r.Name,r.Unit).Value is null&&!EstimateStatistics.IsWorkName(r.Name)&&!identity.HasChildren(id)&&
                r is {Work:false,Kids:false,Fact:false,FactPrice:null,ProcurementIdentityKnown:true,NativeProcurementId:null,NativeCostValues:{SupplierKnown:true,SupplierId:null}}&&
                r.SystemId==raw.System&&raw.Name.MatchesNative(r.Name)&&raw.Unit.MatchesNative(r.Unit)&&r.Qty==2m&&
                raw.Name.MatchesNative(group?"\u042d\u043b\u0435\u043a\u0442\u0440\u043e\u043f\u0440\u0438\u0432\u043e\u0434":"\u041a\u043b\u0430\u043f\u0430\u043d \u0432\u043e\u0437\u0434\u0443\u0448\u043d\u044b\u0439 600\u0445400")&&raw.Unit.MatchesNative("\u0448\u0442")&&
                Raw(id,"price").MatchesNative(group?6610d:8881d)&&Raw(id,"purchase_price").MatchesNative(group?3990d:5350d)&&
                Raw(id,"work_cost").MatchesNative(group?1300d:2600d)&&Raw(id,"work_sell").MatchesNative(group?1690d:3380d)&&Raw(id,"work_price").Value is null&&
                tab!.IndependentCompanyQuantities?.Contains(id)==true&&parent!.IndependentCompanyQuantities?.Contains(id)==true&&
                roots!.Operands.TryGetValue(id,out var operand)&&parentRoots!.Operands.TryGetValue(id,out var parentOperand)&&
                SqlFinancialGraphCommand.SameFinancialRootOperands(parentOperand,operand,requireWorkPrice:false)&&operand.ProcurementId is null&&operand.Fact.Value is null&&
                operand.Quantity?.Equals(Raw(id,"qty"))==true&&operand.Sale.Price.Equals(Raw(id,"price"))&&operand.Plan.Price.Equals(Raw(id,"purchase_price"))&&
                operand.Plan.Formulas.Equals(Raw(id,"formulas"))&&r.NativeSaleValues is {} sale&&sale.MatchesSaleBefore("qty",Raw(id,"qty"))&&
                sale.MatchesSaleBefore("price",Raw(id,"price"))&&r.NativeCostValues is {} costs&&costs.MatchesBefore("purchase_price",Raw(id,"purchase_price"))&&
                costs.MatchesBefore("cost_price",SqlWriteValue.From(null))&&
                (group?numbers!.TryGetValue((id,"price"),out var n)&&n.GroupMaterialPriceOnly&&n.Value.Equals(Raw(id,"price"))&&
                    n.Identity.NumericOwner==opening.Identity&&SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialOriginal(n):roots.CanReserve(tab,id,"qty")),
                "reviewed native numeric role "+id);
        }
        var pre=Native();SummarySameQtyNeed(pre.Journal==0&&SqlLinkedFinancialGraph.Same(pre.Graph,initial.Graph)&&pre.Digest==initial.Digest,"grouping J0 unchanged");
        Console.WriteLine($"SUMMARY_SAME_GROUP_QTY_OPENING J=0 cells={initial.Graph.Cells.Count} raw_all_sha={initialAll.Digest} collateral_sha={initial.Digest} "+ReadyBits());
        var colA=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&c.SortMemberPath=="m_uprice");
        var colB=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&c.SortMemberPath=="qty");
        var sa=new Sample(new Slot(fixture.Reverse?2:1,"price",SummarySameQtyA[0],true)){Input="6621"};
        var sb=new Sample(new Slot(fixture.Reverse?1:2,"qty",SummarySameQtyB,true)){Input="3"};
        var first=fixture.Reverse?sb:sa;var second=fixture.Reverse?sa:sb;
        long[] firstIds=fixture.Reverse?[SummarySameQtyB]:SummarySameQtyA;
        long[] secondIds=fixture.Reverse?SummarySameQtyA:[SummarySameQtyB];
        object? firstBurst=null;SqlFinancialGraphCommand.FinancialRootSeries.Reservation? firstTicket=null;
        SqlWritePreparedCommand? firstWriter=null;
        (long[] Ids,string Field)[] Reservations()
        {
            var burst=S("_scopedCellBurst");
            if(M(M(burst,"GroupLane"),"Reservations") is System.Collections.IEnumerable slots)
                return slots.Cast<object>().Select(r=>((long[])M(r,"MemberIds")!,(string)M(r,"Field")!)).ToArray();
            if(fixture.Reverse&&M(burst,"FinancialReservations") is IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> scalar)
                return scalar.Select(r=>(new[]{r.Position},r.Field)).ToArray();
            return [];
        }
        bool ExactPrefix(int count)
        {var r=Reservations();return r.Length==count&&(count==0||r[0].Field==first.Slot.Field&&r[0].Ids.SequenceEqual(firstIds))&&
            (count<2||r[1].Field==second.Slot.Field&&r[1].Ids.SequenceEqual(secondIds));}
        void CaptureReverseFirst()
        {
            if(!fixture.Reverse)return;
            firstBurst=S("_scopedCellBurst");
            var slot=M(firstBurst,"FinancialReservations") as IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation>;
            SummarySameQtyNeed(firstBurst is not null&&M(firstBurst,"GroupLane") is null&&M(firstBurst,"FinancialRootBasis") is {} basis&&
                ReferenceEquals(basis,S("_scopedSummaryFinancial"))&&slot?.ToArray() is [var typed]&&typed.Position==SummarySameQtyB&&typed.Field=="qty"&&
                typed.Previous is null&&typed.Label is null&&roots!.OwnsReservation(tab!,typed,null),"actual first typed scalar reservation, not one-member group");
            firstTicket=slot!.Single();
        }
        void VerifyReverseFirstPrepared()
        {
            if(!fixture.Reverse)return;
            var entries=(M(firstBurst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray();
            SummarySameQtyNeed(ReferenceEquals(firstBurst,S("_scopedCellBurst"))&&M(firstBurst,"GroupLane") is null&&entries is [var entry]&&
                M(entry,"Command") is SqlWritePreparedCommand cmd&&cmd.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} graph&&
                roots!.OwnsCommand(graph,tab!,SummarySameQtyB,"qty",firstTicket!)&&M(entry,"PricePreview") is not null,
                "real issued first qty command and owned preview before SQL ACK");
            firstWriter=(SqlWritePreparedCommand)M(entries![0],"Command")!;
        }
        void VerifyReversePromotion(int count)
        {
            if(!fixture.Reverse||count!=2)return;
            var lane=M(firstBurst,"GroupLane");var slots=(M(lane,"Reservations") as System.Collections.IEnumerable)?.Cast<object>().ToArray();
            SummarySameQtyNeed(ReferenceEquals(firstBurst,S("_scopedCellBurst"))&&ReferenceEquals(M(lane,"CompanyBasis"),S("_scopedSummaryFinancial"))&&
                slots is [var prior,var group]&&ReferenceEquals(M(prior,"FinancialReservation"),firstTicket)&&ReferenceEquals(M(prior,"Prepared"),firstWriter)&&
                M(prior,"Key") is null&&Equals(M(M(group,"Key"),"Mode"),SqlCostGroupMode.Same)&&ExactPrefix(2),
                "same actual first native token and prepared command retained on exact distinct group promotion");
            Console.WriteLine("SUMMARY_SAME_GROUP_QTY_REVERSE_PROMOTION retained_ticket=True retained_writer=True same_fifo=True distinct_group=True");
        }
        var seen=new HashSet<Guid>();
        bool idleAdmitted=false,idleDenied=false,firstCommitted=false,secondCommitted=false,blocked=false,preAckMoney=false;
        int accepted=0;long firstReturned=0,secondStarted=0,firstEnter=0,secondReady=0,release=0;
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
                hold.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;hold.Parameters.Add("@sys",SqlDbType.BigInt).Value=32769L;
                var param=hold.Parameters.Add("@id",SqlDbType.BigInt);
                foreach(var id in firstIds){param.Value=id;SummarySameQtyNeed(Convert.ToInt64(hold.ExecuteScalar())==id,"exact real first row lock");}
                grid.ScrollIntoView(b,colB);grid.UpdateLayout();
                var cell=ScopedEnterHarness.VisibleCell(grid,b,colB);
                SummarySameQtyNeed(cell is not null,"idle B actual viewport visible before marker");
                using(var marker=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {JsonSerializer.Serialize(marker,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,Document=document,Session=session,fixture.Reverse,Group=SummarySameQtyA,Singleton=SummarySameQtyB});marker.Flush(true);}
                var items=grid.ItemsSource;GridEditingChecks.Click(cell!,1);
                bool Current()=>ReferenceEquals(grid.ItemsSource,items)&&ReferenceEquals(grid.CurrentCell.Item,b)&&ReferenceEquals(grid.CurrentCell.Column,colB)&&ReferenceEquals(cell!.DataContext,b);
                SummarySameQtyNeed(Current()&&cell!.IsKeyboardFocusWithin&&!cell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null,"idle B actual focused cell");
                DataGridBeginningEditEventArgs? begun=null;
                void Capture(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,b)&&ReferenceEquals(e.Column,colB))begun=e;}
                grid.BeginningEdit+=Capture;TextCompositionEventArgs typed;
                try{typed=GridEditingChecks.TypeAtCell(cell,"3");}finally{grid.BeginningEdit-=Capture;}
                var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                idleAdmitted=begun is {Cancel:false}&&typed.Handled&&editor is {Text:"3",IsKeyboardFocusWithin:true,IsReadOnly:false}&&Current();
                idleDenied=begun is {Cancel:true}&&editor is null&&!cell.IsEditing&&Current();
                if(idleAdmitted)
                {
                    var visual=PresentationSource.FromVisual(editor!)??throw new InvalidOperationException("idle editor not mounted");
                    var escape=new KeyEventArgs(Keyboard.PrimaryDevice,visual,Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                    editor!.RaiseEvent(escape);if(!escape.Handled){escape.RoutedEvent=Keyboard.KeyDownEvent;editor.RaiseEvent(escape);}
                    // No Enter, SQL wait or alternate writer. The actual Escape must close the draft.
                }
                SummarySameQtyNeed((idleAdmitted||idleDenied)&&!cell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null&&
                    MatchesText("qty",Displayed(b,"qty"),"2")&&!Failed()&&ExactPrefix(0)&&History().Length==0&&Native().Journal==0,
                    "idle B actual first-symbol outcome and Escape/J0");
                Console.WriteLine($"SUMMARY_SAME_GROUP_QTY_IDLE mounted=True begin_seen={begun is not null} canceled={begun?.Cancel} admitted={idleAdmitted} returned_to_original=True J=0");
                if(fixture.Reverse&&!idleAdmitted)
                {
                    Console.WriteLine("SUMMARY_SAME_GROUP_QTY_NOT_EXERCISED reverse idle qty not admitted J=0");return 3;
                }
                firstCommitted=Gesture(grid,fixture.Reverse?b:a,fixture.Reverse?colB:colA,first,editorReady:()=>{},enterStarting:()=>firstEnter=Stopwatch.GetTimestamp());firstReturned=Stopwatch.GetTimestamp();
                if(!firstCommitted&&ExactPrefix(0))
                {
                    SummarySameQtyNeed(!Failed()&&Idle()&&S("_scopedCellBurst") is null&&S("_scopedWritePending") is false&&History().Length==0&&Native().Journal==0,"first unadmitted before any write");
                    Console.WriteLine($"SUMMARY_SAME_GROUP_QTY_NOT_EXERCISED first_reason={first.Reason} idle_B_denied={idleDenied} J=0");
                    return 3;
                }
                SummarySameQtyNeed(firstCommitted&&ExactPrefix(1)&&History().Length==0,"actual first native reservation and entered preview");
                CaptureReverseFirst();
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",c,tx){CommandTimeout=2};
                var fence=Stopwatch.StartNew();Program.PumpUntil(()=>Failed()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||fence.ElapsedMilliseconds>3000,"real first SQL writer held");
                SummarySameQtyNeed(blocked&&!Failed()&&ExactPrefix(1)&&History().Length==0,"real first SQL wait before next edit");VerifyReverseFirstPrepared();
                secondStarted=Stopwatch.GetTimestamp();
                secondCommitted=Gesture(grid,fixture.Reverse?a:b,fixture.Reverse?colA:colB,second,editorReady:()=>secondReady=Stopwatch.GetTimestamp(),enterStarting:()=>{});
                accepted=Reservations().Length;VerifyReversePromotion(accepted);
                // Only AFTER both real input attempts, allow the existing
                // background aggregate publisher to paint while SQL is still held.
                // No extra wait before B, no ACK, no synthetic paint.
                var paint=Stopwatch.StartNew();
                Program.PumpUntil(()=>Failed()||(preAckMoney=ExactMoney(accepted))||paint.ElapsedMilliseconds>2500,"actual held entered group and singleton money");
                Console.WriteLine($"SUMMARY_SAME_GROUP_QTY_HELD_MONEY exact={preAckMoney} elapsed_ms={paint.Elapsed.TotalMilliseconds:F2}");
                var preAck=Native();
                SummarySameQtyNeed(accepted is 1 or 2&&ExactPrefix(accepted)&&History().Length==0&&Convert.ToInt32(inspect.ExecuteScalar())>0&&
                    preAck.Journal==0&&SqlLinkedFinancialGraph.Same(preAck.Graph,initial.Graph)&&preAck.Digest==initial.Digest&&!Failed(),"exact held native J0 and known reservation prefix");
            }
            finally{release=Stopwatch.GetTimestamp();tx.Rollback();}
        }
        double Ms(long a0,long a1)=>a0>0&&a1>=a0?Stopwatch.GetElapsedTime(a0,a1).TotalMilliseconds:double.NaN;
        foreach(var sample in new[]{first,second})Console.WriteLine($"SUMMARY_SAME_GROUP_QTY_PHASE index={sample.Slot.Index} field={sample.Slot.Field} reason={sample.Reason} ready={sample.Ready} committed={sample.Committed} initial_visible={sample.InitiallyVisible} native_scroll_ms={sample.ScrollPhase?.NativeMs??0:F2} layout_ms={sample.ScrollPhase?.LayoutMs??0:F2} click_ms={sample.ClickMs:F2} first_symbol_ms={sample.FirstSymbolMs:F2} enter_ms={sample.EnterMs:F2}");
        Console.WriteLine($"SUMMARY_SAME_GROUP_QTY_PREACK reverse={fixture.Reverse} actual_sql_wait={blocked} accepted={accepted} J=0 fence_wait_ms={Ms(firstReturned,secondStarted):F2} second_editor_gesture_ms={Ms(secondStarted,secondReady):F2} first_Enter_to_second_with_fence_ms={Ms(firstEnter,secondReady):F2}");
        Wait(()=>TerminalReady(accepted,0),"exact admitted forward prefix");long settled=Stopwatch.GetTimestamp();Console.WriteLine("SUMMARY_SAME_GROUP_QTY_TERMINAL "+ReadyBits());
        SqlLinkedFinancialGraph.Snapshot Expected(int count)
        {
            var graph=initial.Graph;
            if(GroupDone(count))foreach(var id in SummarySameQtyA)graph=graph.ProjectCell(new(Target(id,"price"),SqlWriteValue.From(6610d),SqlWriteValue.From(6621d)));
            if(QtyDone(count))graph=graph.ProjectCell(new(Target(SummarySameQtyB,"qty"),SqlWriteValue.From(2d),SqlWriteValue.From(3d)));
            return graph;
        }
        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) h,int i,bool inverse)
        {
            var intent=h.Command.Intent;var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,h.Result);
            bool aGroup=i==(fixture.Reverse?1:0);long[] ids=aGroup?SummarySameQtyA:[SummarySameQtyB];string field=aGroup?"price":"qty";
            double old=aGroup?6610d:2d,next=aGroup?6621d:3d;
            var expected=ids.Order().SelectMany(id=>
            {
                var map=Raw(id,"formulas");var formula=aGroup?SqlFormulaKeyEvidence.Read(map,field):map;
                return new[]{new SqlWriteAppliedChange(Target(id,aGroup?"formula_price":"formulas"),formula,formula),
                    new SqlWriteAppliedChange(Target(id,field),SqlWriteValue.From(inverse?next:old),SqlWriteValue.From(inverse?old:next))};
            }).ToArray();
            SummarySameQtyNeed(seen.Add(intent.OperationId)&&!h.Result.AlreadyRecorded&&receipt.GeneratedIdentity is null&&(intent.AtomicGroupId is not null)==aGroup&&
                (aGroup?h.Command.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true} writer&&writer.MatchesOwnedGroupComposition(ids):
                    h.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true})&&receipt.Changes.SequenceEqual(expected),"exact typed own operation receipt");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,intent,h.Result);tx.Commit();
        }
        void Readback(int left,int journal)
        {
            var native=Native();var ui=Rows();
            SummarySameQtyNeed(native.Journal==journal&&native.Digest==initial.Digest&&SqlLinkedFinancialGraph.Same(Expected(left),native.Graph)&&
                S("_scopedCursor") is SqlWriteFeedCursor shown&&shown.IsSameCompletedCheckpoint(native.Cursor)&&Partition()&&
                MatchesText("price",Displayed(ui[8],"price"),GroupDone(left)?"6621":"6610")&&MatchesText("qty",Displayed(ui[9],"qty"),QtyDone(left)?"3":"2")&&ExactMoney(left),
                "full expected native graph/raw collateral/mounted Same amounts");
            Console.WriteLine($"SUMMARY_SAME_GROUP_QTY_NATIVE remaining={left} J={journal} cells={native.Graph.Cells.Count} collateral=True");
        }
        var forward=History();for(int i=0;i<accepted;i++)VerifyReceipt(forward[i],i,false);Readback(accepted,accepted);
        for(int i=accepted-1;i>=0;i--)
        {
            SummarySameQtyNeed(!Failed()&&GridEditInteraction.EditingCellContent(grid) is null&&page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"actual own undo available");
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            int left=i;Wait(()=>TerminalReady(left,accepted-left),"own toolbar Undo");Console.WriteLine("SUMMARY_SAME_GROUP_QTY_INVERSE_TERMINAL "+ReadyBits());
            VerifyReceipt(History("_scopedRedo")[^1],i,true);Readback(i,2*accepted-i);
        }
        var restored=Native(allRaw:true);SummarySameQtyNeed(restored.Journal==2*accepted&&restored.Digest==initialAll.Digest&&SqlLinkedFinancialGraph.Same(restored.Graph,initial.Graph),"full exact raw and financial restoration");
        string result=idleAdmitted&&firstCommitted&&secondCommitted&&accepted==2&&preAckMoney?"PASS":accepted==1&&second.Reason=="native_begin_canceled"?"RED_NATIVE_ADMISSION":"RED_OR_NOT_EXERCISED";
        Console.WriteLine($"{result} SUMMARY_SAME_GROUP_QTY reverse={fixture.Reverse} idle_B_admitted={idleAdmitted} idle_B_denied={idleDenied} first={firstCommitted} second={secondCommitted} accepted={accepted} J={restored.Journal} own_undo={accepted} full_raw_restored=True preack_money={preAckMoney} settle_after_release_ms={Ms(release,settled):F2} second_reason={second.Reason}");
        return result=="PASS"?0:1;
    }
}
