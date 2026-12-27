using System.Collections;
using System.Data;
using System.Globalization;
using System.Reflection;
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

// A real completed or still-running hidden native read, actual pending
// routed quantity, first visible Materials loan. Dispatcher priority is
// test orchestration only.
internal static class RuntimeMaterialsAcceptedPrewarmChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const string Database="GmcSmetaPilot_Test_Dot_PosPairH_20261225",Deployment="55322ef524514b8da7967e7ca7d01530";
    private static readonly Guid DatabaseGuid=Guid.Parse("6e97a58e-b1b1-4c9d-baa8-d21c1f905c11"),Epoch=Guid.Parse("f96bc048-09f9-4a1c-8889-a37e31835620");
    private const int Document=30072,A=71133,B=71134;
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("ACCEPTED_PREWARM: "+why);}
    private static bool Same(object? before,object? after)=>SqlWriteValue.From(before).MatchesNative(after);
    private static Dictionary<(long,string),object?> ReadNative(string connection,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var cmd=new SqlCommand("SELECT p.id,p.qty,p.price,p.purchase_price,p.work_price,p.work_cost,p.work_sell,p.formulas,p.name,p.unit "+
            "FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.id IN (@a,@b) "+
            "AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.area_manual IS NULL AND ISNULL(p.out_of_kp,0)=0 ORDER BY p.id",conn);
        cmd.Parameters.AddWithValue("@doc",Document);cmd.Parameters.AddWithValue("@a",A);cmd.Parameters.AddWithValue("@b",B);
        using var reader=cmd.ExecuteReader();var result=new Dictionary<(long,string),object?>();
        while(reader.Read())for(int i=1;i<reader.FieldCount;i++)
            result.Add((reader.GetInt64(0),reader.GetName(i)),reader.IsDBNull(i)?null:reader.GetValue(i));
        Need(result.Count==18,"exact two native roots missing");
        return result;
    }

    // Real completed native packet; priority only selects the natural gap before
    // the hidden dispatcher formatter has published. No SQL hold, edit or DML.
    private static int RunClean(EstimateView page,string connection,string nonce,int document)
    {
        if(Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_CLEAN_PREWARM_COMPANY") is {Length:>0} company)
            return RunCleanCompany(page,connection,nonce,document,company);
        // Two separate exact fixtures: 47 complete native cell originals,
        // or 2,547 native roots with the actual 2,500-root budget refusal.
        // The latter preserves that refusal; it does not invent a cell role.
        bool large=Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_CLEAN_PREWARM_LARGE")=="1";
        string database=large?"GmcSmetaPilot_Test_Dot_MaterialsCleanPrewarmLarge2_20261226":"GmcSmetaPilot_Test_Dot_MaterialsCleanPrewarmB_20261226";
        string deploy=large?"a1b5af3ec8d148459073e7dc5e59c0d0":"dc482f37ce6d4a52beb12053808608e0";
        Guid guid=Guid.Parse(large?"492331ae-e77b-4d6e-8c59-ba92ab8bc5c1":"baa3ffc8-2e65-4b37-8edc-211c410dd145");
        Guid epoch=Guid.Parse(large?"03829da3-1e6c-44fe-a5e1-1e923c0b8942":"de0be2c1-f8e7-4994-ace9-014129ce5193");
        int roots=large?2547:47;
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM")=="1" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM_PENDING")!="1" &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==database && document==Document &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var suppliedGuid) && suppliedGuid==guid &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH"),out var suppliedEpoch) && suppliedEpoch==epoch &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==deploy &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) && StartupTrace.Enabled,"exact reviewed clean prewarm fixture only");
        long Journal()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
            return Convert.ToInt64(cmd.ExecuteScalar(),CultureInfo.InvariantCulture);
        }
        object? State(string name)=>Member(page,name);
        bool Unsafe()=>page.HasUnsettledCacheWrites || State("_scopedUnresolved") is not null ||
            State("_saveError") is not null || State("_serverConflict") is true;
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        var doc=State("_estimate") as EstimateDocument;
        var revision=page.ServerRevision;
        Need(Journal()==0 && floor is {IsPartial:false} && floor.ProtocolEpoch==epoch &&
            doc is {Locked:false,MoneyFromStages:false} && doc.PositionsInOrder.Count==roots && !Unsafe(),"exact fresh native owner");
        var baseline=ReadNative(connection,nonce);
        Need(Same(baseline[(A,"qty")],2d)&&Same(baseline[(A,"price")],11d)&&Same(baseline[(B,"qty")],2d)&&Same(baseline[(B,"price")],0d),"exact native baseline changed");
        bool Current()=>!Unsafe() && ReferenceEquals(floor,State("_scopedCursor")) &&
            ReferenceEquals(doc,State("_estimate")) && revision==page.ServerRevision;
        EstimateMaterialsPanel? panel()=>((Border)page.FindName("MaterialsPanel")).Child as EstimateMaterialsPanel;
        bool Unpublished()=>State("_materialsData") is null && panel()?.MaterialsGrid.ItemsSource is null;
        Program.PumpUntil(()=>Unsafe()||State("_materialsAcceptedPrewarm") is not null||!Unpublished(),"actual hidden native task starts");
        var prewarm=State("_materialsAcceptedPrewarm");
        Need(Current() && prewarm is not null && Unpublished() && Member(prewarm,"Read") is Task,"actual hidden prewarm not exercised");
        var task=(Task)Member(prewarm,"Read")!;
        bool done=false;Exception? failure=null;
        Action exercise=()=>
        {
            try
            {
                Need(Current() && task.IsCompletedSuccessfully && ReferenceEquals(prewarm,State("_materialsAcceptedPrewarm")) &&
                    Unpublished() && State("_materialsLoading") is true && ReferenceEquals(floor,Member(prewarm,"Owner")),
                    "natural completed-unpublished native packet not exercised");
                var packet=Member(task,"Result");
                var data=Member(packet,"Data") as CostMaterialsData;
                var cursor=Member(packet,"Cursor") as SqlWriteFeedCursor;
                var cells=Member(packet,"Cells");
                var financial=Member(packet,"Financial");
                var markup=Member(packet,"Markup");var suppliers=Member(packet,"Suppliers");
                var planLeaf=Member(packet,"PlanLeaf");
                bool budget=Member(packet,"CellsRootBudgetExceeded") is true;
                var checkpoint=(Member(prewarm,"Checkpoint") as Func<SqlFeedSnapshot.OwnedProjectionCheckpoint?>)?.Invoke();
                Need(data is not null && data.Positions.Count==roots && financial is not null &&
                    (large ? cells is null && budget && planLeaf is null : cells is not null && !budget) &&
                    checkpoint is not null && ReferenceEquals(cursor,checkpoint.Cursor) &&
                    checkpoint.MatchesDisplayFloor(floor!,State("_scopedFeedKinds") as IReadOnlySet<string>),
                    $"complete exact Materials native packet missing: rows={data?.Positions.Count} cells={cells is not null} financial={financial is not null} checkpoint={checkpoint is not null} cursor_ref={ReferenceEquals(cursor,checkpoint?.Cursor)} floor={checkpoint?.MatchesDisplayFloor(floor!,State("_scopedFeedKinds") as IReadOnlySet<string>)} root_budget={budget} plan_leaf={planLeaf is not null}");
                var a=data!.Positions.Single(p=>p.Id==A);var b=data.Positions.Single(p=>p.Id==B);
                Need(a.Qty==2m&&a.Price==11m&&b.Qty==2m&&b.Price==0m &&
                    a.NativeReadValues?.SalePair is {} rawA && b.NativeReadValues?.SalePair is {} rawB &&
                    Same(rawA.Qty,baseline[(A,"qty")]) && Same(rawA.Price,baseline[(A,"price")]) &&
                    Same(rawB.Qty,baseline[(B,"qty")]) && Same(rawB.Price,baseline[(B,"price")]),"native control bits changed");
                var oldLoad=(int)State("_materialsLoadVersion")!;
                ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
                Need(Current() && Equals(State("_visibleEstimateMode"),"summary") && Unpublished() &&
                    State("_materialsAcceptedPrewarm") is null && ReferenceEquals(prewarm,State("_materialsCleanPrewarm")),
                    $"clean completed task not retained: version={State("_materialsLoadVersion")} old={oldLoad} loading={State("_materialsLoading")}");
                Program.PumpUntil(()=>Unsafe() || State("_summaryLoading") is false && State("_costSummaryData") is CostSummaryData,
                    "actual Summary publishes independently");
                Need(Current() && Unpublished() && ReferenceEquals(prewarm,State("_materialsCleanPrewarm")) &&
                    State("_scopedSummaryCursor") is SqlWriteFeedCursor sum && sum.IsSameCompletedCheckpoint(floor!),
                    "Summary replaced parent floor or Materials packet");
                var timer=System.Diagnostics.Stopwatch.StartNew();
                ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
                Need(Current() && Equals(State("_visibleEstimateMode"),"materials"),"actual first Materials switch refused");
                Program.PumpUntil(()=>Unsafe()|| State("_materialsLoading") is false && State("_materialsData") is CostMaterialsData &&
                    Equals(State("_materialsRevision"),revision),"first authoritative Materials publication");
                var ms=timer.Elapsed.TotalMilliseconds;
                Need(Current() && State("_materialsCleanPrewarm") is null &&
                    ReferenceEquals(data,State("_materialsData")) && ReferenceEquals(cursor,State("_scopedMaterialsCursor")) &&
                    ReferenceEquals(cells,State("_scopedMaterialsCells")) && ReferenceEquals(financial,State("_scopedMaterialsFinancial")) &&
                    ReferenceEquals(markup,State("_scopedMaterialsMarkup")) && ReferenceEquals(suppliers,State("_scopedMaterialsSupplier")) &&
                    ReferenceEquals(planLeaf,State("_materialsPlanLeaf")) &&
                    (int)State("_materialsLoadVersion")==unchecked(oldLoad+2),"native data/cursor/originals or absent cell role were replaced rather than retained");
                var view=panel()!;var grid=view.MaterialsGrid;
                var rows=GridViewportOffsets.VisibleItems(grid).OfType<EstimateView.MaterialsRow>()
                    .Where(r=>r.Source is not null&&!r.IsSub).ToArray();
                var native=data.Positions.ToDictionary(p=>p.Id);
                var raw=OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(data);
                Need(grid.IsVisible&&rows.Length>0&&rows.All(r=>
                {
                    var p=r.Source!;var value=MaterialsProjection.Position(p);
                    return ReferenceEquals(native[p.Id],p) && r.QtyText==NumberText.QtyText(p.Qty) &&
                        r.PriceText==Money.Format(p.Price) && r.PendingAmountText==Money.Format(raw?.Invoke(p)?.Amount??value.Amount) &&
                        r.PendingPurchaseAmount==(value.CostSum is decimal cost?Money.Format(cost):"");
                }),"visible Materials native leaf amounts differ");
                var totals=MaterialsTileTotals.IncludeTransport(MaterialsTileTotals.Count(data.Positions),data.TransportAmount,data.TransportCost);
                var margin=view.MatTileMarginValue.Text;
                Need(view.MatTileRevValue.Text==Money.Format(totals.Rev) &&
                    view.MatTileCostValue.Text==(totals.Cost==0m?"\u043d\u0435 \u0432\u043d\u0435\u0441\u0435\u043d\u0430":Money.Format(totals.Cost)) &&
                    (totals.Cov==0m?margin=="-":margin.StartsWith(Money.Format(totals.Cov-totals.Cost),StringComparison.Ordinal) &&
                        margin.EndsWith(((totals.Cov-totals.Cost)/totals.Cov*100m).ToString("0.0",CultureInfo.GetCultureInfo("ru-RU"))+"%",StringComparison.Ordinal)),
                    "Materials tiles differ from exact native packet");
                var traces=System.IO.Directory.GetFiles(Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")!,$"startup-{Environment.ProcessId}-*.csv")
                    .SelectMany(System.IO.File.ReadLines).ToArray();
                int Count(string key)=>traces.Count(s=>s.Contains(","+key+",",StringComparison.Ordinal));
                int full=Count("materials_scoped_native_full_read"),reused=Count("materials_clean_prewarm_native_reused"),retained=Count("materials_clean_prewarm_retained");
                int budgetReused=Count("materials_clean_prewarm_budget_reused");
                var nativeEnd=ReadNative(connection,nonce);
                Need(full==1 && retained==1 && reused==1 && budgetReused==(large?1:0) && Journal()==0 &&
                    baseline.All(p=>nativeEnd.TryGetValue(p.Key,out var value)&&Same(p.Value,value)),
                    "expected one full native read, one guarded reuse, no writes");
                Console.WriteLine($"CLEAN_PREWARM_RESULT rows={roots} full_reads={full} retained={retained} guarded_reuse={reused} root_budget_reused={budgetReused} cells_absent={cells is null} native_ref=True cursor_ref=True originals_ref=True visible={rows.Length} exact_tiles=True journal=0 ready_ms={ms:F1} pass=True");
            }
            catch(Exception ex){failure=ex;}
            finally{done=true;}
        };
        SelectNaturalCompletedPrewarm(page,task,exercise,()=>done);
        if(failure is not null)throw new InvalidOperationException("Clean prewarm scenario failed or was not exercised; no writes",failure);
        return 0;
    }

    // Both clean modes use only the natural task-completed/unpublished gap.
    private static void SelectNaturalCompletedPrewarm(EstimateView page,Task task,Action exercise,Func<bool> done)
    {
        _=task.ContinueWith(_=>page.Dispatcher.InvokeAsync(exercise,DispatcherPriority.Send),TaskContinuationOptions.ExecuteSynchronously);
        Program.PumpUntil(done,"clean prewarm real tab navigation");
    }

    private static int RunCleanCompany(EstimateView page,string connection,string nonce,int document,string mode)
    {
        const int twin=20066,positionCount=1248;
        bool summaryHistory=mode is "summary-history-baseline" or "summary-history-fixed";
        bool historyMode=summaryHistory||mode is "history-baseline" or "history-fixed";
        bool historyFixed=mode is "history-fixed" or "summary-history-fixed",inputMode=mode=="input"||historyMode;
        bool fixedMode=mode!="baseline";
        var fixture=mode switch
        {
            "summary-history-baseline"=>("GmcSmetaPilot_TxMeasure_20261228OwnSummarySaleBaseline1","abc7edc0841347a388269bb588dece1a",
                "340bf80d-a6d3-44d1-a67d-8ccbe51f0c59","de92e80c-abe8-4b67-bd30-fc73c1ae2d03"),
            "summary-history-fixed"=>("GmcSmetaPilot_TxMeasure_20261228OwnSummarySaleFixed1","b8fd9232ac644b079a48dc66cacfac3a",
                "afb72c82-d8dd-48b7-a7c1-7488bff69af0","7adde182-5121-4e28-a31a-779c24e2a2df"),
            "history-baseline"=>("GmcSmetaPilot_TxMeasure_20261228OwnSaleHistoryBaseline1","6dd22c1165af455d87b0c04b2a61d347",
                "8b7274af-417c-4f1f-b6cd-4fd47daca74b","4b8da3ec-1b3e-4630-b7d7-e8b926fbf684"),
            "history-fixed"=>("GmcSmetaPilot_TxMeasure_20261228OwnSaleHistoryFixed1","e949ba3f67ab4f26a886fc8078cf745a",
                "73fc00d3-9115-4812-8829-11835d542487","c3e7e783-bd05-4ab4-ab8a-cdd77707220f"),
            "input"=>("GmcSmetaPilot_TxMeasure_20261228CompanyCleanInput2","1a06d088a60843febed9e6302363bce5",
                "a0fa618d-a67a-4ce9-9b6c-c1a334623324","ee4d8abb-5753-4226-8462-dc847f780403"),
            _=>("GmcSmetaPilot_TxMeasure_20261228PaletteProbe1","c1dfcbed4d6a46c5adcb736c44e8c6bf",
                "e3a3c2ca-e8e4-4dba-b311-98ec5ebfe6f3","8cdf5b5e-3b73-456e-a31c-2a12541b3f71")
        };
        var (database,deployment,guidText,epochText)=fixture;
        var guid=Guid.Parse(guidText);var epoch=Guid.Parse(epochText);
        string AttemptPath()=>System.IO.Path.Combine(System.IO.Path.GetTempPath(),"GmcSmeta-CompanyCleanInput-"+guid.ToString("N")+".once");
        var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY",
            "GMC_INPUT_DATABASE_GUID","GMC_INPUT_MATERIALS_ACCEPTED_PREWARM","GMC_INPUT_MATERIALS_CLEAN_PREWARM",
            "GMC_INPUT_MATERIALS_CLEAN_PREWARM_COMPANY"};
        Need((summaryHistory||mode is "baseline" or "fixed" or "input" or "history-baseline" or "history-fixed") && document==twin &&
            (!inputMode||Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&!System.IO.File.Exists(AttemptPath()))&&
            Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM")=="1" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_CLEAN_PREWARM")=="1" &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==database &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var suppliedGuid)&&suppliedGuid==guid &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH"),out var suppliedEpoch)&&suppliedEpoch==epoch &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==deployment &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&StartupTrace.Enabled &&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !selectors.Contains(name)&&!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))),"exact read-only company prewarm fixture only");
        // RuntimeInputBurstChecks already performed the exact local admin
        // target check before mounting the authorized runtime. Do not construct
        // an installer capability while that runtime is active.
        SqlRuntimeAdmission.RequireEpoch(epoch);
        object? State(string name)=>Member(page,name);
        bool Unsafe()=>page.HasUnsettledCacheWrites||State("_scopedUnresolved") is not null||
            State("_saveError") is not null||State("_serverConflict") is true;
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        var doc=State("_estimate") as EstimateDocument;
        var metadata=State("_doc") as DocRow;
        var native=State("_scopedStructureIdentity") as SqlSectionIdentity;
        var kinds=State("_scopedFeedKinds") as IReadOnlySet<string>;
        var revision=page.ServerRevision;
        Need(floor is {IsPartial:false,Version:0}&&floor.ProtocolEpoch==epoch&&
            doc is {Locked:false,MoneyFromStages:false}&&doc.Rows.Where(r=>!r.IsSystem&&!r.OutOfKp&&r.Id>0).Select(r=>r.Id).Distinct().Count()==positionCount&&
            metadata is {Id:twin,CompanyId:2}&&
            (metadata.LegalIdentity is null||metadata.LegalIdentity is {AgreementId:null,ActiveCard:false,CompanyId:null,Number:"",Date:"",AnnexNumber:""})&&
            native is {ContractId:twin,CompanyId:2}&&SqlNoteWriteBaseline.IsIndependentNumericOwner(native)&&
            kinds is not null&&!Unsafe(),"exact fresh displayed/native company owner required");
        Console.WriteLine($"COMPANY_CLEAN_OWNER visible_legal_metadata={metadata!.LegalIdentity is not null} contract_company_present=True agreement_company_absent=True native_owner=True");
        var before=ReadNativeImage();
        Need(before.Journal==0&&before.Cursor.IsSameCompletedCheckpoint(floor!)&&before.PositionCount==positionCount,
            "exact pristine native company fixture required");
        bool Current()=>!Unsafe()&&ReferenceEquals(floor,State("_scopedCursor"))&&ReferenceEquals(doc,State("_estimate"))&&
            State("_doc") is DocRow shown&&shown.Id==metadata!.Id&&shown.ObjectId==metadata.ObjectId&&
            shown.CompanyId==metadata.CompanyId&&shown.LegalIdentity==metadata.LegalIdentity&&
            Equals(native,State("_scopedStructureIdentity"))&&revision==page.ServerRevision;
        EstimateMaterialsPanel? panel()=>((Border)page.FindName("MaterialsPanel")).Child as EstimateMaterialsPanel;
        bool Unpublished()=>State("_materialsData") is null&&panel()?.MaterialsGrid.ItemsSource is null;
        Program.PumpUntil(()=>Unsafe()||State("_materialsAcceptedPrewarm") is not null||!Unpublished(),"actual company hidden native task starts");
        var prewarm=State("_materialsAcceptedPrewarm");
        Need(Current()&&prewarm is not null&&Unpublished()&&Member(prewarm,"Read") is Task,"actual hidden company prewarm not exercised");
        var task=(Task)Member(prewarm,"Read")!;
        bool done=false;Exception? failure=null;
        Action exercise=()=>
        {
            try
            {
                Need(Current()&&task.IsCompletedSuccessfully&&ReferenceEquals(prewarm,State("_materialsAcceptedPrewarm"))&&
                    Unpublished()&&State("_materialsLoading") is true&&ReferenceEquals(floor,Member(prewarm,"Owner"))&&
                    Member(prewarm,"AcceptedFormatterOwner") is null,"natural completed-unpublished company packet not exercised");
                var packet=Member(task,"Result");
                var data=Member(packet,"Data") as CostMaterialsData;
                var cursor=Member(packet,"Cursor") as SqlWriteFeedCursor;
                var checkpoint=(Member(prewarm,"Checkpoint") as Func<SqlFeedSnapshot.OwnedProjectionCheckpoint?>)?.Invoke();
                var cells=Member(packet,"Cells");var financial=Member(packet,"Financial");var markup=Member(packet,"Markup");
                var suppliers=Member(packet,"Suppliers");var invoice=Member(suppliers,"InvoiceFact");
                var palette=Member(packet,"Palette");var articles=Member(packet,"Articles") as SqlTotalsArticleOriginal;
                var planLeaf=Member(packet,"PlanLeaf") as SqlServerCostSummary.MaterialPlanLeaf;
                var ordinary=Member(packet,"OrdinarySales");
                var companyOwner=Member(prewarm,"CompanyOwner") as SqlSectionIdentity;
                var original=Member(financial,"Original") as SqlFinancialGraphOriginal;
                bool budget=Member(packet,"CellsRootBudgetExceeded") is true;
                Console.WriteLine($"COMPANY_CLEAN_PACKET_PREFLIGHT rows={data?.Positions.Count} cursor_ref={ReferenceEquals(cursor,checkpoint?.Cursor)} floor_exact={checkpoint?.MatchesDisplayFloor(floor!,kinds)} cells={cells is not null} root_budget={budget} financial={original is not null} financial_ref={ReferenceEquals(cursor,Member(financial,"Cursor"))} native_owner={original?.Identity==native} own_terms={original is not null&&SqlLinkedFinancialGraph.HasOwnLeafTermsBasis(original.Graph,native!)} other_contract={original?.Graph.HasOtherContract} company_owner_captured={companyOwner is not null} article={articles is not null} article_owner={articles?.LegalOwner==native} markup={markup is not null} supplier={suppliers is not null} palette={palette is not null} ordinary_sales={ordinary is not null}");
                Need(data is {Locked:false}&&data.Positions.Count==positionCount&&cursor is not null&&checkpoint is not null&&
                    ReferenceEquals(cursor,checkpoint.Cursor)&&checkpoint.MatchesDisplayFloor(floor!,kinds)&&
                    Member(packet,"HistoryLost") is false&&cells is not null&&!budget&&financial is not null&&
                    original is not null&&ReferenceEquals(cursor,Member(financial,"Cursor"))&&
                    original.Identity==native&&original.FixtureNonce==nonce&&original.SummaryLink is null&&
                    original.Graph is {HasOtherContract:false}&&original.Graph.OwnerId==twin&&
                    SqlLinkedFinancialGraph.HasOwnLeafTermsBasis(original.Graph,native!)&&
                    (fixedMode?companyOwner==native:companyOwner is null),"actual complete company packet or expected owner gate differs");
                Need(articles is {Schema32Fixture:true,LegalHasActs:false}&&articles.LegalOwner==native&&
                    articles.ProtocolEpoch==epoch&&markup is not null&&suppliers is not null&&palette is not null&&ordinary is null&&
                    new[]{markup,suppliers,palette}.All(role=>ReferenceEquals(cursor,Member(role,"Cursor")))&&
                    (invoice is null||ReferenceEquals(cursor,Member(invoice,"Cursor"))),"actual complete named company roles unavailable");
                var colors=Map<long,SqlNoteWriteBaseline>(palette,"Originals");
                Need(colors.Count>0&&colors.All(p=>p.Key==p.Value.PositionId&&p.Value.NoteOwner==native&&
                    p.Value.IsIndependentCompanyRootColor),"actual exact palette owner missing");
                var financialFields=SqlPositionFeedProjection.MaterialsDraftFields|SqlPositionFeedFields.Note;
                financialFields|=SqlPositionFeedFields.Supplier|SqlPositionFeedFields.FactCost;
                if(kinds!.Contains(SqlTotalsArticleCommand.FixtureKind))financialFields|=SqlPositionFeedFields.ContractTotalsArticles;
                Console.WriteLine($"COMPANY_CLEAN_PACKET natural_gap=True rows={data.Positions.Count} floor_exact=True company_owner_captured={companyOwner is not null} native_owner=True financial_graph_fields={original.Graph.Cells.Count} cells_notes={Map<long,SqlNoteWriteBaseline>(cells,"Notes").Count} cells_numbers={Map<(long,string),SqlScopedNumericCell>(cells,"Numbers").Count} cells_text={Map<(long,string),SqlNoteWriteBaseline>(cells,"AdditionalText").Count} markup={Map<long,SqlMaterialMarkupOriginal>(markup,"Originals").Count} suppliers={Map<long,SqlProcurementFieldOriginal>(suppliers,"Originals").Count} absent={Map<long,SqlMaterialSupplierAbsence>(suppliers,"Absent").Count} invoice={invoice is not null} palette={colors.Count} articles=True plan_leaf={planLeaf is not null} ordinary_sale=False no_acts=True");
                var oldLoad=(int)State("_materialsLoadVersion")!;
                ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
                bool retained=ReferenceEquals(prewarm,State("_materialsCleanPrewarm"));
                Need(Current()&&Equals(State("_visibleEstimateMode"),"summary")&&Unpublished()&&
                    State("_materialsAcceptedPrewarm") is null&&retained==fixedMode,
                    "actual clean company task retention disagrees with expected baseline/fixed mode");
                Program.PumpUntil(()=>Unsafe()||State("_summaryLoading") is false&&State("_costSummaryData") is CostSummaryData,
                    "company Summary publishes independently");
                Need(Current()&&Unpublished()&&ReferenceEquals(prewarm,State("_materialsCleanPrewarm"))==fixedMode&&
                    State("_scopedSummaryCursor") is SqlWriteFeedCursor sum&&sum.IsSameCompletedCheckpoint(floor!),
                    "Summary replaced parent floor or Materials packet");
                if(summaryHistory)
                {
                    var summaryData=State("_costSummaryData") as CostSummaryData;
                    var summaryFinancial=State("_scopedSummaryFinancial");
                    var summaryOriginal=Member(summaryFinancial,"Original") as SqlFinancialGraphOriginal;
                    var summaryCursor=State("_scopedSummaryCursor") as SqlWriteFeedCursor;
                    var summaryGrid=(DataGrid)((FrameworkElement)((Border)page.FindName("SummaryPanel")).Child).FindName("SummaryGrid");
                    Need(summaryData is not null&&summaryOriginal is not null&&summaryOriginal.Identity==native&&
                        summaryOriginal.FixtureNonce==nonce&&summaryCursor is not null&&
                        ReferenceEquals(summaryCursor,Member(summaryFinancial,"Cursor"))&&
                        SameMap(original.Graph.Cells,summaryOriginal.Graph.Cells,(a,b)=>a.Equals(b))&&
                        summaryCursor.IsSameCompletedCheckpoint(floor!)&&summaryGrid.IsVisible,
                        "exact native mounted Summary role needed");
                    ExerciseRetainedPrice(summaryGrid,null,summaryOriginal!.Graph,before.Digest,summaryCursor!,summaryData);
                    return;
                }
                var timer=System.Diagnostics.Stopwatch.StartNew();
                ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
                Need(Current()&&Equals(State("_visibleEstimateMode"),"materials"),"actual first company Materials switch refused");
                Program.PumpUntil(()=>Unsafe()||State("_materialsLoading") is false&&State("_materialsData") is CostMaterialsData&&
                    Equals(State("_materialsRevision"),revision),"first authoritative company Materials publication");
                var ms=timer.Elapsed.TotalMilliseconds;
                var currentData=State("_materialsData") as CostMaterialsData;
                var currentCursor=State("_scopedMaterialsCursor") as SqlWriteFeedCursor;
                var currentFinancial=State("_scopedMaterialsFinancial");
                var currentOriginal=Member(currentFinancial,"Original") as SqlFinancialGraphOriginal;
                var currentCells=State("_scopedMaterialsCells");var currentMarkup=State("_scopedMaterialsMarkup");
                var currentSuppliers=State("_scopedMaterialsSupplier");var currentInvoice=State("_scopedMaterialsInvoiceFact");
                var currentPalette=State("_scopedMaterialsPalette");var currentArticles=State("_scopedMaterialsArticles") as SqlTotalsArticleOriginal;
                var currentLeaf=State("_materialsPlanLeaf") as SqlServerCostSummary.MaterialPlanLeaf;
                Need(Current()&&State("_materialsCleanPrewarm") is null&&currentCursor is not null&&currentCursor.IsSameCompletedCheckpoint(cursor!)&&
                    currentData is not null&&currentOriginal is not null&&currentOriginal.Identity==native&&
                    currentOriginal.FixtureNonce==nonce&&SameMap(original.Graph.Cells,currentOriginal.Graph.Cells,(a,b)=>a.Equals(b))&&
                    SameMaterialData(data,currentData)&&SameCells(cells,currentCells)&&SameMarkup(markup,currentMarkup)&&
                    SameSuppliers(suppliers,currentSuppliers)&&SameInvoice(invoice,currentInvoice)&&
                    SameMap(colors,Map<long,SqlNoteWriteBaseline>(currentPalette,"Originals"),SameNote)&&
                    SameArticles(articles,currentArticles)&&SameLeaf(planLeaf,currentLeaf)&&State("_publishedMaterialsOrdinarySales") is null&&
                    new[]{currentFinancial,currentMarkup,currentSuppliers,currentPalette}.All(role=>ReferenceEquals(currentCursor,Member(role,"Cursor")))&&
                    (currentInvoice is null||ReferenceEquals(currentCursor,Member(currentInvoice,"Cursor"))),
                    "authoritative current company data/typed role differs from original completed packet");
                bool refs=ReferenceEquals(data,currentData)&&ReferenceEquals(cursor,currentCursor)&&
                    ReferenceEquals(cells,currentCells)&&ReferenceEquals(financial,currentFinancial)&&ReferenceEquals(markup,currentMarkup)&&
                    ReferenceEquals(suppliers,currentSuppliers)&&ReferenceEquals(invoice,currentInvoice)&&ReferenceEquals(palette,currentPalette)&&
                    ReferenceEquals(articles,currentArticles)&&ReferenceEquals(planLeaf,currentLeaf);
                Need(refs==fixedMode&&(int)State("_materialsLoadVersion")==unchecked(oldLoad+2),"unexpected complete packet retention/replacement");
                var view=panel()!;var grid=view.MaterialsGrid;var nativeRows=currentData!.Positions.ToDictionary(p=>p.Id);
                var visible=GridViewportOffsets.VisibleItems(grid).OfType<EstimateView.MaterialsRow>()
                    .Where(r=>r.Source is not null&&!r.IsSub).ToArray();
                Need(grid.IsVisible&&visible.Length>0&&visible.All(r=>
                {
                    var p=r.Source!;var value=MaterialsProjection.Position(p);
                    return ReferenceEquals(nativeRows[p.Id],p)&&r.QtyText==NumberText.QtyText(p.Qty)&&
                        r.PriceText==Money.Format(p.Price)&&r.PendingAmountText==Money.Format(value.Amount)&&
                        r.PendingPurchaseAmount==(value.CostSum is decimal cost?Money.Format(cost):"");
                }),"visible company Materials native amounts differ");
                var totals=MaterialsTileTotals.IncludeTransport(MaterialsTileTotals.Count(currentData.Positions),currentData.TransportAmount,currentData.TransportCost);
                var margin=view.MatTileMarginValue.Text;
                Need(view.MatTileRevValue.Text==Money.Format(totals.Rev)&&
                    view.MatTileCostValue.Text==(totals.Cost==0m?"\u043d\u0435 \u0432\u043d\u0435\u0441\u0435\u043d\u0430":Money.Format(totals.Cost))&&
                    (totals.Cov==0m?margin=="-":margin.StartsWith(Money.Format(totals.Cov-totals.Cost),StringComparison.Ordinal)&&
                    margin.EndsWith(((totals.Cov-totals.Cost)/totals.Cov*100m).ToString("0.0",CultureInfo.GetCultureInfo("ru-RU"))+"%",StringComparison.Ordinal)),
                    "company Materials tiles differ from exact authoritative packet");
                var traces=System.IO.Directory.GetFiles(Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")!,$"startup-{Environment.ProcessId}-*.csv")
                    .SelectMany(System.IO.File.ReadLines).ToArray();
                int Count(string key)=>traces.Count(s=>s.Contains(","+key+",",StringComparison.Ordinal));
                int full=Count("materials_scoped_native_full_read"),reused=Count("materials_clean_prewarm_native_reused"),retains=Count("materials_clean_prewarm_retained");
                var after=ReadNativeImage(original.Graph,financialFields);
                Need(after.Journal==0&&after.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&after.Digest==before.Digest&&
                    after.PositionCount==positionCount&&after.WorkerTerms&&
                    full==(fixedMode?1:2)&&reused==(fixedMode?1:0)&&retains==(fixedMode?1:0),
                    "native document, current worker terms or exact trace count differs");
                Console.WriteLine($"COMPANY_CLEAN_PREWARM_RESULT mode={mode} doc={twin} natural_gap=True full_reads={full} retained={retains} guarded_reuse={reused} exact_all_roles=True refs={refs} same_checkpoint=True raw_document_unchanged=True worker_admission_owner_terms=True visible={visible.Length} journal=0 ready_ms={ms:F1} pass=True");
                if(inputMode)ExerciseRetainedPrice(grid,currentData,original.Graph,before.Digest,currentCursor!);
            }
            catch(Exception ex){failure=ex;}
            finally{done=true;}
        };
        SelectNaturalCompletedPrewarm(page,task,exercise,()=>done);
        if(failure is not null)throw new InvalidOperationException(inputMode?
            "Company clean prewarm input scenario failed; never replay":"Company clean prewarm scenario failed or was not exercised; no writes",failure);
        return 0;

        // A separate fresh fixture only: one real literal sale and its own
        // toolbar inverse after the actual retained complete native packet.
        void ExerciseRetainedPrice(DataGrid grid,CostMaterialsData? source,SqlLinkedFinancialGraph.Snapshot graph,
            string originalDigest,SqlWriteFeedCursor initialCursor,CostSummaryData? summarySource=null)
        {
            const long root=57339,system=32564;
            const double oldPrice=152d,newPrice=153.25d;
            const string input="153.25";
            var price=new SqlWriteTarget(SqlWriteEntity.Position,root,"price");
            var formulas=new SqlWriteTarget(SqlWriteEntity.Position,root,"formulas");
            var map=SqlWriteValue.From("{}");
            var session=(Guid)State("_scopedSession")!;
            bool Failed()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||
                State("_serverConflict") is true||page.HasCellRecovery;
            var tab=summaryHistory?"Summary":"Materials";
            var modeName=summaryHistory?"summary":"materials";
            var cursorField=summaryHistory?"_scopedSummaryCursor":"_scopedMaterialsCursor";
            var revisionField=summaryHistory?"_summaryRevision":"_materialsRevision";
            var dataField=summaryHistory?"_costSummaryData":"_materialsData";
            bool Ready()=>!Failed()&&State("_scopedSession") is Guid active&&active==session&&
                Equals(State("_visibleEstimateMode"),modeName)&&Equals(native,State("_scopedStructureIdentity"))&&
                !page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&
                Equals(State(revisionField),page.ServerRevision)&&
                State("_scopedCursor") is SqlWriteFeedCursor owner&&State(cursorField) is SqlWriteFeedCursor cost&&
                cost.IsSameCompletedCheckpoint(owner);
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string key)=>
                State(key) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> history?history.ToArray():[];
            RuntimeKpPhaseMenuChecks.Native NativeGraph()=>RuntimeKpPhaseMenuChecks.ReadStandaloneNative(connection,nonce,database,guid,epoch,
                document:twin,objectId:10016,positions:positionCount);
            object Row()=>summaryHistory?grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.PositionId==root&&
                r is {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,MemberIds:[root]}):
                grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==root&&
                !r.IsSub&&!r.IsSystemHeader&&!r.IsGroup&&!r.IsWork);
            CostSummaryRow Canonical(double expected)=>SqlServerCostSummary.PreviewCell(summarySource!,[root],"m_uprice",
                expected.ToString(CultureInfo.InvariantCulture)).Rows.Single(r=>r.Id==root);
            string SummarySale(CostSummaryRow row)=>SummaryMoneyDisplay.Unit(row.UPrice,false,true).Text;
            string SummaryAmount(CostSummaryRow row)=>Math.Abs(row.MSell)>=.005m?Money.Format(row.MSell):"";
            bool SummaryNative(CostSummaryRow p,double expected)=>p is {SystemId:system,Qty:2m,Plan:52m,Fact:false,FactPrice:null,
                Kids:false,Work:false,ProcurementIdentityKnown:true,NativeProcurementId:4290}&&p.UPrice==Money.FromDouble(expected)&&
                p.NativeReadValues?.SalePair is {} raw&&SqlWriteValue.From(2d).MatchesNative(raw.Qty)&&
                SqlWriteValue.From(expected).MatchesNative(raw.Price);
            bool Display(double expected)
            {
                if(summaryHistory)
                {
                    if(State(dataField) is not CostSummaryData sum||Row() is not EstimateView.SummaryRow shown)return false;
                    var actual=sum.Rows.Single(r=>r.Id==root);var want=Canonical(expected);
                    return SummaryNative(actual,expected)&&actual.MSell==want.MSell&&actual.MCost==want.MCost&&
                        actual.ComponentCost==want.ComponentCost&&actual.UWcost==want.UWcost&&actual.UWsell==want.UWsell&&
                        shown.PreviewSalePriceText==SummarySale(want)&&shown.ShownMoney.Value.MSellText==SummaryAmount(want)&&
                        State("_estimate") is EstimateDocument parent&&sum.DocumentTotals==parent.Totals;
                }
                if(State(dataField) is not CostMaterialsData data)return false;
                var row=(EstimateView.MaterialsRow)Row();var p=data.Positions.Single(n=>n.Id==root);
                var value=MaterialsProjection.Position(p);
                return ReferenceEquals(row.Source,p)&&p.Qty==2m&&p.Price==Money.FromDouble(expected)&&
                    p.Plan==52m&&p.Fact is null&&p.NativeProcurementId is >0&&
                    p.NativeReadValues?.SalePair is {} raw&&SqlWriteValue.From(2d).MatchesNative(raw.Qty)&&
                    SqlWriteValue.From(expected).MatchesNative(raw.Price)&&
                    row.PriceText==Money.Format(p.Price)&&row.PendingAmountText==Money.Format(value.Amount)&&
                    row.PendingPurchaseAmount==(value.CostSum is decimal cost?Money.Format(cost):"");
            }
            if(summaryHistory)Program.PumpUntil(()=>Failed()||Ready(),"mounted Summary ready for exact physical sale");
            var item=source?.Positions.Single(p=>p.Id==root);
            bool Raw(string field,object? value)=>graph.Cells.TryGetValue(new(SqlWriteEntity.Position,root,field),out var actual)&&actual.MatchesNative(value);
            Need(Ready()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&
                ReferenceEquals(summaryHistory?(object?)summarySource:source,State(dataField))&&initialCursor.IsSameCompletedCheckpoint((SqlWriteFeedCursor)State("_scopedCursor")!)&&
                (summaryHistory?SummaryNative(summarySource!.Rows.Single(r=>r.Id==root),oldPrice):
                    item is {SystemId:system,ParentId:null,IsAreaSummary:false,Work:false,Qty:2m,Price:152m,Plan:52m,Fact:null,NativeProcurementId:>0})&&
                Raw("system_id",system)&&Raw("parent_id",null)&&Raw("stage_src",null)&&Raw("out_of_kp",false)&&
                Raw("qty",2d)&&Raw("price",oldPrice)&&Raw("purchase_price",52d)&&Raw("formulas","{}")&&
                !graph.Cells.Any(p=>p.Key.Entity==SqlWriteEntity.Position&&p.Key.Field is ("parent_id" or "stage_src")&&p.Value.MatchesNative(root))&&
                Display(oldPrice),"exact retained ordinary positive sale root preimage missing; no gesture");
            var exactBefore=NativeGraph();
            var otherBefore=ReadNativeImage(requiredFloor:initialCursor,omitPriceFor:root);
            Need(exactBefore.Journal==0&&exactBefore.Cursor.IsSameCompletedCheckpoint(initialCursor)&&
                SqlLinkedFinancialGraph.Same(graph,exactBefore.Graph)&&otherBefore.Journal==0&&
                otherBefore.SelectedPrice?.MatchesNative(oldPrice)==true&&otherBefore.PositionCount==positionCount,
                "exact native graph and selected raw price needed before gesture");
            var row=Row();
            var column=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
                (RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)=="price"||
                 RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")=="price"));
            grid.ScrollIntoView(row,column);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
            Need(cell is not null&&Ready()&&(summaryHistory||row is EstimateView.MaterialsRow material&&ReferenceEquals(material.Source,item)),"actual retained physical price cell unavailable");
            using(var marker=new System.IO.FileStream(AttemptPath(),System.IO.FileMode.CreateNew,System.IO.FileAccess.Write,System.IO.FileShare.Read))
            {marker.Write(System.Text.Encoding.UTF8.GetBytes($"{DateTime.UtcNow:O} root={root} exact retained price; no replay"));marker.Flush(true);}
            var traceKeys=new[]{"estimate_scoped_financial_root_series_sparse","estimate_scoped_financial_root_history_sparse_exact",
                summaryHistory?"summary_scoped_financial_root_mixed_sparse":"materials_scoped_financial_root_mixed_sparse","p0_native_full_fallback_enter",
                summaryHistory?"summary_open_totals_metadata_captured":"materials_scoped_native_full_read",
                "estimate_scoped_financial_root_history_full_exact"};
            int[] Counts()
            {
                var traces=System.IO.Directory.GetFiles(Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")!,$"startup-{Environment.ProcessId}-*.csv")
                    .SelectMany(System.IO.File.ReadLines).ToArray();
                return traceKeys.Select(key=>traces.Count(s=>s.Contains(","+key+",",StringComparison.Ordinal))).ToArray();
            }
            bool summaryCountersExact=true;
            void Window(string phase,DateTime begin,int[] start,double elapsed,bool forward)
            {
                if(!historyMode)return;
                var endUtc=DateTime.UtcNow;
                var counts=Counts().Zip(start,(now,old)=>now-old).ToArray();
                Console.WriteLine($"COMPANY_OWN_SALE_HISTORY_WINDOW mode={mode} phase={phase} utc_begin={begin:O} utc_end={endUtc:O} settle_ms={elapsed:F3} forward_sparse={counts[0]} history_sparse={counts[1]} {(summaryHistory?"summary_sparse":"materials_sparse")}={counts[2]} parent_full={counts[3]} {(summaryHistory?"summary_full":"materials_full")}={counts[4]} history_full={counts[5]}");
                int[] expected=forward?[1,0,1,0,0,0]:historyFixed?[0,1,1,0,0,0]:[0,0,0,1,1,1];
                if(summaryHistory)summaryCountersExact&=counts.SequenceEqual(expected);
                else Need(counts.SequenceEqual(expected),"actual selected history route counters differ; no replay");
            }
            var traceStart=Counts();var traceUtc=DateTime.UtcNow;
            var settle=System.Diagnostics.Stopwatch.StartNew();
            var clock=System.Diagnostics.Stopwatch.StartNew();
            GridEditingChecks.Click(cell!,1);
            var typed=GridEditingChecks.TypeAtCell(cell!,input[..1]);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            double firstMs=clock.Elapsed.TotalMilliseconds;
            Need(typed.Handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text==input[..1]&&
                ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column),"actual retained first symbol refused; no retry");
            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,input[1..]));
            Need(NumberText.Parse(editor!.Text)==Money.FromDouble(newPrice),"actual retained price editor changed input; no retry");
            clock.Restart();ScopedEnterHarness.Enter(grid);double enterMs=clock.Elapsed.TotalMilliseconds;
            // Observe the actual bound price/sum in the same dispatcher turn:
            // Materials PendingSaleText/PendingAmountText, Summary
            // PreviewSalePriceText/ShownMoney.Value.MSellText. The backing
            // editor or clipboard value can remain old until own publication.
            var painted=Row();
            var desiredSummary=summaryHistory?Canonical(newPrice):null;
            var expectedSale=summaryHistory?SummarySale(desiredSummary!):Money.Format(Money.FromDouble(newPrice));
            var expectedAmount=summaryHistory?SummaryAmount(desiredSummary!):
                Money.Format(MaterialsProjection.Position(item! with {Price=Money.FromDouble(newPrice)}).Amount);
            var (backingSale,visibleSale,visibleAmount)=painted switch
            {
                EstimateView.SummaryRow sr=>(sr.PriceUnitText,sr.PreviewSalePriceText,sr.ShownMoney.Value.MSellText),
                EstimateView.MaterialsRow mr=>(mr.PriceText,mr.PendingSaleText,mr.PendingAmountText),
                _=>throw new InvalidOperationException("unexpected physical row")
            };
            bool immediate=visibleSale==expectedSale&&visibleAmount==expectedAmount;
            var accepted=(Member(State("_scopedCellBurst"),"Accepted") as IEnumerable)?.Cast<object>()
                .SingleOrDefault(e=>Equals(Member(e,"Id"),root)&&Equals(Member(e,"Field"),"price"));
            bool beforeAck=accepted is not null&&Member(accepted,"Completion") is Task {IsCompleted:false}&&
                Member(accepted,"ConfirmedReceipt") is null;
            Console.WriteLine($"COMPANY_CLEAN_INPUT_PAINT backing_sale='{backingSale}' visible_sale='{visibleSale}' expected_sale='{expectedSale}' visible_amount='{visibleAmount}' expected_amount='{expectedAmount}' pending_write={page.HasUnsettledCacheWrites} own_history={History("_scopedUndo").Length} accepted_before_ack={beforeAck} immediate={immediate}");
            Program.PumpUntil(()=>Failed()||Ready()&&History("_scopedUndo").Length==1,"retained company own sale terminal");
            Need(Ready()&&History("_scopedUndo").Length==1&&History("_scopedRedo").Length==0,"retained sale unresolved; no retry");
            Window("forward",traceUtc,traceStart,settle.Elapsed.TotalMilliseconds,true);
            var own=new HashSet<Guid>();
            void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool inverse)
            {
                var receipt=SqlWriteReceipt.RequireConfirmed(session,step.Command.Intent,step.Result);
                Need(step.Command.Adapter is SqlFinancialGraphCommand&&own.Add(step.Command.Intent.OperationId)&&
                    receipt.GeneratedIdentity is null&&receipt.Changes.Count==2&&receipt.Changes.Any(c=>c.Target==price)&&
                    receipt.Changes.Any(c=>c.Target==formulas)&&receipt.Changes.All(c=>
                        c.Target==price?c.Before.MatchesNative(inverse?newPrice:oldPrice)&&c.After.MatchesNative(inverse?oldPrice:newPrice):
                        c.Target==formulas&&c.Before.Equals(map)&&c.After.Equals(map)),"exact own scalar/formula receipt missing; no replay");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,step.Command.Intent,step.Result);
            }
            var forward=History("_scopedUndo").Single();Receipt(forward,false);
            var expected=exactBefore.Graph.ProjectCell(forward.Command.Intent.Changes.Single(c=>c.Target==price));
            var after=NativeGraph();
            var live=(SqlWriteFeedCursor)State("_scopedCursor")!;
            var otherAfter=ReadNativeImage(requiredFloor:live,omitPriceFor:root);
            Need(after.Journal==1&&after.Cursor.IsSameCompletedCheckpoint(live)&&SqlLinkedFinancialGraph.Same(expected,after.Graph)&&
                otherAfter.Journal==1&&otherAfter.Digest==otherBefore.Digest&&otherAfter.PositionCount==positionCount&&
                otherAfter.SelectedPrice?.MatchesNative(newPrice)==true&&Display(newPrice),
                "exact selected sale-only native postimage and display differ; no undo");
            Console.WriteLine($"COMPANY_CLEAN_INPUT_FORWARD root={root} native_graph={after.Graph.Cells.Count} other_fields_and_procurement_unchanged=True own_receipt=True immediate={immediate} first_ms={firstMs:F3} enter_ms={enterMs:F3} journal=1");
            void HistoryStep(bool undo,int journal,string phase)
            {
                var button=(Button)page.FindName(undo?"UndoButton":"RedoButton");
                Need(Ready()&&button is {IsEnabled:true,IsVisible:true},"actual own toolbar history unavailable");
                var startTrace=Counts();var startUtc=DateTime.UtcNow;var timer=System.Diagnostics.Stopwatch.StartNew();
                CostTabToolbarChecks.Click(button);
                Program.PumpUntil(()=>Failed()||Ready()&&History("_scopedUndo").Length==(undo?0:1)&&History("_scopedRedo").Length==(undo?1:0),
                    "retained company own sale "+phase);
                Need(Ready()&&History("_scopedUndo").Length==(undo?0:1)&&History("_scopedRedo").Length==(undo?1:0),
                    "retained own history unresolved; no retry");
                Window(phase,startUtc,startTrace,timer.Elapsed.TotalMilliseconds,false);
                Receipt(History(undo?"_scopedRedo":"_scopedUndo").Single(),undo);
                var actual=NativeGraph();var actualFloor=(SqlWriteFeedCursor)State("_scopedCursor")!;
                var raw=ReadNativeImage(requiredFloor:actualFloor,omitPriceFor:undo?null:root);
                Need(actual.Journal==journal&&actual.Cursor.IsSameCompletedCheckpoint(actualFloor)&&
                    SqlLinkedFinancialGraph.Same(undo?exactBefore.Graph:expected,actual.Graph)&&raw.Journal==journal&&
                    raw.Digest==(undo?originalDigest:otherBefore.Digest)&&raw.PositionCount==positionCount&&
                    (undo||raw.SelectedPrice?.MatchesNative(newPrice)==true)&&own.Count==journal&&Display(undo?oldPrice:newPrice),
                    "exact own history native document, graph or display differs");
                Console.WriteLine($"COMPANY_CLEAN_INPUT_HISTORY phase={phase} root={root} native_graph={actual.Graph.Cells.Count} exact_native_restore={undo} procurement_unchanged=True own_receipts={own.Count} immediate_forward={immediate} journal={journal}");
            }
            HistoryStep(true,2,"undo");
            if(historyMode){HistoryStep(false,3,"redo");HistoryStep(true,4,"undo_final");}
            Need(summaryCountersExact,"actual Summary selected history route counters differ; exact own native Undo already restored; no replay");
            Need(immediate,"retained price was not painted immediately; exact own native Undo already restored");
            Console.WriteLine($"PASS COMPANY_CLEAN_INPUT real_editor=True immediate=True exact_native_restore=True journal={own.Count}");
        }

        (SqlWriteFeedCursor Cursor,long Journal,int PositionCount,string Digest,bool WorkerTerms,SqlWriteValue? SelectedPrice) ReadNativeImage(
            SqlLinkedFinancialGraph.Snapshot? graph=null,SqlPositionFeedFields? fields=null,SqlWriteFeedCursor? requiredFloor=null,long? omitPriceFor=null) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce,ct);
                using(var verify=new SqlCommand("""
                    SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                      EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                      AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch)
                    THEN 1 ELSE 0 END);
                    """,conn,tx))
                {
                    verify.Parameters.AddWithValue("@db",database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
                    verify.Parameters.AddWithValue("@guid",guid);verify.Parameters.AddWithValue("@deployment",deployment);
                    verify.Parameters.AddWithValue("@epoch",epoch);
                    Need(verify.ExecuteScalar() is true,"wrong native database/deployment");
                }
                var point=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                Need(!point.HistoryLost&&point.MatchesDisplayFloor(requiredFloor??floor!,kinds),"native company checkpoint differs");
                var owner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,twin,ct,renameAndOrder:true);
                Need(owner==native,"native current company identity differs");
                long journal;
                using(var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx))
                    journal=Convert.ToInt64(cmd.ExecuteScalar(),CultureInfo.InvariantCulture);
                int positions=0;SqlWriteValue? selectedPrice=null;
                using var read=new SqlCommand("""
                    SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
                    SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY pr.id;
                    SELECT c.* FROM dbo.contracts c WHERE c.id=@doc;
                    SELECT s.* FROM dbo.systems s WHERE s.contract_id=@doc ORDER BY s.id;
                    """,conn,tx);
                read.Parameters.Add("@doc",SqlDbType.BigInt).Value=twin;
                string digest;
                using(var reader=read.ExecuteReader())
                {
                    digest=SqlWriteFingerprint.ComputeEvidence(writer=>
                    {
                        for(int result=0;result<4;result++)
                        {
                            writer.Write(reader.FieldCount);
                            while(reader.Read())
                            {
                                if(result==0)positions++;
                                writer.Write(true);
                                bool selected=result==0&&omitPriceFor is long id&&SqlInteger.ReadInt64(reader,reader.GetOrdinal("id"))==id;
                                for(int i=0;i<reader.FieldCount;i++)
                                {
                                    var name=reader.GetName(i);writer.Write(name);
                                    if(selected&&name=="price")selectedPrice=SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i));
                                    else SqlNativeValueWitness.WriteEvidence(writer,reader,i,ct);
                                }
                            }
                            writer.Write(false);
                            Need(reader.NextResult()==(result<3),"native image result shape differs");
                        }
                    });
                }
                bool worker=graph is null||fields is {} admitted&&
                    SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn,tx,admitted,ct)&&
                    SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,graph,ct);
                Need(omitPriceFor is null||selectedPrice is not null,"exact selected native scalar missing");
                return (point.Cursor,journal,positions,digest,worker,selectedPrice);
            },default).GetAwaiter().GetResult();
    }

    private static IReadOnlyDictionary<K,V> Map<K,V>(object? owner,string property) where K:notnull =>
        Member(owner,property) as IReadOnlyDictionary<K,V>??throw new InvalidOperationException("Missing native company role "+property);
    private static bool SameMap<K,V>(IReadOnlyDictionary<K,V> a,IReadOnlyDictionary<K,V> b,Func<V,V,bool> equal) where K:notnull =>
        a.Count==b.Count&&a.All(x=>b.TryGetValue(x.Key,out var value)&&equal(x.Value,value));
    private static bool SameNote(SqlNoteWriteBaseline a,SqlNoteWriteBaseline b)=>SqlPlainPositionRead.SameIdentity(a,b)&&
        a.Field==b.Field&&a.Name.Equals(b.Name)&&a.Unit.Equals(b.Unit)&&a.OriginalNote.Equals(b.OriginalNote)&&
        a.ContractName==b.ContractName&&a.SystemName==b.SystemName;
    private static bool SameNumber(SqlScopedNumericCell a,SqlScopedNumericCell b)=>SameNote(a.Identity,b.Identity)&&a.Field==b.Field&&
        a.Value.Equals(b.Value)&&a.FormulaEvidence.Equals(b.FormulaEvidence)&&a.GroupMaterialPriceOnly==b.GroupMaterialPriceOnly;
    private static bool SamePurchase(SqlPurchasePriceOriginal a,SqlPurchasePriceOriginal b)=>SameNote(a.Identity,b.Identity)&&a.Field==b.Field&&
        a.Price.Equals(b.Price)&&a.Formulas.Equals(b.Formulas)&&Equals(a.MarkupCost,b.MarkupCost);
    private static bool SameCells(object? a,object? b)=>a is not null&&b is not null&&
        SameMap(Map<long,SqlNoteWriteBaseline>(a,"Notes"),Map<long,SqlNoteWriteBaseline>(b,"Notes"),SameNote)&&
        SameMap(Map<(long,string),SqlScopedNumericCell>(a,"Numbers"),Map<(long,string),SqlScopedNumericCell>(b,"Numbers"),SameNumber)&&
        SameMap(Map<(long,string),SqlNoteWriteBaseline>(a,"AdditionalText"),Map<(long,string),SqlNoteWriteBaseline>(b,"AdditionalText"),SameNote);
    private static bool SamePosition(CostMaterialsPosition a,CostMaterialsPosition b)=>a.Id==b.Id&&a.SystemId==b.SystemId&&
        a.ParentId==b.ParentId&&a.Name==b.Name&&a.Unit==b.Unit&&a.Qty==b.Qty&&a.Price==b.Price&&a.Plan==b.Plan&&
        a.Fact==b.Fact&&a.Supplier==b.Supplier&&a.CostColor==b.CostColor&&a.CostNote==b.CostNote&&a.Work==b.Work&&
        a.IsAreaSummary==b.IsAreaSummary&&a.NativeProcurementId==b.NativeProcurementId&&a.SameNativeInputs(b);
    private static bool SameMaterialData(CostMaterialsData a,CostMaterialsData b)=>a.Systems.SequenceEqual(b.Systems)&&
        a.Positions.Count==b.Positions.Count&&a.Positions.Zip(b.Positions,SamePosition).All(x=>x)&&
        a.TransportAmount==b.TransportAmount&&a.TransportCost==b.TransportCost&&a.Locked==b.Locked&&
        a.TransportNoteJson==b.TransportNoteJson&&a.NativeRowRounding==b.NativeRowRounding;
    private static bool SameMarkup(object? a,object? b)=>a is not null&&b is not null&&
        Equals(Member(a,"SelectionDigest"),Member(b,"SelectionDigest"))&&
        (Member(a,"FullRootMembership") as IReadOnlyList<long>)!.SequenceEqual((Member(b,"FullRootMembership") as IReadOnlyList<long>)!)&&
        SameMap(Map<long,SqlMaterialMarkupOriginal>(a,"Originals"),Map<long,SqlMaterialMarkupOriginal>(b,"Originals"),(x,y)=>
            SamePurchase(x.Sale,y.Sale)&&SamePurchase(x.Plan,y.Plan)&&x.ProcurementId==y.ProcurementId&&x.Fact.Equals(y.Fact)&&
            Equals(x.Quantity,y.Quantity)&&Equals(x.WorkCost,y.WorkCost)&&Equals(x.WorkSell,y.WorkSell));
    private static bool SameSuppliers(object? a,object? b)=>a is not null&&b is not null&&
        SameMap(Map<long,SqlProcurementFieldOriginal>(a,"Originals"),Map<long,SqlProcurementFieldOriginal>(b,"Originals"),(x,y)=>x.SameEvidence(y))&&
        SameMap(Map<long,SqlMaterialSupplierAbsence>(a,"Absent"),Map<long,SqlMaterialSupplierAbsence>(b,"Absent"),(x,y)=>x==y)&&
        Equals(Member(a,"Locked"),Member(b,"Locked"))&&Equals(Member(a,"CanCreateSupplierRow"),Member(b,"CanCreateSupplierRow"))&&
        Equals(Member(a,"CanReassignByName"),Member(b,"CanReassignByName"))&&
        (Member(a,"OrdinaryComponentSupplierEligibility") as IReadOnlySet<long>)!.SetEquals((Member(b,"OrdinaryComponentSupplierEligibility") as IReadOnlySet<long>)!)&&
        SameDirectory(Member(a,"Directory"),Member(b,"Directory"));
    private static bool SameDirectory(object? a,object? b)=>a is null?b is null:
        a is IReadOnlyList<SqlSupplierChoice> xs&&b is IReadOnlyList<SqlSupplierChoice> ys&&xs.Count==ys.Count&&
        xs.Zip(ys,(x,y)=>x.Id==y.Id&&x.ProtocolEpoch==y.ProtocolEpoch&&x.Name==y.Name).All(x=>x);
    private static bool SameOptionalNumberMap(object? a,object? b)=>a is null?b is null:
        a is IReadOnlyDictionary<long,SqlScopedNumericCell> xs&&b is IReadOnlyDictionary<long,SqlScopedNumericCell> ys&&SameMap(xs,ys,SameNumber);
    private static bool SameInvoice(object? a,object? b)=>a is null?b is null:b is not null&&
        SameMap(Map<long,SqlProcurementFieldOriginal>(a,"Originals"),Map<long,SqlProcurementFieldOriginal>(b,"Originals"),(x,y)=>x.SameEvidence(y))&&
        SameOptionalNumberMap(Member(a,"MarkupSales"),Member(b,"MarkupSales"))&&SameOptionalNumberMap(Member(a,"MarkupPlans"),Member(b,"MarkupPlans"))&&
        (Member(a,"DirectRoots") is null?Member(b,"DirectRoots") is null:Member(a,"DirectRoots") is IReadOnlySet<long> roots&&
            Member(b,"DirectRoots") is IReadOnlySet<long> peers&&roots.SetEquals(peers));
    private static bool SameArticles(SqlTotalsArticleOriginal? a,SqlTotalsArticleOriginal? b)=>a is not null&&b is not null&&
        a.SameIdentity(b)&&a.Locked.Equals(b.Locked)&&a.SmrMode.Equals(b.SmrMode)&&Equals(a.TransportNote,b.TransportNote)&&
        a.LegalHasActs==b.LegalHasActs&&a.StageGroupAllocated==b.StageGroupAllocated&&a.StageHasTarget==b.StageHasTarget&&
        Enum.GetValues<SqlTotalsArticle>().All(article=>a.Value(article).Equals(b.Value(article)));
    private static bool SameLeaf(SqlServerCostSummary.MaterialPlanLeaf? a,SqlServerCostSummary.MaterialPlanLeaf? b)=>a is null?b is null:
        b is not null&&SamePosition(a.Leaf,b.Leaf)&&SamePosition(a.Parent,b.Parent)&&SameNumber(a.Cell,b.Cell);

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        if(Environment.GetEnvironmentVariable("GMC_INPUT_TOTALS_SUMMARY_METADATA_READONLY")=="1")
            return RuntimeTotalsSummaryMetadataChecks.Run(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_TOTALS_METADATA_READONLY")=="1")
            return RuntimeSummaryTotalsMetadataChecks.Run(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_CLEAN_PREWARM") == "1")
            return RunClean(page,connection,nonce,document);
        bool pendingMode=Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM_PENDING")=="1";
        string database=pendingMode?"GmcSmetaPilot_Test_Dot_PosPairPendingLarge_20261225":Database;
        string deployment=pendingMode?"f392a2cc96d04c05a3cdec90e00bc550":Deployment;
        Guid databaseGuid=pendingMode?Guid.Parse("e28a415f-ab1b-4cb2-82e8-097be64a3002"):DatabaseGuid;
        Guid epoch=pendingMode?Guid.Parse("9bd7edc8-e193-4640-8102-0671e8654eea"):Epoch;
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM")=="1" &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==database && document==Document &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid) && guid==databaseGuid &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==deployment &&
            (!pendingMode || Guid.TryParse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH"),out var suppliedEpoch) && suppliedEpoch==epoch) &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) && StartupTrace.Enabled,"exact reviewed disposable prewarm fixture and trace directory only");
        if(pendingMode)
        {
            using var seed=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var journal=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",seed);
            Need(Convert.ToInt64(journal.ExecuteScalar(),CultureInfo.InvariantCulture)==0,"pending prewarm fixture has operations; no replay");
        }
        object? State(string name)=>Member(page,name);
        bool Unsafe()=>State("_scopedUnresolved") is not null || State("_saveError") is not null || State("_serverConflict") is true;
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            State(name) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> h?h.ToArray():[];
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        Need(floor is {IsPartial:false} && floor.ProtocolEpoch==epoch && History("_scopedUndo").Length==0 && !Unsafe(),"fresh actual owner/history required");
        var session=(Guid)State("_scopedSession")!;
        var doc=(EstimateDocument)State("_estimate")!;
        Need(!pendingMode || doc.PositionsInOrder.Count==2547,"exact large ordinary prewarm fixture required");
        var baseline=ReadNative(connection,nonce);
        Need(Same(baseline[(A,"qty")],2d)&&Same(baseline[(A,"price")],11d)&&Same(baseline[(B,"qty")],2d)&&Same(baseline[(B,"price")],0d),"fixture baseline already changed; no retry");
        var desired=new Dictionary<(long,string),object?>(baseline){[(A,"qty")]=3d};
        bool NativeExact(Dictionary<(long,string),object?> expected)
        {var read=ReadNative(connection,nonce);return expected.All(p=>read.TryGetValue(p.Key,out var value)&&Same(p.Value,value));}
        var post=EstimateEditPreview.TryCreate(doc,[new(A,"qty","3")])??throw new InvalidOperationException("Exact KP quantity oracle unavailable");
        var kp=(DataGrid)page.FindName("EstimateGrid");
        var row=kp.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==A&&!r.IsSystem&&!r.IsSub);
        var col=kp.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&RuntimeInputBurstChecks.NativeField("Estimate",c.SortMemberPath)=="qty");
        kp.ScrollIntoView(row,col);kp.UpdateLayout();
        var cell=ScopedEnterHarness.VisibleCell(kp,row,col);
        Need(cell is not null,"actual physical quantity cell not visible");
        Program.PumpUntil(()=>Unsafe()||State("_materialsAcceptedPrewarm") is not null||State("_materialsData") is not null,"actual hidden prewarm read started");
        var prewarm=State("_materialsAcceptedPrewarm");
        Need(prewarm is not null && State("_materialsData") is null && Member(prewarm,"Read") is Task,"hidden native prewarm already published or not started; scenario not exercised");
        var nativeTask=(Task)Member(prewarm,"Read")!;
        if(pendingMode)Need(!nativeTask.IsCompleted,"pending native task already completed; scenario not exercised");
        Guid operation=Guid.Empty;bool held=false,done=false;Exception? failure=null;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id "+
                "WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,tx);
            hold.Parameters.AddWithValue("@id",A);hold.Parameters.AddWithValue("@doc",Document);hold.CommandTimeout=5;
            Need(Convert.ToInt64(hold.ExecuteScalar())==A,"exact A hold refused");
            // Real input for the pending case is queued immediately while the
            // actual original native task runs; the completed control retains
            // its old continuation ordering. No fake task or production delay.
            Action exercise=()=>
            {
                try
                {
                    Need((pendingMode?!nativeTask.IsCompleted:nativeTask.IsCompletedSuccessfully) && ReferenceEquals(prewarm,State("_materialsAcceptedPrewarm")) &&
                        State("_materialsData") is null && ReferenceEquals(floor,Member(prewarm,"Owner")),"prewarm retired/replaced before actual input");
                    (SqlFeedSnapshot.OwnedProjectionCheckpoint Checkpoint,CostMaterialsData Native) ValidatePacket()
                    {
                        Need(nativeTask.IsCompletedSuccessfully,"native task failed while accepted input held");
                        var checkpoint=(Member(prewarm,"Checkpoint") as Func<SqlFeedSnapshot.OwnedProjectionCheckpoint?>)?.Invoke();
                        var native=Member(Member(nativeTask,"Result"),"Data") as CostMaterialsData;
                        Need(checkpoint is not null && checkpoint.MatchesDisplayFloor(floor!,State("_scopedFeedKinds") as IReadOnlySet<string>) && native is not null,"completed packet is not the exact old checkpoint");
                        var oldA=native!.Positions.Single(p=>p.Id==A);var oldB=native.Positions.Single(p=>p.Id==B);
                        Need(oldA.Qty==2m&&oldA.Price==11m&&oldB.Qty==2m&&oldB.Price==0m && (!pendingMode||native.Positions.Count>=2500),"prewarm native before-image mismatch");
                        return (checkpoint!,native);
                    }
                    // Preserve the completed-control proof before writing;
                    // a pending task must supply that same proof after switch.
                    (SqlFeedSnapshot.OwnedProjectionCheckpoint Checkpoint,CostMaterialsData Native)? completed=pendingMode?null:ValidatePacket();
                    GridEditingChecks.Click(cell!,1);Need(!cell!.IsEditing,"single click opened editor");
                    var typed=GridEditingChecks.TypeAtCell(cell,"3");
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(kp));
                    Need(typed.Handled && editor is {IsKeyboardFocusWithin:true,Text:"3" },"real first digit refused");
                    ScopedEnterHarness.Enter(kp);
                    var accept=(Member(State("_scopedCellBurst"),"Accepted") as IEnumerable)?.Cast<object>().ToArray();
                    Need(accept is [var input] && Member(input,"Completion") is Task {IsCompleted:false} &&
                        Member(input,"Command") is SqlWritePreparedCommand,"actual accepted pending qty missing");
                    var command=(SqlWritePreparedCommand)Member(accept![0],"Command")!;operation=command.Intent.OperationId;
                    var target=new SqlWriteTarget(SqlWriteEntity.Position,A,"qty");
                    Need(command.Intent.ClientSessionId==session && command.Intent.Changes.Any(c=>c.Target==target&&Same(c.Expected.Value,2d)&&Same(c.Desired.Value,3d)),"accepted native target differs");
                    bool pendingAtSwitch=!nativeTask.IsCompleted;
                    if(pendingMode)Need(pendingAtSwitch,"native task already completed at actual switch; pending case not exercised");
                    var switchTimer=System.Diagnostics.Stopwatch.StartNew();
                    ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
                    Need(Equals(State("_visibleEstimateMode"),"materials"),"actual Materials switch refused");
                    Console.WriteLine($"ACCEPTED_PREWARM_SWITCH pending_native={pendingAtSwitch} ms={switchTimer.Elapsed.TotalMilliseconds:F1}");
                    EstimateMaterialsPanel? panel()=>((Border)page.FindName("MaterialsPanel")).Child as EstimateMaterialsPanel;
                    if(pendingMode && !nativeTask.IsCompleted)Need(State("_materialsData") is null && panel()?.MaterialsGrid.ItemsSource is null,"unproved native rows mounted");
                    if(pendingMode)Program.PumpUntil(()=>Unsafe()||nativeTask.IsCompleted,"same pending native task completes");
                    Need(!Unsafe(),"unsafe state while actual native task held");
                    var (checkpoint,native)=completed??ValidatePacket();
                    EstimateView.MaterialsRow? Mat(long id)=>panel()?.MaterialsGrid.Items.OfType<EstimateView.MaterialsRow>().SingleOrDefault(r=>r.PositionId==id&&!r.IsSystemHeader&&!r.IsSub);
                    var tiles=MaterialsTileTotals.IncludeTransport(MaterialsTileTotals.Count(native.Positions.Select(p=>p.Id==A?p with {Qty=3m}:p)),native.TransportAmount,native.TransportCost);
                    bool Paint()=>panel() is {} view && view.MaterialsGrid.IsVisible && Mat(A) is {Source:{Qty:3m,Price:11m}} a &&
                        a.PendingAmountText==Money.Format(33m) && Mat(B) is {Source:{Qty:2m,Price:0m}} &&
                        view.MatTileRevValue.Text==Money.Format(tiles.Rev) && (tiles.Cost==0m||view.MatTileCostValue.Text==Money.Format(tiles.Cost));
                    Program.PumpUntil(()=>Unsafe()||Paint(),"first actual accepted Materials frame");
                    var tab=State("_acceptedCellTab");var coldRead=Member(tab,"ColdMaterialsRead");
                    var traces=System.IO.Directory.GetFiles(Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")!,$"startup-{Environment.ProcessId}-*.csv")
                        .SelectMany(System.IO.File.ReadLines).ToArray();
                    int Count(string phase)=>traces.Count(line=>line.Contains(","+phase+",",StringComparison.Ordinal));
                    var reused=Count("accepted_materials_prewarm_native_reused");
                    var pendingReused=Count("accepted_materials_prewarm_pending_native_reused");
                    var waits=Count("accepted_materials_prewarm_native_wait");
                    held=!Unsafe()&&Paint()&&ReferenceEquals(native,Member(tab,"ColdMaterials"))&&ReferenceEquals(checkpoint,Member(coldRead,"Item1"))&&
                        State("_materialsData") is null&&Member(accept[0],"Completion") is Task {IsCompleted:false}&&History("_scopedUndo").Length==0&&reused==1&&
                        (!pendingMode||pendingAtSwitch&&waits==1&&pendingReused==1);
                    Console.WriteLine($"ACCEPTED_PREWARM_HELD exact_frame={Paint()} same_native_ref={ReferenceEquals(native,Member(tab,"ColdMaterials"))} same_checkpoint_ref={ReferenceEquals(checkpoint,Member(coldRead,"Item1"))} reused={reused} pending_wait={waits} pending_reused={pendingReused} obsolete_formatter_skipped={Count("accepted_materials_prewarm_formatter_superseded")} pass={held}");
                }
                catch(Exception ex){failure=ex;}
                finally{done=true;}
            };
            if(pendingMode)_=page.Dispatcher.InvokeAsync(exercise,DispatcherPriority.Send);
            else _=nativeTask.ContinueWith(_=>page.Dispatcher.InvokeAsync(exercise,DispatcherPriority.Send),TaskContinuationOptions.ExecuteSynchronously);
            try{Program.PumpUntil(()=>done,"actual prewarm accepted visit");}
            finally{tx.Rollback();}
        }
        Program.PumpUntil(()=>Unsafe()||Idle(),"actual quantity receipt");
        Need(!Unsafe()&&Idle(),"unknown actual quantity completion; no retry");
        var history=History("_scopedUndo");
        if(history.Length==0){Need(NativeExact(baseline),"unconfirmed native difference");throw new InvalidOperationException("Prewarm test not exercised",failure);}
        Need(history.Length==1 && history[0].Command.Intent.OperationId==operation &&
            SqlWriteReceipt.IsConfirmed(session,history[0].Command.Intent,history[0].Result) && NativeExact(desired),"wrong own receipt/native state; no inverse");
        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()||Idle(),"actual KP own history");
        var footer=(TextBlock)page.FindName("TotalText");
        bool footerExact=footer.Text==post.Totals.Total.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));
        Need(!Unsafe()&&page.FindName("UndoButton") is Button {IsEnabled:true},"own undo route unavailable");
        ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==0,"actual own inverse");
        var redo=History("_scopedRedo");
        bool restore=!Unsafe()&&redo.Length==1&&SqlWriteReceipt.IsConfirmed(session,redo[0].Command.Intent,redo[0].Result)&&NativeExact(baseline);
        Console.WriteLine($"ACCEPTED_PREWARM_RESULT held={held} own_receipt=true footer={footerExact} exact_restore={restore} pass={held&&footerExact&&restore&&failure is null}");
        if(failure is not null)Console.WriteLine(failure);
        return held&&footerExact&&restore&&failure is null?0:1;
    }
}