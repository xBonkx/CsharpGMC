using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Run exactly two independent processes (a/b), or exact Twin three (a/b/c), each with its own actual
// runtime startup lease, WPF owner, session and displayed checkpoint. File
// barriers coordinate this isolated fixture only; no private submit or fake ACK.
internal static class RuntimeOrdinaryTwoWpfClientsChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const long A=71128,B=71130,LinkedA=4496,LinkedB=4489,LinkedDraft=4488;
    private const string Db="GmcSmetaPilot_Test_Dot_PosPairPeerWpf_20261226";
    private static readonly Guid DbGuid=Guid.Parse("8023895e-e7d8-45a9-815c-b77081b836de");
    private static readonly CultureInfo Ru=CultureInfo.GetCultureInfo("ru-RU");
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("TWO_WPF: "+why);
    }

    internal static int Run(string cs,SqlRuntimeInstallTarget target,string deployment,Guid epoch,int document)
    {
        var requestedRole=Environment.GetEnvironmentVariable("GMC_ORDINARY_WPF_ROLE");
        bool fiveNatural=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_FIVE_NATURAL")=="1";
        var fivePlan=fiveNatural?RuntimeFiveWpfClientsChecks.ForRole(requestedRole??""):null;
        var role=fivePlan?.LocalRole??requestedRole;
        bool naturalTwin=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN_NATURAL")=="1";
        bool naturalTriple=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN3_NATURAL")=="1";
        bool stale=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_STALE")=="1";
        bool oldCompany=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_COMPANY")=="1";
        bool company=oldCompany||fivePlan?.Twin==false;
        bool oldThree=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN3")=="1";
        bool three=oldThree||naturalTriple||fivePlan?.Twin==true;
        bool twinPair=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN")=="1";
        bool twin=twinPair||three||naturalTwin;
        bool grouped=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_GROUP_WORK")=="1";
        bool sameRoot=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_COMPANY_SAME_ROOT")=="1";
        bool companyStale=stale&&company;
        bool linked=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_LINKED_REST")=="1";
        bool linkedStale=linked&&stale;
        Need(!fiveNatural||!naturalTwin&&!naturalTriple&&!oldThree&&!twinPair&&!stale&&!oldCompany&&!grouped&&!sameRoot&&!linked&&
            new SqlConnectionStringBuilder(cs).DataSource=="localhost","choose only the exact fresh independent five-WPF mode");
        Need(!naturalTriple||!naturalTwin&&!oldThree&&!twinPair&&!stale&&!company&&!grouped&&!sameRoot&&!linked,
            "choose only the exact fresh independent natural Twin triple mode");
        Need(!naturalTwin||!twinPair&&!three&&!stale&&!company&&!grouped&&!sameRoot&&!linked,
            "choose only the exact fresh independent natural Twin pair mode");
        Need(!three||!twinPair&&!stale,"choose only the exact fresh independent three-window mode");
        Need(!twin||!company&&!grouped&&!linked&&!sameRoot&&new SqlConnectionStringBuilder(cs).DataSource=="localhost",
            "choose exact Twin local retained-root independent or same-cell stale mode only");
        Need(!grouped||!company&&!linked&&!stale&&!sameRoot,"choose only the exact grouped work peer mode");
        if(grouped)RuntimeGroupedSummaryTwoWpfClientsChecks.RequireSelectors();
        Need(!linked||!company&&!sameRoot,"choose exact copied-root independent or same-target stale fixture only");
        Need(!sameRoot||company&&!stale,"select exactly one reviewed test mode");
        long aId=twin?RuntimeTwinTwoWpfClientsChecks.A:grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.SystemA:linked?LinkedA:company?RuntimeCompanySummaryTwoWpfClientsChecks.A:A,
            bId=twin?RuntimeTwinTwoWpfClientsChecks.B:grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.SystemB:linked?LinkedB:sameRoot||companyStale?aId:company?RuntimeCompanySummaryTwoWpfClientsChecks.B:B;
        string aField=company||grouped?"work_cost":"qty",bField=linked?"qty":company||grouped?"work_sell":"price";
        decimal? aBefore=twin?RuntimeTwinTwoWpfClientsChecks.ABefore:company||grouped?null:1m,
            bBefore=twin?RuntimeTwinTwoWpfClientsChecks.BBefore:linked?2m:company||grouped?null:1m;
        decimal aAfter=twin?RuntimeTwinTwoWpfClientsChecks.AAfter:company||grouped?7m:2m,
            bAfter=twin?RuntimeTwinTwoWpfClientsChecks.BAfter:linked?3m:company||grouped?8m:4m;
        var expectedDb=fiveNatural?RuntimeFiveWpfClientsChecks.NaturalDb:naturalTriple?RuntimeTwinThreeWpfClientsChecks.NaturalDb:naturalTwin?RuntimeTwinTwoWpfClientsChecks.NaturalDb:three?RuntimeTwinThreeWpfClientsChecks.Database:twin?RuntimeTwinTwoWpfClientsChecks.Database(stale):grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.Database:linkedStale?"GmcSmetaPilot_Test_Dot_LinkedRestStaleNight_20261227":linked?"GmcSmetaPilot_Test_Dot_LinkedRestPeerSnapNight_20261227":companyStale?"GmcSmetaPilot_Test_Dot_WorkCompanyPeerWpfStaleD_20261226":sameRoot?"GmcSmetaPilot_Test_Dot_WorkCompanyPeerWpfSameB_20261226":company?"GmcSmetaPilot_Test_Dot_WorkCompanyPeerWpfC_20261226":stale?"GmcSmetaPilot_Test_Dot_PosPairPeerStaleWpf_20261226":Db;
        var expectedGuid=fiveNatural?RuntimeFiveWpfClientsChecks.NaturalGuid:naturalTriple?RuntimeTwinThreeWpfClientsChecks.NaturalGuid:naturalTwin?RuntimeTwinTwoWpfClientsChecks.NaturalGuid:three?RuntimeTwinThreeWpfClientsChecks.DatabaseGuid:twin?RuntimeTwinTwoWpfClientsChecks.DatabaseGuid(stale):grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.DatabaseGuid:linkedStale?Guid.Parse("3478f36d-7be4-4129-a9a7-617a8eff2d89"):linked?Guid.Parse("6848dc5b-7c89-4e8d-a2c5-80e2c3c0b357"):companyStale?Guid.Parse("cc36eb2e-8639-4b0f-81af-ac35a5bf9d1c"):sameRoot?Guid.Parse("06daf583-bb6e-48dc-ae2b-ce628d5f1323"):company?Guid.Parse("6d42e01a-bb5b-4826-afb3-5a4c7c68eb28"):stale?Guid.Parse("e42c53ff-8597-4733-afd2-b41105a67bdd"):DbGuid;
        var expectedDeployment=fiveNatural?RuntimeFiveWpfClientsChecks.NaturalDeployment:naturalTriple?RuntimeTwinThreeWpfClientsChecks.NaturalDeployment:naturalTwin?RuntimeTwinTwoWpfClientsChecks.NaturalDeployment:three?RuntimeTwinThreeWpfClientsChecks.Deployment:twin?RuntimeTwinTwoWpfClientsChecks.Deployment(stale):grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.Deployment:linkedStale?"2b7209c02fbe493f9101c427d01b8980":linked?"decfee9f95084f309e429128d102c63d":companyStale?"b4d92d29c09241a7a767806d6aea14bd":sameRoot?"733b0fba4557461ca0ad2b13865cbc13":company?"89de17e946154b08875cd11946e5ba1e":stale?"bf98a4fe8b7141c9a213eb2705f20879":"4f1642f69da34cb7817f76b8801569af";
        var expectedEpoch=fiveNatural?RuntimeFiveWpfClientsChecks.NaturalEpoch:naturalTriple?RuntimeTwinThreeWpfClientsChecks.NaturalEpoch:naturalTwin?RuntimeTwinTwoWpfClientsChecks.NaturalEpoch:three?RuntimeTwinThreeWpfClientsChecks.Epoch:twin?RuntimeTwinTwoWpfClientsChecks.Epoch(stale):grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.Epoch:linkedStale?Guid.Parse("80f7b7b2-842f-4a91-9cea-43dbcc123692"):linked?Guid.Parse("f905e25d-e6ad-472c-909d-55894b46f6ec"):companyStale?Guid.Parse("095398c8-5c93-4b09-9e99-eeda1f2dbec3"):sameRoot?Guid.Parse("d5f40349-5b73-4579-a231-79dd98a38f37"):company?Guid.Parse("b4a40206-55b9-46bd-889c-616732d2c00e"):stale?Guid.Parse("2c3f7de4-c227-4811-9d8e-7ae781810e66"):Guid.Parse("2c3ef3f8-d266-4c07-9c8c-6ffbe8fcc021");
        Need((role is "a" or "b" || three&&role=="c") && target.Database==expectedDb && target.DatabaseGuid==expectedGuid &&
            deployment==expectedDeployment && epoch==expectedEpoch &&
            document==(fiveNatural?fivePlan!.Document:twin?RuntimeTwinTwoWpfClientsChecks.Document:linked?13:company?37:30072) && Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS")== (fiveNatural?RuntimeFiveWpfClientsChecks.Positions:three?RuntimeTwinThreeWpfClientsChecks.Positions:twin?RuntimeTwinTwoWpfClientsChecks.Positions:grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.Positions:linked?"4496,4489":sameRoot||companyStale?"15866,15866":company?"15866,15867":"71128,71130"),
            "require exact fresh two-process disposable fixture and role");
        if(fiveNatural)RuntimeFiveWpfClientsChecks.RequireNaturalManifest();
        else if(naturalTriple)RuntimeTwinThreeWpfClientsChecks.RequireNaturalManifest();
        else if(naturalTwin)RuntimeTwinTwoWpfClientsChecks.RequireNaturalManifest();
        bool first=role=="a";string peer=first?"b":"a";
        string[] peers=three?RuntimeTwinThreeWpfClientsChecks.Roles.Where(x=>x!=role).ToArray():[peer];
        var five=fiveNatural?new RuntimeFiveWpfClientsChecks(requestedRole!,expectedGuid,expectedEpoch):null;
        five?.ClaimBeforeLease();
        var barriers=five?.GroupDirectory??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225",(naturalTriple?"forgeNaturalTwinTripleWpf-barriers-":naturalTwin?"forgeNaturalTwinWpf-barriers-":three?"twinTripleWpf-barriers-":twin?"twinPeerWpf-barriers-":grouped?"groupWorkPeerWpf-barriers-":linkedStale?"linkedRestStaleWpf-barriers-":linked?"linkedRestPeerWpf-barriers-":companyStale?"workcompanyPeerWpfStaleD-barriers-":sameRoot?"workcompanyPeerWpfSameB-barriers-":company?"workcompanyPeerWpfC-barriers-":stale?"pospairPeerStaleWpf-barriers-":"pospairPeerWpf-barriers-")+expectedGuid.ToString("N"));
        Directory.CreateDirectory(barriers);
        string Marker(string owner,string phase)=>Path.Combine(barriers,owner+"-"+phase);
        // Preflight before either role submits. A stale role cannot reuse this
        // directory or database. Only immutable, atomic marker publication.
        Need(!Directory.EnumerateFiles(barriers,role+"-*").Any(),"role already started; no replay");
        if(naturalTwin||naturalTriple)
        {
            // The one-shot exclusive role claim closes the race between two launchers
            // that passed the preceding enumeration. No stale role or claim can be reused.
            // A duplicate must fail before startup lease, application or peer-failure markers.
            using(var claim=new StreamWriter(new FileStream(Marker(role!,"claimed"),FileMode.CreateNew,FileAccess.Write,FileShare.None)))
                claim.WriteLine(expectedGuid.ToString("N")+"|"+Environment.ProcessId);
            var profile=Path.Combine(barriers,"profile-"+role);
            Need(!Directory.Exists(profile)&&!File.Exists(profile),"natural Twin role profile already exists; no replay");
        }
        void Mark(string phase,string payload)
        {
            if(five is {Plan.GlobalRole:"b"}&&phase=="release")five.ReleasePeers();
            string path=Marker(role!,phase),temp=path+"."+Environment.ProcessId+".tmp";
            using(var output=new StreamWriter(new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
                output.WriteLine(payload);
            File.Move(temp,path);
            if(five is not null&&phase=="inverse")
            {
                var tag=payload.Split('|');
                Need(tag.Length==2&&Guid.TryParseExact(tag[1],"N",out _),"exact global inverse marker required");
                five.RecordInverse(Guid.ParseExact(tag[1],"N"));
            }
        }
        void WaitFor(Func<bool> condition,string phase,int seconds=15,bool cleanup=false)
        {
            var clock=Stopwatch.StartNew();
            bool PeerFailed()=>!cleanup&&(peers.Any(owner=>File.Exists(Marker(owner,"failed")))||five?.Failed()==true);
            Program.PumpUntil(()=>{five?.PumpNativeWitness();return condition()||PeerFailed()||clock.Elapsed>TimeSpan.FromSeconds(seconds);},phase);
            Need(condition()&&!PeerFailed(),phase+" refused, failed or timed out; do not replay");
        }
        string WaitFrom(string owner,string phase,int seconds=15,bool cleanup=false)
        {
            Need(peers.Contains(owner),"exact other role required");
            var marker=Marker(owner,phase);
            WaitFor(()=>File.Exists(marker),"peer "+owner+" "+phase,seconds,cleanup);
            return File.ReadAllText(marker).Trim();
        }

        Application? app=null;MainWindow? window=null;
        EstimateView? page=null;
        try
        {
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest),"exact ordinary KP");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var check=new SqlCommand(twin?RuntimeTwinTwoWpfClientsChecks.FreshSql:grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.FreshSql:linked?"""
                SELECT CASE WHEN (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations)=0
                  AND EXISTS(SELECT 1 FROM dbo.contracts WHERE id=13 AND company_id=2 AND locked=0 AND stage_of IS NULL
                    AND agreement_id IS NULL AND base_contract_id IS NULL AND kind=N'kp' AND smr_mode=N'sum')
                  AND EXISTS(SELECT 1 FROM dbo.contracts WHERE id=17 AND stage_of=13 AND stage_rest=1 AND locked=0 AND smr_mode=N'systems')
                  AND EXISTS(SELECT 1 FROM dbo.contracts WHERE id=14 AND stage_of=13 AND stage_rest=0 AND locked=1 AND stage_sum=9670296.05)
                  AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                    JOIN (VALUES(4496,7852,591,831,1.0,1325.0),(4489,7849,590,830,2.0,533.0),(4488,7848,590,830,1.0,4647.0)) q(root,copy,rs,cs,qty,price)
                      ON q.root=p.id OR q.copy=p.id
                    WHERE p.qty=q.qty AND p.price=q.price AND p.parent_id IS NULL AND p.area_manual IS NULL AND p.out_of_kp=0
                    AND ISNULL(p.formulas,N'')=N'' AND ((p.id=q.root AND p.stage_src IS NULL AND p.system_id=q.rs AND s.contract_id=13)
                      OR (p.id=q.copy AND p.stage_src=q.root AND p.system_id=q.cs AND s.contract_id=17))
                    AND (SELECT COUNT_BIG(*) FROM dbo.positions r WHERE r.stage_src=p.id)=CASE WHEN p.id=q.root THEN 1 ELSE 0 END
                    AND NOT EXISTS(SELECT 1 FROM dbo.positions r WHERE r.parent_id=p.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.act_lines r WHERE r.position_id=p.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.procurement r WHERE r.position_id=p.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines r WHERE r.position_id=p.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.movements r WHERE r.position_id=p.id))=6
                  THEN 1 ELSE 0 END;
                """:company?"""
                SELECT CASE WHEN
                  (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations)=0
                  AND EXISTS(SELECT 1 FROM dbo.contracts WHERE id=37 AND company_id=2 AND locked=0 AND stage_of IS NULL
                      AND agreement_id IS NULL AND base_contract_id IS NULL AND kind=N'kp' AND smr_mode=N'sum' AND smr_amount=0 AND vat_rate=22)
                  AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=37)=616
                  AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=37
                      AND p.id BETWEEN 15866 AND 16481 AND p.system_id=1640 AND p.parent_id IS NULL AND p.stage_src IS NULL
                      AND p.out_of_kp=0 AND p.price=0 AND p.qty>0 AND p.work_cost IS NULL AND p.work_sell IS NULL
                      AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)
                      AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)
                      AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id))=616
                  AND (SELECT COUNT(*) FROM dbo.positions WHERE id IN (15866,15867) AND qty=1)=2
                  THEN 1 ELSE 0 END;
                """:"""
                SELECT CASE WHEN
                  (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations)=0
                  AND EXISTS(SELECT 1 FROM dbo.contracts WHERE id=30072 AND company_id IS NULL AND locked=0 AND stage_of IS NULL AND kind=N'kp')
                  AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=30072)=47
                  AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                       WHERE s.contract_id=30072 AND p.id IN (71128,71130) AND p.parent_id IS NULL AND p.stage_src IS NULL
                       AND p.out_of_kp=0 AND p.purchase_price=3 AND p.work_price=2 AND p.area_manual IS NULL
                       AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)
                       AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id))=2
                  THEN 1 ELSE 0 END;
                """,conn))
                Need(Convert.ToInt32(check.ExecuteScalar())==1,"fixture no longer fresh; no replay");

            void CheckNaturalTwin(long journal)
            {
                if(!naturalTwin&&!naturalTriple)return;
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                // The new three-root witness has two bounded queries; keep them on the
                // same native snapshot. The established pair path retains its existing read.
                using var snapshot=naturalTriple?conn.BeginTransaction(IsolationLevel.Snapshot):null;
                using var check=new SqlCommand(RuntimeTwinTwoWpfClientsChecks.NaturalPairSql,conn,snapshot);
                check.Parameters.Add("@journal",SqlDbType.BigInt).Value=journal;
                Need(Convert.ToInt32(check.ExecuteScalar())==1,
                    "exact natural Twin owner, retained roots or journal differ; no replay");
                if(naturalTriple)
                {
                    using var third=new SqlCommand(RuntimeTwinThreeWpfClientsChecks.NaturalThirdRootSql,conn,snapshot);
                    Need(Convert.ToInt32(third.ExecuteScalar())==1,
                        "exact natural Twin third retained root differs; no replay");
                    snapshot!.Commit();
                }
            }
            CheckNaturalTwin(0);
            void CheckNaturalFive(long journal)
            {
                if(five is null)return;
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                RuntimeFiveWpfClientsChecks.RequireNativeBaseline(conn,journal);
            }
            CheckNaturalFive(0);
            string? groupedRawDigest=null;
            SqlLinkedFinancialGraph.Snapshot Native()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                var graph=SqlLinkedFinancialGraph.Read(conn,tx,document);
                if(grouped)
                {
                    var digest=RuntimeGroupedSummaryTwoWpfClientsChecks.NativeOtherDigest(conn,tx,document);
                    groupedRawDigest??=digest;Need(groupedRawDigest==digest,"group native owner/system/other physical values changed");
                }
                tx.Commit();return graph;
            }
            RuntimeTwinTwoWpfClientsChecks? twinFixture=null;
            if(twin)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                twinFixture=RuntimeTwinTwoWpfClientsChecks.Capture(conn,tx,lease.Nonce,epoch,three);
                tx.Commit();
            }
            var baseline=twinFixture?.Graph??Native();
            SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
            Need(baseline.HasOtherContract==linked && (twin?twinFixture is not null:grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.ExactBaseline(baseline):linked?
                new[]{(Root:LinkedA,Copy:7852L,Qty:1d,Price:1325d),(Root:LinkedB,Copy:7849L,Qty:2d,Price:533d),(Root:LinkedDraft,Copy:7848L,Qty:1d,Price:4647d)}.All(p=>
                    baseline.Cells[Target(p.Root,"qty")].MatchesNative(p.Qty)&&baseline.Cells[Target(p.Copy,"qty")].MatchesNative(p.Qty)&&
                    baseline.Cells[Target(p.Root,"price")].MatchesNative(p.Price)&&baseline.Cells[Target(p.Copy,"price")].MatchesNative(p.Price)&&
                    baseline.Cells[Target(p.Copy,"stage_src")].MatchesNative(p.Root)):
                company?
                new[]{aId,bId}.All(id=>baseline.Cells[Target(id,"qty")].MatchesNative(1d)&&baseline.Cells[Target(id,"price")].MatchesNative(0d)&&
                    baseline.Cells[Target(id,"work_cost")].Value is null&&baseline.Cells[Target(id,"work_sell")].Value is null):
                baseline.Cells[Target(A,"qty")].MatchesNative(1d) && baseline.Cells[Target(A,"price")].MatchesNative(1183d) &&
                baseline.Cells[Target(B,"qty")].MatchesNative(2d) && baseline.Cells[Target(B,"price")].MatchesNative(1d)),"exact initial native values");
            SqlLinkedFinancialGraph.Snapshot Expected(double? a,double? b)
            {
                var graph=baseline;
                if(a!=(double?)aBefore)foreach(long id in grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.Members(aId):new[]{aId})
                    graph=graph.ProjectCell(new(Target(id,aField),baseline.Cells[Target(id,aField)],SqlWriteValue.From(a)));
                if(b!=(double?)bBefore)foreach(long id in grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.Members(bId):new[]{bId})
                    graph=graph.ProjectCell(new(Target(id,bField),baseline.Cells[Target(id,bField)],SqlWriteValue.From(b)));
                return graph;
            }
            bool NativeExact(double? a,double? b,decimal? c=null)
            {
                if(twinFixture is null)return SqlLinkedFinancialGraph.Same(Expected(a,b),Native());
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                bool exact=twinFixture.NativeExact(conn,tx,(decimal?)a,(decimal?)b,c);
                tx.Commit();return exact;
            }
            bool NativePair(decimal? a,decimal? b,decimal? c=null)=>NativeExact((double?)a,(double?)b,c);
            long Applied()
            {
                if(five is not null)return five.GroupApplied();
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE outcome=1",conn);
                return Convert.ToInt64(count.ExecuteScalar());
            }

            if(five is not null)EstimateUiSettings.CheckProfileDirectory=five.ProfileDirectory;
            else if(linked||grouped||twin)EstimateUiSettings.CheckProfileDirectory=Path.Combine(barriers,"profile-"+role);
            app=Program.CreateApplication();GridEditInteraction.Install();
            window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            window.InitializeWorkspaceNavigation();window.Show();
            var init=window.InitializeWorkspaceAsync(offerRetry:false);WaitFor(()=>init.IsCompleted,"runtime workspace");
            Need(init.GetAwaiter().GetResult(),"runtime workspace failed");
            window.RetentionOpen(document);
            var host=(ContentControl)window.FindName("PageHost");
            WaitFor(()=>host.Content is EstimateView p&&p.IsLoaded&&!p.CacheReadOrWriteInProgress&&p.CacheRowWeight>=1,"actual KP opening");
            page=(EstimateView)host.Content;
            var grid=(DataGrid)page.FindName("EstimateGrid");
            object? State(string name)=>Member(page,name);
            bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
            bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
                State(name) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> h?h.ToArray():[];
            var session=(Guid)(State("_scopedSession")??throw new InvalidOperationException("Missing actual WPF session"));
            Need(State("_estimate") is EstimateDocument {Locked:false} doc&&doc.ContractId==document&&
                (twin?!doc.MoneyFromStages&&(!(naturalTwin||naturalTriple||fiveNatural)||doc.SmrMode=="sum")&&State("_scopedEstimateFinancial") is not null:
                    linked?doc.MoneyFromStages&&doc.SmrMode=="sum"&&State("_scopedEstimateFinancial") is not null:
                    company?doc.SmrMode=="sum"&&doc.VatRate==22m&&State("_scopedEstimateFinancial") is not null:
                    doc.SmrMode=="pos"&&State("_scopedCells") is not null) &&
                State("_scopedCursor") is SqlWriteFeedCursor {IsPartial:false} && History("_scopedUndo").Length==0&&Idle()&&!Unsafe(),"native WPF editor not ready");
            var source=(EstimateDocument)State("_estimate")!;
            RuntimeCompanySummaryTwoWpfClientsChecks? summaryView=null;
            RuntimeGroupedSummaryTwoWpfClientsChecks? groupView=null;
            if(company||grouped)
            {
                ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
                WaitFor(()=>Unsafe()||Idle()&&State("_costSummaryData") is CostSummaryData&&Equals(State("_visibleEstimateMode"),"summary"),"actual company Summary opening",25);
                Need(!Unsafe()&&Idle()&&Equals(State("_summaryMode"),"kp")&&State("_summaryMissingOn") is false&&
                    State("_scopedCursor") is SqlWriteFeedCursor ownerFloor&&State("_scopedSummaryCursor") is SqlWriteFeedCursor costFloor&&
                    ownerFloor.IsSameCompletedCheckpoint(costFloor)&&State("_summaryMissingChecked") is HashSet<string>,"exact company Summary owner/checkpoint");
                if(grouped)
                {
                    groupView=new(page,(CostSummaryData)State("_costSummaryData")!,baseline);grid=groupView.Grid;
                }
                else
                {
                    summaryView=new(page,(CostSummaryData)State("_costSummaryData")!,(HashSet<string>)State("_summaryMissingChecked")!,sameRoot,companyStale);
                    grid=summaryView.Grid;
                }
                grid.UpdateLayout();
            }
            var opening=(SqlWriteFeedCursor)State("_scopedCursor")!;
            Need(opening.ProtocolEpoch==epoch&&session!=Guid.Empty,"exact opening owner/checkpoint");
            EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem);
            if(three)
            {
                var purchase=(CheckBox)page.FindName("PurchaseToggle");
                Need(purchase.IsVisible&&purchase.IsEnabled,"real Estimate purchase toolbar toggle available");
                purchase.IsChecked=true;
                Need(grid.Columns.Single(c=>c.SortMemberPath=="purchase").Visibility==Visibility.Visible&&page.FindName("UndoButton") is Button {IsEnabled:false},
                    "third purchase column visible and initially no foreign Undo");
            }
            Need(company||grouped||(three?new[]{Row(aId),Row(bId),Row(RuntimeTwinThreeWpfClientsChecks.C)}:linked?new[]{Row(aId),Row(bId),Row(LinkedDraft)}:new[]{Row(aId),Row(bId)}).All(r=>!r.IsSub&&!r.IsGroup&&!r.OutOfKp&&!r.IsAreaSummary),"exact independent mounted physical roots");
            var linkedBasis=linked?Member(State("_scopedEstimateFinancial"),"Original") as SqlFinancialGraphOriginal:null;
            var linkedSeries=linked?Member(State("_scopedEstimateFinancial"),"LinkedQuantities") as SqlEstimateIdentityCommand.LinkedQuantitySeries:null;
            var linkedIdentity=linked?State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal:null;
            if(linked)Need(linkedBasis is not null&&linkedSeries is {HasRestCopies:true}&&linkedIdentity is not null&&
                ReferenceEquals(Member(State("_scopedEstimateFinancial"),"Cursor"),opening)&&SqlLinkedFinancialGraph.Same(linkedBasis.Graph,baseline)&&
                new[]{aId,bId,LinkedDraft}.All(id=>linkedSeries.CanReserve(linkedIdentity,linkedBasis,source,opening,Row(id).Source)),"exact canonical copied-root series for both real clients and the draft");
            EstimateDocument LinkedModel(decimal a,decimal b)
            {
                var edits=new List<EstimateEditPreview.Edit>();
                foreach(var (id,value,beforeValue) in new[]{(aId,a,aBefore!.Value),(bId,b,bBefore!.Value)})
                {
                    if(value==beforeValue)continue;
                    var row=Row(id).Source;var input=value.ToString(CultureInfo.InvariantCulture);
                    Need(linkedSeries!.TryLiteral(linkedIdentity!,linkedBasis!,source,opening,row,input,out var delta),"linked exact model literal");
                    edits.Add(new((int)id,"qty",input){LinkedPrice=new EstimateEditPreview.LinkedPriceMoney(linkedBasis!,null,row,input,delta!){QuantitySeries=linkedSeries}});
                }
                if(edits.Count==0)return source;
                var projection=EstimateDeletePreview.RootSaleProjection.CaptureLinked(source,edits[0],default);
                foreach(var edit in edits)projection=projection?.Append(edit);
                return projection?.Document??throw new InvalidOperationException("Missing shared linked total oracle");
            }
            var linkedModels=linked?(linkedStale?new[]{(aBefore!.Value,bBefore!.Value),(aAfter,bBefore.Value),(3m,bBefore.Value)}:
                new[]{(aBefore!.Value,bBefore!.Value),(aAfter,bBefore.Value),(aBefore.Value,bAfter),(aAfter,bAfter)}).ToDictionary(x=>x,x=>LinkedModel(x.Item1,x.Item2)):null;
            bool LinkedExact(decimal? a,decimal? b,bool pending)
            {
                if(a is not decimal aq||b is not decimal bq||linkedModels is null||!linkedModels.TryGetValue((aq,bq),out var expected)||!grid.IsVisible)return false;
                if(Row(aId).PreviewQtyText!=EstimateVisualPolicy.Quantity(aq)||Row(bId).PreviewQtyText!=EstimateVisualPolicy.Quantity(bq)||
                    Row(aId).DisplayAmount!=Money.Amount(aq,1325m)||Row(bId).DisplayAmount!=Money.Amount(bq,533m))return false;
                var labels=EstimateView.FormatEstimateMoneyLabels(expected,provisional:pending);
                if(((TextBlock)page.FindName("TotalText")).Text!=labels.Total||((TextBlock)page.FindName("MaterialsText")).Text!=labels.Materials||
                    ((TextBlock)page.FindName("VatText")).Text!=labels.Vat)return false;
                foreach(int system in new[]{590,591})
                {
                    var section=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&r.Source.SystemId==system);
                    var amount=expected.Rows.Single(r=>r.IsSystem&&r.SystemId==system).Amount;
                    if(section.DisplayAmountText!=EstimateVisualPolicy.AmountText(amount)||pending&&system==(linkedStale||first?591:590)&&!section.OwnsSectionAmountPreview(amount))return false;
                }
                return true;
            }
            var footer=(TextBlock)page.FindName("TotalText");
            decimal Calculate(decimal a,decimal b)
            {
                if(a==1m&&b==1m)return source.Totals.Total;
                var edits=new List<EstimateEditPreview.Edit>();
                if(a!=1m)edits.Add(new((int)A,"qty",a.ToString(CultureInfo.InvariantCulture)));
                if(b!=1m)edits.Add(new((int)B,"price",b.ToString(CultureInfo.InvariantCulture)));
                return (EstimateEditPreview.TryCreate(source,edits)??throw new InvalidOperationException("Missing canonical total oracle")).Totals.Total;
            }
            var totals=company||linked||grouped||twin?null:(stale?new[]{(1m,1m),(2m,1m),(3m,1m)}:new[]{(1m,1m),(2m,1m),(1m,4m),(2m,4m)})
                .ToDictionary(x=>x,x=>Calculate(x.Item1,x.Item2));
            var twinModels=twinFixture is null?null:(stale?new[]{(aBefore!.Value,bBefore!.Value),(aAfter,bBefore.Value),(RuntimeTwinTwoWpfClientsChecks.AStale,bBefore.Value)}:
                new[]{(aBefore!.Value,bBefore!.Value),(aAfter,bBefore.Value),(aBefore.Value,bAfter),(aAfter,bAfter)})
                .ToDictionary(x=>x,x=>twinFixture.Model(source,x.Item1,x.Item2));
            bool TwinExact(decimal? a,decimal? b,bool pending,decimal? c=null)
            {
                if(a is not decimal qty||b is not decimal price||twinModels is null||!twinModels.TryGetValue((qty,price),out var model)||!grid.IsVisible)return false;
                if(Row(aId).PreviewQtyText!=EstimateVisualPolicy.Quantity(qty)||Row(bId).PreviewPriceText!=EstimateVisualPolicy.Money(price)||
                    Row(aId).DisplayAmount!=Money.Amount(qty,115059m)||Row(bId).DisplayAmount!=Money.Amount(1m,price))return false;
                if(three)
                {
                    if(c is not decimal plan)return false;
                    var purchase=Row(RuntimeTwinThreeWpfClientsChecks.C);
                    var purchaseSection=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&r.Source.SystemId==32559);
                    if(purchase.PreviewPurchaseText!=EstimateVisualPolicy.Money(plan)||purchase.DisplayAmount!=Money.Amount(2m,6690m)||
                        purchaseSection.DisplayAmountText!=EstimateVisualPolicy.AmountText(model.Rows.Single(r=>r.IsSystem&&r.SystemId==32559).Amount))return false;
                }
                var labels=EstimateView.FormatEstimateMoneyLabels(model,provisional:pending);
                var section=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&r.Source.SystemId==32560);
                return footer.Text==labels.Total&&((TextBlock)page.FindName("MaterialsText")).Text==labels.Materials&&
                    ((TextBlock)page.FindName("VatText")).Text==labels.Vat&&section.DisplayAmountText==EstimateVisualPolicy.AmountText(model.Rows.Single(r=>r.IsSystem&&r.SystemId==32560).Amount);
            }
            // The independently refreshed Summary has its own authoritative
            // completed cursor. Its parent remains the exact owning object;
            // only the native Summary cut advances on the cost-tab peer poll.
            bool GroupCheckpoint(long expectedVersion)=>State("SummarySnapshotReady") is true&&
                State("_scopedCursor") is SqlWriteFeedCursor {IsPartial:false} parent&&
                State("_scopedSummaryCursor") is SqlWriteFeedCursor {IsPartial:false} summary&&
                State("_summaryFeedObserved") is SqlWriteFeedCursor {IsPartial:false} observed&&
                ReferenceEquals(State("_scopedSummaryOwner"),parent)&&ReferenceEquals(State("_summaryFeedBasis"),summary)&&
                summary.IsCompletedContinuationOf(parent)&&summary.IsSameCompletedCheckpoint(observed)&&
                parent.ProtocolEpoch==epoch&&summary.ProtocolEpoch==epoch&&summary.Version==expectedVersion;
            bool CompanyExact(RuntimeCompanySummaryTwoWpfClientsChecks view,decimal? a,decimal? b,bool pending,Action<string,bool>? observe)
            {
                if(!view.Exact(a,b,pending,first?aId:bId,observe))return false;
                bool parentTotal=State("_estimate") is EstimateDocument parent&&parent.Totals==source.Totals;
                observe?.Invoke("parent_total",parentTotal);
                return parentTotal;
            }
            bool Exact(decimal? a,decimal? b,bool pending=false,long groupedVersion=0,decimal? c=null,Action<string,bool>? observe=null)=>twin?TwinExact(a,b,pending,c):groupView is {} groups?
                groups.Exact(a,b,pending,State("_costSummaryData") as CostSummaryData)&&(pending||GroupCheckpoint(groupedVersion)):
                summaryView is {} view?
                CompanyExact(view,a,b,pending,observe):
                linked?LinkedExact(a,b,pending):
                a is decimal qty&&b is decimal price&&grid.IsVisible&&Row(A).PreviewQtyText==EstimateVisualPolicy.Quantity(qty)&&
                Row(B).PreviewPriceText==EstimateVisualPolicy.Money(price)&&Row(A).DisplayAmount==Money.Amount(qty,1183m)&&
                Row(B).DisplayAmount==Money.Amount(2m,price)&&footer.Text==totals![(qty,price)].ToString("N2",Ru);
            void DescribeGroupedObservation(decimal? a,decimal? b,string phase,long expectedVersion,bool report=false)
            {
                var published=State("_costSummaryData") as CostSummaryData;
                string Cursor(string name)=>State(name) is SqlWriteFeedCursor c?$"{c.Version}/{c.IsPartial}/{c.ProtocolEpoch:N}":"none";
                var paint=groupView!.Exact(a,b,true,published,report);
                var dto=groupView.PublishedExact(a,b,published);
                Console.WriteLine($"WPF_GROUP_PEER_OBSERVE role={role} phase={phase} expected_version={expectedVersion} paint={paint} dto={dto} checkpoint={GroupCheckpoint(expectedVersion)} parent={Cursor("_scopedCursor")} summary={Cursor("_scopedSummaryCursor")} observed={Cursor("_summaryFeedObserved")} parent_owner_ref={ReferenceEquals(State("_scopedSummaryOwner"),State("_scopedCursor"))} summary_basis_ref={ReferenceEquals(State("_summaryFeedBasis"),State("_scopedSummaryCursor"))} summary_ready={State("SummarySnapshotReady")} idle={Idle()} unsafe={Unsafe()} active={window.IsActive} history={History("_scopedUndo").Length} saveError={State("_saveError")} conflict={State("_serverConflict")} unresolved={State("_scopedUnresolved") is not null}");
            }
            void Observe(decimal? a,decimal? b,string phase,bool cleanup=false,long groupedVersion=0,decimal? c=null)
            {
                using var fiveForeground=five?.Foreground();
                // A foreground peer poll uses the existing real Window.IsActive
                // guard. Both processes take turns; never change that guard.
                var elapsed=Stopwatch.StartNew();
                if(!Exact(a,b,groupedVersion:groupedVersion,c:c)||!Idle())window.Activate();
                try{WaitFor(()=>Unsafe()||Idle()&&Exact(a,b,groupedVersion:groupedVersion,c:c),phase,20,cleanup);}
                catch
                {
                    if(linked)DescribeLinkedObservation(a,b,phase);
                    if(grouped)DescribeGroupedObservation(a,b,phase+" timeout",groupedVersion,report:true);
                    throw;
                }
                if(linked)DescribeLinkedObservation(a,b,phase);
                if(grouped)DescribeGroupedObservation(a,b,phase,groupedVersion);
                if(company&&(!Exact(a,b)||Unsafe()||!Idle()))Console.WriteLine($"WPF_COMPANY_PEER_OBSERVE phase={phase} exact={Exact(a,b)} idle={Idle()} serverConflict={State("_serverConflict")} saveError={State("_saveError")} unresolved={State("_scopedUnresolved") is not null} history={History("_scopedUndo").Length}");
                Need(!Unsafe()&&Exact(a,b,groupedVersion:groupedVersion,c:c)&&Idle(),phase+" local authoritative peer values differ");
                Console.WriteLine($"WPF_PEER_OBSERVED role={role} wait_ms={elapsed.Elapsed.TotalMilliseconds:F1} phase={phase}");
            }
            void DescribeLinkedObservation(decimal? a,decimal? b,string phase)
            {
                try
                {
                    string Cursor(string name)=>State(name) is SqlWriteFeedCursor c?$"{c.Version}/{c.IsPartial}":"none";
                    Console.WriteLine($"WPF_LINKED_OBSERVE role={role} phase={phase} exact={Exact(a,b)} idle={Idle()} unsafe={Unsafe()} server_conflict={State("_serverConflict")} save_error={State("_saveError")} unresolved={State("_scopedUnresolved") is not null} await_readback={State("_saveAwaitingReadback")} refreshing={State("_refreshing")} own_history={History("_scopedUndo").Length} cursor={Cursor("_scopedCursor")} feed={Cursor("_scopedFeedCursor")} actual_a={Row(aId).PreviewQtyText} actual_b={Row(bId).PreviewQtyText} expected_a={a} expected_b={b} total=[{footer.Text}] active={window.IsActive}");
                }
                catch(Exception ex){Console.WriteLine($"WPF_LINKED_OBSERVE_DIAGNOSTIC {ex.GetType().Name}");}
            }
            if(grouped)
            {
                DescribeGroupedObservation(aBefore,bBefore,"opening",0,report:true);
                Need(groupView!.Exact(aBefore,bBefore,false,State("_costSummaryData") as CostSummaryData,report:true)&&GroupCheckpoint(0),"exact pristine grouped projection differs");
                Console.WriteLine($"WPF_GROUP_OPEN role={role} graph_cells={baseline.Cells.Count} full_groups=2 members=8 raw_digest={groupedRawDigest}");
            }
            Need(Exact(aBefore,bBefore,c:three?RuntimeTwinThreeWpfClientsChecks.CBefore:null),"opening canonical UI differs");
            Need(State("_scopedEstimatePollTimer") is DispatcherTimer {IsEnabled:true} feedTimer &&
                feedTimer.Interval>TimeSpan.Zero && feedTimer.Interval<=TimeSpan.FromSeconds(2),
                "active estimate must observe peer changes on the shared two-second timer");
            if(five is not null)
            {
                five.BindRuntime(WaitFor,()=>RuntimeFiveWpfClientsChecks.ReadJournal(
                    ()=>SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce)),
                    state=>five.Plan.Twin?NativePair(state.A,state.B,state.C):NativePair(state.D,state.E));
                five.Ready(session,opening.ProtocolEpoch,opening.Version.ToString(CultureInfo.InvariantCulture));
            }
            Mark("ready",session.ToString("N")+"|"+Environment.ProcessId+"|"+opening.Version);
            var peerReadies=peers.ToDictionary(owner=>owner,owner=>WaitFrom(owner,"ready").Split('|'));
            var peerSessions=new Dictionary<string,Guid>();var pids=new HashSet<int>{Environment.ProcessId};
            foreach(var (owner,ready) in peerReadies)
            {
                Need(ready.Length==3&&Guid.TryParseExact(ready[0],"N",out var peerSession)&&peerSession!=session&&
                    int.TryParse(ready[1],out var pid)&&pids.Add(pid)&&!peerSessions.ContainsValue(peerSession)&&
                    ready[2]==opening.Version.ToString(CultureInfo.InvariantCulture),"independent WPF process sessions and opening checkpoints");
                peerSessions.Add(owner,Guid.ParseExact(ready[0],"N"));
            }
            var peerReady=peerReadies[peer];
            string Tag(Guid owner,Guid op)=>owner.ToString("N")+"|"+op.ToString("N");
            Guid OperationFrom(string owner,string phase,bool cleanup=false,int seconds=15)
            {
                var marker=WaitFrom(owner,phase,seconds,cleanup).Split('|');
                if(marker.Length!=2||marker[0]!=peerReadies[owner][0]||!Guid.TryParseExact(marker[1],"N",out var op)||op==Guid.Empty)
                    throw new InvalidOperationException("Missing exact peer operation identity for "+owner+" "+phase);
                if(three&&(phase is "applied" or "inverse"))VerifyJournal(op,peerSessions[owner]);
                return op;
            }
            Guid PeerOperation(string phase,bool cleanup=false,int seconds=15)=>OperationFrom(peer,phase,cleanup,seconds);
            void VerifyJournal(Guid op,Guid owner)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var q=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session AND outcome=1",conn);
                q.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=op;q.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=owner;
                Need(Convert.ToInt64(q.ExecuteScalar())==1,"actual exact peer durable receipt absent");
            }
            void VerifyTwinJournal(long applied,Guid own,Guid peer,Guid? rejected=null)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var cmd=new SqlCommand("SELECT COUNT_BIG(CASE WHEN outcome=1 AND client_session_id=@own THEN 1 END),COUNT_BIG(CASE WHEN outcome=1 AND client_session_id=@peer THEN 1 END),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT_BIG(CASE WHEN outcome<>1 AND (@rejected IS NULL OR operation_id<>@rejected OR client_session_id<>@peer) THEN 1 END) FROM dbo.gmc_write_operations",conn);
                cmd.Parameters.Add("@own",SqlDbType.UniqueIdentifier).Value=own;cmd.Parameters.Add("@peer",SqlDbType.UniqueIdentifier).Value=peer;
                cmd.Parameters.Add("@rejected",SqlDbType.UniqueIdentifier).Value=(object?)rejected??DBNull.Value;
                using var row=cmd.ExecuteReader();
                Need(row.Read()&&row.GetInt64(0)==2&&row.GetInt64(1)==(rejected is null?2:0)&&row.GetInt64(2)==applied&&row.GetInt64(3)==0,
                    "Twin exact own/peer durable journal and no extra applied/replayed operation");
            }
            void VerifyCopiedSnapshotReceipt(SqlWritePreparedCommand prepared,bool current)
            {
                Need(prepared.Adapter is SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true},"copied Snapshot receipt adapter required");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var snapshot=conn.BeginTransaction(IsolationLevel.Snapshot);
                var values=((SqlEstimateIdentityCommand)prepared.Adapter).ReadReceiptValues(conn,snapshot,document,default);
                bool matched=values is not null&&values.Count==prepared.Intent.Changes.Count&&prepared.Intent.Changes.All(c=>
                    values.TryGetValue(c.Target,out var value)&&value.Equals(c.Desired));
                Need(current?matched:values is null,"copied Snapshot postimage must match or refuse superseded own receipt");
                snapshot.Rollback();
                Console.WriteLine($"WPF_LINKED_SNAPSHOT_RECEIPT role={role} current={current} matched={matched} stale_refused={!current} operation={prepared.Intent.OperationId:N}");
            }
            bool LinkedLiteralIntent(SqlWritePreparedCommand prepared,long id,double? before,double? after)
            {
                // The native identity writer owns both the qty field and its
                // formula key, even though a literal changes only raw qty.
                // Require the exact unchanged NULL formula guard, not a
                // one-field approximation or an unrestricted change list.
                return prepared.Adapter is SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true}&&prepared.Intent.Changes.Count==2&&
                    prepared.Intent.Changes.SingleOrDefault(c=>c.Target==Target(id,"qty")) is {} quantity&&
                    quantity.Expected.MatchesNative(before)&&quantity.Desired.MatchesNative(after)&&
                    prepared.Intent.Changes.SingleOrDefault(c=>c.Target==Target(id,"formula_qty")) is {} formula&&
                    formula.Expected.Value is null&&formula.Desired.Value is null;
            }
            Task<ContractCellSaveQueue.Receipt>? enteredCompletion=null;
            IDisposable? fiveInputPermit=null;
            SqlWritePreparedCommand Enter(long id,string field,string input)
            {
                if(five is not null)
                {
                    Need(fiveInputPermit is null,"one actual foreground input at a time");
                    fiveInputPermit=five.Foreground();
                    Need(!five.Failed(),"five input refused after acquiring foreground on failed campaign");
                }
                window.Activate();object row=groupView is {} group?group.Header(id):summaryView is {} costView?costView.Row(id):Row(id);
                var key=company||grouped?RuntimeCompanySummaryTwoWpfClientsChecks.Column(field):three&&field=="purchase_price"?"purchase":field;
                var col=grid.Columns.Single(c=>c.SortMemberPath==key&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
                grid.ScrollIntoView(row,col);grid.UpdateLayout();
                var cell=ScopedEnterHarness.VisibleCell(grid,row,col)??throw new InvalidOperationException("Physical cell not visible");
                var watch=Stopwatch.StartNew();GridEditingChecks.Click(cell,1);
                Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col),"first click must select only");
                Need(GridEditingChecks.TypeAtCell(cell,input).Handled&&GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))
                    is {IsReadOnly:false,IsKeyboardFocusWithin:true} editor&&editor.Text==input,"real first-key editor rejected");
                double ready=watch.Elapsed.TotalMilliseconds;watch.Restart();ScopedEnterHarness.Enter(grid);
                double enterMs=watch.Elapsed.TotalMilliseconds;
                // The company scalar reserves synchronously and prepares its
                // actual typed FIFO head on the existing worker. Observe that
                // exact command while the real native hold is still active.
                if(company||linked||grouped||twin)WaitFor(()=>Unsafe()||Member(State("_scopedCellBurst"),"Accepted") is System.Collections.IEnumerable q&&
                    q.Cast<object>().Any(),grouped?"actual complete group work head prepared":linked?"actual copied quantity head prepared":"actual company work head prepared",5);
                var burst=State("_scopedCellBurst");
                var entries=(Member(burst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray();
                var prepared=entries is [var entry]?Member(entry,"Command") as SqlWritePreparedCommand:null;
                enteredCompletion=entries is [var pending]?Member(pending,"Completion") as Task<ContractCellSaveQueue.Receipt>:null;
                if(linked)Console.WriteLine($"WPF_LINKED_PREPARED role={role} id={id} entries={entries?.Length??0} unsafe={Unsafe()} conflict={State("_serverConflict")} save_error={State("_saveError")} unresolved={State("_scopedUnresolved") is not null} adapter={prepared?.Adapter.GetType().Name??"none"} completion={enteredCompletion is not null} fields={string.Join(",",prepared?.Intent.Changes.Select(c=>$"{c.Target.Id}/{c.Target.Field}:{c.Expected.Value??"NULL"}->{c.Desired.Value??"NULL"}")??[])}");
                if(grouped)Console.WriteLine($"WPF_GROUP_PREPARED role={role} system={id} entries={entries?.Length??0} unsafe={Unsafe()} adapter={prepared?.Adapter.GetType().Name??"none"} changes={prepared?.Intent.Changes.Count??0}");
                Need((!linked&&!grouped||!Unsafe())&&enteredCompletion is not null&&prepared is not null&&prepared.Intent.ClientSessionId==session&&prepared.Intent.ProtocolEpoch==epoch&&
                    (twin?twinFixture!.Intent(prepared,id,field,decimal.Parse(input,CultureInfo.InvariantCulture))&&
                        Member(burst,"FinancialReservations") is IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> twinReservations&&
                        twinReservations.SingleOrDefault() is {} twinReservation&&twinReservation.Position==id&&twinReservation.Field==field&&prepared.Intent.Changes.Contains(twinReservation.Change):
                        grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.ExactIntent(prepared,id,field,null,double.Parse(input,CultureInfo.InvariantCulture)):
                        linked?LinkedLiteralIntent(prepared,id,id==aId?(double)aBefore!.Value:(double)bBefore!.Value,double.Parse(input,CultureInfo.InvariantCulture)):
                        company?prepared.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true}&&prepared.Intent.Changes.Count==1&&
                        Member(burst,"FinancialReservations") is IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> reservations&&
                        reservations.SingleOrDefault() is {} reservation&&reservation.Position==id&&reservation.Field==field&&
                        prepared.Intent.Changes.Contains(reservation.Change):
                        prepared.Adapter is SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} writer&&writer.PositionIds.SequenceEqual([id])&&prepared.Intent.Changes.Count==2)&&
                    (grouped||prepared.Intent.Changes.Any(c=>c.Target==Target(id,field)&&
                        c.Expected.MatchesNative(twin?(double?)(three&&id==RuntimeTwinThreeWpfClientsChecks.C?RuntimeTwinThreeWpfClientsChecks.CBefore:id==aId?aBefore:bBefore):company?null:linked?(id==aId?(double)aBefore!.Value:(double)bBefore!.Value):1d)&&c.Desired.MatchesNative(double.Parse(input,CultureInfo.InvariantCulture)))),"actual Enter did not create exact common native writer");
                if(companyStale||twin&&stale)Need(prepared!.DomainScope.TryGetMode(SqlWriteScopeKey.ForField(Target(id,field)),out var staleMode)&&
                    staleMode==SqlWriteLockMode.Exclusive,"same-target company command lacks exclusive native field scope");
                if(sameRoot)
                {
                    var mine=Target(id,field);var other=Target(id,field==aField?bField:aField);
                    Need(prepared!.Intent.Changes is [var change]&&change.Target==mine&&
                        !prepared.Intent.Expectations.Any(e=>e.Target==other)&&
                        prepared.DomainScope.TryGetMode(SqlWriteScopeKey.ForField(mine),out var mode)&&mode==SqlWriteLockMode.Exclusive&&
                        !prepared.DomainScope.TryGetMode(SqlWriteScopeKey.ForField(other),out _),
                        "same physical root work fields did not keep disjoint logical scopes");
                }
                Console.WriteLine($"WPF_PEER_INPUT role={role} company={company} grouped={grouped} same_root={sameRoot} id={id} field={field} ready_ms={ready:F1} enter_ms={enterMs:F1}");
                return prepared!;
            }
            bool Pending(SqlWritePreparedCommand command)=>State("_scopedQueue") is ContractCellSaveQueue {PendingCount:>0,Blocked:false} &&
                Member(State("_scopedCellBurst"),"Accepted") is System.Collections.IEnumerable entries&&
                entries.Cast<object>().Any(e=>ReferenceEquals(Member(e,"Command"),command)&&Member(e,"Completion") is Task {IsCompleted:false}) &&
                History("_scopedUndo").Length==0&&!Unsafe();
            void Hold(long id,Action<SqlConnection,SqlTransaction> work)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
                using var lockRow=new SqlCommand(twin?"""
                    SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)
                    WHERE p.id=@id AND p.system_id=@system AND p.parent_id IS NULL AND p.stage_src IS NULL;
                    """:grouped?"""
                    SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)
                    WHERE p.id=@id AND p.system_id=@system AND p.parent_id IS NULL AND p.stage_src IS NULL
                      AND p.work_cost IS NULL AND p.work_sell IS NULL;
                    """:"""
                    SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK)
                    JOIN dbo.systems s ON s.id=p.system_id
                    WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL;
                    """,conn,tx){CommandTimeout=5};
                var key=lockRow.Parameters.Add("@id",SqlDbType.BigInt);
                if(grouped)lockRow.Parameters.Add("@system",SqlDbType.BigInt).Value=id;
                else if(twin)lockRow.Parameters.Add("@system",SqlDbType.BigInt).Value=three&&id==RuntimeTwinThreeWpfClientsChecks.C?32559L:32560L;
                else if(!twin)lockRow.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
                foreach(var physical in grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.Members(id):new[]{id})
                {
                    key.Value=physical;Need(Convert.ToInt64(lockRow.ExecuteScalar())==physical,"cannot hold exact physical fixture root/group member");
                }
                try
                {
                    work(conn,tx);
                    if(five is {Plan.GlobalRole:"a" or "d"})five.BeforeHolderRelease();
                }
                catch
                {
                    // Publish the campaign failure before another global role can
                    // obtain the foreground permit or the held SQL row is released.
                    // Marker failure must not replace the original exception.
                    if(five is not null)
                        try{five.MarkFailed();}catch(Exception markerError){Console.WriteLine("FIVE_WPF_FAILURE_MARKER_ERROR "+markerError.GetType().Name);}
                    throw;
                }
                finally
                {
                    fiveInputPermit?.Dispose();fiveInputPermit=null;
                    tx.Rollback();
                }
            }
            void Held(SqlConnection conn,SqlTransaction tx,SqlWritePreparedCommand command,decimal? a,decimal? b,decimal? c=null)
            {
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",conn,tx){CommandTimeout=2};
                bool blocked=false;
                if(five is null)
                {
                    WaitFor(()=>{if(!blocked)blocked=Convert.ToInt32(inspect.ExecuteScalar())>0;return blocked&&Exact(a,b,pending:true,c:c)||!Pending(command);},"actual held local canonical UI",5);
                    Need(blocked&&Pending(command)&&Exact(a,b,pending:true,c:c),"pending SQL lock and exact visible own amount/total not simultaneously proved");
                }
                else
                {
                    // Preserve the original short-circuit predicates and five-second
                    // deadline. Record only the booleans actually observed while the
                    // same native row lock is held, not a second query after release.
                    var elapsed=Stopwatch.StartNew();
                    var parts=new Dictionary<string,bool>(StringComparer.Ordinal);
                    bool? pendingObserved=null,exactObserved=null,queueBlocked=null,queueFailed=null,unsafeObserved=null,globalFailed=null;
                    int? queuePending=null;
                    void ResetObservation(){parts.Clear();pendingObserved=null;exactObserved=null;}
                    bool ObservePending(){pendingObserved=Pending(command);return pendingObserved.Value;}
                    bool ObserveExact(){exactObserved=Exact(a,b,pending:true,c:c,observe:(name,equal)=>parts[name]=equal);return exactObserved.Value;}
                    void QueueState()
                    {
                        var queue=State("_scopedQueue") as ContractCellSaveQueue;
                        queueBlocked=queue?.Blocked;queuePending=queue?.PendingCount;
                        queueFailed=queue is null?null:queue.FirstFailure is not null;
                        unsafeObserved=Unsafe();globalFailed=five.Failed();
                    }
                    bool ObserveWait()
                    {
                        ResetObservation();
                        if(!blocked)blocked=Convert.ToInt32(inspect.ExecuteScalar())>0;
                        bool result=blocked&&ObserveExact()||!ObservePending();
                        QueueState();
                        return result;
                    }
                    bool ObserveFinal()
                    {
                        ResetObservation();
                        bool result=blocked&&ObservePending()&&ObserveExact();
                        QueueState();
                        return result;
                    }
                    static string Flag(bool? value)=>value is null?"UNKNOWN":value.Value?"true":"false";
                    try
                    {
                        WaitFor(ObserveWait,"actual held local canonical UI",5);
                        Need(ObserveFinal(),"pending SQL lock and exact visible own amount/total not simultaneously proved");
                    }
                    catch
                    {
                        string detail=string.Join(",",parts.OrderBy(p=>p.Key).Select(p=>$"{p.Key}:{Flag(p.Value)}"));
                        Console.WriteLine(FormattableString.Invariant($"FORGE_FIVE_HELD_FAILURE role={five.Plan.GlobalRole} observed_blocked={Flag(blocked)} observed_pending={Flag(pendingObserved)} observed_exact={Flag(exactObserved)} queue_pending={queuePending?.ToString(CultureInfo.InvariantCulture)??"UNKNOWN"} queue_blocked={Flag(queueBlocked)} queue_failed={Flag(queueFailed)} unsafe={Flag(unsafeObserved)} global_failed={Flag(globalFailed)} elapsed_ms={elapsed.Elapsed.TotalMilliseconds:F3} observed_components={detail} unobserved_components=UNKNOWN native_hold_release_pending=true"));
                        throw;
                    }
                }
                Console.WriteLine($"WPF_PEER_HELD role={role} native_blocked=True own_visible=True ack=False");
                if(five is not null)
                {
                    five.RecordPending(command);
                    fiveInputPermit?.Dispose();fiveInputPermit=null;
                }
            }
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) Confirm(SqlWritePreparedCommand prepared,bool cleanup=false)
            {
                WaitFor(()=>Unsafe()||History("_scopedUndo").Length==1,"actual own WPF receipt",cleanup:cleanup);
                var history=History("_scopedUndo");
                if(sameRoot&&(Unsafe()||history.Length!=1))Console.WriteLine($"WPF_SAME_ROOT_ACK role={role} serverConflict={State("_serverConflict")} saveError={State("_saveError")} unresolved={State("_scopedUnresolved") is not null} history={history.Length}");
                Need(!Unsafe()&&history.Length==1&&ReferenceEquals(history[0].Command,prepared)&&
                    SqlWriteReceipt.IsConfirmed(session,prepared.Intent,history[0].Result),"missing exact own confirmed WPF history; no replay");
                VerifyJournal(prepared.Intent.OperationId,session);
                if(grouped)Need(RuntimeGroupedSummaryTwoWpfClientsChecks.ExactReceipt(prepared,history[0].Result,first?aId:bId,first?aField:bField,null,first?(double)aAfter:(double)bAfter),"exact full group own receipt missing");
                if(linked)Need(prepared.Adapter is SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true} writer&&
                    prepared.Intent.Changes.SingleOrDefault(c=>c.Target==Target(first?aId:bId,"qty")) is {} qty&&
                    LinkedLiteralIntent(prepared,qty.Target.Id,first?(double)aBefore!.Value:(double)bBefore!.Value,first?(double)aAfter:(double)bAfter)&&
                    linkedSeries!.OwnReceipt(writer,history[0].Result.Receipt!,session,linkedIdentity!) is {} change&&change.Target==qty.Target&&
                    change.Before.Equals(qty.Expected)&&change.After.Equals(qty.Desired),"exact copied-root own receipt and unchanged formula missing");
                if(twin)
                {
                    var cell=three?RuntimeTwinThreeWpfClientsChecks.Target(role!):new RuntimeTwinThreeWpfClientsChecks.Cell(first||stale?aId:bId,
                        first||stale?aField:bField,first||stale?aBefore!.Value:bBefore!.Value,first||stale?aAfter:bAfter);
                    Need(prepared.Adapter is SqlFinancialGraphCommand twinWriter&&twinWriter.OwnFinancialRootValue(history[0].Result.Receipt!,session) is {} twinValue&&
                        twinValue.Target==Target(cell.Id,cell.Field)&&twinValue.Before.MatchesNative((double)cell.Before)&&twinValue.After.MatchesNative((double)cell.After),
                        "Twin actual own exact numeric/formula receipt missing");
                }
                if(company)Need(prepared.Adapter is SqlFinancialGraphCommand graph&&graph.OwnFinancialRootValue(history[0].Result.Receipt!,session) is {} scalar&&
                    scalar.Before.Value is null&&scalar.Target==prepared.Intent.Changes.Single().Target&&scalar.After.Equals(prepared.Intent.Changes.Single().Desired),
                    "company exact native addressed work receipt missing");
                void Denied(Action inverse,string reason)
                {
                    try{inverse();}catch(InvalidOperationException){return;}
                    throw new InvalidOperationException(reason+" unexpectedly admitted");
                }
                void TryInverse(Guid owner,SqlWriteExecutionResult result)
                {
                    if(prepared.Adapter is SqlFinancialGraphCommand financial)_=financial.CreateInverse(owner,result,Guid.NewGuid());
                    else if(prepared.Adapter is SqlEstimateIdentityCommand identityCommand)_=identityCommand.CreateInverse(owner,result,Guid.NewGuid());
                    else _=((SqlPurchasePriceKeyCommand)prepared.Adapter).CreateInverse(owner,result,Guid.NewGuid());
                }
                foreach(var other in five?.ForeignSessions()??peerSessions.Values.ToArray())
                    Denied(()=>TryInverse(other,history[0].Result),"Foreign owner inverse");
                Denied(()=>TryInverse(session,new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed)),"Unknown own inverse");
                // Simulate lost ACK only by reading an already confirmed exact
                // fingerprint. Do not retry the original operation.
                var recovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,prepared.Intent);
                Need(SqlWriteReceipt.IsConfirmed(session,prepared.Intent,recovered)&&
                    recovered.Receipt!.Changes.SequenceEqual(history[0].Result.Receipt!.Changes),"exact durable ACK reconciliation failed");
                if(linked)VerifyCopiedSnapshotReceipt(prepared,current:true);
                five?.RecordForward(prepared,history[0].Result);
                return history[0];
            }
            object? ReadTwinUndoPredicate(string name,params object?[] args)
            {
                try
                {
                    var method=page.GetType().GetMethods(Members).SingleOrDefault(m=>m.Name==name&&m.GetParameters().Length==args.Length);
                    return method?.Invoke(page,args)??"missing";
                }
                catch(Exception ex){return "diagnostic_"+ex.GetType().Name;}
            }
            void DescribeTwinUndo(string phase,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) own)
            {
                if(!twin||!stale&&!three)return;
                var button=(Button)page.FindName("UndoButton");
                var history=History("_scopedUndo");
                string Cursor(string name)=>State(name) is SqlWriteFeedCursor c?$"{c.Version}/{c.IsPartial}/{c.ProtocolEpoch:N}":"none";
                bool feed=State("_scopedCursor") is SqlWriteFeedCursor ownCursor&&State("_scopedFeedCursor") is SqlWriteFeedCursor observed&&observed.IsCompletedContinuationOf(ownCursor);
                Console.WriteLine($"WPF_TWIN_UNDO_GATE role={role} phase={phase} button={button.IsEnabled} button_visible={button.IsVisible} active={window.IsActive} page_enabled={page.IsEnabled} page_visible={page.IsVisible} idle={Idle()} unsafe={Unsafe()} owner_ready={ReadTwinUndoPredicate("ScopedEstimateReady",State("_estimate"))} history_ready={ReadTwinUndoPredicate("ScopedHistoryReady",true,false)} own_history={history.Length} exact_step={history.Length==1&&ReferenceEquals(history[0].Command,own.Command)} confirmed={SqlWriteReceipt.IsConfirmed(session,own.Command.Intent,own.Result)} redo={History("_scopedRedo").Length} feed_continuation={feed} cursor={Cursor("_scopedCursor")} observed={Cursor("_scopedFeedCursor")}");
                Console.WriteLine($"WPF_TWIN_UNDO_DETAIL phase={phase} read_write={page.CacheReadOrWriteInProgress} unsettled={page.HasUnsettledCacheWrites} nested_async={page.NestedCacheAsyncInProgress} nested={page.HasNestedCacheActivity} active_editor={ReadTwinUndoPredicate("HasActiveEstimateEdit")} deferred_readback={State("_deferredFinancialReadback") is not null} pending={State("_pendingWrites")} scoped_pending={State("ScopedQueuePending")} scoped_blocked={State("ScopedQueueBlocked")} refreshing={State("_refreshing")} reload_cancel={State("_reloadCancellation") is not null} revision_equal={Equals(State("_publishedEstimateRevision"),State("_serverRevision"))} await_readback={State("_saveAwaitingReadback")} unresolved={State("_scopedUnresolved") is not null} save_error={State("_saveError") is not null} has_recovery={page.HasCellRecovery} focus={Keyboard.FocusedElement?.GetType().Name}");
            }
            Guid Undo((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) own,long id,string field,double? previous,double? restored,bool cleanup=false)
            {
                five?.BeforeUndo();
                using var fiveForeground=five?.Foreground();
                var button=(Button)page.FindName("UndoButton");
                bool OwnStep()=>History("_scopedUndo") is [var step]&&ReferenceEquals(step.Command,own.Command)&&
                    SqlWriteReceipt.IsConfirmed(session,own.Command.Intent,step.Result);
                if(five is not null&&company)
                {
                    window.Activate();
                    WaitFor(()=>Unsafe()||Idle()&&button.IsEnabled&&OwnStep(),"five company natural own Undo readiness",20,cleanup);
                }
                if(twin&&(stale||three))
                {
                    DescribeTwinUndo("before_activation",own);
                    Need(!Unsafe()&&OwnStep(),"Twin winner lost exact own receipt before Undo; no replay");
                    // The peer's normal recovery report owned focus. Clicking
                    // the winner's window naturally reactivates it, allowing
                    // its ordinary foreground observation/publish gate to run.
                    // Do not call/force the history predicate's side effects.
                    bool activated=window.Activate();
                    Console.WriteLine($"WPF_TWIN_UNDO_ACTIVATE role={role} returned={activated}");
                    bool Ready()=>Idle()&&button.IsEnabled&&OwnStep()&&!page.HasNestedCacheActivity&&
                        ReadTwinUndoPredicate("HasActiveEstimateEdit") is false&&ReadTwinUndoPredicate("ScopedHistoryReady",true,false) is true;
                    try{WaitFor(()=>Unsafe()||!OwnStep()||Ready(),"Twin winner natural exact own Undo readiness",20,cleanup);}
                    catch{DescribeTwinUndo("natural_ready_timeout",own);throw;}
                    DescribeTwinUndo("after_natural_ready",own);
                    Need(!Unsafe()&&Ready(),"Twin winner actual own Undo still gated; no bypass");
                }
                Need(Idle()&&!Unsafe()&&button.IsEnabled&&History("_scopedUndo") is [var h]&&ReferenceEquals(h.Command,own.Command),"actual own Undo unavailable");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                fiveForeground?.Dispose();
                WaitFor(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==0,"actual own WPF inverse",cleanup:cleanup);
                var redo=History("_scopedRedo");
                if(company&&(Unsafe()||redo.Length!=1))Console.WriteLine($"WPF_COMPANY_PEER_UNDO role={role} serverConflict={State("_serverConflict")} saveError={State("_saveError")} unresolved={State("_scopedUnresolved") is not null} undo={History("_scopedUndo").Length} redo={redo.Length}");
                Need(!Unsafe()&&redo.Length==1&&SqlWriteReceipt.IsConfirmed(session,redo[0].Command.Intent,redo[0].Result)&&
                    (grouped?RuntimeGroupedSummaryTwoWpfClientsChecks.ExactReceipt(redo[0].Command,redo[0].Result,id,field,previous,restored):
                        redo[0].Command.Intent.Changes.Any(c=>c.Target==Target(id,field)&&c.Expected.MatchesNative(previous)&&c.Desired.MatchesNative(restored))),"missing exact own inverse receipt");
                if(linked)Need(LinkedLiteralIntent(redo[0].Command,id,previous,restored),"copied root own inverse must use exact typed qty + unchanged formula guard");
                if(twin)Need(redo[0].Command.Adapter is SqlFinancialGraphCommand twinWriter&&twinWriter.OwnFinancialRootValue(redo[0].Result.Receipt!,session) is {} twinValue&&
                    twinValue.Target==Target(id,field)&&twinValue.Before.MatchesNative(previous)&&twinValue.After.MatchesNative(restored)&&
                    redo[0].Command.Intent.Changes.Count==2&&redo[0].Command.Intent.Changes.Any(c=>c.Target==Target(id,"formulas")&&c.Expected.MatchesNative("{}")&&c.Desired.MatchesNative("{}")),
                    "Twin actual own inverse lost exact numeric/raw map receipt");
                if(company)Need(redo[0].Command.Adapter is SqlFinancialGraphCommand graph&&graph.OwnFinancialRootValue(redo[0].Result.Receipt!,session) is {} scalar&&
                    scalar.Target==Target(id,field)&&scalar.Before.MatchesNative(previous)&&scalar.After.MatchesNative(restored)&&scalar.After.Value is null,
                    "company native own inverse must restore SQL NULL exactly");
                VerifyJournal(redo[0].Command.Intent.OperationId,session);
                if(linked)
                {
                    VerifyCopiedSnapshotReceipt(own.Command,current:false); // same root now restored: old forward receipt is superseded
                    VerifyCopiedSnapshotReceipt(redo[0].Command,current:true); // actual own inverse has exact native postimage
                }
                return redo[0].Command.Intent.OperationId;
            }


            if(three)
            {
                void VerifyFinal(IReadOnlyDictionary<string,(Guid Forward,Guid Inverse)> receipts)
                {
                    Need(!Unsafe()&&Idle()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==1&&page.FindName("UndoButton") is Button {IsEnabled:false},
                        "Triple own history contains no other client's Undo");
                    var sessions=peerSessions.Append(KeyValuePair.Create(role!,session)).ToDictionary(x=>x.Key,x=>x.Value);
                    Need(receipts.Count==3&&sessions.Values.Distinct().Count()==3,"exact three native client sessions");
                    foreach(var (owner,ops) in receipts){VerifyJournal(ops.Forward,sessions[owner]);VerifyJournal(ops.Inverse,sessions[owner]);}
                    if(five is not null)
                    {
                        five.RequireGroupFinal(receipts);
                        five.Finish(()=>CheckNaturalFive(10));
                        return;
                    }
                    using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                    using var count=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT client_session_id),COUNT(DISTINCT operation_id) FROM dbo.gmc_write_operations",conn);
                    using var row=count.ExecuteReader();
                    Need(row.Read()&&row.GetInt64(0)==6&&row.GetInt64(1)==6&&row.GetInt32(2)==3&&row.GetInt32(3)==6,
                        "Triple exact six unique own/peer durable operations, no extras or replay");
                    if(naturalTriple)
                    {
                        row.Close();
                        CheckNaturalTwin(6);
                        Console.WriteLine($"FORGE_NATURAL_TWIN_TRIPLE role={role} exact_native_roots=True original_owner=True own2_each=True J6=True independent_full_native_postflight_required=True");
                    }
                }
                RuntimeTwinThreeWpfClientsChecks.Run(role!,session,new(
                    Mark,(owner,phase)=>OperationFrom(owner,phase,seconds:phase is "observed" or "inverse" or "restored"?45:20),Hold,Enter,
                    (conn,tx,cmd,a,b,c)=>Held(conn,tx,cmd,a,b,c),Pending,cmd=>Confirm(cmd),
                    (a,b,c)=>NativePair(a,b,c),Applied,(a,b,c,phase)=>Observe(a,b,phase,c:c),
                    (own,id,field,previous,restored)=>Undo(own,id,field,previous,restored),VerifyFinal));
                return 0;
            }

            if(stale)
            {
                // Both actual owners opened the same checkpoint and target.
                // B's actual FIFO command must retain the old native field
                // (company SQL NULL, ordinary qty=1) while A owns the native
                // row lock. No synthetic stale intent or duplicated writer.
                decimal staleProposal=twin?RuntimeTwinTwoWpfClientsChecks.AStale:companyStale?8m:3m;
                string winnerText=aAfter.ToString(CultureInfo.InvariantCulture),loserText=staleProposal.ToString(CultureInfo.InvariantCulture);
                string triple=(aBefore?.ToString(CultureInfo.InvariantCulture)??"NULL")+"/"+winnerText+"/"+loserText;
                if(first)
                {
                    SqlWritePreparedCommand? staleA=null;Guid staleB=Guid.Empty;
                    Hold(aId,(conn,tx)=>
                    {
                        staleA=Enter(aId,aField,winnerText);Held(conn,tx,staleA,aAfter,bBefore);
                        Mark("held",Tag(session,staleA.Intent.OperationId));
                        staleB=PeerOperation("pending");
                        Need(Pending(staleA)&&NativePair(aBefore,bBefore)&&Applied()==0,"both actual stale commands not held before A ACK");
                    });
                    Need(staleA is not null&&staleB!=Guid.Empty,"missing actual stale contenders");
                    var winner=Confirm(staleA!,cleanup:true);Observe(aAfter,bBefore,"A won exact native field",cleanup:true);
                    DescribeTwinUndo("winner_published_before_peer_recovery",winner);
                    Mark("applied",Tag(session,winner.Command.Intent.OperationId));
                    // If B's presentation fails after its *definite* refusal,
                    // own A inverse can still restore this isolated fixture.
                    // Never restore while peer outcome remains unknown.
                    var definite=PeerOperation("definite",cleanup:true);
                    Need(definite==staleB&&NativePair(aAfter,bBefore)&&Applied()==1,"B did not definitively refuse its stale actual writer");
                    Exception? recoveryFailure=null;
                    try{Need(PeerOperation("recovered")==staleB,"B recovery referred to another operation");}
                    catch(Exception ex){recoveryFailure=ex;}
                    Need(NativePair(aAfter,bBefore)&&Applied()==1,"peer changed native field after refusal; no inverse");
                    var inverse=Undo(winner,aId,aField,(double)aAfter,(double?)aBefore,cleanup:true);
                    Need(NativePair(aBefore,bBefore)&&Applied()==2,"A own inverse failed exact restore");
                    Mark("inverse",Tag(session,inverse));
                    if(recoveryFailure is not null)throw new InvalidOperationException("B recovery not proved; A known inverse restored",recoveryFailure);
                    // Allow B's actual foreground timer to deliver its existing
                    // 10s poll and finish before A's barrier can preempt it.
                    Need(PeerOperation("restored",seconds:companyStale||linkedStale?30:15)==staleB,"B recovery/restore did not finish exact stale operation");
                    if(twin)VerifyTwinJournal(2,session,Guid.ParseExact(peerReady[0],"N"),staleB);
                    Console.WriteLine($"PASS WPF_STALE twin={twin} role=a company_summary={companyStale} linked_rest={linkedStale} own_winner=True peer_rejected=True own_inverse=True native_restored=True applied=2");
                }
                else
                {
                    var winnerOp=PeerOperation("held");
                    var losing=Enter(aId,aField,loserText);
                    var completion=enteredCompletion??throw new InvalidOperationException("Missing actual FIFO completion");
                    WaitFor(()=>Pending(losing)&&Exact(staleProposal,bBefore,pending:true)||completion.IsCompleted,"B actual held stale preview",5);
                    Need(Pending(losing)&&!completion.IsCompleted&&Exact(staleProposal,bBefore,pending:true)&&NativePair(aBefore,bBefore)&&Applied()==0,
                        "B did not retain original native field and visible stale proposal before A ACK");
                    Console.WriteLine($"WPF_STALE_HELD role=b company_summary={companyStale} expected_winner_proposal={triple} local_proposal=True native_baseline=True ack=False");
                    Mark("pending",Tag(session,losing.Intent.OperationId));
                    WaitFor(()=>completion.IsCompleted,"B actual same-target rejection");
                    Need(completion.IsCompletedSuccessfully,"B FIFO completion not settled");
                    var receipt=completion.Result;var refused=receipt.ScopedResult;
                    bool typedConflict=refused?.Conflict is {} conflict&&conflict.Target==Target(aId,aField)&&
                        conflict.Expected.MatchesNative((double?)aBefore)&&conflict.Current.MatchesNative((double)aAfter)&&
                        conflict.Entered.MatchesNative((double)staleProposal);
                    // The addressed company writer validates its locked root
                    // packet before DML. A changed own raw work operand can
                    // return a definite dependency rejection, not a three-way
                    // conflict receipt. Require that actual result only for
                    // this exact company case, and the complete native winner
                    // graph below; never invent a conflict from its addresses.
                    bool guardedDependency=(companyStale||twin)&&refused is {State:SqlWriteExecutionState.Rejected,
                        ErrorType:nameof(SqlWriteDependencyException),SqlErrorNumber:null,Conflict:null}&&
                        losing.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true}&&
                        (twin?twinFixture!.Intent(losing,aId,aField,staleProposal):
                            losing.Intent.Changes is [var change]&&change.Target==Target(aId,aField)&&
                            change.Expected.Value is null&&change.Desired.MatchesNative((double)staleProposal));
                    // A copied-root command likewise validates the exact native
                    // row + copy/range before DML. Require its distinct proven
                    // literal intent and definite dependency nonapplication.
                    bool copiedGuardedDependency=linkedStale&&refused is {State:SqlWriteExecutionState.Rejected,
                        ErrorType:nameof(SqlWriteDependencyException),SqlErrorNumber:null,Conflict:null}&&
                        LinkedLiteralIntent(losing,aId,(double?)aBefore,(double)staleProposal);
                    string refusalProof=typedConflict?"typed_conflict":guardedDependency?"guarded_dependency":copiedGuardedDependency?"copied_guarded_dependency":"unproved";
                    Console.WriteLine($"WPF_STALE_RESULT role=b company_summary={companyStale} linked_rest={linkedStale} saved={receipt.Saved} unknown={receipt.UnknownCommit} intent={ReferenceEquals(receipt.ScopedIntent,losing.Intent)} state={refused?.State} error_type={refused?.ErrorType} sql_number={refused?.SqlErrorNumber} conflict_present={refused?.Conflict is not null} proof={refusalProof}");
                    Need(!receipt.Saved&&!receipt.UnknownCommit&&ReferenceEquals(receipt.ScopedIntent,losing.Intent)&&
                        SqlWriteReceipt.IsConfirmedNonApplication(session,losing.Intent,refused,journalOnly:false)&&
                        refused is {State:SqlWriteExecutionState.Rejected}&&(typedConflict||guardedDependency||copiedGuardedDependency),
                        "B exact guarded stale refusal not definitively proved; no replay");
                    VerifyJournal(winnerOp,Guid.ParseExact(peerReady[0],"N"));
                    Need(NativePair(aAfter,bBefore)&&Applied()==1,"B actually overwrote winning native field");
                    using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
                    using(var outcome=new SqlCommand("SELECT outcome FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn))
                    {
                        outcome.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=losing.Intent.OperationId;
                        outcome.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=session;
                        var result=outcome.ExecuteScalar();
                        Need(result is null||Convert.ToInt32(result)!=1,"rejected same-target writer has applied journal entry");
                        Console.WriteLine($"WPF_STALE_DEFINITE role=b company_summary={companyStale} linked_rest={linkedStale} expected_winner_proposal={triple} proof={refusalProof} rejected_journal={result?.ToString()??"absent"} unknown=False");
                    }
                    Mark("definite",Tag(session,losing.Intent.OperationId));
                    var ledger=(CellEditRecoveryLedger)(State("_cellRecovery")??throw new InvalidOperationException("Missing actual recovery ledger"));
                    try{WaitFor(()=>Idle()&&!Unsafe()&&Exact(aAfter,bBefore)&&ledger.Count==1,"B actual authoritative recovery",20);}
                    catch
                    {
                        if(linkedStale)DescribeLinkedObservation(aAfter,bBefore,"B authoritative stale recovery refused");
                        Console.WriteLine($"WPF_STALE_RECOVERY_REFUSED role=b company_summary={companyStale} idle={Idle()} exact={Exact(aAfter,bBefore)} conflict={State("_serverConflict")} saveError={State("_saveError")} unresolved={State("_scopedUnresolved") is not null} recovery_count={ledger.Count} undo={History("_scopedUndo").Length} redo={History("_scopedRedo").Length}");
                        throw;
                    }
                    if(linkedStale)DescribeLinkedObservation(aAfter,bBefore,"B authoritative stale recovery retained");
                    var failures=ledger.Snapshot();
                    Need(failures is [var failure]&&!failure.UnknownCommit&&failure.Edit.PositionIds.SequenceEqual([aId])&&
                        failure.Edit.Field==aField&&failure.Edit.Input==loserText&&
                        History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&
                        page.FindName("UndoButton") is Button {IsEnabled:false},
                        "stale input/definite recovery or foreign Undo protection lost");
                    // Show the actual report and choose Later. This preserves
                    // the typed text and permits the real foreground poll.
                    if(companyStale)DescribeSummaryPeerGate(page,window,grid,ledger,"before_later");
                    ReviewRecovery(window,page,discard:false,aId,loserText);
                    Need(ledger.Count==1&&page.HasCellRecovery&&!page.CanTransferDocument&&ledger.Snapshot()[0].Edit.Input==loserText&&
                        History("_scopedUndo").Length==0&&page.FindName("UndoButton") is Button {IsEnabled:false},
                        "postponed recovery lost exact input or acquired peer Undo");
                    var peerTimer=companyStale?State("_scopedEstimatePollTimer") as DispatcherTimer:null;
                    EventHandler timerDiagnostic=(_,_)=>DescribeSummaryPeerGate(page,window,grid,ledger,"existing_timer_tick");
                    if(peerTimer is not null)peerTimer.Tick+=timerDiagnostic;
                    try
                    {
                        if(companyStale)DescribeSummaryPeerGate(page,window,grid,ledger,"after_later");
                        Mark("recovered",Tag(session,losing.Intent.OperationId));
                        var inverse=PeerOperation("inverse");VerifyJournal(inverse,Guid.ParseExact(peerReady[0],"N"));
                        if(companyStale)DescribeSummaryPeerGate(page,window,grid,ledger,"peer_inverse_durable_before_activation");
                        bool activated=window.Activate();
                        if(companyStale){Console.WriteLine($"WPF_STALE_POLL activation_return={activated}");DescribeSummaryPeerGate(page,window,grid,ledger,"after_activation");}
                        try{Observe(aBefore,bBefore,"B sees winner's own inverse");}
                        catch{if(companyStale)DescribeSummaryPeerGate(page,window,grid,ledger,"peer_inverse_not_observed");throw;}
                        if(companyStale)DescribeSummaryPeerGate(page,window,grid,ledger,"peer_inverse_observed");
                    }
                    finally{if(peerTimer is not null)peerTimer.Tick-=timerDiagnostic;}
                    Need(NativePair(aBefore,bBefore)&&Applied()==2&&ledger.Count==1&&!page.CanTransferDocument&&ledger.Snapshot()[0].Edit.Input==loserText&&
                        page.FindName("UndoButton") is Button {IsEnabled:false},"peer restore or retained stale input differs");
                    // Only the known synthetic test text is discarded, through
                    // that exact report's existing explicit default-No prompt.
                    ReviewRecovery(window,page,discard:true,aId,loserText);
                    Need(ledger.Count==0&&!page.HasCellRecovery&&Idle()&&NativePair(aBefore,bBefore)&&Applied()==2,
                        "explicit disposable recovery cleanup altered native state");
                    Mark("restored",Tag(session,losing.Intent.OperationId));
                    if(twin)VerifyTwinJournal(2,Guid.ParseExact(peerReady[0],"N"),session,losing.Intent.OperationId);
                    Console.WriteLine($"PASS WPF_STALE twin={twin} role=b company_summary={companyStale} linked_rest={linkedStale} expected_winner_proposal={triple} proof={refusalProof} authoritative_restore=True recovery_retained=True foreign_undo_disabled=True native_restored=True applied=2");
                }
                return 0;
            }

            SqlWritePreparedCommand? command=null;
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) own;
            if(first)
            {
                Hold(aId,(conn,tx)=>
                {
                    command=Enter(aId,aField,aAfter.ToString(CultureInfo.InvariantCulture));Held(conn,tx,command,aAfter,bBefore);
                    Mark("held",Tag(session,command.Intent.OperationId));
                    if(sameRoot)
                    {
                        _=PeerOperation("pending");
                        Need(Pending(command)&&NativePair(aBefore,bBefore)&&Applied()==0,"both same-row actual work inputs did not remain held before SQL ACK");
                        Console.WriteLine("WPF_SAME_ROOT_BOTH_PENDING local_exact=True native_baseline=True physical_serialization=True");
                    }
                    else
                    {
                        var peerOp=PeerOperation("applied");
                        VerifyJournal(peerOp,Guid.ParseExact(peerReady[0],"N"));
                        Need(Pending(command)&&NativePair(aBefore,bAfter),"B did not commit while A's native root remained held");
                        Console.WriteLine("WPF_PEER_INDEPENDENT B_actual_receipt_before_A_ACK=True");
                    }
                });
                Need(command is not null,"A was not submitted");
                own=Confirm(command!);
                if(linked)Mark("native-applied",Tag(session,own.Command.Intent.OperationId));
                if(sameRoot)
                {
                    Mark("applied",Tag(session,own.Command.Intent.OperationId));
                    var peerOp=PeerOperation("applied");VerifyJournal(peerOp,Guid.ParseExact(peerReady[0],"N"));
                    // The single physical row lock necessarily serializes the
                    // two native DML statements; neither ACK order is assumed.
                    window.Activate();Observe(aAfter,bAfter,"A combined same-root after both ACKs");
                    Mark("observed",Tag(session,own.Command.Intent.OperationId));
                }
                else
                {
                    Observe(aAfter,bAfter,"A combined after ACK",groupedVersion:2);
                    Mark("applied",Tag(session,own.Command.Intent.OperationId));
                }
                Need(NativePair(aAfter,bAfter)&&Applied()==2,"both independent native work receipts exact");
                _=PeerOperation("observed"); // other actual owner saw both values
                Observe(aAfter,bAfter,"A owns current history before Undo",groupedVersion:2);
                var inverse=Undo(own,aId,aField,(double)aAfter,(double?)aBefore);
                Need(NativePair(aBefore,bAfter),"A own inverse damaged peer B");
                Mark("inverse",Tag(session,inverse));
                var peerInverse=PeerOperation("inverse");VerifyJournal(peerInverse,Guid.ParseExact(peerReady[0],"N"));
                Observe(aBefore,bBefore,"A sees peer's own inverse",groupedVersion:4);
            }
            else
            {
                _=PeerOperation("held");
                if(sameRoot)
                {
                    // A already holds our physical row. Taking a second
                    // holder here would block the UI rather than test it.
                    command=Enter(bId,bField,bAfter.ToString(CultureInfo.InvariantCulture));
                    WaitFor(()=>Pending(command)&&Exact(aBefore,bAfter,pending:true)||!Pending(command),"B opposite work local before A ACK",5);
                    Need(Pending(command)&&Exact(aBefore,bAfter,pending:true)&&NativePair(aBefore,bBefore)&&Applied()==0,
                        "B opposite work editor/row/group/tiles not independently visible before physical release");
                    Mark("pending",Tag(session,command.Intent.OperationId));
                }
                else Hold(bId,(conn,tx)=>
                {
                    command=Enter(bId,bField,bAfter.ToString(CultureInfo.InvariantCulture));Held(conn,tx,command,aBefore,bAfter);
                    if(five is {Plan.GlobalRole:"e"})five.AwaitPeerRelease();
                });
                Need(command is not null,"B was not submitted");
                own=Confirm(command!);
                if(!sameRoot)Need(NativePair(aBefore,bAfter)&&Applied()==1,"B committed independently while A was held");
                if(grouped)Observe(aBefore,bAfter,"B own native full group while A still held",groupedVersion:1);
                Guid peerOp;
                if(linked)
                {
                    WaitFor(()=>Unsafe()||Idle()&&Exact(aBefore,bAfter),"B own native receipt while A remains held");
                    Need(!Unsafe()&&Idle()&&Exact(aBefore,bAfter)&&Applied()==1,"B terminal before peer release");
                    window.Activate();var draft=Row(LinkedDraft);var col=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
                    grid.ScrollIntoView(draft,col);grid.UpdateLayout();var cell=ScopedEnterHarness.VisibleCell(grid,draft,col)??throw new InvalidOperationException("Draft cell not visible");
                    bool commitAttempt=false;
                    void ProtectUnsubmittedDraft(object? _,DataGridCellEditEndingEventArgs e)
                    {if(ReferenceEquals(e.Row.Item,draft)&&e.EditAction==DataGridEditAction.Commit){commitAttempt=true;e.Cancel=true;}}
                    grid.CellEditEnding+=ProtectUnsubmittedDraft;
                    try
                    {
                        GridEditingChecks.Click(cell,1);Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,draft),"C must select only before first key");
                        Need(GridEditingChecks.TypeAtCell(cell,"7").Handled&&GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is TextBox {IsReadOnly:false,Text:"7"},"C first key draft not accepted");
                        var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                        Mark("applied",Tag(session,own.Command.Intent.OperationId));
                        peerOp=PeerOperation("native-applied",seconds:30);VerifyJournal(peerOp,Guid.ParseExact(peerReady[0],"N"));
                        Need(!commitAttempt&&cell.IsEditing&&ReferenceEquals(editor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)))&&editor?.Text=="7"&&Applied()==2,
                            "peer real commit lost active C editor or unplanned draft Commit; no replay");
                        Console.WriteLine("WPF_LINKED_PEER_DRAFT exact_peer_commit=True editor_text_retained=True no_draft_commit=True");
                    }
                    finally
                    {
                        grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
                        grid.CellEditEnding-=ProtectUnsubmittedDraft;
                    }
                    Need(!commitAttempt&&!GridEditInteraction.HasPendingEdit(grid)&&Applied()==2,"unsubmitted draft must be cancelled only, no extra receipt");
                    Need(PeerOperation("applied",seconds:30)==peerOp,"peer combined frame must belong to the same actual native receipt");
                }
                else
                {
                    Mark("applied",Tag(session,own.Command.Intent.OperationId));
                    peerOp=PeerOperation("applied");VerifyJournal(peerOp,Guid.ParseExact(peerReady[0],"N"));
                }
                if(sameRoot)_=PeerOperation("observed");
                if(five is null)window.Activate();
                Observe(aAfter,bAfter,"B sees A actual peer receipt",groupedVersion:2);
                Mark("observed",Tag(session,own.Command.Intent.OperationId));
                var peerInverse=PeerOperation("inverse");VerifyJournal(peerInverse,Guid.ParseExact(peerReady[0],"N"));
                if(five is null)window.Activate();
                Observe(aBefore,bAfter,"B sees only A own inverse",groupedVersion:3);
                Need(NativePair(aBefore,bAfter),"peer undo must retain B");
                var inverse=Undo(own,bId,bField,(double)bAfter,(double?)bBefore);
                Mark("inverse",Tag(session,inverse));
            }
            Need(NativePair(aBefore,bBefore)&&Applied()==4&&History("_scopedUndo").Length==0,"exact native restore and 4 actual own receipts");
            if(grouped)
            {
                Observe(aBefore,bBefore,"group own and peer inverse entire mounted restore",groupedVersion:4);
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var check=new SqlCommand("SELECT CASE WHEN COUNT_BIG(*)=4 AND COUNT_BIG(CASE WHEN outcome=1 AND client_session_id=@own THEN 1 END)=2 AND COUNT_BIG(CASE WHEN outcome=1 AND client_session_id=@peer THEN 1 END)=2 THEN 1 ELSE 0 END FROM dbo.gmc_write_operations;",conn);
                check.Parameters.Add("@own",SqlDbType.UniqueIdentifier).Value=session;check.Parameters.Add("@peer",SqlDbType.UniqueIdentifier).Value=Guid.ParseExact(peerReady[0],"N");
                Need(Convert.ToInt32(check.ExecuteScalar())==1,"exact two own plus two peer durable group receipts");
            }
            if(twin)VerifyTwinJournal(4,session,Guid.ParseExact(peerReady[0],"N"));
            CheckNaturalTwin(4);
            Mark("restored",Tag(session,own.Command.Intent.OperationId));_=PeerOperation("restored");
            if(five is not null)
            {
                Need(!Unsafe()&&Idle()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==1&&
                    page.FindName("UndoButton") is Button {IsEnabled:false},"five Summary own history contains no other client's Undo");
                five.Finish(()=>CheckNaturalFive(10));
            }
            if(naturalTwin)Console.WriteLine($"FORGE_NATURAL_TWIN_PAIR role={role} exact_native_roots=True original_owner=True own2_peer2=True J4=True independent_full_native_postflight_required=True");
            Console.WriteLine($"PASS WPF_PEER twin={twin} role={role} company_summary={company} grouped_work={grouped} linked_rest={linked} same_root={sameRoot} session={session:N} local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=4");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex);
            try{Mark("failed","no replay");}catch(IOException){}
            try{five?.MarkFailed();}catch(IOException){}
            return 1;
        }
        finally
        {
            // Holds above always rollback, even on a failed assertion. Normal
            // application close/recovery guards stay in place; no synthetic ACK.
            if(page is null||!page.HasUnsettledCacheWrites&&!page.HasCellRecovery)window?.Close();
            app?.Shutdown();
        }
    }

    // Read-only observations of the ACTUAL current recovery and foreground
    // feed. Invoke only pure predicate methods, never a poll, current setter,
    // writer, recovery acknowledgment or synthetic display update.
    private static void DescribeSummaryPeerGate(EstimateView page,MainWindow window,DataGrid grid,CellEditRecoveryLedger ledger,string phase)
    {
        try
        {
            object? S(string name)=>Member(page,name);
            object? Predicate(string name,params object?[] args)
            {
                try
                {
                    var method=page.GetType().GetMethods(Members|BindingFlags.Static)
                        .SingleOrDefault(m=>m.Name==name&&m.GetParameters().Length==args.Length);
                    return method?.Invoke(method.IsStatic?null:page,args)??"missing";
                }
                catch(Exception ex){return "diagnostic_"+ex.GetType().Name;}
            }
            string Cursor(string name)=>S(name) is SqlWriteFeedCursor c?$"{c.Version}/{c.IsPartial}":"null";
            string Pending(string name)=>Member(S(name),"IsPending")?.ToString()??"null";
            string Enabled(string name)=>Member(S(name),"IsEnabled")?.ToString()??"null";
            var owner=S("_estimate");var doc=S("_doc");var focused=Keyboard.FocusedElement;
            var thumb=S("_scopedEstimatePollTimer") as DispatcherTimer;
            var summaryPanel=page.FindName("SummaryPanel") as FrameworkElement;
            var native=S("_costSummaryData") is CostSummaryData data?data.Rows.FirstOrDefault(r=>r.Id==RuntimeCompanySummaryTwoWpfClientsChecks.A):null;
            string flag(string name)=>S(name)?.ToString()??"null";
            Console.WriteLine($"WPF_STALE_POLL phase={phase} timer={thumb?.IsEnabled} interval_ms={thumb?.Interval.TotalMilliseconds} running_probe={S("_scopedEstimatePollCancellation") is not null} probe_owner_summary={ReferenceEquals(S("_scopedEstimatePollOwner"),summaryPanel)} active={window.IsActive} loaded={page.IsLoaded} visible={page.IsVisible} enabled={page.IsEnabled} panel_visible={summaryPanel?.IsVisible} mode={flag("_visibleEstimateMode")} grid_visible={grid.IsVisible} mouse={Mouse.LeftButton} modal={System.Windows.Interop.ComponentDispatcher.IsThreadModal} focus_type={focused?.GetType().Name} input_in_page={(focused is TextBox input?Predicate("IsInside",input,page):false)}");
            Console.WriteLine($"WPF_STALE_GATE phase={phase} poll={Predicate("CanPollScopedSummary",false)} foreground_poll={Predicate("CanPollScopedSummary",true)} owner_ready={Predicate("ScopedEstimateReady",owner)} recovery_read={Predicate("ScopedPeerRecoveryReadReady")} settled={S("CanReadSettledEstimate")} transfer={page.CanTransferDocument} nested={page.HasNestedCacheActivity} cache_busy={page.CacheReadOrWriteInProgress} unsettled={page.HasUnsettledCacheWrites} close_barrier={S("HasScopedCloseBarrier")} estimate_editor={Predicate("HasActiveEstimateEdit")} summary_editor={Predicate("HasGridEdit",grid)} ledger_count={ledger.Count} report={ledger.ReportVersion}/{flag("_lastPresentedCellRecovery")} unknown={ledger.Snapshot().Any(f=>f.UnknownCommit)} dialog={flag("_cellRecoveryDialogOpen")} kp={flag("_isKp")} stage={Member(doc,"IsStage")} rest={Member(doc,"StageRest")} inline={flag("_inlineStagesOn")} unresolved={S("_scopedUnresolved") is not null}");
            Console.WriteLine($"WPF_STALE_GATE_DETAIL phase={phase} revision_equal={Equals(S("_publishedEstimateRevision"),S("_serverRevision"))} scoped_queue_blocked={S("ScopedQueueBlocked")} scoped_queue_pending={S("ScopedQueuePending")} server_conflict={flag("_serverConflict")} save_error={S("_saveError") is not null} await_readback={flag("_saveAwaitingReadback")} pending={flag("_pendingWrites")} refreshing={flag("_refreshing")} write_pending={flag("_scopedWritePending")} reload_after_attach={flag("_reloadAfterAttach")} reload_timer={Enabled("_reloadTimer")} reload_cancel={S("_reloadCancellation") is not null} search_debounce={Enabled("_summarySearchDebounce")} summary_search={Pending("_summarySearchProjection")} summary_projection={Pending("_summaryProjection")} supplier_read={flag("_summarySupplierReadPending")} worker={flag("_summaryCellWorkerActive")} deferred={S("_summaryDeferredRows") is not null} excel_cancel={S("_summaryExcelCancellation") is not null} detached={flag("_detached")}");
            Console.WriteLine($"WPF_STALE_CURSOR phase={phase} parent={Cursor("_scopedCursor")} feed={Cursor("_scopedFeedCursor")} summary={Cursor("_scopedSummaryCursor")} basis={Cursor("_summaryFeedBasis")} observed={Cursor("_summaryFeedObserved")} source_cost={native?.UWcost} row={grid.Items.OfType<EstimateView.SummaryRow>().FirstOrDefault(r=>r.IsPositionRow&&r.PositionId==RuntimeCompanySummaryTwoWpfClientsChecks.A)?.PreviewWorkCostText}");
        }
        catch(Exception ex){Console.WriteLine($"WPF_STALE_DIAGNOSTIC_ERROR phase={phase} type={ex.GetType().Name}");}
    }

    // Only the actual owned recovery report for this isolated B owner.
    // No OS-wide input, clipboard, forced ledger acknowledgement or guard bypass.
    private static void ReviewRecovery(MainWindow owner,EstimateView page,bool discard,long id,string input)
    {
        const string title="\u041D\u0435\u0441\u043E\u0445\u0440\u0430\u043D\u0451\u043D\u043D\u044B\u0435 \u043F\u0440\u0430\u0432\u043A\u0438";
        const string later="\u041E\u0442\u043B\u043E\u0436\u0438\u0442\u044C";
        const string drop="\u041E\u0442\u0431\u0440\u043E\u0441\u0438\u0442\u044C";
        const string yes="\u0414\u0430",no="\u041D\u0435\u0442";
        Window? report=null;
        bool selected=false,confirmed=false;
        Exception? error=null;
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        var clock=Stopwatch.StartNew();
        void Invoke(Button button)=>((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
        timer.Tick+=(_,_) =>
        {
            try
            {
                report??=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>
                    ReferenceEquals(w.Owner,owner)&&w.IsVisible&&w.Title==title);
                if(report is null)return;
                if(!selected)
                {
                    var panel=report.Content as DockPanel??throw new InvalidOperationException("Unexpected recovery report layout");
                    var text=panel.Children.OfType<TextBox>().Single();
                    Need(text.IsReadOnly&&text.Text.Contains(id.ToString(CultureInfo.InvariantCulture),StringComparison.Ordinal)&&
                        text.Text.Split('\n').Any(line=>line.Trim()==input),"recovery report did not display exact rejected input");
                    var button=panel.Children.OfType<StackPanel>().Single().Children.OfType<Button>()
                        .Single(b=>Equals(b.Content,discard?drop:later));
                    Need(discard||button.IsCancel,"postpone must be safe cancel");
                    selected=true;
                    if(!discard)timer.Stop();
                    Invoke(button);return;
                }
                if(discard&&!confirmed)
                {
                    var prompt=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>
                        ReferenceEquals(w.Owner,report)&&w.IsVisible&&w.Title==title);
                    if(prompt is not null)
                    {
                        var buttons=((DockPanel)prompt.Content).Children.OfType<Border>()
                            .Select(x=>x.Child).OfType<WrapPanel>().Single().Children.OfType<Button>().ToArray();
                        var accept=buttons.Single(b=>Equals(b.Content,yes));var decline=buttons.Single(b=>Equals(b.Content,no));
                        Need(!accept.IsDefault&&decline.IsDefault,"discard confirmation not default-No");
                        confirmed=true;timer.Stop();Invoke(accept);return;
                    }
                }
                if(clock.Elapsed>TimeSpan.FromSeconds(5))
                    throw new TimeoutException("Exact recovery confirmation not observed");
            }
            catch(Exception ex)
            {
                error=ex;timer.Stop();
                // Close only this exact report, retaining its input; never
                // answer any unrelated confirmation on a failing check.
                if(report is {IsVisible:true}&&Application.Current.Windows.OfType<Window>().All(w=>!ReferenceEquals(w.Owner,report)||!w.IsVisible))
                    report.Close();
            }
        };
        timer.Start();
        try{page.ShowCellRecoveryReport(owner);}finally{timer.Stop();}
        if(error is not null)throw new InvalidOperationException("Actual recovery report action failed",error);
        Need(selected&&(!discard||confirmed),"exact actual recovery report action not observed");
    }

}
