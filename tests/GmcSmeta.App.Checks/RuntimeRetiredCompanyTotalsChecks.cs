using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Demo;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A1984: actual company Totals -> Estimate -> normal document refresh ->
// actual Summary -> retired Totals. No injected projection, owner, cursor or
// modified database terms. An accepted header loan is NOT fallback coverage.
internal static class RuntimeRetiredCompanyTotalsChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? M(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static string Env(string key)=>Environment.GetEnvironmentVariable(key)
        ??throw new InvalidOperationException("Missing "+key);
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("RETIRED_COMPANY_TOTALS: "+why);
    }

    private sealed record NativeState(long Journal,long Audit,string Document,string Systems,string Positions,string Procurements);

    internal static int Run()
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        Application? app=null; MainWindow? window=null;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            Need(Env("GMC_RETIRED_COMPANY_TOTALS_CHECK")=="1" && Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1" &&
                Env("GMC_INPUT_DISPOSABLE_COPY")=="YES" && StartupTrace.Enabled,"isolated explicit read-only test with trace");
            var connection=Env("GMC_SMETA_SQL_CONNECTION");
            var nonce=Env("GMC_S01_TAB_NONCE");
            var epoch=Guid.Parse(Env("GMC_S01_TAB_EPOCH"));
            var databaseGuid=Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"));
            var document=int.Parse(Env("GMC_RETIRED_COMPANY_TOTALS_DOCUMENT"));
            var company=long.Parse(Env("GMC_RETIRED_COMPANY_TOTALS_COMPANY"));
            var ids=Env("GMC_RETIRED_COMPANY_TOTALS_ROWS").Split(',').Select(long.Parse).Order().ToArray();
            var journal=long.Parse(Env("GMC_RETIRED_COMPANY_TOTALS_JOURNAL"));
            var trace=Path.GetFullPath(Env("GMC_SMETA_STARTUP_TRACE_DIR"));
            var builder=new SqlConnectionStringBuilder(connection);
            Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) && epoch!=Guid.Empty &&
                databaseGuid!=Guid.Empty && company>0 && document>0 && ids.Length==3 && ids.Distinct().Count()==3 &&
                ids.All(id=>id>0) && journal>=0 &&
                builder.IntegratedSecurity && builder.DataSource.StartsWith(@"(localdb)\GmcSqlConcur_",StringComparison.OrdinalIgnoreCase) &&
                builder.InitialCatalog=="GmcSmetaPilot_SqlConcur_"+nonce[..12] &&
                string.Equals(Path.GetPathRoot(trace),@"D:\",StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(trace) && !Directory.EnumerateFileSystemEntries(trace).Any(),"exact fresh nonce-owned LocalDB and empty trace directory");
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connection,nonce);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(180));
            var title="S1 company new name supplier KP "+nonce;

            NativeState Native()=>SqlFeedSnapshot.RunOwnedSchema32OnWorker(connection,nonce,(conn,tx,ct)=>
            {
                using var cmd=new SqlCommand("""
                    SELECT CONVERT(int,SERVERPROPERTY('IsLocalDB')),rs.database_guid,p.epoch,
                        (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
                        (SELECT COUNT_BIG(*) FROM dbo.change_log),
                        (SELECT c.* FROM dbo.contracts c WHERE c.id=@doc FOR JSON PATH,INCLUDE_NULL_VALUES),
                        (SELECT s.* FROM dbo.systems s WHERE s.contract_id=@doc ORDER BY s.id FOR JSON PATH,INCLUDE_NULL_VALUES),
                        (SELECT n.* FROM dbo.positions n JOIN dbo.systems s ON s.id=n.system_id
                            WHERE s.contract_id=@doc ORDER BY n.id FOR JSON PATH,INCLUDE_NULL_VALUES),
                        (SELECT q.* FROM dbo.procurement q JOIN dbo.positions n ON n.id=q.position_id
                            JOIN dbo.systems s ON s.id=n.system_id WHERE s.contract_id=@doc
                            ORDER BY q.id FOR JSON PATH,INCLUDE_NULL_VALUES)
                    FROM dbo.gmc_write_protocol p,sys.database_recovery_status rs
                    WHERE p.id=1 AND rs.database_id=DB_ID() AND EXISTS(
                        SELECT 1 FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
                        WHERE c.id=@doc AND c.company_id=@company AND c.name=@title AND c.kind=N'kp'
                            AND c.locked=0 AND o.archived=0 AND c.stage_of IS NULL
                            AND c.base_contract_id IS NULL AND c.agreement_id IS NULL AND c.annex_number=N''
                            AND NOT EXISTS(SELECT 1 FROM dbo.contracts link WHERE link.stage_of=c.id OR link.base_contract_id=c.id)
                            AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id));
                    SELECT n.id,n.parent_id FROM dbo.positions n JOIN dbo.systems s ON s.id=n.system_id
                        WHERE s.contract_id=@doc ORDER BY n.id;
                    """,conn,tx){CommandTimeout=15};
                cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
                cmd.Parameters.Add("@company",SqlDbType.BigInt).Value=company;
                cmd.Parameters.Add("@title",SqlDbType.NVarChar,100).Value=title;
                using var r=cmd.ExecuteReader();
                Need(r.Read()&&r.GetInt32(0)==1&&r.GetGuid(1)==databaseGuid&&r.GetGuid(2)==epoch,
                    "native fixture identity/standalone unsigned owner changed");
                var state=new NativeState(r.GetInt64(3),r.GetInt64(4),r.GetString(5),r.GetString(6),
                    r.GetString(7),r.IsDBNull(8)?"":r.GetString(8));
                Need(!r.Read()&&r.NextResult(),"native fixture root set missing");
                var rows=new List<long>();
                while(r.Read()){Need(r.IsDBNull(1),"fixture contains an unexpected component");rows.Add(SqlInteger.ReadInt64(r,0));}
                Need(rows.SequenceEqual(ids)&&!r.NextResult()&&(state.Procurements is "" or "[]"),
                    "fresh exact three absent procurement roots required");
                return state;
            },timeout.Token);

            var before=Native();
            Need(before.Journal==journal,"fixture journal differs from reviewed seed");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(connection,nonce);
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(connection,nonce,epoch,timeout.Token)
                .GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==document&&d.CompanyId==company&&d.Name==title&&d.Kind=="kp"&&
                !d.Locked&&!d.IsStage&&!d.StageRest&&!d.IsKpArchived&&d.BaseContractId is null&&
                d.LegalIdentity is {AgreementId:null,AnnexNumber:""}),"workspace exact owner not admitted");
            DemoMode.ConfigureOwnedProcess(lease);
            EstimateUiSettings.CheckProfileDirectory=Path.Combine(trace,"profile-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(EstimateUiSettings.CheckProfileDirectory);
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();GridEditInteraction.Install();
            window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1440,Height=900};
            window.InitializeWorkspaceNavigation();window.Show();
            var init=window.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"retired Totals workspace");
            Need(init.GetAwaiter().GetResult(),"workspace initialization");
            var host=(ContentControl)window.FindName("PageHost");
            window.RetentionOpen(document);
            Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&!p.CacheReadOrWriteInProgress&&
                p.CacheRowWeight>0&&Equals(M(p,"_contractId"),document),"exact mounted company KP");
            var page=(EstimateView)host.Content;
            object? State(string member)=>M(page,member);
            bool Unsafe()=>page.HasUnsettledCacheWrites||State("_saveError") is not null||
                State("_serverConflict") is true||State("_scopedUnresolved") is not null;
            bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasNestedCacheActivity;
            void Tab(string name)=>((RadioButton)page.FindName(name+"ModeTab")).IsChecked=true;
            bool Current()=>ReferenceEquals(host.Content,page)&&page.IsLoaded&&Equals(State("_contractId"),document)&&!Unsafe();
            var floor=State("_scopedCursor") as SqlWriteFeedCursor;
            var firstEstimate=State("_estimate");
            Need(Current()&&floor is {IsPartial:false}&&floor.ProtocolEpoch==epoch&&firstEstimate is EstimateDocument exact&&
                exact.PositionsInOrder.Select(r=>(long)r.Id).Order().SequenceEqual(ids)&&
                State("_costTotalsData") is null&&State("_costSummaryData") is null,"fresh exact mounted parent");
            bool TotalsReady()=>Idle()&&State("_totalsLoading") is false&&
                State("_totalsPublishedRead") is SqlServerCostTotals.OwnedTotals&&
                Equals(State("_totalsRevision"),page.ServerRevision);
            Tab("Totals");
            Program.PumpUntil(()=>Unsafe()||TotalsReady(),"first native Totals publication");
            var originalTotals=State("_totalsPublishedRead") as SqlServerCostTotals.OwnedTotals;
            var oldPublished=State("_totalsPublishedCursor") as SqlWriteFeedCursor;
            Need(Current()&&originalTotals?.Original is {} original&&SqlTotalsArticleCommand.CompanyClientReadback(original)&&
                original.LegalOwner?.CompanyId==company&&oldPublished?.IsSameCompletedCheckpoint(floor)==true,
                "first company native article publication");
            Tab("Estimate");
            Program.PumpUntil(()=>Unsafe()||State("_visibleEstimateMode") is "estimate"&&Idle(),"return to mounted Estimate");
            // This is the production read request also used by the normal F5
            // handler; the scheduler invokes real ReloadDocumentAsync and SetDocument.
            page.RequestRefresh();
            Program.PumpUntil(()=>Unsafe()||Idle()&&!ReferenceEquals(State("_estimate"),firstEstimate)&&
                State("_costTotalsData") is null&&State("_totalsPublishedRead") is null,
                "actual authoritative refresh retires Totals without a database change");
            var refreshed=State("_estimate");
            var parent=State("_scopedCursor") as SqlWriteFeedCursor;
            var retiredPublished=State("_totalsPublishedCursor") as SqlWriteFeedCursor;
            var retiredObserved=State("_totalsFeedObserved") as SqlWriteFeedCursor;
            Need(Current()&&refreshed is EstimateDocument&&parent?.IsSameCompletedCheckpoint(floor)==true&&
                retiredPublished?.IsSameCompletedCheckpoint(oldPublished!)==true&&
                retiredObserved?.IsSameCompletedCheckpoint(parent)==true&&State("_totalsFeedOwner") is null&&
                State("_scopedTotalsGridOriginal") is null&&State("_totalsFeedKinds") is null&&State("OrdinaryEstimateMoneyOwner") is true,
                "actual retired same-checkpoint history missing");
            Tab("Summary");
            Program.PumpUntil(()=>Unsafe()||Idle()&&State("_summaryLoading") is false&&
                State("_costSummaryData") is CostSummaryData&&Equals(State("_summaryRevision"),page.ServerRevision),
                "actual refreshed Summary publication");
            var summary=State("_costSummaryData") as CostSummaryData;
            var amounts=State("_summaryPublishedAmounts") as CostSummaryAmounts.Snapshot;
            var published=State("_scopedSummaryCursor") as SqlWriteFeedCursor;
            var observed=State("_summaryFeedObserved") as SqlWriteFeedCursor;
            var kinds=State("_summaryFeedKinds") as IReadOnlySet<string>;
            var rules=State("_scopedSummaryTotalsRules") as TagRules;
            Need(Current()&&ReferenceEquals(refreshed,State("_estimate"))&&ReferenceEquals(parent,State("_scopedSummaryOwner"))&&
                summary is not null&&summary.Rows.Select(r=>r.Id).Order().SequenceEqual(ids)&&
                amounts is {Exact:true}&&ReferenceEquals(amounts.Data,summary)&&published is not null&&
                ReferenceEquals(published,State("_summaryFeedBasis"))&&observed?.IsSameCompletedCheckpoint(published)==true&&
                published.IsSameCompletedCheckpoint(parent!)&&State("_summaryClientHeader") is not null&&
                kinds is not null&&rules is not null&&State("_costTotalsData") is null,
                "real Summary cannot supply exact retired company header/cursor; no fallback coverage");
            string[] Marks()=>Directory.GetFiles(trace,$"startup-{Environment.ProcessId}-*.csv").SelectMany(File.ReadLines)
                .Where(line=>!line.StartsWith("Utc,",StringComparison.Ordinal)).ToArray();
            var start=Marks();
            var sw=Stopwatch.StartNew();
            Tab("Totals");
            Program.PumpUntil(()=>Unsafe()||TotalsReady(),"actual retired company Totals return");
            var elapsed=sw.Elapsed.TotalMilliseconds;
            var end=Marks();
            Need(end.Take(start.Length).SequenceEqual(start),"trace prefix changed");
            var marks=end.Skip(start.Length).ToArray();
            int Count(string key)=>marks.Count(line=>line.Contains(","+key+",",StringComparison.Ordinal));
            int refused=Count("totals_summary_retired_header_refused"), freshReads=Count("totals_native_article_read"),
                reuse=Count("totals_native_article_read_reused"), accepted=Count("totals_summary_retired_publication_reused");
            Console.WriteLine($"A1984_ROUTE refused={refused} fresh_native_read={freshReads} native_reused={reuse} accepted_header={accepted} elapsed_ms={elapsed:F1}");
            var actual=State("_totalsPublishedRead") as SqlServerCostTotals.OwnedTotals;
            Need(Current()&&actual is not null&&actual.Cursor.IsSameCompletedCheckpoint(parent!)&&
                !actual.HistoryLost&&actual.Original is not null&&ReferenceEquals(actual.Original,State("_scopedTotalsGridOriginal"))&&
                SqlTotalsArticleCommand.CompanyClientReadback(actual.Original)&&actual.Original.LegalOwner?.CompanyId==company&&
                actual.Document?.Id==document&&ReferenceEquals(actual.Totals,State("_costTotalsData")),
                "retired Totals did not publish the exact independently admitted native owner");
            // The canonical SQL reader and native article role are run after
            // the measured production trace, in one independent unchanged Snapshot.
            var expected=SqlFeedSnapshot.RunOwnedSchema32OnWorker(connection,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:parent);
                Need(checkpoint.MatchesDisplayFloor(parent!,actual!.EnabledKinds),"independent native oracle floor changed");
                var data=SqlServerCostSummary.Summary(conn,document,out var doc,out var tagRules,ct,transaction:tx,rehearsalSchema:32);
                var totals=SqlServerCostTotals.BuildTotals(conn,document,data,doc,tagRules,ct,tx);
                var role=SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,document,"kp",ct);
                return (Document:doc,Totals:totals,Role:role);
            },timeout.Token);
            var seen=actual!.Original!;
            Need(expected.Document==actual.Document&&actual.Totals.SameTotals(expected.Totals)&&
                seen.SameIdentity(expected.Role)&&seen.Locked.Equals(expected.Role.Locked)&&
                seen.SmrMode.Equals(expected.Role.SmrMode)&&seen.LegalHasActs==expected.Role.LegalHasActs&&
                seen.SameStageEditability(expected.Role)&&SqlTotalsArticlePolicy.Articles.All(a=>
                    seen.Value(a).Equals(expected.Role.Value(a))),"canonical totals or native article proof mismatch");
            var view=(EstimateTotalsPanel)((Border)page.FindName("TotalsPanel")).Child;
            var rows=view.TotalsGrid.Items.OfType<EstimateView.TotalsRow>().Where(r=>r.Kind=="line").ToArray();
            Need(view.TotalsGrid.IsVisible&&rows.Length==7&&rows.Zip(expected.Totals.Lines).All(p=>
                p.First.Key==p.Second.Key&&p.First.CostText==TotalsDisplayPolicy.MoneyText(p.Second.Cost)&&
                p.First.SellText==TotalsDisplayPolicy.SellText(p.Second.Sell)),"seven visible financial lines differ");
            var (cost,sell)=expected.Totals.ArticleSubtotals();
            var pct=TotalsDisplayPolicy.PercentText(cost,sell);
            var margin=pct.Length>0?Money.Format(sell-cost)+"  ·  "+pct:sell!=0m?Money.Format(sell-cost):"-";
            Need(view.TotalsTileCostValue.Text==Money.Format(cost)&&
                view.TotalsTileSellValue.Text==Money.Format(expected.Totals.VatTop?expected.Totals.Total:sell)&&
                view.TotalsTileMarginValue.Text==margin,"visible cost/sale/margin tiles differ");
            Need(Native()==before&&Current()&&!File.Exists(guard.ReportPath),"read-only database, audit, journal or strict guard changed");
            if(refused!=1||freshReads!=1||reuse!=1||accepted!=0)
            {
                Console.WriteLine("A1984_NOT_REACHED: native canonical/read-only parity passed, but exact refused retired-header fallback was not observed.");
                return 1;
            }
            Console.WriteLine($"PASS A1984 refused retired company header: exact one fresh original reused in same snapshot, lines=7, journal={before.Journal}->{before.Journal}, native unchanged");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{window?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
