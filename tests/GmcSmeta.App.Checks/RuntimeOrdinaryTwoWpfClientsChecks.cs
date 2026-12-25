using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Run exactly two independent processes (role a/b), each with its own actual
// runtime startup lease, WPF owner, session and displayed checkpoint. File
// barriers coordinate this isolated fixture only; no private submit or fake ACK.
internal static class RuntimeOrdinaryTwoWpfClientsChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const long A=71128,B=71130;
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
        var role=Environment.GetEnvironmentVariable("GMC_ORDINARY_WPF_ROLE");
        bool stale=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_STALE")=="1";
        bool company=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_COMPANY")=="1";
        bool sameRoot=Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_WPF_COMPANY_SAME_ROOT")=="1";
        Need(!(stale&&company)&&(!sameRoot||company),"select exactly one reviewed test mode");
        long aId=company?RuntimeCompanySummaryTwoWpfClientsChecks.A:A,bId=sameRoot?aId:company?RuntimeCompanySummaryTwoWpfClientsChecks.B:B;
        string aField=company?"work_cost":"qty",bField=company?"work_sell":"price";
        decimal? aBefore=company?null:1m,bBefore=company?null:1m;
        decimal aAfter=company?7m:2m,bAfter=company?8m:4m;
        var expectedDb=sameRoot?"GmcSmetaPilot_Test_Dot_WorkCompanyPeerWpfSameB_20261226":company?"GmcSmetaPilot_Test_Dot_WorkCompanyPeerWpfC_20261226":stale?"GmcSmetaPilot_Test_Dot_PosPairPeerStaleWpf_20261226":Db;
        var expectedGuid=sameRoot?Guid.Parse("06daf583-bb6e-48dc-ae2b-ce628d5f1323"):company?Guid.Parse("6d42e01a-bb5b-4826-afb3-5a4c7c68eb28"):stale?Guid.Parse("e42c53ff-8597-4733-afd2-b41105a67bdd"):DbGuid;
        var expectedDeployment=sameRoot?"733b0fba4557461ca0ad2b13865cbc13":company?"89de17e946154b08875cd11946e5ba1e":stale?"bf98a4fe8b7141c9a213eb2705f20879":"4f1642f69da34cb7817f76b8801569af";
        var expectedEpoch=sameRoot?Guid.Parse("d5f40349-5b73-4579-a231-79dd98a38f37"):company?Guid.Parse("b4a40206-55b9-46bd-889c-616732d2c00e"):stale?Guid.Parse("2c3f7de4-c227-4811-9d8e-7ae781810e66"):Guid.Parse("2c3ef3f8-d266-4c07-9c8c-6ffbe8fcc021");
        Need(role is "a" or "b" && target.Database==expectedDb && target.DatabaseGuid==expectedGuid &&
            deployment==expectedDeployment && epoch==expectedEpoch &&
            document==(company?37:30072) && Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS")== (sameRoot?"15866,15866":company?"15866,15867":"71128,71130"),
            "require exact fresh two-process disposable fixture and role");
        bool first=role=="a";string peer=first?"b":"a";
        var barriers=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225",(sameRoot?"workcompanyPeerWpfSameB-barriers-":company?"workcompanyPeerWpfC-barriers-":stale?"pospairPeerStaleWpf-barriers-":"pospairPeerWpf-barriers-")+expectedGuid.ToString("N"));
        Directory.CreateDirectory(barriers);
        string Marker(string owner,string phase)=>Path.Combine(barriers,owner+"-"+phase);
        // Preflight before either role submits. A stale role cannot reuse this
        // directory or database. Only immutable, atomic marker publication.
        Need(!Directory.EnumerateFiles(barriers,role+"-*").Any(),"role already started; no replay");
        void Mark(string phase,string payload)
        {
            string path=Marker(role!,phase),temp=path+"."+Environment.ProcessId+".tmp";
            using(var output=new StreamWriter(new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
                output.WriteLine(payload);
            File.Move(temp,path);
        }
        void WaitFor(Func<bool> condition,string phase,int seconds=15,bool cleanup=false)
        {
            var clock=Stopwatch.StartNew();
            bool PeerFailed()=>!cleanup&&File.Exists(Marker(peer,"failed"));
            Program.PumpUntil(()=>condition()||PeerFailed()||clock.Elapsed>TimeSpan.FromSeconds(seconds),phase);
            Need(condition()&&!PeerFailed(),phase+" refused, failed or timed out; do not replay");
        }
        string Wait(string phase,int seconds=15,bool cleanup=false)
        {
            var marker=Marker(peer,phase);
            WaitFor(()=>File.Exists(marker),"peer "+phase,seconds,cleanup);
            return File.ReadAllText(marker).Trim();
        }

        Application? app=null;MainWindow? window=null;
        EstimateView? page=null;
        try
        {
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest),"exact ordinary KP");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var check=new SqlCommand(company?"""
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

            SqlLinkedFinancialGraph.Snapshot Native()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                var graph=SqlLinkedFinancialGraph.Read(conn,tx,document);tx.Commit();return graph;
            }
            var baseline=Native();
            SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
            Need(!baseline.HasOtherContract && (company?
                new[]{aId,bId}.All(id=>baseline.Cells[Target(id,"qty")].MatchesNative(1d)&&baseline.Cells[Target(id,"price")].MatchesNative(0d)&&
                    baseline.Cells[Target(id,"work_cost")].Value is null&&baseline.Cells[Target(id,"work_sell")].Value is null):
                baseline.Cells[Target(A,"qty")].MatchesNative(1d) && baseline.Cells[Target(A,"price")].MatchesNative(1183d) &&
                baseline.Cells[Target(B,"qty")].MatchesNative(2d) && baseline.Cells[Target(B,"price")].MatchesNative(1d)),"exact initial native values");
            SqlLinkedFinancialGraph.Snapshot Expected(double? a,double? b)
            {
                var graph=baseline;
                if(a!=(double?)aBefore)graph=graph.ProjectCell(new(Target(aId,aField),baseline.Cells[Target(aId,aField)],SqlWriteValue.From(a)));
                if(b!=(double?)bBefore)graph=graph.ProjectCell(new(Target(bId,bField),baseline.Cells[Target(bId,bField)],SqlWriteValue.From(b)));
                return graph;
            }
            bool NativeExact(double? a,double? b)=>SqlLinkedFinancialGraph.Same(Expected(a,b),Native());
            bool NativePair(decimal? a,decimal? b)=>NativeExact((double?)a,(double?)b);
            long Applied()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE outcome=1",conn);
                return Convert.ToInt64(count.ExecuteScalar());
            }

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
                (company?doc.SmrMode=="sum"&&doc.VatRate==22m&&State("_scopedEstimateFinancial") is not null:
                    doc.SmrMode=="pos"&&State("_scopedCells") is not null) &&
                State("_scopedCursor") is SqlWriteFeedCursor {IsPartial:false} && History("_scopedUndo").Length==0&&Idle()&&!Unsafe(),"native WPF editor not ready");
            var source=(EstimateDocument)State("_estimate")!;
            RuntimeCompanySummaryTwoWpfClientsChecks? summaryView=null;
            if(company)
            {
                ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
                WaitFor(()=>Unsafe()||Idle()&&State("_costSummaryData") is CostSummaryData&&Equals(State("_visibleEstimateMode"),"summary"),"actual company Summary opening",25);
                Need(!Unsafe()&&Idle()&&Equals(State("_summaryMode"),"kp")&&State("_summaryMissingOn") is false&&
                    State("_scopedCursor") is SqlWriteFeedCursor ownerFloor&&State("_scopedSummaryCursor") is SqlWriteFeedCursor costFloor&&
                    ownerFloor.IsSameCompletedCheckpoint(costFloor)&&State("_summaryMissingChecked") is HashSet<string>,"exact company Summary owner/checkpoint");
                summaryView=new(page,(CostSummaryData)State("_costSummaryData")!,(HashSet<string>)State("_summaryMissingChecked")!,sameRoot);
                grid=summaryView.Grid;grid.UpdateLayout();
            }
            var opening=(SqlWriteFeedCursor)State("_scopedCursor")!;
            Need(opening.ProtocolEpoch==epoch&&session!=Guid.Empty,"exact opening owner/checkpoint");
            EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem);
            Need(company||new[]{Row(A),Row(B)}.All(r=>!r.IsSub&&!r.IsGroup&&!r.OutOfKp&&!r.IsAreaSummary),"exact independent mounted physical roots");
            var footer=(TextBlock)page.FindName("TotalText");
            decimal Calculate(decimal a,decimal b)
            {
                if(a==1m&&b==1m)return source.Totals.Total;
                var edits=new List<EstimateEditPreview.Edit>();
                if(a!=1m)edits.Add(new((int)A,"qty",a.ToString(CultureInfo.InvariantCulture)));
                if(b!=1m)edits.Add(new((int)B,"price",b.ToString(CultureInfo.InvariantCulture)));
                return (EstimateEditPreview.TryCreate(source,edits)??throw new InvalidOperationException("Missing canonical total oracle")).Totals.Total;
            }
            var totals=company?null:(stale?new[]{(1m,1m),(2m,1m),(3m,1m)}:new[]{(1m,1m),(2m,1m),(1m,4m),(2m,4m)})
                .ToDictionary(x=>x,x=>Calculate(x.Item1,x.Item2));
            bool Exact(decimal? a,decimal? b,bool pending=false)=>summaryView is {} view?
                view.Exact(a,b,pending,first?aId:bId)&&State("_estimate") is EstimateDocument parent&&parent.Totals==source.Totals:
                a is decimal qty&&b is decimal price&&grid.IsVisible&&Row(A).PreviewQtyText==EstimateVisualPolicy.Quantity(qty)&&
                Row(B).PreviewPriceText==EstimateVisualPolicy.Money(price)&&Row(A).DisplayAmount==Money.Amount(qty,1183m)&&
                Row(B).DisplayAmount==Money.Amount(2m,price)&&footer.Text==totals![(qty,price)].ToString("N2",Ru);
            void Observe(decimal? a,decimal? b,string phase,bool cleanup=false)
            {
                // A foreground peer poll uses the existing real Window.IsActive
                // guard. Both processes take turns; never change that guard.
                if(!Exact(a,b)||!Idle())window.Activate();
                WaitFor(()=>Unsafe()||Idle()&&Exact(a,b),phase,20,cleanup);
                if(company&&(!Exact(a,b)||Unsafe()||!Idle()))Console.WriteLine($"WPF_COMPANY_PEER_OBSERVE phase={phase} exact={Exact(a,b)} idle={Idle()} serverConflict={State("_serverConflict")} saveError={State("_saveError")} unresolved={State("_scopedUnresolved") is not null} history={History("_scopedUndo").Length}");
                Need(!Unsafe()&&Exact(a,b)&&Idle(),phase+" local authoritative peer values differ");
            }
            Need(Exact(aBefore,bBefore),"opening canonical UI differs");
            Mark("ready",session.ToString("N")+"|"+Environment.ProcessId+"|"+opening.Version);
            var peerReady=Wait("ready").Split('|');
            Need(peerReady.Length==3&&Guid.TryParseExact(peerReady[0],"N",out var peerSession)&&peerSession!=session&&
                int.TryParse(peerReady[1],out var pid)&&pid!=Environment.ProcessId&&
                peerReady[2]==opening.Version.ToString(CultureInfo.InvariantCulture),"two independent WPF process sessions and opening checkpoints");
            string Tag(Guid owner,Guid op)=>owner.ToString("N")+"|"+op.ToString("N");
            Guid PeerOperation(string phase,bool cleanup=false)
            {
                var marker=Wait(phase,cleanup:cleanup).Split('|');
                if(marker.Length!=2||marker[0]!=peerReady[0]||!Guid.TryParseExact(marker[1],"N",out var op)||op==Guid.Empty)
                    throw new InvalidOperationException("Missing exact peer operation identity for "+phase);
                return op;
            }
            void VerifyJournal(Guid op,Guid owner)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var q=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session AND outcome=1",conn);
                q.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=op;q.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=owner;
                Need(Convert.ToInt64(q.ExecuteScalar())==1,"actual exact peer durable receipt absent");
            }
            Task<ContractCellSaveQueue.Receipt>? enteredCompletion=null;
            SqlWritePreparedCommand Enter(long id,string field,string input)
            {
                window.Activate();object row=summaryView is {} costView?costView.Row(id):Row(id);
                var key=company?RuntimeCompanySummaryTwoWpfClientsChecks.Column(field):field;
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
                if(company)WaitFor(()=>Unsafe()||Member(State("_scopedCellBurst"),"Accepted") is System.Collections.IEnumerable q&&
                    q.Cast<object>().Any(),"actual company work head prepared",5);
                var burst=State("_scopedCellBurst");
                var entries=(Member(burst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray();
                var prepared=entries is [var entry]?Member(entry,"Command") as SqlWritePreparedCommand:null;
                enteredCompletion=entries is [var pending]?Member(pending,"Completion") as Task<ContractCellSaveQueue.Receipt>:null;
                Need(enteredCompletion is not null&&prepared is not null&&prepared.Intent.ClientSessionId==session&&prepared.Intent.ProtocolEpoch==epoch&&
                    (company?prepared.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true}&&prepared.Intent.Changes.Count==1&&
                        Member(burst,"FinancialReservations") is IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> reservations&&
                        reservations.SingleOrDefault() is {} reservation&&reservation.Position==id&&reservation.Field==field&&
                        prepared.Intent.Changes.Contains(reservation.Change):
                        prepared.Adapter is SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} writer&&writer.PositionIds.SequenceEqual([id])&&prepared.Intent.Changes.Count==2)&&
                    prepared.Intent.Changes.Any(c=>c.Target==Target(id,field)&&
                        c.Expected.MatchesNative(company?null:1d)&&c.Desired.MatchesNative(double.Parse(input,CultureInfo.InvariantCulture))),"actual Enter did not create exact common native writer");
                if(sameRoot)
                {
                    var mine=Target(id,field);var other=Target(id,field==aField?bField:aField);
                    Need(prepared!.Intent.Changes is [var change]&&change.Target==mine&&
                        !prepared.Intent.Expectations.Any(e=>e.Target==other)&&
                        prepared.DomainScope.TryGetMode(SqlWriteScopeKey.ForField(mine),out var mode)&&mode==SqlWriteLockMode.Exclusive&&
                        !prepared.DomainScope.TryGetMode(SqlWriteScopeKey.ForField(other),out _),
                        "same physical root work fields did not keep disjoint logical scopes");
                }
                Console.WriteLine($"WPF_PEER_INPUT role={role} company={company} same_root={sameRoot} id={id} field={field} ready_ms={ready:F1} enter_ms={enterMs:F1}");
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
                using var lockRow=new SqlCommand("""
                    SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK)
                    JOIN dbo.systems s ON s.id=p.system_id
                    WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL;
                    """,conn,tx){CommandTimeout=5};
                lockRow.Parameters.Add("@id",SqlDbType.BigInt).Value=id;lockRow.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
                Need(Convert.ToInt64(lockRow.ExecuteScalar())==id,"cannot hold physical fixture root");
                try{work(conn,tx);}finally{tx.Rollback();}
            }
            void Held(SqlConnection conn,SqlTransaction tx,SqlWritePreparedCommand command,decimal? a,decimal? b)
            {
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",conn,tx){CommandTimeout=2};
                bool blocked=false;
                WaitFor(()=>{if(!blocked)blocked=Convert.ToInt32(inspect.ExecuteScalar())>0;return blocked&&Exact(a,b,pending:true)||!Pending(command);},"actual held local canonical UI",5);
                Need(blocked&&Pending(command)&&Exact(a,b,pending:true),"pending SQL lock and exact visible own amount/total not simultaneously proved");
                Console.WriteLine($"WPF_PEER_HELD role={role} native_blocked=True own_visible=True ack=False");
            }
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) Confirm(SqlWritePreparedCommand prepared,bool cleanup=false)
            {
                WaitFor(()=>Unsafe()||History("_scopedUndo").Length==1,"actual own WPF receipt",cleanup:cleanup);
                var history=History("_scopedUndo");
                if(sameRoot&&(Unsafe()||history.Length!=1))Console.WriteLine($"WPF_SAME_ROOT_ACK role={role} serverConflict={State("_serverConflict")} saveError={State("_saveError")} unresolved={State("_scopedUnresolved") is not null} history={history.Length}");
                Need(!Unsafe()&&history.Length==1&&ReferenceEquals(history[0].Command,prepared)&&
                    SqlWriteReceipt.IsConfirmed(session,prepared.Intent,history[0].Result),"missing exact own confirmed WPF history; no replay");
                VerifyJournal(prepared.Intent.OperationId,session);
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
                    else _=((SqlPurchasePriceKeyCommand)prepared.Adapter).CreateInverse(owner,result,Guid.NewGuid());
                }
                Denied(()=>TryInverse(Guid.ParseExact(peerReady[0],"N"),history[0].Result),"Foreign owner inverse");
                Denied(()=>TryInverse(session,new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed)),"Unknown own inverse");
                // Simulate lost ACK only by reading an already confirmed exact
                // fingerprint. Do not retry the original operation.
                var recovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,prepared.Intent);
                Need(SqlWriteReceipt.IsConfirmed(session,prepared.Intent,recovered)&&
                    recovered.Receipt!.Changes.SequenceEqual(history[0].Result.Receipt!.Changes),"exact durable ACK reconciliation failed");
                return history[0];
            }
            Guid Undo((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) own,long id,string field,double? previous,double? restored,bool cleanup=false)
            {
                var button=(Button)page.FindName("UndoButton");
                Need(Idle()&&!Unsafe()&&button.IsEnabled&&History("_scopedUndo") is [var h]&&ReferenceEquals(h.Command,own.Command),"actual own Undo unavailable");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitFor(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==0,"actual own WPF inverse",cleanup:cleanup);
                var redo=History("_scopedRedo");
                if(company&&(Unsafe()||redo.Length!=1))Console.WriteLine($"WPF_COMPANY_PEER_UNDO role={role} serverConflict={State("_serverConflict")} saveError={State("_saveError")} unresolved={State("_scopedUnresolved") is not null} undo={History("_scopedUndo").Length} redo={redo.Length}");
                Need(!Unsafe()&&redo.Length==1&&SqlWriteReceipt.IsConfirmed(session,redo[0].Command.Intent,redo[0].Result)&&
                    redo[0].Command.Intent.Changes.Any(c=>c.Target==Target(id,field)&&c.Expected.MatchesNative(previous)&&c.Desired.MatchesNative(restored)),"missing exact own inverse receipt");
                if(company)Need(redo[0].Command.Adapter is SqlFinancialGraphCommand graph&&graph.OwnFinancialRootValue(redo[0].Result.Receipt!,session) is {} scalar&&
                    scalar.Target==Target(id,field)&&scalar.Before.MatchesNative(previous)&&scalar.After.MatchesNative(restored)&&scalar.After.Value is null,
                    "company native own inverse must restore SQL NULL exactly");
                VerifyJournal(redo[0].Command.Intent.OperationId,session);return redo[0].Command.Intent.OperationId;
            }


            if(stale)
            {
                // Both actual owners opened the same checkpoint and target.
                // B's actual FIFO command must retain old native qty=1 even
                // while A owns the native row lock. No synthetic stale intent.
                if(first)
                {
                    SqlWritePreparedCommand? staleA=null;Guid staleB=Guid.Empty;
                    Hold(A,(conn,tx)=>
                    {
                        staleA=Enter(A,"qty","2");Held(conn,tx,staleA,2m,1m);
                        Mark("held",Tag(session,staleA.Intent.OperationId));
                        staleB=PeerOperation("pending");
                        Need(Pending(staleA)&&NativeExact(1d,1d)&&Applied()==0,"both actual stale commands not held before A ACK");
                    });
                    Need(staleA is not null&&staleB!=Guid.Empty,"missing actual stale contenders");
                    var winner=Confirm(staleA!,cleanup:true);Observe(2m,1m,"A won exact qty",cleanup:true);
                    Mark("applied",Tag(session,winner.Command.Intent.OperationId));
                    // If B's presentation fails after its *definite* refusal,
                    // own A inverse can still restore this isolated fixture.
                    // Never restore while peer outcome remains unknown.
                    var definite=PeerOperation("definite",cleanup:true);
                    Need(definite==staleB&&NativeExact(2d,1d)&&Applied()==1,"B did not definitively refuse its stale actual writer");
                    Exception? recoveryFailure=null;
                    try{Need(PeerOperation("recovered")==staleB,"B recovery referred to another operation");}
                    catch(Exception ex){recoveryFailure=ex;}
                    Need(NativeExact(2d,1d)&&Applied()==1,"peer changed qty after refusal; no inverse");
                    var inverse=Undo(winner,A,"qty",2d,1d,cleanup:true);
                    Need(NativeExact(1d,1d)&&Applied()==2,"A own inverse failed exact restore");
                    Mark("inverse",Tag(session,inverse));
                    if(recoveryFailure is not null)throw new InvalidOperationException("B recovery not proved; A known inverse restored",recoveryFailure);
                    Need(PeerOperation("restored")==staleB,"B recovery/restore did not finish exact stale operation");
                    Console.WriteLine("PASS WPF_STALE role=a own_winner=True peer_rejected=True own_inverse=True native_restored=True applied=2");
                }
                else
                {
                    var winnerOp=PeerOperation("held");
                    var losing=Enter(A,"qty","3");
                    var completion=enteredCompletion??throw new InvalidOperationException("Missing actual FIFO completion");
                    WaitFor(()=>Pending(losing)&&Exact(3m,1m)||completion.IsCompleted,"B actual held stale preview",5);
                    Need(Pending(losing)&&!completion.IsCompleted&&Exact(3m,1m)&&NativeExact(1d,1d)&&Applied()==0,
                        "B did not retain original qty and visible stale proposal before A ACK");
                    Mark("pending",Tag(session,losing.Intent.OperationId));
                    WaitFor(()=>completion.IsCompleted,"B actual same-target rejection");
                    Need(completion.IsCompletedSuccessfully,"B FIFO completion not settled");
                    var receipt=completion.Result;var refused=receipt.ScopedResult;
                    Need(!receipt.Saved&&!receipt.UnknownCommit&&ReferenceEquals(receipt.ScopedIntent,losing.Intent)&&
                        SqlWriteReceipt.IsConfirmedNonApplication(session,losing.Intent,refused,journalOnly:false)&&
                        refused is {State:SqlWriteExecutionState.Rejected,Conflict:{} conflict}&&
                        conflict.Target==Target(A,"qty")&&conflict.Expected.MatchesNative(1d)&&
                        conflict.Current.MatchesNative(2d)&&conflict.Entered.MatchesNative(3d),
                        "B exact three-way stale conflict not definitively proved; no replay");
                    VerifyJournal(winnerOp,Guid.ParseExact(peerReady[0],"N"));
                    Need(NativeExact(2d,1d)&&Applied()==1,"B actually overwrote winning native quantity");
                    Mark("definite",Tag(session,losing.Intent.OperationId));
                    var ledger=(CellEditRecoveryLedger)(State("_cellRecovery")??throw new InvalidOperationException("Missing actual recovery ledger"));
                    WaitFor(()=>Idle()&&!Unsafe()&&Exact(2m,1m)&&ledger.Count==1,"B actual authoritative recovery",20);
                    var failures=ledger.Snapshot();
                    Need(failures is [var failure]&&!failure.UnknownCommit&&failure.Edit.PositionIds.SequenceEqual([A])&&
                        failure.Edit.Field=="qty"&&failure.Edit.Input=="3"&&
                        History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&
                        page.FindName("UndoButton") is Button {IsEnabled:false},
                        "stale input/definite recovery or foreign Undo protection lost");
                    // Show the actual report and choose Later. This preserves
                    // the typed text and permits the real foreground poll.
                    ReviewRecovery(window,page,discard:false);
                    Need(ledger.Count==1&&page.HasCellRecovery&&ledger.Snapshot()[0].Edit.Input=="3"&&
                        History("_scopedUndo").Length==0&&page.FindName("UndoButton") is Button {IsEnabled:false},
                        "postponed recovery lost exact input or acquired peer Undo");
                    Mark("recovered",Tag(session,losing.Intent.OperationId));
                    var inverse=PeerOperation("inverse");VerifyJournal(inverse,Guid.ParseExact(peerReady[0],"N"));
                    window.Activate();Observe(1m,1m,"B sees winner's own inverse");
                    Need(NativeExact(1d,1d)&&Applied()==2&&ledger.Count==1&&ledger.Snapshot()[0].Edit.Input=="3"&&
                        page.FindName("UndoButton") is Button {IsEnabled:false},"peer restore or retained stale input differs");
                    // Only the known synthetic test text is discarded, through
                    // that exact report's existing explicit default-No prompt.
                    ReviewRecovery(window,page,discard:true);
                    Need(ledger.Count==0&&!page.HasCellRecovery&&Idle()&&NativeExact(1d,1d)&&Applied()==2,
                        "explicit disposable recovery cleanup altered native state");
                    Mark("restored",Tag(session,losing.Intent.OperationId));
                    Console.WriteLine("PASS WPF_STALE role=b exact_three_way=1/2/3 authoritative_restore=True recovery_retained=True foreign_undo_disabled=True native_restored=True applied=2");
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
                    Observe(aAfter,bAfter,"A combined after ACK");
                    Mark("applied",Tag(session,own.Command.Intent.OperationId));
                }
                Need(NativePair(aAfter,bAfter)&&Applied()==2,"both independent native work receipts exact");
                _=PeerOperation("observed"); // other actual owner saw both values
                Observe(aAfter,bAfter,"A owns current history before Undo");
                var inverse=Undo(own,aId,aField,(double)aAfter,(double?)aBefore);
                Need(NativePair(aBefore,bAfter),"A own inverse damaged peer B");
                Mark("inverse",Tag(session,inverse));
                var peerInverse=PeerOperation("inverse");VerifyJournal(peerInverse,Guid.ParseExact(peerReady[0],"N"));
                Observe(aBefore,bBefore,"A sees peer's own inverse");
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
                else Hold(bId,(conn,tx)=>{command=Enter(bId,bField,bAfter.ToString(CultureInfo.InvariantCulture));Held(conn,tx,command,aBefore,bAfter);});
                Need(command is not null,"B was not submitted");
                own=Confirm(command!);
                if(!sameRoot)Need(NativePair(aBefore,bAfter)&&Applied()==1,"B committed independently while A was held");
                Mark("applied",Tag(session,own.Command.Intent.OperationId));
                var peerOp=PeerOperation("applied");VerifyJournal(peerOp,Guid.ParseExact(peerReady[0],"N"));
                if(sameRoot)_=PeerOperation("observed");
                window.Activate();Observe(aAfter,bAfter,"B sees A actual peer receipt");
                Mark("observed",Tag(session,own.Command.Intent.OperationId));
                var peerInverse=PeerOperation("inverse");VerifyJournal(peerInverse,Guid.ParseExact(peerReady[0],"N"));
                window.Activate();Observe(aBefore,bAfter,"B sees only A own inverse");
                Need(NativePair(aBefore,bAfter),"peer undo must retain B");
                var inverse=Undo(own,bId,bField,(double)bAfter,(double?)bBefore);
                Mark("inverse",Tag(session,inverse));
            }
            Need(NativePair(aBefore,bBefore)&&Applied()==4&&History("_scopedUndo").Length==0,"exact native restore and 4 actual own receipts");
            Mark("restored",Tag(session,own.Command.Intent.OperationId));_=PeerOperation("restored");
            Console.WriteLine($"PASS WPF_PEER role={role} company_summary={company} same_root={sameRoot} session={session:N} local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=4");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex);
            try{Mark("failed","no replay");}catch(IOException){}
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

    // Only the actual owned recovery report for this isolated B owner.
    // No OS-wide input, clipboard, forced ledger acknowledgement or guard bypass.
    private static void ReviewRecovery(MainWindow owner,EstimateView page,bool discard)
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
                    Need(text.IsReadOnly&&text.Text.Contains("71128",StringComparison.Ordinal)&&
                        text.Text.Split('\n').Any(line=>line.Trim()=="3"),"recovery report did not display exact rejected input");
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
