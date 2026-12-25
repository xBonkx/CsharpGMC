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

// A real first Summary -> first Totals visit, no edit, hold, fake projection
// or DML. Old summary metadata is not the independent fresh writer role.
internal static class RuntimeSummaryTotalsMetadataChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("SUMMARY_TOTALS_METADATA: "+why);}

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        const string database="GmcSmetaPilot_Test_Dot_SummaryTotalsMetadata_20261226",deploy="652cc8b93e5b498790f172ca9ed8df9c";
        Guid guid=Guid.Parse("d6d1865f-9b13-4c47-850e-7d3f877e6881"),epoch=Guid.Parse("95a3ad63-a744-4807-a45b-8e30c6fcd6d9");
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_TOTALS_METADATA_READONLY")=="1" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM")=="1" &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==database && document==30072 &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var suppliedGuid) && suppliedGuid==guid &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH"),out var suppliedEpoch) && suppliedEpoch==epoch &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==deploy &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) && StartupTrace.Enabled,"exact reviewed disposable fixture only");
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
            doc is {Locked:false,MoneyFromStages:false} && doc.PositionsInOrder.Count==47 && !Unsafe() &&
            State("_costSummaryData") is null && State("_costTotalsData") is null,"fresh exact ordinary owner and both unopened cost tabs");
        bool Current()=>!Unsafe() && ReferenceEquals(floor,State("_scopedCursor")) &&
            ReferenceEquals(doc,State("_estimate")) && revision==page.ServerRevision;
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()|| State("_summaryLoading") is false &&
            State("_costSummaryData") is CostSummaryData && Equals(State("_summaryRevision"),revision),"real first Summary authority");
        var data=State("_costSummaryData") as CostSummaryData;
        var cursor=State("_scopedSummaryCursor") as SqlWriteFeedCursor;
        var rules=State("_scopedSummaryTotalsRules") as TagRules;
        var amounts=State("_summaryPublishedAmounts") as CostSummaryAmounts.Snapshot;
        var header=State("_summaryTotalsDisplay") as SqlServerCostTotals.OwnedSummaryDisplay;
        var summaryArticle=State("_scopedSummaryArticles") as SqlTotalsArticleOriginal;
        Need(Current() && data is {Rows.Count:47} && cursor is not null && cursor.IsSameCompletedCheckpoint(floor!) &&
            rules is not null && amounts is {Exact:true} && ReferenceEquals(amounts.Data,data) &&
            header is not null && ReferenceEquals(header.Data,data) && ReferenceEquals(header.Cursor,cursor) &&
            header.Nonce==nonce && summaryArticle is not null && State("_costTotalsData") is null,
            $"exact native Summary metadata missing: rows={data?.Rows.Count} cursor={cursor is not null} exact={amounts?.Exact} metadata={header is not null} article={summaryArticle is not null}");
        var saved=header!.Metadata;
        Need(saved is {Locked:false,StageOf:null,FromStages:false,SmrMode:"pos",TransportAmount:20000m,TransportCost:14688.9m,
            PnrAmount:20000m,PnrCost:null,Consumables:null,Other:null,Reserve:null},"exact native fixture metadata (including SQL NULL) changed");
        var timer=Stopwatch.StartNew();
        ((RadioButton)page.FindName("TotalsModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe() || State("_totalsLoading") is false &&
            State("_costTotalsData") is CostTotalsData && Equals(State("_totalsRevision"),revision),"first actual Totals authority");
        var ms=timer.Elapsed.TotalMilliseconds;
        var actual=State("_costTotalsData") as CostTotalsData;
        var published=State("_totalsPublishedRead") as SqlServerCostTotals.OwnedTotals;
        var fresh=State("_scopedTotalsGridOriginal") as SqlTotalsArticleOriginal;
        Need(Current() && Equals(State("_visibleEstimateMode"),"totals") && ReferenceEquals(data,State("_costSummaryData")) &&
            ReferenceEquals(header,State("_summaryTotalsDisplay")) && ReferenceEquals(cursor,State("_scopedSummaryCursor")) &&
            ReferenceEquals(floor,State("_totalsFeedOwner")) && published is not null && published.Cursor.IsSameCompletedCheckpoint(cursor) &&
            ReferenceEquals(published.Document,data!.DocumentTotals) && ReferenceEquals(published.Totals,actual) &&
            fresh is not null && ReferenceEquals(published.Original,fresh) && !ReferenceEquals(fresh,summaryArticle) &&
            fresh.ContractId==document && fresh.ProtocolEpoch==epoch,"first Totals native owner or fresh separate writer role missing");
        // Production counts before the test's independent native SQL oracle.
        string trace=Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")!;
        var marks=System.IO.Directory.GetFiles(trace,$"startup-{Environment.ProcessId}-*.csv").SelectMany(System.IO.File.ReadLines).ToArray();
        var phases=System.IO.Directory.GetFiles(trace,$"performance-{Environment.ProcessId}-*.csv").SelectMany(System.IO.File.ReadLines).ToArray();
        int Count(string key)=>marks.Count(s=>s.Contains(","+key+",",StringComparison.Ordinal));
        var summaries=phases.Count(s=>s.Contains(",cost_summary_sql_and_mapping,",StringComparison.Ordinal));
        int captured=Count("summary_open_totals_metadata_captured"), reused=Count("totals_summary_metadata_reused"),
            reread=Count("totals_metadata_sql"), role=Count("totals_native_article_read");
        Need(summaries==1 && captured==1 && reused==1 && reread==0 && role==1,
            $"production reads: summary={summaries} capture={captured} reused={reused} metadata_sql={reread} native_role={role}");
        var oracle=SqlFeedSnapshot.RunOwnedSchema32OnWorker(connection,nonce,(conn,tx,ct)=>
        {
            var current=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:cursor);
            Need(current.MatchesDisplayFloor(cursor!,State("_summaryFeedKinds") as IReadOnlySet<string>),"oracle floor changed");
            SqlServerCostTotals.DisplayMetadata metadata;
            using(var cmd=new SqlCommand(SqlServerCostTotals.TotalsMetadataReadSql,conn,tx))
            {
                cmd.Parameters.AddWithValue("@id",document);
                using var reader=cmd.ExecuteReader();
                Need(reader.Read(),"native metadata row absent");
                metadata=SqlServerCostTotals.ReadDisplayMetadata(reader,ct);
                Need(!reader.Read(),"ambiguous native metadata");
            }
            var original=SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,document,"kp",ct);
            return (metadata,original);
        },default);
        Need(saved==oracle.metadata && fresh!.SameIdentity(oracle.original) &&
            SqlTotalsArticlePolicy.Articles.All(a=>fresh.Value(a).MatchesNative(oracle.original.Value(a).Value)),
            "borrowed metadata or independently refreshed article native values differ");
        var expected=SqlServerCostTotals.BuildTotalsFromMetadata(data!,data!.DocumentTotals,rules!,oracle.metadata,default);
        Need(actual is not null && actual.Lines.SequenceEqual(expected.Lines) && (actual with {Lines=expected.Lines})==expected &&
            expected.Lines.Count==7,"canonical seven financial lines/total/VAT/discount differ");
        var view=(EstimateTotalsPanel)((Border)page.FindName("TotalsPanel")).Child;
        var grid=view.TotalsGrid;
        var rows=grid.Items.OfType<EstimateView.TotalsRow>().Where(r=>r.Kind=="line").ToArray();
        Need(grid.IsVisible && rows.Length==7 && rows.Zip(expected.Lines).All(p=>p.First.Key==p.Second.Key &&
            p.First.CostText==TotalsDisplayPolicy.MoneyText(p.Second.Cost) && p.First.SellText==TotalsDisplayPolicy.SellText(p.Second.Sell)),
            "actual seven visible row labels differ");
        var (cost,sell)=expected.ArticleSubtotals();
        var pct=TotalsDisplayPolicy.PercentText(cost,sell);
        var margin=pct.Length>0?Money.Format(sell-cost)+"  ·  "+pct:sell!=0m?Money.Format(sell-cost):"-";
        Need(view.TotalsTileCostValue.Text==Money.Format(cost) && view.TotalsTileSellValue.Text==Money.Format(expected.VatTop?expected.Total:sell) &&
            view.TotalsTileMarginValue.Text==margin && Journal()==0 && Current(),"Tiles or read-only native journal changed");
        Console.WriteLine($"SUMMARY_TOTALS_METADATA_RESULT summary_reads={summaries} captured={captured} metadata_reused={reused} metadata_sql={reread} fresh_article_role={role} exact_native=True exact_lines=7 exact_tiles=True journal=0 ready_ms={ms:F1} pass=True");
        return 0;
    }
}
