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
using GmcSmeta.Core.Isolation;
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

    private sealed record NativeState(long Journal,long Audit,long TargetAudit,string Document,string Systems,string Positions,string Procurements);

    private sealed record PeerFixture(long Trash,long Object,long Document)
    {
        internal static PeerFixture FromEnvironment(int current)
        {
            var result=new PeerFixture(long.Parse(Env("GMC_RETIRED_COMPANY_TOTALS_PEER_TRASH")),
                long.Parse(Env("GMC_RETIRED_COMPANY_TOTALS_PEER_OBJECT")),
                long.Parse(Env("GMC_RETIRED_COMPANY_TOTALS_PEER_DOCUMENT")));
            Need(new[]{result.Trash,result.Object,result.Document}.All(id=>id>0) &&
                result.Document!=current,"explicit separate retired empty peer identities required");
            return result;
        }

        // Read the exact preguard canonical envelope and verify that none of
        // its retired native IDs is live, before starting the mounted visit.
        internal (SqlServerTrash.TrashEntry Entry,string Digest) Inspect(string cs,string nonce,CancellationToken token) =>
            SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs,nonce,(conn,tx,ct)=>
            {
                using var record=SqlServerTrash.ReadStageRestoreRecord(conn,tx,Trash,token:ct);
                var envelope=record.Document.RootElement;
                var exact=SqlServerTrash.ReadOrdinaryForgetRows(envelope,record.Entry.Kind,record.Entry.Rows);
                Need(record.Entry is {Kind:"contract",Rows:0,StageOf:null,IsPairedEmptyDop:false} &&
                    record.Entry.ObjectName=="S1 A1984 peer object "+nonce &&
                    exact.Object is null && !envelope.TryGetProperty("objects",out _) &&
                    envelope.GetProperty("contracts")[0].GetProperty("object_id").GetInt64()==Object &&
                    envelope.GetProperty("contracts")[0].GetProperty("name").GetString()=="S1 A1984 peer KP "+nonce &&
                    exact.Documents.SequenceEqual(new[]{Document}) && exact.Systems.Length==0 &&
                    exact.Positions.Length==0,"native unrelated empty ordinary peer snapshot identity changed");
                using var missing=new SqlCommand("""
                    SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.objects WHERE id=@obj)
                       OR EXISTS(SELECT 1 FROM dbo.contracts WHERE id=@doc)
                       OR EXISTS(SELECT 1 FROM dbo.systems WHERE contract_id=@doc) THEN 0 ELSE 1 END;
                    """,conn,tx);
                missing.Parameters.Add("@obj",SqlDbType.BigInt).Value=Object;
                missing.Parameters.Add("@doc",SqlDbType.BigInt).Value=Document;
                Need(Convert.ToInt32(missing.ExecuteScalar())==1,"retired peer still has a live native owner");
                return (record.Entry,record.Digest);
            },token);

        // Only this one actual reviewed peer Forget mutates the fresh fixture.
        // Never replay it after an exception or an unknown COMMIT.
        internal SqlWriteFeedCursor Forget(string cs,string nonce,Guid epoch,SqlWriteFeedCursor floor,
            (SqlServerTrash.TrashEntry Entry,string Digest) shown,CancellationToken token)
        {
            var current=Inspect(cs,nonce,token);
            Need(current.Digest==shown.Digest&&SqlServerTrash.SameTrashMetadata(current.Entry,shown.Entry),
                "reviewed peer snapshot changed");
            var original=SqlTrashForgetCommand.CaptureOwnedEntryAsync(cs,nonce,shown.Entry,epoch,token,floor)
                .GetAwaiter().GetResult();
            Need(original is {Ordinary:not null,Stage:null,Paired:null} && original.Digest==shown.Digest,
                "peer typed ordinary forget basis not admitted");
            var session=Guid.NewGuid();
            var operation=Guid.NewGuid();
            var command=SqlTrashForgetCommand.CreateOwnedSchema32(nonce,original,operation,session);
            var expected=new SqlWriteTarget(SqlWriteEntity.Trash,Trash,"snapshot");
            Need(command.Intent.Changes.Count==1&&command.Intent.Changes[0].Target==expected&&
                command.Intent.Changes[0].Expected.Equals(SqlWriteValue.From(shown.Digest))&&
                command.Intent.Changes[0].Desired.Value is null,"one exact peer-only operation required");
            Console.WriteLine($"A1984_PEER_BEGIN trash={Trash} operation={operation:N} session={session:N}");
            var result=SqlWriteExecutor.Execute(cs,command.Intent,command);
            var receipt=SqlWriteReceipt.RequireConfirmed(session,command.Intent,result);
            Need(!result.AlreadyRecorded&&receipt.Changes.Count==1&&receipt.Changes[0].Target==expected&&receipt.Changes[0].After.Value is null,
                "exact native peer receipt missing");
            var end=SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs,nonce,(conn,tx,ct)=>
            {
                var terminal=command.ReadReceiptValues(conn,tx,ct);
                var page=SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,floor,token:ct);
                Need(terminal.Count==1&&terminal.TryGetValue(expected,out var native)&&native.Value is null&&
                    page.HasValidContinuationFrom(floor)&&!page.HasSilentJournalEntries&&!page.MoreInWindow&&
                    !page.RequiresResync&&page.Notifications.Count==1,
                    "actual exact terminal peer proof/window missing");
                var published=page.Notifications[0];
                Need(published.OperationId==operation&&published.ClientSessionId==session&&
                    published.ProtocolEpoch==epoch&&published.RequestFingerprint==receipt.RequestFingerprint&&
                    page.ContainsNotificationAfter(floor,published)&&published.Targets.SequenceEqual(new[]{expected})&&
                    SqlWriteNotificationFeed.CanReuseUnchangedProjection(floor,page,SqlTrashForgetCommand.IsTrashOnlyTarget),
                    "peer native notification was not exactly one ignorable trash-only target");
                return page.Cursor;
            },token);
            Console.WriteLine($"A1984_PEER_CONFIRMED operation={operation:N} version={end.Version} exact_target=Trash:{Trash}:snapshot");
            return end;
        }
    }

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
            var peer=Environment.GetEnvironmentVariable("GMC_RETIRED_COMPANY_TOTALS_PEER")=="1"
                ?PeerFixture.FromEnvironment(document):null;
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
                        (SELECT COUNT_BIG(*) FROM dbo.change_log l WHERE l.contract_id=@doc OR
                            (l.entity IN(N'position',N'procurement') AND EXISTS(
                                SELECT 1 FROM dbo.positions n JOIN dbo.systems s ON s.id=n.system_id
                                WHERE s.contract_id=@doc AND n.id=l.entity_id))),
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
                var state=new NativeState(r.GetInt64(3),r.GetInt64(4),r.GetInt64(5),r.GetString(6),r.GetString(7),
                    r.GetString(8),r.IsDBNull(9)?"":r.GetString(9));
                Need(!r.Read()&&r.NextResult(),"native fixture root set missing");
                var rows=new List<long>();
                while(r.Read()){Need(r.IsDBNull(1),"fixture contains an unexpected component");rows.Add(SqlInteger.ReadInt64(r,0));}
                Need(rows.SequenceEqual(ids)&&!r.NextResult()&&(state.Procurements is "" or "[]"),
                    "fresh exact three absent procurement roots required");
                return state;
            },timeout.Token);

            var before=Native();
            Need(before.Journal==journal&&before.TargetAudit==0,"fixture journal differs from reviewed seed or target has prior audit");
            var shownPeer=peer?.Inspect(connection,nonce,timeout.Token);
            var admitted=SqlFeedSnapshot.RunOwnedSchema32OnWorker(connection,nonce,(conn,tx,ct)=>
                SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct),timeout.Token);
            Need(admitted.Contains(SqlPurchasePriceKeyCommand.FixtureKind)&&admitted.Contains(SqlTotalsArticleCommand.FixtureKind)&&
                admitted.Contains(SqlProcurementFieldCommand.FixtureKind)&&
                (peer is null||admitted.SetEquals(new[]{SqlPurchasePriceKeyCommand.FixtureKind,SqlTotalsArticleCommand.FixtureKind,
                    SqlProcurementFieldCommand.FixtureKind,SqlMaterialSupplierCreateCommand.FixtureKind,SqlTrashForgetCommand.FixtureKind})),
                "required genuine registered native fixture kinds missing: "+string.Join(",",admitted.Order()));
            using var guard=SqlStrictMetaRevGuard.BeginOwned(connection,nonce);
            // Prove the existing ordinary typed route before opening the window.
            // The real peer action will recapture the same exact original under
            // Summary's observed floor and then submit its one receipt.
            if(peer is not null&&shownPeer is {} preflight)
            {
                var offer=SqlTrashForgetCommand.CaptureOwnedEntryAsync(connection,nonce,preflight.Entry,epoch,timeout.Token)
                    .GetAwaiter().GetResult();
                Need(offer is {Ordinary:not null,Stage:null,Paired:null} && offer.Digest==preflight.Digest,
                    "native empty ordinary typed peer guard refused");
                Console.WriteLine("A1984_EMPTY_PEER_NATIVE_ADMITTED before mounted visit");
            }
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(connection,nonce,epoch,timeout.Token)
                .GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==document&&d.CompanyId==company&&d.Name==title&&d.Kind=="kp"&&
                !d.Locked&&!d.IsStage&&!d.StageRest&&!d.IsKpArchived&&d.BaseContractId is null&&
                d.LegalIdentity is {AgreementId:null,AnnexNumber:""}),"workspace exact owner not admitted");
            IsolatedProfile.ConfigureOwnedProcess(lease);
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
                $"first company native article publication: current={Current()} original={originalTotals?.Original is not null} " +
                $"company={originalTotals?.Original?.LegalOwner?.CompanyId} floor={oldPublished?.IsSameCompletedCheckpoint(floor)} " +
                $"header={originalTotals?.HasOwnHeaderBasis(nonce)}");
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
            // A genuine independent peer operates on its separate retired snapshot
            // only after Summary publication. The UI thread is not pumped in this
            // narrow interval, so the existing owner/cursor guards stay authoritative.
            var expectedFloor=parent!;
            var expectedState=before;
            if(peer is not null&&shownPeer is {} shown)
            {
                Need(Current()&&ReferenceEquals(parent,State("_scopedCursor"))&&Native()==before,"target changed before peer operation");
                expectedFloor=peer.Forget(connection,nonce,epoch,published!,shown,timeout.Token);
                expectedState=before with {Journal=before.Journal+1,Audit=before.Audit+1};
                Need(Native()==expectedState&&Current()&&ReferenceEquals(parent,State("_scopedCursor"))&&
                    ReferenceEquals(published,State("_scopedSummaryCursor")),"peer changed the company target or consumed a different cursor");
            }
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
            Need(Current()&&actual is not null&&actual.Cursor.IsSameCompletedCheckpoint(expectedFloor)&&
                !actual.HistoryLost&&actual.Original is not null&&ReferenceEquals(actual.Original,State("_scopedTotalsGridOriginal"))&&
                SqlTotalsArticleCommand.CompanyClientReadback(actual.Original)&&actual.Original.LegalOwner?.CompanyId==company&&
                actual.Document?.Id==document&&ReferenceEquals(actual.Totals,State("_costTotalsData")),
                "retired Totals did not publish the exact independently admitted native owner");
            // The canonical SQL reader and native article role are run after
            // the measured production trace, in one independent unchanged Snapshot.
            var expected=SqlFeedSnapshot.RunOwnedSchema32OnWorker(connection,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:expectedFloor);
                Need(checkpoint.MatchesDisplayFloor(expectedFloor,actual!.EnabledKinds),"independent native oracle floor changed");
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
            Need(Native()==expectedState&&Current()&&!File.Exists(guard.ReportPath),"target native data, exact journal/audit or strict guard changed");
            if(refused!=1||freshReads!=1||reuse!=1||accepted!=0)
            {
                Console.WriteLine("A1984_NOT_REACHED: native canonical/read-only parity passed, but exact refused retired-header fallback was not observed.");
                return 1;
            }
            Console.WriteLine($"PASS A1984 refused retired company header: exact one fresh original reused in same snapshot, lines=7, journal={before.Journal}->{expectedState.Journal}, target native unchanged, actual_peer={peer is not null}");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{window?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
