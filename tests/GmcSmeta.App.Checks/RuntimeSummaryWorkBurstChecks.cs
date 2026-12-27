using System.Collections;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real Summary, exact fresh disposable native fixture. A single independent SQL
// lock holds the first writer; actual routed gestures use the normal editor/FIFO.
// No direct editor admission, synthetic receipt, DML, retry or per-gesture wait.
internal static class RuntimeSummaryWorkBurstChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const string Database="GmcSmetaPilot_Test_Dot_WorkSummaryC_20261225";
    private static readonly Guid DatabaseGuid=Guid.Parse("0e144422-a3b3-41b1-9998-3bea21998d7a");
    private static readonly Guid Epoch=Guid.Parse("11a539a1-8d2d-4230-b4a1-5c514a53adc9");
    private const string Deployment="2fb940e1e99f46469ff2bd0ca9b9fd9e";
    private const int Document=30072;
    private static readonly long[] Ids=[71124,71125,71126,71127,71128,71129,71130];
    private const string CompanyDatabase="GmcSmetaPilot_Test_Dot_WorkCompany_20261225";
    private static readonly Guid CompanyDatabaseGuid=Guid.Parse("4854bb84-6816-4ce0-9bc9-819bb14a143b");
    private static readonly Guid CompanyEpoch=Guid.Parse("da96404f-08f1-47d6-bf39-d87414c7ec54");
    private const string CompanyDeployment="26eb5cb22e2e412c866bbc8bfcfefb2d";
    private const string CompanyColdDatabase="GmcSmetaPilot_Test_Dot_WorkCompanyCold_20261225";
    private static readonly Guid CompanyColdDatabaseGuid=Guid.Parse("1980ee20-313a-47f1-824b-a773731a3881");
    private static readonly Guid CompanyColdEpoch=Guid.Parse("a4da08e3-dbd8-4015-990b-68d8d537dec7");
    private const string CompanyColdDeployment="1fb32c5d330443cd918d771c1236aae9";
    private const string CompanyTraceDatabase="GmcSmetaPilot_Test_Dot_WorkCompanyTrace_20261225";
    private static readonly Guid CompanyTraceDatabaseGuid=Guid.Parse("621fa015-86a5-4abe-80d2-b400beed7956");
    private static readonly Guid CompanyTraceEpoch=Guid.Parse("873b15cb-e1b3-4c1f-80d6-8ab6d899429f");
    private const string CompanyTraceDeployment="af2efb4b2df44d2cb5dfeef15931eb99";
    // A fresh archive restore for the common addressed history regression.
    // The old exact company fixture selectors remain untouched.
    internal const string Work1Flag="GMC_INPUT_SUMMARY_COMPANY_WORK_HISTORY_WORK1";
    internal static bool Work1Requested=>Environment.GetEnvironmentVariable(Work1Flag)=="1";
    private const string Work1Database="GmcSmetaPilot_TxMeasure_20261228Work1";
    private static readonly Guid Work1DatabaseGuid=Guid.Parse("18886bd3-7afc-45a6-ad22-55e95f0b33f4");
    private const string Work1Deployment="13b748e017ca49eaa87ae1bc1ddde685";
    private static readonly Guid Work1Epoch=Guid.Parse("8a71ea33-aa6f-4b2c-a4f4-a9d29c399654");
    private static string Work1Attempt=>System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","nightCompanyWork1-attempt.json");
    internal static void RequireWork1(string catalog)
    {
        if(!Work1Requested)
        {
            Need(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Work1Flag)) && catalog!=Work1Database,
                "Work1 requires explicit new selector; do not replay");
            return;
        }
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_SUMMARY_WORK_BURST",
            "GMC_INPUT_SUMMARY_COMPANY_WORK_BURST","GMC_INPUT_SUMMARY_COMPANY_WORK_TRACE",
            "GMC_INPUT_SUMMARY_COMPANY_WORK_HISTORY",Work1Flag};
        Need(!Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
            name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(name)&&
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))) &&
            Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_BURST")=="1" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_COMPANY_WORK_BURST")=="1" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_COMPANY_WORK_TRACE")=="1" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_COMPANY_WORK_HISTORY")=="1" &&
            catalog==Work1Database && Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid) &&
            guid==Work1DatabaseGuid && Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Work1Deployment &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH"),out var epoch) && epoch==Work1Epoch &&
            Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")=="37" && !System.IO.File.Exists(Work1Attempt),
            "exact unused Work1 company history fixture and clean selectors required");
    }
    private const int CompanyDocument=37;
    private static readonly long[] CompanyIds=Enumerable.Range(15866,30).Select(id=>(long)id).ToArray();
    private sealed record Edit(long Id,string Field,double After)
    {
        internal SqlWriteTarget Target=>new(SqlWriteEntity.Position,Id,Field);
        internal string Column=>Field=="work_cost"?"w_ucost":"w_usell";
        internal string SumColumn=>Field=="work_cost"?"w_wcost":"w_wsell";
    }
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why)
    {if(!condition)throw new InvalidOperationException("SUMMARY_WORK_BURST: "+why);}
    private static string Sum(decimal x)=>Math.Abs(x)>=0.005m?Money.Format(x):"";
    private static string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>
        [Sum(mc),Sum(ms),Sum(wc),Sum(ws),Sum(mc+wc+oc),Sum(ms+ws+os)];
    private static string[] Paint(EstimateView.SummaryRow row)=>
        [row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,row.ShownMoney.Value.WCostText,
         row.ShownMoney.Value.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        if(RuntimeSummarySystemTransferChecks.Enabled)return RuntimeSummarySystemTransferChecks.Run(page,connection,nonce,document);
        if(RuntimePercentHeaderSummaryWorkChecks.Enabled)return RuntimePercentHeaderSummaryWorkChecks.Run(page,connection,nonce,document);
        bool company=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_COMPANY_WORK_BURST")=="1";
        bool ordinary30=RuntimeOrdinarySummaryWorkBurst30Checks.Enabled;
        bool large=RuntimeLargeSummaryWorkInputChecks.Enabled;
        string? largeSlots=RuntimeLargeSummaryWorkInputChecks.SlotPairSide;
        Need(largeSlots is null||large && largeSlots is ("before" or "after") &&
            RuntimeLargeSummaryWorkInputChecks.Diagnostic && !RuntimeLargeSummaryWorkInputChecks.SharedDisplayExpected &&
            !RuntimeLargeSummaryWorkInputChecks.ScrollDiagnostic,"exact paired large mounted-slot profile");
        bool sameRootPair=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_PAIR")=="1";
        bool positiveOrdinary=ordinary30||large||sameRootPair&&!company;
        bool companyCold=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_COMPANY_WORK_COLD")=="1";
        bool companyTrace=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_COMPANY_WORK_TRACE")=="1";
        bool companyHistory=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_COMPANY_WORK_HISTORY")=="1";
        Need(!companyHistory||companyTrace,"exact work history fixture requires trace mode");
        bool ordinaryCold=RuntimeOrdinarySummaryWorkBurst30Checks.ColdEnabled;
        bool ordinaryHistory=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_BURST_30_HISTORY")=="1";
        bool insertReuse=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_INSERT_REUSE")=="1";
        bool smrOwnerReuse=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_SMR_OWNER_REUSE")=="1";
        bool ordinarySum=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_SUM_MODE")=="1";
        bool ordinaryPercent=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_PERCENT_MODE")=="1";
        bool alternateMode=ordinarySum||ordinaryPercent;
        Need(!ordinaryPercent||ordinaryHistory&&!ordinarySum&&!insertReuse&&!smrOwnerReuse,"percent mode is its own exact ordinary history fixture");
        Need(!large||!company&&!ordinary30&&!ordinaryCold&&!ordinaryHistory&&!sameRootPair&&!insertReuse&&!smrOwnerReuse&&!alternateMode&&
            !companyCold&&!companyTrace&&!companyHistory&&!StartupTrace.Enabled,"large work mode is a separate clean untouched fixture");
        Need(!ordinarySum||ordinaryHistory&&!insertReuse&&!smrOwnerReuse,"sum mode is its own exact ordinary history fixture");
        Need(!(insertReuse||smrOwnerReuse)||ordinaryHistory,"exact reuse fixture requires ordinary history trace");
        Need(!smrOwnerReuse||!insertReuse,"SMR owner reuse is its own untouched fixture");
        Need(!ordinaryHistory||ordinary30&&!ordinaryCold&&!company,"exact ordinary history fixture requires ordinary 30 trace only");
        bool traceMode=companyTrace||ordinaryHistory;
        Need(!sameRootPair||!ordinary30&&!ordinaryCold&&!ordinaryHistory&&!companyCold&&!companyTrace&&!companyHistory,
            "same-row work pair is its own exact fixture");
        Need((!company||!ordinary30)&&(!companyCold||company)&&(!companyTrace||company)&&(!companyCold||!companyTrace)&&(!ordinaryCold||ordinary30),
            "select only one reviewed work burst fixture");
        Need(!traceMode||StartupTrace.Enabled,"work trace requires opt-in GMC_SMETA_STARTUP_TRACE_DIR before process start");
        Need(!(companyCold||ordinaryCold)||!StartupTrace.Enabled,"clean cold timing must have StartupTrace disabled");
        bool coldOracle=companyCold||traceMode||ordinaryCold||sameRootPair||large;
        string mode=large?"ordinary_large_work":ordinaryPercent?"ordinary_percent_mode":ordinarySum?"ordinary_sum_mode":smrOwnerReuse?"ordinary_history_smr_owner_reuse":insertReuse?"ordinary_history_insert_reuse":sameRootPair?(company?"company_pair":"ordinary_pair"):ordinaryHistory?"ordinary_history":companyHistory?"company_history":companyCold?"company_cold":companyTrace?"company_trace":ordinaryCold?"ordinary_cold":"existing";
        string database=large?RuntimeLargeSummaryWorkInputChecks.Database:sameRootPair?(company?"GmcSmetaPilot_Test_Dot_WorkCompanyPair_20261225":"GmcSmetaPilot_Test_Dot_WorkSummaryPair_20261225"):companyHistory?"GmcSmetaPilot_Test_Dot_WorkCompanyHistory_20261225":companyTrace?CompanyTraceDatabase:companyCold?CompanyColdDatabase:company?CompanyDatabase:
            ordinaryPercent?"GmcSmetaPilot_Test_Dot_WorkSummaryPercent_20261226":ordinarySum?"GmcSmetaPilot_Test_Dot_WorkSummarySum_20261226":smrOwnerReuse?"GmcSmetaPilot_Test_Dot_WorkSummaryOwner_20261226":insertReuse?"GmcSmetaPilot_Test_Dot_WorkSummaryInsert_20261225":ordinaryHistory?"GmcSmetaPilot_Test_Dot_WorkSummaryF_20261225":ordinaryCold?RuntimeOrdinarySummaryWorkBurst30Checks.ColdDatabase:ordinary30?RuntimeOrdinarySummaryWorkBurst30Checks.Database:Database;
        Guid databaseGuid=large?RuntimeLargeSummaryWorkInputChecks.DatabaseGuid:sameRootPair?Guid.Parse(company?"ee06bfc8-90e8-4136-90ef-7878eba216e1":"e3d6c3a3-ea5d-4f04-8dc1-29872f141466"):companyHistory?Guid.Parse("821aa2b7-34ec-47bf-a3ef-1e59ea3d5119"):companyTrace?CompanyTraceDatabaseGuid:companyCold?CompanyColdDatabaseGuid:company?CompanyDatabaseGuid:
            ordinaryPercent?Guid.Parse("43ed1ab6-a5d0-4862-ac7c-5bb547067757"):ordinarySum?Guid.Parse("e5734038-646e-496f-9682-287e9882b978"):smrOwnerReuse?Guid.Parse("3dc46942-7166-4be1-8f1b-4b03e9d9a937"):insertReuse?Guid.Parse("dad6d1ab-7814-4cf5-8e0b-067cf2da3ec4"):ordinaryHistory?Guid.Parse("89ca387f-2d4d-4b71-be05-dae1621cf69d"):ordinaryCold?RuntimeOrdinarySummaryWorkBurst30Checks.ColdDatabaseGuid:ordinary30?RuntimeOrdinarySummaryWorkBurst30Checks.DatabaseGuid:DatabaseGuid;
        Guid epoch=large?RuntimeLargeSummaryWorkInputChecks.Epoch:sameRootPair?Guid.Parse(company?"6684e7ec-3db2-4092-a4ae-284818ce0f99":"79564d5b-79f6-42e9-9b22-e4a59e52563f"):companyHistory?Guid.Parse("f286b425-5729-4c4b-9442-df0259b88931"):companyTrace?CompanyTraceEpoch:companyCold?CompanyColdEpoch:company?CompanyEpoch:
            ordinaryPercent?Guid.Parse("14bb21d4-2de3-48a9-9a2e-b3fa1958ae44"):ordinarySum?Guid.Parse("d437d6e0-c34e-4cfb-9ae9-1676e9bfefc7"):smrOwnerReuse?Guid.Parse("6904de7b-6874-4c91-be62-84536e1a125f"):insertReuse?Guid.Parse("b3d9134d-d516-4760-9c4c-a74dd50ceae3"):ordinaryHistory?Guid.Parse("67d309d9-e18a-4db6-bb16-8b89e08c225d"):ordinaryCold?RuntimeOrdinarySummaryWorkBurst30Checks.ColdEpoch:ordinary30?RuntimeOrdinarySummaryWorkBurst30Checks.Epoch:Epoch;
        string deployment=large?RuntimeLargeSummaryWorkInputChecks.Deployment:sameRootPair?(company?"89859f9af3984e8e831bd9c0fec1e8da":"cb2e6c3b2fc04adbb72cbcb50063c276"):companyHistory?"24ce56cd725246fb8150b073c20a70ad":companyTrace?CompanyTraceDeployment:companyCold?CompanyColdDeployment:company?CompanyDeployment:
            ordinaryPercent?"7a7997a44b11485db669b3d09e7721b4":ordinarySum?"fc3ecf13524b4af59611f4c320821801":smrOwnerReuse?"eaf0ae74a4234ae6999edcd491044152":insertReuse?"7d42ea772aad4766a8c033a5c823468b":ordinaryHistory?"fd34ca94b07940afbab3f20db75de139":ordinaryCold?RuntimeOrdinarySummaryWorkBurst30Checks.ColdDeployment:ordinary30?RuntimeOrdinarySummaryWorkBurst30Checks.Deployment:Deployment;
        // Matched BEFORE and AFTER: separate disposable restores of the identical
        // pre-install backup. Never accept a caller-supplied identity/epoch or replay
        // a used fixture. Native graph, opening and journal checks below still apply.
        var instantPair=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_PAIR_062");
        Need(!RuntimeSummaryWorkColdProfile.NotifyPairEnabled||RuntimeSummaryWorkColdProfile.IsProfile(instantPair),
            "exact paired notification fixture requires the native profile");
        if(instantPair is not null)
        {
            Need(sameRootPair && !company && !StartupTrace.Enabled && instantPair is ("before" or "after" or "profile-before" or "profile-after"),"exact ordinary immediate-work pair required");
            bool before=instantPair=="before";
            database=before?"GmcSmetaPilot_Test_Dot_Smr062Before_20261227":"GmcSmetaPilot_Test_Dot_Smr062After_20261227";
            databaseGuid=Guid.Parse(before?"804a0d9c-d299-4a45-ae0b-b8a39d63f24a":"37a2ecd8-c151-4033-a951-8379024ea398");
            deployment=before?"d48ee0712cf74989ba12744640d69581":"f4983786d57241ab8e9044ca6649b248";
            epoch=Guid.Parse(before?"8747187b-dd33-4db3-a46f-ebd75eb16784":"5831130d-8fc2-4aa3-93ba-86c40199a9b0");
            if(RuntimeSummaryWorkColdProfile.IsProfile(instantPair))
                (database,databaseGuid,deployment,epoch)=RuntimeSummaryWorkColdProfile.Target(instantPair);
        }
        if(Work1Requested)
        {
            RequireWork1(new SqlConnectionStringBuilder(connection).InitialCatalog);
            Need(companyHistory&&companyTrace&&company,"Work1 requires exact company history run");
            (database,databaseGuid,deployment,epoch)=(Work1Database,Work1DatabaseGuid,Work1Deployment,Work1Epoch);
        }
        int expectedDocument=large?RuntimeLargeSummaryWorkInputChecks.Document:company?CompanyDocument:positiveOrdinary?RuntimeOrdinarySummaryWorkBurst30Checks.Document:Document;
        int expectedNativeRoots=large?RuntimeLargeSummaryWorkInputChecks.NativeRootCount:company?616:47;
        string expectedSmrMode=large?RuntimeLargeSummaryWorkInputChecks.SmrMode:ordinaryPercent?"percent":company||ordinarySum?"sum":"pos";
        long[] ids=large?RuntimeLargeSummaryWorkInputChecks.Ids:company?CompanyIds:positiveOrdinary?RuntimeOrdinarySummaryWorkBurst30Checks.Ids:Ids;
        if(sameRootPair)ids=ids.Take(3).ToArray();
        if(alternateMode)ids=ids.Take(6).ToArray();
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_BURST")=="1" &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==database && document==expectedDocument &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==databaseGuid &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==deployment &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only the reviewed untouched work burst fixture");
        object? State(string name)=>Member(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            State(name) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        Need(Idle()&&!Unsafe()&&State("_estimate") is EstimateDocument {Locked:false} documentOwner &&
            documentOwner.ContractId==expectedDocument&&documentOwner.SmrMode==expectedSmrMode&&(!company||documentOwner.VatRate==22m)&&
            State("_scopedCursor") is SqlWriteFeedCursor floor&&floor.ProtocolEpoch==epoch&&!floor.IsPartial &&
            History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&JournalCount()==0,"fresh exact owner/history required");
        var session=(Guid)(State("_scopedSession")??throw new InvalidOperationException("Missing real session"));
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()||Idle()&&State("_costSummaryData") is CostSummaryData&&Equals(State("_visibleEstimateMode"),"summary"),"native Summary opening");
        Need(!Unsafe()&&Idle()&&Equals(State("_summaryMode"),"kp")&&State("_scopedCursor") is SqlWriteFeedCursor current&&
            State("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&current.IsSameCompletedCheckpoint(summary),"exact ordinary current Summary opening");
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=(DataGrid)panel.FindName("SummaryGrid");
        var warm=(CostSummaryData)State("_costSummaryData")!;
        var openingParent=(EstimateDocument)State("_estimate")!;
        var openingParentTotals=openingParent.Totals;
        bool ExactPercentParent()=>!ordinaryPercent||State("_estimate") is EstimateDocument currentParent&&
            currentParent.ContractId==expectedDocument&&currentParent.SmrMode=="percent"&&currentParent.SmrPercent==7.5m&&
            currentParent.Totals==openingParentTotals&&currentParent.Totals.Materials>0m&&
            currentParent.Totals.Smr==Totals.PercentSmr(currentParent.Totals.Materials,7.5m)&&
            State("_costSummaryData") is CostSummaryData currentSummary&&currentSummary.DocumentTotals==openingParentTotals;
        if(ordinaryPercent)Need(ExactPercentParent(),"canonical nonzero percent parent does not match opening Summary");
        grid.UpdateLayout();
        EstimateView.SummaryRow Row(long id)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsPositionRow&&r.PositionId==id);
        Dictionary<string,SqlWriteValue>? nativeOwner=null;
        var original=ReadRows();
        Need(original.Keys.Select(k=>k.Item1).Distinct().Count()==expectedNativeRoots&&ids.All(id=>
            original[(id,"parent_id")].Value is null&&original[(id,"stage_src")].Value is null&&original[(id,"out_of_kp")].MatchesNative(false)&&
            (positiveOrdinary||original[(id,"work_cost")].Value is null&&original[(id,"work_sell")].Value is null)&&
            original[(id,"procurement_count")].MatchesNative(0L)&&original[(id,"child_count")].MatchesNative(0L)&&
            original[(id,"linked_count")].MatchesNative(0L)&&original[(id,"act_count")].MatchesNative(0L)&&
            original[(id,"qty")].Value is double q&&q>0&&
            Row(id) is {Kind:"pos",IsFact:false,HasKids:false,IsTransport:false,SupplierGroupKey:null,MemberIds:[var physical]}&&physical==id&&
            (positiveOrdinary||!Row(id).IsWork)),"seed or singleton native work row changed; no retry/replay");
        Need(nativeOwner is not null&&nativeOwner["kind"].MatchesNative("kp")&&nativeOwner["locked"].MatchesNative(false)&&
            nativeOwner["stage_of"].Value is null&&nativeOwner["agreement_id"].Value is null&&nativeOwner["base_contract_id"].Value is null&&
            nativeOwner["linked_count"].MatchesNative(0L)&&nativeOwner["act_count"].MatchesNative(0L)&&
            (company?Convert.ToInt64(nativeOwner["company_id"].Value,CultureInfo.InvariantCulture)==2&&nativeOwner["vat_rate"].MatchesNative(22d)&&
                nativeOwner["form"].MatchesNative("")&&nativeOwner["smr_amount"].MatchesNative(0d)&&nativeOwner["smr_mode"].MatchesNative("sum"):nativeOwner["company_id"].Value is null),
            "native contract ownership/terms changed");
        if(ordinarySum)Need(nativeOwner!["smr_mode"].MatchesNative("sum")&&
            nativeOwner["smr_amount"].MatchesNative(BitConverter.Int64BitsToDouble(0x4061466666666666L))&&nativeOwner["smr_percent"].MatchesNative(0d),
            "exact synthetic sum-mode terms not retained");
        if(ordinaryPercent)Need(nativeOwner!["smr_mode"].MatchesNative("percent")&&
            nativeOwner["smr_amount"].MatchesNative(BitConverter.Int64BitsToDouble(0x4061466666666666L))&&
            nativeOwner["smr_percent"].MatchesNative(7.5d),"exact synthetic nonzero percent terms not retained");
        if(company)Need(ids.All(id=>original[(id,"qty")].MatchesNative(1d)&&original[(id,"system_id")].MatchesNative(1640L))&&
            Enumerable.Range(15866,616).All(key=>
            original.TryGetValue((key,"qty"),out var qty)&&qty.Value is double q&&q>0&&original[(key,"price")].MatchesNative(0d)&&
            original[(key,"work_cost")].Value is null&&original[(key,"work_sell")].Value is null&&
            original[(key,"parent_id")].Value is null&&original[(key,"stage_src")].Value is null&&original[(key,"out_of_kp")].MatchesNative(false)&&
            original[(key,"system_id")].MatchesNative(1640L)&&original[(key,"procurement_count")].MatchesNative(0L)&&
            original[(key,"child_count")].MatchesNative(0L)&&original[(key,"linked_count")].MatchesNative(0L)&&original[(key,"act_count")].MatchesNative(0L)),
            "exact 616 company leaves changed");
        if(positiveOrdinary)Need(large?RuntimeLargeSummaryWorkInputChecks.MatchesSeed(original):
            RuntimeOrdinarySummaryWorkBurst30Checks.MatchesSeed(original,sameRootPair),"exact ordinary seed changed");
        if(large)Need(nativeOwner!["smr_mode"].MatchesNative(expectedSmrMode),"large exact native work mode changed");
        // Same physical root, different exact native fields. Both gestures
        // must be admitted before ACK; no same-field repeat or second FIFO.
        var gestureIds=sameRootPair?ids.SelectMany(id=>new[]{id,id}).ToArray():ids;
        var edits=gestureIds.Select((id,i)=>
        {
            string field=i%2==0?"work_cost":"work_sell";double after=7d+i;
            if(original[(id,field)].MatchesNative(after))after+=0.25d;
            return new Edit(id,field,after);
        }).ToArray();
        var source=grid.ItemsSource;
        var chosenMarks=(State("_summaryMissingChecked") as HashSet<string>)?.ToHashSet(StringComparer.Ordinal);
        Need(State("_summaryMissingOn") is false&&chosenMarks is not null&&chosenMarks.Contains("nowcost")&&chosenMarks.Contains("nowsell"),
            "exact unfiltered opening with default chosen work-missing marks required");
        // Confirmed unfiltered rows do not mark a NULL unit. The admitted joint
        // row preview uses the chosen missing marks, so its untouched NULL is
        // U+2014, not a fake numeric zero. Use the same typed unit formatter.
        (string Cost,string Sell) Units(CostSummaryRow native,bool heldRow)=>
            (SummaryMoneyDisplay.Unit(native.UWcost,false,false,markMissing:heldRow&&chosenMarks!.Contains("nowcost")&&native.NowCost).Text,
             SummaryMoneyDisplay.Unit(native.UWsell,false,false,markMissing:heldRow&&chosenMarks!.Contains("nowsell")&&native.NowSell).Text);
        var groupMembers=grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.IsSystemHeader&&r.MemberIds.Any(ids.Contains))
            .ToDictionary(r=>r.SystemId,r=>r.MemberIds.ToHashSet());
        Need(groupMembers.Count>0&&ids.All(id=>groupMembers.Values.Count(g=>g.Contains(id))==1),"reviewed system groups not mounted");
        DataGridColumn Column(string key)=>grid.Columns.Single(c=>c.SortMemberPath==key&&c.Visibility==Visibility.Visible);
        Need(!Column("w_ucost").IsReadOnly&&!Column("w_usell").IsReadOnly,"both actual work unit editors must be visible");
        // Precompute expected images from the exact native seed. For the new
        // cold/trace runs do NOT warm the actual writer's PreparedMoneyRows
        // method from its own oracle before the first Enter. These reviewed
        // plain rows have a positive fixed quantity, no components/fact and
        // one changed work rate; the shared Money.Amount rounding suffices.
        // Compare that independent detached oracle to the canonical finalizer
        // only AFTER the timed series and successful held paint below.
        CostSummaryRow ColdExpected(CostSummaryRow before,Edit e)
        {
            var rate=Money.FromDouble(e.After);
            var nativeQty=Money.FromDouble((double)original[(e.Id,"qty")].Value!);
            Need(before.Qty==nativeQty,"cold oracle native quantity mismatch");
            var amount=Money.Amount(nativeQty,rate,MidpointRounding.ToEven);
            return e.Field=="work_cost"?before with {UWcost=rate,WCost=amount,NowCost=false}:
                before with {UWsell=rate,WSell=amount,NowSell=false};
        }
        Dictionary<long,CostSummaryRow>? coldImages=coldOracle?new():null;
        var frames=new CostSummaryData[edits.Length+1];frames[0]=warm;
        for(int count=1;count<frames.Length;count++)
        {
            var prefix=edits.Take(count).ToArray();
            var changes=prefix.Select(e=>new SqlWriteChange(e.Target,original[(e.Id,e.Field)],SqlWriteValue.From(e.After))).ToArray();
            IReadOnlyDictionary<long,CostSummaryRow> post;
            if(coldImages is not null)
            {
                // Fold only the independently known raw input for this step
                // over the *expected* prior row, never over actual UI output.
                // This preserves the first rate when its sibling changes.
                var edit=edits[count-1];
                var before=coldImages.GetValueOrDefault(edit.Id)??warm.Rows.Single(r=>r.Id==edit.Id);
                coldImages[edit.Id]=ColdExpected(before,edit);post=coldImages;
            }
            else post=SqlServerCostSummary.PreparedMoneyRows(warm,prefix.Select(e=>e.Id).Distinct().ToArray(),changes);
            Need(post.Count==prefix.Select(e=>e.Id).Distinct().Count(),"no canonical work preview for seed prefix "+count);
            frames[count]=warm with{Rows=warm.Rows.Select(r=>post.GetValueOrDefault(r.Id,r)).ToArray()};
        }
        void VerifyColdOracle()
        {
            if(!coldOracle)return;
            var changes=edits.Select(e=>new SqlWriteChange(e.Target,original[(e.Id,e.Field)],SqlWriteValue.From(e.After))).ToArray();
            var canonical=SqlServerCostSummary.PreparedMoneyRows(warm,ids,changes);
            Need(canonical.Count==ids.Length&&coldImages!.All(x=>
                canonical.TryGetValue(x.Key,out var actual)&&actual.SystemId==x.Value.SystemId&&actual.Qty==x.Value.Qty&&
                actual.UWcost==x.Value.UWcost&&actual.UWsell==x.Value.UWsell&&actual.WCost==x.Value.WCost&&actual.WSell==x.Value.WSell&&
                actual.MCost==x.Value.MCost&&actual.MSell==x.Value.MSell&&actual.NowCost==x.Value.NowCost&&actual.NowSell==x.Value.NowSell),
                "independent cold oracle disagreed with canonical work postimage");
        }
        bool ExactPaint(int count,bool pending=false)
        {
            if(!ExactPercentParent())return false;
            var expected=frames[count];var amounts=CostSummaryAmounts.Calculate(expected);
            foreach(var id in ids)
            {
                var row=Row(id);var native=expected.Rows.Single(r=>r.Id==id);
                var unit=Units(native,pending&&edits.Take(count).Any(a=>a.Id==id));
                if(row.PreviewWorkCostText!=unit.Cost||row.PreviewWorkSellText!=unit.Sell||
                   !Paint(row).SequenceEqual(Values(native.MCost,native.MSell,native.WCost,native.WSell)))return false;
            }
            foreach(var pair in groupMembers)
            {
                var rows=expected.Rows.Where(r=>pair.Value.Contains(r.Id)).ToArray();
                var group=grid.Items.OfType<EstimateView.SummaryRow>().SingleOrDefault(r=>r.IsSystemHeader&&r.SystemId==pair.Key);
                if(group is null||!Paint(group).SequenceEqual(Values(rows.Sum(r=>r.MCost),rows.Sum(r=>r.MSell),rows.Sum(r=>r.WCost),rows.Sum(r=>r.WSell))))return false;
            }
            var total=grid.Items.OfType<EstimateView.SummaryRow>().SingleOrDefault(r=>r.IsTotalRow);
            (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
                ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),
                ("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
            return total is not null&&Paint(total).SequenceEqual(Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell))&&
                tiles.All(v=>panel.FindName(v.Item1) is TextBlock value&&value.IsVisible&&value.Text==Money.Format(v.Item2));
        }
        void ReportPaint(int count,string phase)
        {
            var expected=frames[count];var amounts=CostSummaryAmounts.Calculate(expected);
            if(ordinaryPercent)Console.WriteLine($"SUMMARY_WORK_PERCENT_PARENT phase={phase} exact={ExactPercentParent()} materials={openingParentTotals.Materials} canonical_smr={openingParentTotals.Smr} percent=7.5");
            foreach(var id in ids)
            {
                var row=Row(id);var native=expected.Rows.Single(r=>r.Id==id);
                var unit=Units(native,phase=="held"&&edits.Take(count).Any(a=>a.Id==id));
                string[] got=[row.PreviewWorkCostText,row.PreviewWorkSellText,..Paint(row)];
                string[] want=[unit.Cost,unit.Sell,
                    ..Values(native.MCost,native.MSell,native.WCost,native.WSell)];
                Console.WriteLine($"SUMMARY_WORK_COMPONENT phase={phase} row={id} exact={got.SequenceEqual(want)} got='{string.Join("|",got)}' want='{string.Join("|",want)}'");
            }
            foreach(var pair in groupMembers)
            {
                var rows=expected.Rows.Where(r=>pair.Value.Contains(r.Id)).ToArray();
                var group=grid.Items.OfType<EstimateView.SummaryRow>().SingleOrDefault(r=>r.IsSystemHeader&&r.SystemId==pair.Key);
                var got=group is null?Array.Empty<string>():Paint(group);
                var want=Values(rows.Sum(r=>r.MCost),rows.Sum(r=>r.MSell),rows.Sum(r=>r.WCost),rows.Sum(r=>r.WSell));
                Console.WriteLine($"SUMMARY_WORK_COMPONENT phase={phase} group={pair.Key} exact={got.SequenceEqual(want)} got='{string.Join("|",got)}' want='{string.Join("|",want)}'");
            }
            var total=grid.Items.OfType<EstimateView.SummaryRow>().SingleOrDefault(r=>r.IsTotalRow);
            var actualTotal=total is null?Array.Empty<string>():Paint(total);
            var expectedTotal=Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell);
            Console.WriteLine($"SUMMARY_WORK_COMPONENT phase={phase} total exact={actualTotal.SequenceEqual(expectedTotal)} got='{string.Join("|",actualTotal)}' want='{string.Join("|",expectedTotal)}'");
            (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
                ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),
                ("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
            foreach(var tile in tiles)
            {
                var value=panel.FindName(tile.Item1) as TextBlock;var want=Money.Format(tile.Item2);
                Console.WriteLine($"SUMMARY_WORK_COMPONENT phase={phase} tile={tile.Item1} exact={value is {IsVisible:true}&&value.Text==want} visible={value?.IsVisible} got='{value?.Text}' want='{want}'");
            }
            var drafts=(State("_summaryMoneyDrafts") as IDictionary)?.Values.Cast<object>().ToArray()??[];
            var painted=(State("_summaryPaintedGroups") as ICollection)?.Count;
            Console.WriteLine($"SUMMARY_WORK_FRAME phase={phase} drafts={drafts.Length} complete={drafts.Count(d=>Member(d,"Complete") is true)} fixed_document={drafts.Count(d=>Member(d,"FixedDocument") is true)} painted_groups={painted} generation={State("_summaryDraftGeneration")} aggregate_pending={Member(State("_summaryMoneyRequest"),"IsPending")} retry={State("_summaryRetryFrame") is not null} deferred={State("_summaryDeferredRows") is not null} read_only_shape={State("_summaryReadOnlyShape")} source_same={ReferenceEquals(source,grid.ItemsSource)} sale_sort={State("_summarySort")} search_dirty={State("_summarySearchDirty")} owner_same={ReferenceEquals(State("_scopedSummaryOwner"),State("_scopedCursor"))} basis_same={ReferenceEquals(State("_summaryFeedBasis"),State("_scopedSummaryCursor"))} aggregate_basis_same={ReferenceEquals(Member(Member(State("_summaryAggregateBaseline"),"AmountSnapshot"),"Data"),State("_costSummaryData"))} display_missing={State("_summaryDisplayMissing") is not null}");
        }
        if(!ExactPaint(0)){ReportPaint(0,"opening");Need(false,"opening row/group/total/six tile comparison is not exact");}
        // Only opt-in diagnostic runs read their own process's actual existing
        // StartupTrace CSV. Never add fake markers or per-input I/O. Trace
        // append overhead makes those timings diagnostic, not a clean benchmark.
        bool traceReadable=true,forwardSparse=false,historyOptimized=true,insertOptimized=true,smrOwnerOptimized=true,smrOwnerForward=false;
        int immediateTraceCount=0,smrOwnerCount=0,insertCount=0;
        Dictionary<string,int>? TraceMarks()
        {
            if(!traceMode)return null;
            try
            {
                var marks=ShipmentLiveSupport.ShipmentMarks("");
                if(marks.Count!=0)return marks;
            }
            catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException or IndexOutOfRangeException)
            { Console.WriteLine($"SUMMARY_WORK_TRACE read_failed={ex.GetType().Name}"); }
            traceReadable=false;return null;
        }
        var tracePrevious=TraceMarks();
        if(traceMode)Console.WriteLine($"SUMMARY_WORK_TRACE phase=opening evidence_readable={tracePrevious is not null} header_index_prepared_bind={tracePrevious?.GetValueOrDefault("summary_header_index_prepared_bind")??0} header_index_mounted_fallback={tracePrevious?.GetValueOrDefault("summary_header_index_mounted_fallback")??0}");
        void ReportTrace(string phase)
        {
            if(!traceMode)return;
            var next=TraceMarks();var previous=tracePrevious;
            if(previous is null||next is null)
            {traceReadable=false;Console.WriteLine($"SUMMARY_WORK_TRACE phase={phase} evidence_readable=false");tracePrevious=next;return;}
            int Delta(string key)=>next.GetValueOrDefault(key)-previous.GetValueOrDefault(key);
            int immediateMarks=Delta("summary_financial_work_sparse_immediate");
            int sparse=Delta("estimate_scoped_financial_root_series_sparse");
            int exact=Delta("estimate_scoped_financial_root_series_exact");
            int summarySparse=ordinaryHistory?Delta("summary_scoped_own_work_sparse")+Delta("summary_scoped_own_work_fifo_sparse"):Delta("summary_scoped_financial_work_sparse");
            int full=Delta("estimate_scoped_financial_root_series_full_exact");
            int historyFull=Delta("estimate_scoped_financial_root_history_full_exact");
            int historySparse=Delta(ordinaryHistory?"estimate_scoped_summary_work_history_sparse_exact":"estimate_scoped_financial_root_history_sparse_exact");
            int insertReused=Delta("estimate_scoped_summary_work_insert_originals_reused");
            int smrOwnerReused=Delta("estimate_scoped_summary_work_smr_owner_reused");
            int fallback=Delta("estimate_sparse_fallback");
            var refusals=next.Keys.Where(key=>Delta(key)>0&&
                (key.StartsWith("summary_financial_root_prepare_",StringComparison.Ordinal)||key.StartsWith("financial_root_cost_",StringComparison.Ordinal)||
                 key.StartsWith("financial_root_cross_cost_",StringComparison.Ordinal)||key.StartsWith("addressed_cost_",StringComparison.Ordinal))&&
                (key.Contains("refused",StringComparison.Ordinal)||key.Contains("exception",StringComparison.Ordinal)||key.Contains("fallback",StringComparison.Ordinal)))
                .Order(StringComparer.Ordinal).ToArray();
            Console.WriteLine($"SUMMARY_WORK_TRACE phase={phase} immediate={immediateMarks} estimate_series_sparse={sparse} estimate_series_exact={exact} summary_work_sparse={summarySparse} estimate_series_full_exact={full} history_full_exact={historyFull} history_sparse_exact={historySparse} insert_originals_reused={insertReused} smr_owner_reused={smrOwnerReused} estimate_sparse_fallback={fallback} header_index_prepared_bind={Delta("summary_header_index_prepared_bind")} header_index_mounted_fallback={Delta("summary_header_index_mounted_fallback")} cost_capture_exact={Delta("financial_root_cost_capture_exact")} cost_prepared_exact={Delta("financial_root_cost_prepared_exact")} refusals={refusals.Sum(Delta)}");
            foreach(var key in refusals)Console.WriteLine($"SUMMARY_WORK_TRACE_REFUSAL phase={phase} marker={key} count={Delta(key)}");
            if(phase=="held")immediateTraceCount=immediateMarks;
            if((companyHistory||ordinaryHistory) && phase is ("undo" or "redo" or "restore"))historyOptimized &= historySparse==edits.Length && historyFull==0 && summarySparse==edits.Length && refusals.Sum(Delta)==0;
            if(phase=="forward_terminal")forwardSparse=sparse>0&&exact>0&&summarySparse>0&&full==0&&fallback==0&&refusals.Length==0;
            if((insertReuse||smrOwnerReuse||alternateMode) && phase is ("undo" or "redo" or "restore"))insertOptimized &= insertReused==edits.Length;
            if(smrOwnerReuse||alternateMode)
            {
                bool history=phase is ("undo" or "redo" or "restore");
                // Percent has no mode-switch reader; there is no duplicate
                // mode owner query to omit in this separate admitted route.
                int expectedOwner=ordinaryPercent?0:phase=="forward_terminal"?1:history?edits.Count(e=>e.Field=="work_sell"):0;
                int expectedInsert=phase=="forward_terminal"?1:history?edits.Length:0;
                smrOwnerOptimized &= smrOwnerReused==expectedOwner;
                insertOptimized &= insertReused==expectedInsert;
                smrOwnerCount+=smrOwnerReused;insertCount+=insertReused;
                // The unrelated addressed-purchase prefix is deliberately
                // ineligible for this ordinary work lane. Require its own
                // actual selected series and no refusal of that series.
                if(phase=="forward_terminal")smrOwnerForward=Delta("estimate_scoped_summary_work_series_sparse_exact")==1&&
                    Delta("estimate_scoped_summary_work_series_sparse_refused")==0&&summarySparse==1&&full==0&&fallback==0&&
                    refusals.All(key=>key=="addressed_cost_prefix_owner_refused");
            }
            tracePrevious=next;
        }
        object? burst=null,queue=null;
        SqlFinancialGraphCommand.FinancialRootSeries? companySeries=null;
        SqlFinancialGraphOriginal? companyBasis=null;
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation[] reserved=[];
        var reservedScopes=new List<SqlWriteScopePlan>();
        bool ExactCommand(SqlWritePreparedCommand command,Edit e)=>
            (company?command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true}:
                command.Adapter is SqlPurchasePriceKeyCommand {RequiresOwnedSummaryWorkJournalProof:true,IsIndependentLiteralPrice:true})&&
            command.Intent.AtomicGroupId is null&&command.Intent.Changes is [var change]&&change.Target==e.Target&&
            change.Expected.Equals(original[(e.Id,e.Field)])&&change.Desired.MatchesNative(e.After);
        bool CompanyHeadPending()=>!company||Member(burst,"Accepted") is ICollection {Count:>0}&&queue is ContractCellSaveQueue {PendingCount:>0};
        SqlWritePreparedCommand[] HeldCommands(int count,bool requireHead=false)
        {
            Need(burst is not null&&ReferenceEquals(burst,State("_scopedCellBurst"))&&ReferenceEquals(queue,State("_scopedQueue"))&&
                queue is ContractCellSaveQueue {Blocked:false}&&!Unsafe()&&History("_scopedUndo").Length==0&&
                ReferenceEquals(source,grid.ItemsSource),"not the same unpublished native FIFO after gesture "+count);
            var accepted=((IEnumerable)Member(burst,"Accepted")!).Cast<object>().ToArray();
            Need(accepted.All(x=>Member(x,"Completion") is Task {IsCompleted:false}),"a held native ACK escaped");
            var commands=accepted.Select(x=>(SqlWritePreparedCommand)Member(x,"Command")!).ToArray();
            if(company)
            {
                // The shared company FIFO prepares each actual command only
                // after its authenticated predecessor ACK. Synchronously issued
                // sealed reservations are the real UI admission for the tail.
                // Do not call them SQL tickets or invent an operation ID.
                var basis=Member(burst,"FinancialRootBasis");
                var series=Member(basis,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
                var originalGraph=Member(basis,"Original") as SqlFinancialGraphOriginal;
                companySeries??=series;companyBasis??=originalGraph;
                Need(series is not null&&originalGraph is not null&&ReferenceEquals(series,companySeries)&&ReferenceEquals(originalGraph,companyBasis),
                    "not the common company financial owner and reservation series");
                var slots=(Member(burst,"FinancialReservations") as IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation>)?.ToArray()??[];
                var pending=Member(burst,"Pending") as ISet<(long,string)>;
                var rowIds=Member(burst,"CompanyRows") as ISet<long>;
                Need(slots.Length==count&&pending is not null&&pending.SetEquals(edits.Take(count).Select(e=>(e.Id,e.Field)))&&
                    rowIds is not null&&rowIds.SetEquals(edits.Take(count).Select(e=>e.Id))&&
                    Member(burst,"Preparation") is Task preparation&&(!preparation.IsCompleted||preparation.IsCompletedSuccessfully&&commands.Length==count)&&
                    commands.Length<=count&&(!requireHead||CompanyHeadPending()),
                    "not all exact independent company reservations held before ACK");
                for(int i=0;i<slots.Length;i++)
                {
                    var slot=slots[i];var e=edits[i];
                    var previous=sameRootPair?slots.Take(i).LastOrDefault(s=>s.Position==e.Id):null;
                    SqlWriteValue ExpectedWork(string field,bool changed)
                    {
                        if(!sameRootPair)return changed&&e.Field==field?SqlWriteValue.From(e.After):original[(e.Id,field)];
                        var earlier=edits.Take(i+(changed?1:0)).LastOrDefault(x=>x.Id==e.Id&&x.Field==field);
                        return earlier is null?original[(e.Id,field)]:SqlWriteValue.From(earlier.After);
                    }
                    bool NativeOperand(SqlMaterialMarkupOriginal operand,bool changed)=>operand.PositionId==e.Id&&
                        operand.ProcurementId is null&&operand.Fact.Value is null&&operand.Quantity?.Equals(original[(e.Id,"qty")])==true&&
                        operand.Sale.Price.Equals(original[(e.Id,"price")])&&operand.Plan.Price.Equals(original[(e.Id,"purchase_price")])&&
                        operand.Sale.Formulas.Equals(original[(e.Id,"formulas")])&&operand.Plan.Formulas.Equals(original[(e.Id,"formulas")])&&
                        operand.WorkCost?.Equals(ExpectedWork("work_cost",changed))==true&&
                        operand.WorkSell?.Equals(ExpectedWork("work_sell",changed))==true;
                    Need(slot.Position==e.Id&&slot.Field==e.Field&&ReferenceEquals(slot.Previous,previous)&&slot.Depth==(previous?.Depth??0)+1&&
                        (previous is null||ReferenceEquals(slot.Before,previous.After))&&
                        (!sameRootPair||series!.OwnsReservation(originalGraph!,slot,previous))&&slot.Change.Target==e.Target&&
                        slot.Change.Expected.Equals(original[(e.Id,e.Field)])&&slot.Change.Desired.MatchesNative(e.After)&&
                        NativeOperand(slot.Before,false)&&NativeOperand(slot.After,true)&&
                        (i>=reserved.Length||ReferenceEquals(slot,reserved[i])),"wrong immutable physical work reservation "+i);
                    if(i>=reservedScopes.Count)
                    {
                        var scope=series!.ReservationScope(originalGraph!,slot);
                        Need(scope is not null&&reservedScopes.All(p=>!p.ConflictsWith(scope)),"company reservation scopes not independent "+i);
                        reservedScopes.Add(scope!);
                    }
                }
                reserved=slots;
                for(int i=0;i<commands.Length;i++)
                    Need(ExactCommand(commands[i],edits[i])&&commands[i].Adapter is SqlFinancialGraphCommand graph&&
                        series!.OwnsCommand(graph,originalGraph!,edits[i].Id,edits[i].Field,slots[i])&&
                        commands[i].DomainScope.Requests.SequenceEqual(reservedScopes[i].Requests)&&
                        commands.Take(i).All(c=>!c.DomainScope.ConflictsWith(commands[i].DomainScope)),"wrong prepared company work command "+i);
            }
            else
            {
                Need(queue is ContractCellSaveQueue {PendingCount:>0}&&accepted.Length==count,"not all exact ordinary commands pending before first ACK");
                for(int i=0;i<commands.Length;i++)
                    Need(ExactCommand(commands[i],edits[i])&&commands.Take(i).All(c=>!c.DomainScope.ConflictsWith(commands[i].DomainScope)),
                        "not exact disjoint common work command "+i);
            }
            Need(commands.Select(c=>c.Intent.OperationId).Distinct().Count()==commands.Length,"native command IDs not unique");
            return commands;
        }
        var coldProfile=RuntimeSummaryWorkColdProfile.IsProfile(instantPair)?new RuntimeSummaryWorkColdProfile():null;
        using var notifySeries=RuntimeSummaryWorkColdProfile.NotifyPairEnabled?new RuntimeSummaryWorkColdProfile.NotifySeries(
            grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.IsTotalRow||r.IsSystemHeader&&groupMembers.ContainsKey(r.SystemId))):null;
        var immediateFrames=new List<(double Editor,bool Paint,bool Group,bool Total,int Tiles)>();
        var sparseLabelCounts=new List<int>();
        (bool Group,bool Total,int Tiles) VisibleWorkFrame(int i)
        {
            var frame=frames[i+1];var amounts=CostSummaryAmounts.Calculate(frame);
            var position=Row(edits[i].Id);var group=grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsSystemHeader&&r.SystemId==position.SystemId);
            var members=frame.Rows.Where(r=>groupMembers[group.SystemId].Contains(r.Id)).ToArray();
            bool head=Paint(group).SequenceEqual(Values(members.Sum(r=>r.MCost),members.Sum(r=>r.MSell),members.Sum(r=>r.WCost),members.Sum(r=>r.WSell)));
            bool total=Paint(grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow)).SequenceEqual(Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell));
            (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
                ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
            return(head,total,tiles.Count(t=>panel.FindName(t.Item1) is TextBlock value&&value.IsVisible&&value.Text==Money.Format(t.Item2)));
        }
        var times=new List<(double Next,double Enter,bool RowPaint)>();var nextClock=Stopwatch.StartNew();SqlWritePreparedCommand[] held=[];
        if(Work1Requested)
        {
            // Consume the exact fixture only after all native seed and opening
            // proofs succeeded, and before the first held transaction or input.
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Work1Attempt)!);
            using var marker=new System.IO.FileStream(Work1Attempt,System.IO.FileMode.CreateNew,System.IO.FileAccess.Write);
            System.Text.Json.JsonSerializer.Serialize(marker,new{database,databaseGuid,deployment,epoch,document,StartedUtc=DateTime.UtcNow});
            marker.Flush(flushToDisk:true);
            Console.WriteLine("SUMMARY_WORK_WORK1_ATTEMPT exact=true no_replay=true");
        }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0 AND (p.work_cost=@cost OR (p.work_cost IS NULL AND @cost IS NULL)) AND (p.work_sell=@sell OR (p.work_sell IS NULL AND @sell IS NULL)) AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions c WHERE c.parent_id=p.id)",conn,tx);
                hold.Parameters.AddWithValue("@id",edits[0].Id);hold.Parameters.AddWithValue("@doc",document);
                hold.Parameters.Add("@cost",SqlDbType.Float).Value=original[(edits[0].Id,"work_cost")].Value??DBNull.Value;
                hold.Parameters.Add("@sell",SqlDbType.Float).Value=original[(edits[0].Id,"work_sell")].Value??DBNull.Value;
                hold.CommandTimeout=5;
                Need(Convert.ToInt64(hold.ExecuteScalar(),CultureInfo.InvariantCulture)==edits[0].Id,"first exact writer row not locked");
                nextClock.Restart();
                for(int i=0;i<edits.Length;i++)
                {
                    Gesture(edits[i],i);
                    if(i==0){burst=State("_scopedCellBurst");queue=State("_scopedQueue");}
                    using(RuntimeLargeSummaryWorkInputChecks.MeasureCheck(i))held=HeldCommands(i+1);
                }
                var paintClock=Stopwatch.StartNew();
                Program.PumpUntil(()=>Unsafe()||ExactPaint(edits.Length,pending:true)&&CompanyHeadPending()||paintClock.Elapsed>TimeSpan.FromSeconds(3),"combined visible native work sums before SQL release");
                ReportPaint(edits.Length,"held");
                Need(ExactPaint(edits.Length,pending:true),"combined row/group/total/six tiles missing before ACK");
                held=HeldCommands(edits.Length,requireHead:true);
                Console.WriteLine($"SUMMARY_WORK_BURST_PENDING edits={edits.Length} company={company} reserved_company={reserved.Length} actual_prepared_before_ack={held.Length} one_fifo=true all_no_ack=true exact_row_group_total_six_tiles=true combined_render_ms={paintClock.Elapsed.TotalMilliseconds:F1}");
                foreach(var e in edits)
                {
                    var row=Row(e.Id);var col=Column(e.Column);grid.ScrollIntoView(row,col);grid.UpdateLayout();
                    Need(VisibleText(ScopedEnterHarness.VisibleCell(grid,row,col)).Contains(Money.Format((decimal)e.After)),"actual unit template missing value "+e.Id);
                    var amount=frames[^1].Rows.Single(r=>r.Id==e.Id);var money=Sum(e.Field=="work_cost"?amount.WCost:amount.WSell);
                    var sumCol=Column(e.SumColumn);grid.ScrollIntoView(row,sumCol);grid.UpdateLayout();
                    Need(VisibleText(ScopedEnterHarness.VisibleCell(grid,row,sumCol)).Contains(money),"actual work amount template missing value "+e.Id);
                }
                held=HeldCommands(edits.Length,requireHead:true);
                ReportTrace("held");
                VerifyColdOracle();
                notifySeries?.Finish();
            }
            catch
            {
                ReportInputs();
                RuntimeLargeSummaryWorkInputChecks.ReportDiagnostics();
                coldProfile?.Report();
                ReportTrace("partial_held");
                Console.WriteLine($"SUMMARY_WORK_BURST_PARTIAL committed_gestures={times.Count} reserved_company={(Member(burst,"FinancialReservations") as ICollection)?.Count} pending_commands={(Member(burst,"Accepted") as ICollection)?.Count} queue_pending={(queue as ContractCellSaveQueue)?.PendingCount} unsafe={Unsafe()} no_retry=true");
                throw;
            }
            finally{tx.Rollback();}
        }
        // No retries, even if a gesture or paint failed. The held lock is always
        // released; the disposable fixture is inspected by the coordinator.
        Program.PumpUntil(()=>Unsafe()||Idle(),"work FIFO native settle");
        var confirmed=History("_scopedUndo");var opIds=new HashSet<Guid>();
        Need(!Unsafe()&&confirmed.Length==edits.Length&&History("_scopedRedo").Length==0,"individual confirmed undo steps missing");
        var desired=new Dictionary<(long,string),SqlWriteValue>(original);
        for(int i=0;i<edits.Length;i++)
        {
            var cmd=confirmed[i].Command;var e=edits[i];
            Need(ExactCommand(cmd,e)&&(i>=held.Length||cmd.Intent.OperationId==held[i].Intent.OperationId)&&
                confirmed.Take(i).All(c=>!c.Command.DomainScope.ConflictsWith(cmd.DomainScope)),"confirmed native command not from exact disjoint held input");
            if(company)Need(companySeries is not null&&companyBasis is not null&&reserved.Length==edits.Length&&
                cmd.Adapter is SqlFinancialGraphCommand graph&&companySeries.OwnsCommand(graph,companyBasis,e.Id,e.Field,reserved[i])&&
                reservedScopes.Count==edits.Length&&cmd.DomainScope.Requests.SequenceEqual(reservedScopes[i].Requests),
                "company terminal command did not consume its actual UI reservation");
            VerifyReceipt(confirmed[i],e,false);desired[(e.Id,e.Field)]=SqlWriteValue.From(e.After);
        }
        Confirm(desired);Need(ExactPaint(edits.Length),"settled native work paint differs");
        ReportTrace("forward_terminal");
        for(int i=edits.Length-1;i>=0;i--)HistoryAction(true,i,i);
        ReportTrace("undo");
        for(int i=0;i<edits.Length;i++)HistoryAction(false,i,i+1);
        ReportTrace("redo");
        for(int i=edits.Length-1;i>=0;i--)HistoryAction(true,i,i);
        ReportTrace("restore");
        Confirm(original);
        Need(opIds.Count==edits.Length*4&&JournalCount()==opIds.Count&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==edits.Length,"exact individual journal receipts and restore required");
        ReportInputs();
        RuntimeLargeSummaryWorkInputChecks.ReportDiagnostics();
        Need(RuntimeLargeSummaryWorkInputChecks.SharedDisplayVerified(),"one canonical single-work display consumed twice without remapping");
        if(ordinaryPercent)Console.WriteLine($"SUMMARY_WORK_PERCENT_PARENT phase=restored exact={ExactPercentParent()} materials={openingParentTotals.Materials} canonical_smr={openingParentTotals.Smr} percent=7.5");
        double maxEnter=times.Max(t=>t.Enter),maxNext=times.Skip(1).Max(t=>t.Next);
        double warmEnter=times.Skip(1).Max(t=>t.Enter);bool immediate=times.All(t=>t.RowPaint);
        static double P95(IEnumerable<double> values)
        {
            var sorted=values.Order().ToArray();return sorted[(int)Math.Ceiling(sorted.Length*0.95)-1];
        }
        if(large)Console.WriteLine($"SUMMARY_WORK_LARGE_LATENCY roots={expectedNativeRoots} edits={edits.Length} enter_p95_ms={P95(times.Select(t=>t.Enter)):F1} enter_max_ms={maxEnter:F1} warm_enter_p95_ms={P95(times.Skip(1).Select(t=>t.Enter)):F1} warm_enter_max_ms={warmEnter:F1} next_p95_ms={P95(times.Skip(1).Select(t=>t.Next)):F1} next_max_ms={maxNext:F1} timing_kind={(RuntimeLargeSummaryWorkInputChecks.Diagnostic?"buffered_native_phases":"clean")}");
        bool cleanTiming=maxEnter<500&&maxNext<500;
        bool allSmrOwners=smrOwnerOptimized&&smrOwnerCount==(ordinaryPercent?0:ordinarySum?10:46)&&insertCount==(alternateMode?19:91);
        bool pass=immediate&&(traceMode?traceReadable:cleanTiming)&&(!(companyHistory||ordinaryHistory)||historyOptimized)&&(!insertReuse||insertOptimized)&&
            (!(smrOwnerReuse||alternateMode)||smrOwnerForward&&insertOptimized&&allSmrOwners&&opIds.Count==(alternateMode?24:120))&&ExactPercentParent();
        if(traceMode)Console.WriteLine($"SUMMARY_WORK_TRACE_RESULT actual_markers_readable={traceReadable} immediate_count={immediateTraceCount} immediate_all_markers={immediateTraceCount>=edits.Length} forward_sparse_exact={forwardSparse} history_sparse_all={historyOptimized} insert_reuse_all={insertOptimized} smr_owner_selected_forward={smrOwnerForward} smr_owner_reuse_all={allSmrOwners} smr_owner_count={smrOwnerCount} insert_reuse_count={insertCount} timing_kind=diagnostic_io_not_benchmark");
        Console.WriteLine($"SUMMARY_WORK_BURST_RESULT mode={mode} client_smr_mode={expectedSmrMode} edits={edits.Length} company={company} physical_roots={ids.Length} same_root_pair={sameRootPair} journal={opIds.Count} exact_native=true exact_restore=true own_undo_redo=true immediate_all_rows={immediate} enter_max_ms={maxEnter:F1} warm_enter_max_ms={warmEnter:F1} next_max_ms={maxNext:F1} under_50ms={maxEnter<50&&maxNext<50} warm_under_50ms={warmEnter<50&&maxNext<50} timing_kind={(RuntimeLargeSummaryWorkInputChecks.Diagnostic?"buffered_native_phases":StartupTrace.Enabled?"diagnostic_io":"clean")} pass={pass}");
        if(instantPair is not null)
        {
            var n=immediateFrames.Count(v=>v.Paint);
            Console.WriteLine($"SMR062_RETURN side={instantPair} gestures={immediateFrames.Count} complete_frames_at_enter={n} first_enter_ms={times[0].Enter:F2} warm_enter_p95_ms={P95(times.Skip(1).Select(t=>t.Enter)):F2} next_editor_p95_ms={P95(immediateFrames.Skip(1).Select(t=>t.Editor)):F2} next_editor_max_ms={immediateFrames.Skip(1).Max(t=>t.Editor):F2} receipts={opIds.Count} native_restore=true");
            for(int i=0;i<immediateFrames.Count;i++)
            {
                var f=immediateFrames[i];Console.WriteLine($"SMR062_FRAME gesture={i+1} editor_ms={f.Editor:F2} enter_ms={times[i].Enter:F2} row={times[i].RowPaint} group={f.Group} total={f.Total} tiles={f.Tiles}/6");
            }
            if(instantPair is "after" or "profile-after")pass &= n==edits.Length;
            coldProfile?.Report();
            if(notifySeries is not null)pass &= notifySeries.Report(instantPair,edits.Length,groupMembers.Count+1);
        }
        if(largeSlots is not null)
        {
            var n=immediateFrames.Count(v=>v.Paint);
            Console.WriteLine($"LARGE_SUMMARY_SLOT_RETURN side={largeSlots} gestures={immediateFrames.Count} complete_frames_at_enter={n} first_enter_ms={times[0].Enter:F2} warm_enter_p95_ms={P95(times.Skip(1).Select(t=>t.Enter)):F2} next_editor_gesture_p95_ms={P95(immediateFrames.Skip(1).Select(t=>t.Editor)):F2} next_editor_gesture_max_ms={immediateFrames.Skip(1).Max(t=>t.Editor):F2} receipts={opIds.Count} native_restore=true");
            pass &= n==edits.Length&&RuntimeLargeSummaryWorkInputChecks.ReportSlotPair(sparseLabelCounts);
        }
        return pass?0:1;

        void ReportInputs()
        {
            for(int i=0;i<times.Count;i++)Console.WriteLine($"SUMMARY_WORK_BURST_INPUT row={edits[i].Id} field={edits[i].Field} enter_return_ms={times[i].Enter:F1} {(i==0?"first_editor_ms":"enter_to_next_editor_ms")}={times[i].Next:F1} immediate_row_money={times[i].RowPaint}");
        }
        void Gesture(Edit e,int index)
        {
            long gestureStart=Stopwatch.GetTimestamp();
            using var probe=coldProfile?.Gesture(grid,e.Id,e.Field,index)??RuntimeLargeSummaryWorkInputChecks.BeginGesture(grid,e.Id,e.Field,index);
            EstimateView.SummaryRow row;DataGridColumn col;
            using(probe?.Phase("row_lookup")){row=Row(e.Id);col=Column(e.Column);}
            if(probe is not null)probe.TargetVisible(ScopedEnterHarness.VisibleCell(grid,row,col) is not null);
            using(probe?.Phase("scroll_into_view"))grid.ScrollIntoView(row,col);
            using(probe?.Phase("update_layout"))grid.UpdateLayout();
            DataGridCell cell;
            using(probe?.Phase("cell_lookup"))cell=ScopedEnterHarness.VisibleCell(grid,row,col)??throw new InvalidOperationException("Missing real cell "+e.Id);
            var input=e.After.ToString("R",CultureInfo.InvariantCulture);
            using(probe?.Phase("click"))
            {
                GridEditingChecks.Click(cell,1);
                Need(cell.IsKeyboardFocusWithin&&!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col),"single click missed "+e.Id);
            }
            TextBox? editor;
            using(probe?.Phase("first_symbol"))
            {
                var typed=GridEditingChecks.TypeAtCell(cell,input[..1]);editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                Need(typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input[..1],"first key refused "+e.Id+" "+e.Field);
            }
            var editorMs=Stopwatch.GetElapsedTime(gestureStart).TotalMilliseconds;
            var ready=nextClock.Elapsed.TotalMilliseconds;
            using(probe?.Phase("composition"))
            {
                if(input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,input[1..]));
                Need(editor!.Text==input&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col),"editor lost input "+e.Id);
            }
            int commits=0;bool canceled=false;
            void End(object? _,DataGridCellEditEndingEventArgs args)
            {if(ReferenceEquals(args.Row.Item,row)&&ReferenceEquals(args.Column,col)&&args.EditAction==DataGridEditAction.Commit){commits++;canceled|=args.Cancel;}}
            using var coldCommit=coldProfile?.ObserveCommit(grid,row,
                grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsSystemHeader&&r.SystemId==row.SystemId),
                grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow));
            grid.CellEditEnding+=End;
            coldCommit?.Begin();
            var enterClock=Stopwatch.StartNew();
            try{using(probe?.Phase("enter_route"))ScopedEnterHarness.Enter(grid,probe is null?null:probe.RecordPhase);}
            finally{coldCommit?.Finish();grid.CellEditEnding-=End;}
            var elapsed=enterClock.Elapsed.TotalMilliseconds;nextClock.Restart();
            bool instant;
            using(probe?.Phase("immediate_oracle"))
            {
                Need(commits==1&&!canceled&&!cell.IsEditing,"Enter did not commit exactly once "+e.Id);
                var native=frames[index+1].Rows.Single(r=>r.Id==e.Id);
                instant=Paint(row).SequenceEqual(Values(native.MCost,native.MSell,native.WCost,native.WSell));
                if(sameRootPair)
                {
                    var units=Units(native,heldRow:true);
                    instant&=row.PreviewWorkCostText==units.Cost&&row.PreviewWorkSellText==units.Sell;
                }
            }
            // Do not yield the dispatcher: row, group, total and six live tiles must
            // already agree with the independent native prefix when Enter returns.
            // Report the new gesture's own editor latency separately from the QA oracle.
            if(instantPair is not null||largeSlots is not null)
            {
                var status=VisibleWorkFrame(index);
                // Large fixture validates this touched row, its entire group,
                // total and six live tiles now, and the complete 30-row
                // accumulated image under SQL hold. Do not add a 30x full
                // DataGrid scan to the next-editor diagnostic.
                immediateFrames.Add((editorMs,largeSlots is null?ExactPaint(index+1,pending:true):
                    instant&&status.Group&&status.Total&&status.Tiles==6,status.Group,status.Total,status.Tiles));
                if(largeSlots is not null)
                {
                    var frame=State("_ordinaryWorkFrame");
                    int expected=edits.Take(index+1).Select(e=>Convert.ToInt64(original[(e.Id,"system_id")].Value,CultureInfo.InvariantCulture)).Distinct().Count()+1;
                    Need(ReferenceEquals(Member(frame,"Burst"),State("_scopedCellBurst")) &&
                        ReferenceEquals(Member(frame,"Baseline"),State("_summaryAggregateBaseline")) &&
                        Member(frame,"Prefix") is ICollection prefix && prefix.Count==index+1 &&
                        Member(Member(Member(frame,"Image"),"Labels"),"Count") is int count && count==expected,
                        "exact sparse frame/labels not published for slot profile "+(index+1));
                    sparseLabelCounts.Add(expected);
                }
            }
            times.Add((ready,elapsed,instant));
        }
        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,Edit e,bool inverse)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;
            var before=original[(e.Id,e.Field)];var after=SqlWriteValue.From(e.After);
            Need((company?cmd.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true}:cmd.Adapter is SqlPurchasePriceKeyCommand)&&
                opIds.Add(cmd.Intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt is not null&&
                receipt.Changes is [var change]&&change.Target==e.Target&&change.Before.Equals(inverse?after:before)&&change.After.Equals(inverse?before:after),"exact own work receipt mismatch "+e.Id);
            if(company)Need(cmd.Adapter is SqlFinancialGraphCommand graph&&graph.OwnFinancialRootValue(receipt!,session) is {} scalar&&
                scalar.Target==e.Target&&scalar.Before.Equals(inverse?after:before)&&scalar.After.Equals(inverse?before:after),"company addressed native receipt proof mismatch");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
            using var r=sql.ExecuteReader();
            Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&r.GetInt32(1)==SqlWriteReceiptCodec.Version&&
                r.GetByte(2)==1&&!r.IsDBNull(3)&&SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&!r.Read(),"actual journal mismatch");
        }
        void HistoryAction(bool undo,int index,int prefix)
        {
            var from=undo?"_scopedUndo":"_scopedRedo";var to=undo?"_scopedRedo":"_scopedUndo";int n=History(from).Length,m=History(to).Length;
            var button=(Button)page.FindName(undo?"UndoButton":"RedoButton");Need(n>0&&button.IsEnabled,"real own inverse unavailable");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>Unsafe()||Idle()&&History(from).Length==n-1,"real own "+(undo?"Undo":"Redo"));
            Need(!Unsafe()&&History(from).Length==n-1&&History(to).Length==m+1,"own history not moved exactly once");
            var e=edits[index];VerifyReceipt(History(to)[^1],e,undo);desired[(e.Id,e.Field)]=undo?original[(e.Id,e.Field)]:SqlWriteValue.From(e.After);
            Confirm(desired);Need(ExactPaint(prefix),"exact own inverse dependent paint mismatch "+e.Id);
        }
        void Confirm(IReadOnlyDictionary<(long,string),SqlWriteValue> expected)
        {
            var actual=ReadRows();Need(actual.Count==expected.Count&&expected.All(x=>actual.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"native work or untouched field changed");
        }
        long JournalCount()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
            return Convert.ToInt64(sql.ExecuteScalar(),CultureInfo.InvariantCulture);
        }
        Dictionary<(long,string),SqlWriteValue> ReadRows()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            // All native columns in the reviewed positions table, plus the
            // protected dependency counts and unchanged contract terms.
            using var sql=new SqlCommand("""
                SELECT p.id,p.system_id,p.parent_id,p.catalog_item_id,p.num,p.name,p.unit,p.qty,p.price,p.purchase_price,
                    p.note,p.extra_json,p.source_row,p.[order],p.out_of_kp,p.formulas,p.stage_src,p.area_manual,p.work_price,
                    p.cost_note,p.cost_color,p.work_sell,p.work_cost,p.basis,
                    (SELECT COUNT_BIG(*) FROM dbo.procurement pr WHERE pr.position_id=p.id) procurement_count,
                    (SELECT COUNT_BIG(*) FROM dbo.positions child WHERE child.parent_id=p.id) child_count,
                    (SELECT COUNT_BIG(*) FROM dbo.positions linked WHERE linked.stage_src=p.id) linked_count,
                    (SELECT COUNT_BIG(*) FROM dbo.act_lines al WHERE al.position_id=p.id) act_count,
                    (SELECT COUNT_BIG(*) FROM dbo.shipment_lines sl WHERE sl.position_id=p.id) shipment_count,
                    (SELECT COUNT_BIG(*) FROM dbo.movements m WHERE m.position_id=p.id) movement_count
                FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
                SELECT c.id,c.object_id,c.company_id,c.kind,c.form,c.stage_of,c.agreement_id,c.base_contract_id,c.smr_mode,c.vat_rate,
                    c.locked,c.smr_amount,c.smr_percent,c.transport_amount,c.pnr_amount,c.discount_percent,
                    (SELECT COUNT_BIG(*) FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id) linked_count,
                    (SELECT COUNT_BIG(*) FROM dbo.acts a WHERE a.contract_id=c.id) act_count
                FROM dbo.contracts c WHERE c.id=@doc;
                """,conn,tx);
            sql.Parameters.AddWithValue("@doc",document);var rows=new Dictionary<(long,string),SqlWriteValue>();
            using(var r=sql.ExecuteReader())
            {
                while(r.Read())
                {
                    var id=Convert.ToInt64(r.GetValue(0),CultureInfo.InvariantCulture);
                    for(int i=1;i<r.FieldCount;i++)rows.Add((id,r.GetName(i)),SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i)));
                }
                Need(r.NextResult()&&r.Read(),"native owner missing from exact read");
                var currentOwner=new Dictionary<string,SqlWriteValue>();
                for(int i=0;i<r.FieldCount;i++)currentOwner.Add(r.GetName(i),SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i)));
                Need(!r.Read()&&!r.NextResult(),"unexpected native owner/image");
                if(nativeOwner is null)nativeOwner=currentOwner;
                else Need(currentOwner.Count==nativeOwner.Count&&nativeOwner.All(x=>currentOwner.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"native contract terms changed by planning edit");
            }
            tx.Commit();return rows;
        }
    }
    private static IEnumerable<string> VisibleText(DependencyObject? element)
    {
        if(element is null)yield break;
        if(element is TextBlock {IsVisible:true} label)yield return label.Text;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)foreach(string text in VisibleText(VisualTreeHelper.GetChild(element,i)))yield return text;
    }
}
