using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native non-sum mode disproves only the ordinary sales opening query;
// the normal Totals -> Summary handoff still owns its existing exact rows.
internal static class RuntimeTotalsSummaryMetadataChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TOTALS_SUMMARY_METADATA: "+why);}
    private static string Sum(decimal x)=>Math.Abs(x)>=0.005m?Money.Format(x):"";
    private static string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>
        [Sum(mc),Sum(ms),Sum(wc),Sum(ws),Sum(mc+wc+oc),Sum(ms+ws+os)];
    private static string[] Paint(EstimateView.SummaryRow row)=>
        [row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,row.ShownMoney.Value.WCostText,
            row.ShownMoney.Value.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        const string db="GmcSmetaPilot_Test_Dot_TotalsSummaryMetadata_20261226",deploy="4250c6846e514e2b829a128b8fd21b04";
        Guid guid=Guid.Parse("078251a4-1966-440c-9ddf-59cd7e6ade42"),epoch=Guid.Parse("e784822c-b434-45a7-8415-173bc91a6041");
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_TOTALS_SUMMARY_METADATA_READONLY")=="1" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM")=="1" &&
            Environment.GetEnvironmentVariable("GMC_S01_DIAGNOSTIC_CASE_ID")!="ordinary_sale_opening" &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==db && document==30072 &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var suppliedGuid) && suppliedGuid==guid &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH"),out var suppliedEpoch) && suppliedEpoch==epoch &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==deploy &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) && StartupTrace.Enabled,"exact clean native pos fixture only");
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
        var parentFinancial=State("_scopedEstimateFinancial");
        var original=Member(parentFinancial,"Original") as SqlFinancialGraphOriginal;
        var revision=page.ServerRevision;
        Need(Journal()==0 && floor is {IsPartial:false} && floor.ProtocolEpoch==epoch &&
            doc is {Locked:false,MoneyFromStages:false,SmrMode:"pos"} && doc.PositionsInOrder.Count==47 &&
            SqlOrdinarySaleOpening.MayProbe(State("_doc") as DocRow,document,doc.MoneyFromStages) &&
            original is not null && original.FixtureNonce==nonce && ReferenceEquals(Member(parentFinancial,"Cursor"),floor) &&
            original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Contract,document,"smr_mode"),out var mode) && mode.MatchesNative("pos") &&
            original.Graph.HasCompleteNativeSnapshot && !Unsafe() && State("_costTotalsData") is null && State("_costSummaryData") is null,
            "exact native parent/old ordinary hint/SMR negative or unopened tabs missing");
        bool Current()=>!Unsafe() && ReferenceEquals(doc,State("_estimate")) && ReferenceEquals(floor,State("_scopedCursor")) && revision==page.ServerRevision;
        var timer=Stopwatch.StartNew();
        ((RadioButton)page.FindName("TotalsModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()|| State("_totalsLoading") is false &&
            State("_costTotalsData") is CostTotalsData && Equals(State("_totalsRevision"),revision),"first actual Totals authority");
        var totalsMs=timer.Elapsed.TotalMilliseconds;
        var read=State("_totalsPublishedRead") as SqlServerCostTotals.OwnedTotals;
        var opening=read?.Opening;
        var data=opening?.Data;
        var amounts=opening?.SameOpeningAmounts;
        var totals=State("_costTotalsData") as CostTotalsData;
        var article=State("_scopedTotalsGridOriginal") as SqlTotalsArticleOriginal;
        Need(Current() && read is not null && read.Cursor.IsSameCompletedCheckpoint(floor) &&
            totals is not null && ReferenceEquals(read.Totals,totals) && data is {Rows.Count:47} &&
            amounts is {Exact:true} && ReferenceEquals(amounts.Data,data) && opening!.OrdinarySales is null &&
            article is not null && ReferenceEquals(read.Original,article) && data.DocumentTotals==doc!.Totals &&
            State("_costSummaryData") is null,"complete native Totals packet/actual original missing");
        var totalsView=(EstimateTotalsPanel)((Border)page.FindName("TotalsPanel")).Child;
        var lines=totalsView.TotalsGrid.Items.OfType<EstimateView.TotalsRow>().Where(r=>r.Kind=="line").ToArray();
        Need(lines.Length==7 && lines.Zip(totals!.Lines).All(x=>x.First.Key==x.Second.Key &&
            x.First.CostText==TotalsDisplayPolicy.MoneyText(x.Second.Cost) && x.First.SellText==TotalsDisplayPolicy.SellText(x.Second.Sell)),
            "actual first Totals seven financial lines differ");
        timer.Restart();
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe() || State("_summaryLoading") is false &&
            State("_costSummaryData") is CostSummaryData && Equals(State("_summaryRevision"),revision),"first actual Summary publication");
        var summaryMs=timer.Elapsed.TotalMilliseconds;
        var sumCursor=State("_scopedSummaryCursor") as SqlWriteFeedCursor;
        var fresh=State("_scopedSummaryArticles") as SqlTotalsArticleOriginal;
        Need(Current() && sumCursor is not null && sumCursor.IsSameCompletedCheckpoint(read!.Cursor) &&
            ReferenceEquals(floor,State("_scopedSummaryOwner")) && ReferenceEquals(data,State("_costSummaryData")) &&
            ReferenceEquals(amounts,State("_summaryPublishedAmounts")) && ReferenceEquals(opening!.Rules,State("_scopedSummaryTotalsRules")) &&
            fresh is not null && fresh.ProtocolEpoch==epoch && fresh.ContractId==document && !ReferenceEquals(fresh,article) &&
            State("_scopedSummaryNumbers") is not null,"borrowed native source/amounts or separate current Summary roles missing");
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=(DataGrid)panel.FindName("SummaryGrid");
        var rows=grid.Items.OfType<EstimateView.SummaryRow>().ToArray();
        var native=data!.Rows.ToDictionary(x=>x.Id);
        var leaves=rows.Where(r=>r.IsPositionRow && r.MemberIds.Length==1).ToArray();
        Need(grid.IsVisible && leaves.Length==47 && leaves.All(r=>
        {
            var p=native[r.MemberIds[0]];
            return r.Name==p.Name && r.Unit==p.Unit && r.QtyText==NumberText.QtyText(p.Qty) &&
                Paint(r).SequenceEqual(Values(p.MCost,p.MSell,p.WCost,p.WSell));
        }),"actual Summary leaf values differ");
        var groups=rows.Where(r=>r.IsSystemHeader&&r.MemberIds.Length>0).ToArray();
        Need(groups.Length>0&&groups.All(g=>
        {
            var members=g.MemberIds.Select(id=>native[id]).ToArray();
            return Paint(g).SequenceEqual(Values(members.Sum(r=>r.MCost),members.Sum(r=>r.MSell),members.Sum(r=>r.WCost),members.Sum(r=>r.WSell)));
        }),"actual Summary group values differ");
        var money=CostSummaryAmounts.Calculate(data);
        var total=rows.SingleOrDefault(r=>r.IsTotalRow);
        (string Name,decimal Value)[] tiles=[("SummaryTileMatValue",money.DocumentMaterialSell),("SummaryTileWorkValue",money.WorkSell),
            ("SummaryTileCostValue",money.TotalCost),("SummaryTileSellValue",money.DocumentSell),
            ("SummaryTileMatMarginValue",money.MaterialMargin),("SummaryTileWorkMarginValue",money.WorkMargin)];
        Need(total is not null&&Paint(total).SequenceEqual(Values(money.MaterialCost,money.MaterialSell,money.WorkCost,money.WorkSell,money.OtherCost,money.OtherSell)) &&
            tiles.All(t=>panel.FindName(t.Name) is TextBlock value&&value.Text==Money.Format(t.Value)),"canonical Summary total or tiles differ");
        // Production counts before independent old-path/terms oracle.
        string trace=Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")!;
        var marks=System.IO.Directory.GetFiles(trace,$"startup-{Environment.ProcessId}-*.csv").SelectMany(System.IO.File.ReadLines).ToArray();
        var phases=System.IO.Directory.GetFiles(trace,$"performance-{Environment.ProcessId}-*.csv").SelectMany(System.IO.File.ReadLines).ToArray();
        int Count(string key)=>marks.Count(s=>s.Contains(","+key+",",StringComparison.Ordinal));
        var summaries=phases.Count(s=>s.Contains(",cost_summary_sql_and_mapping,",StringComparison.Ordinal));
        int omitted=Count("totals_ordinary_sale_opening_known_non_sum_skipped"), saleSql=Count("totals_ordinary_sale_opening_sql")+Count("summary_ordinary_sale_opening_sql"),
            borrowed=Count("summary_native_opening_borrowed"),amountsReuse=Count("summary_native_opening_amounts_reused");
        Need(summaries==1&&omitted==1&&saleSql==0&&borrowed==1&&amountsReuse==1,
            $"production reads: summary={summaries} omitted={omitted} raw_sale_sql={saleSql} borrowed={borrowed} amounts={amountsReuse}");
        var verified=SqlFeedSnapshot.RunOwnedSchema32OnWorker(connection,nonce,(conn,tx,ct)=>
        {
            var current=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:sumCursor);
            Need(current.MatchesDisplayFloor(sumCursor!,State("_summaryFeedKinds") as IReadOnlySet<string>),"oracle floor changed");
            using(var cmd=new SqlCommand("SELECT smr_mode FROM dbo.contracts WHERE id=@id",conn,tx))
            {
                cmd.Parameters.AddWithValue("@id",document);
                Need(Equals(cmd.ExecuteScalar(),"pos"),"native mode not pos");
            }
            var (actual,rules)=Totals.ReadOneWithRules(conn,document,ct,tx,32);
            return actual;
        },default);
        Need(verified==data.DocumentTotals&&Current()&&Journal()==0,"native contract total/journal changed");
        Console.WriteLine($"TOTALS_SUMMARY_METADATA_RESULT summary_reads={summaries} impossible_header_old=1 actual={saleSql} omitted={omitted} native_data_reused={borrowed} amounts_reused={amountsReuse} exact_totals=True exact_leaves={leaves.Length} exact_groups={groups.Length} exact_tiles=True journal=0 totals_ms={totalsMs:F1} summary_ms={summaryMs:F1} pass=True");
        return 0;
    }
}
