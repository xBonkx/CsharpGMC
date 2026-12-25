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
        var expectedDb=stale?"GmcSmetaPilot_Test_Dot_PosPairPeerStaleWpf_20261226":Db;
        var expectedGuid=stale?Guid.Parse("e42c53ff-8597-4733-afd2-b41105a67bdd"):DbGuid;
        var expectedDeployment=stale?"bf98a4fe8b7141c9a213eb2705f20879":"4f1642f69da34cb7817f76b8801569af";
        var expectedEpoch=stale?Guid.Parse("2c3f7de4-c227-4811-9d8e-7ae781810e66"):Guid.Parse("2c3ef3f8-d266-4c07-9c8c-6ffbe8fcc021");
        Need(role is "a" or "b" && target.Database==expectedDb && target.DatabaseGuid==expectedGuid &&
            deployment==expectedDeployment && epoch==expectedEpoch &&
            document==30072 && Environment.GetEnvironmentVariable("GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS")=="71128,71130",
            "require exact fresh two-process disposable fixture and role");
        bool first=role=="a";string peer=first?"b":"a";
        var barriers=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225",(stale?"pospairPeerStaleWpf-barriers-":"pospairPeerWpf-barriers-")+expectedGuid.ToString("N"));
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
            using(var check=new SqlCommand("""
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
            Need(!baseline.HasOtherContract && baseline.Cells[Target(A,"qty")].MatchesNative(1d) &&
                baseline.Cells[Target(A,"price")].MatchesNative(1183d) &&
                baseline.Cells[Target(B,"qty")].MatchesNative(2d) && baseline.Cells[Target(B,"price")].MatchesNative(1d),"exact initial native values");
            SqlLinkedFinancialGraph.Snapshot Expected(double a,double b)
            {
                var graph=baseline;
                if(a!=1d)graph=graph.ProjectCell(new(Target(A,"qty"),SqlWriteValue.From(1d),SqlWriteValue.From(a)));
                if(b!=1d)graph=graph.ProjectCell(new(Target(B,"price"),SqlWriteValue.From(1d),SqlWriteValue.From(b)));
                return graph;
            }
            bool NativeExact(double a,double b)=>SqlLinkedFinancialGraph.Same(Expected(a,b),Native());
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
            Need(State("_estimate") is EstimateDocument {ContractId:30072,SmrMode:"pos",Locked:false} && State("_scopedCells") is not null &&
                State("_scopedCursor") is SqlWriteFeedCursor {IsPartial:false} && History("_scopedUndo").Length==0&&Idle()&&!Unsafe(),"ordinary native WPF editor not ready");
            var source=(EstimateDocument)State("_estimate")!;
            var opening=(SqlWriteFeedCursor)State("_scopedCursor")!;
            Need(opening.ProtocolEpoch==epoch&&session!=Guid.Empty,"exact opening owner/checkpoint");
            EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem);
            Need(new[]{Row(A),Row(B)}.All(r=>!r.IsSub&&!r.IsGroup&&!r.OutOfKp&&!r.IsAreaSummary),"exact independent mounted physical roots");
            var footer=(TextBlock)page.FindName("TotalText");
            decimal Calculate(decimal a,decimal b)
            {
                if(a==1m&&b==1m)return source.Totals.Total;
                var edits=new List<EstimateEditPreview.Edit>();
                if(a!=1m)edits.Add(new((int)A,"qty",a.ToString(CultureInfo.InvariantCulture)));
                if(b!=1m)edits.Add(new((int)B,"price",b.ToString(CultureInfo.InvariantCulture)));
                return (EstimateEditPreview.TryCreate(source,edits)??throw new InvalidOperationException("Missing canonical total oracle")).Totals.Total;
            }
            var totals=(stale?new[]{(1m,1m),(2m,1m),(3m,1m)}:new[]{(1m,1m),(2m,1m),(1m,4m),(2m,4m)})
                .ToDictionary(x=>x,x=>Calculate(x.Item1,x.Item2));
            bool Exact(decimal a,decimal b)=>grid.IsVisible&&Row(A).PreviewQtyText==EstimateVisualPolicy.Quantity(a)&&
                Row(B).PreviewPriceText==EstimateVisualPolicy.Money(b)&&Row(A).DisplayAmount==Money.Amount(a,1183m)&&
                Row(B).DisplayAmount==Money.Amount(2m,b)&&footer.Text==totals[(a,b)].ToString("N2",Ru);
            void Observe(decimal a,decimal b,string phase,bool cleanup=false)
            {
                // A foreground peer poll uses the existing real Window.IsActive
                // guard. Both processes take turns; never change that guard.
                if(!Exact(a,b)||!Idle())window.Activate();
                WaitFor(()=>Unsafe()||Idle()&&Exact(a,b),phase,20,cleanup);
                Need(!Unsafe()&&Exact(a,b)&&Idle(),phase+" local authoritative peer values differ");
            }
            Need(Exact(1m,1m),"opening canonical UI differs");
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
                window.Activate();var row=Row(id);
                var col=grid.Columns.Single(c=>c.SortMemberPath==field&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
                grid.ScrollIntoView(row,col);grid.UpdateLayout();
                var cell=ScopedEnterHarness.VisibleCell(grid,row,col)??throw new InvalidOperationException("Physical cell not visible");
                var watch=Stopwatch.StartNew();GridEditingChecks.Click(cell,1);
                Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col),"first click must select only");
                Need(GridEditingChecks.TypeAtCell(cell,input).Handled&&GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))
                    is {IsReadOnly:false,IsKeyboardFocusWithin:true} editor&&editor.Text==input,"real first-key editor rejected");
                double ready=watch.Elapsed.TotalMilliseconds;watch.Restart();ScopedEnterHarness.Enter(grid);
                var burst=State("_scopedCellBurst");
                var entries=(Member(burst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray();
                var prepared=entries is [var entry]?Member(entry,"Command") as SqlWritePreparedCommand:null;
                enteredCompletion=entries is [var pending]?Member(pending,"Completion") as Task<ContractCellSaveQueue.Receipt>:null;
                Need(enteredCompletion is not null&&prepared?.Adapter is SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} writer&&
                    writer.PositionIds.SequenceEqual([id])&&prepared.Intent.ClientSessionId==session&&prepared.Intent.ProtocolEpoch==epoch&&
                    prepared.Intent.Changes.Count==2&&prepared.Intent.Changes.Any(c=>c.Target==Target(id,field)&&
                        c.Expected.MatchesNative(1d)&&c.Desired.MatchesNative(double.Parse(input,CultureInfo.InvariantCulture))),"actual Enter did not create exact ordinary common writer");
                Console.WriteLine($"WPF_PEER_INPUT role={role} id={id} field={field} ready_ms={ready:F1} enter_ms={watch.Elapsed.TotalMilliseconds:F1}");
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
            void Held(SqlConnection conn,SqlTransaction tx,SqlWritePreparedCommand command,decimal a,decimal b)
            {
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",conn,tx){CommandTimeout=2};
                bool blocked=false;
                WaitFor(()=>{if(!blocked)blocked=Convert.ToInt32(inspect.ExecuteScalar())>0;return blocked&&Exact(a,b)||!Pending(command);},"actual held local canonical UI",5);
                Need(blocked&&Pending(command)&&Exact(a,b),"pending SQL lock and exact visible own amount/total not simultaneously proved");
                Console.WriteLine($"WPF_PEER_HELD role={role} native_blocked=True own_visible=True ack=False");
            }
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) Confirm(SqlWritePreparedCommand prepared,bool cleanup=false)
            {
                WaitFor(()=>Unsafe()||History("_scopedUndo").Length==1,"actual own WPF receipt",cleanup:cleanup);
                var history=History("_scopedUndo");
                Need(!Unsafe()&&history.Length==1&&ReferenceEquals(history[0].Command,prepared)&&
                    SqlWriteReceipt.IsConfirmed(session,prepared.Intent,history[0].Result),"missing exact own confirmed WPF history; no replay");
                VerifyJournal(prepared.Intent.OperationId,session);
                var actual=(SqlPurchasePriceKeyCommand)prepared.Adapter;
                void Denied(Action inverse,string reason)
                {
                    try{inverse();}catch(InvalidOperationException){return;}
                    throw new InvalidOperationException(reason+" unexpectedly admitted");
                }
                Denied(()=>{_=actual.CreateInverse(Guid.ParseExact(peerReady[0],"N"),history[0].Result,Guid.NewGuid());},"Foreign owner inverse");
                Denied(()=>{_=actual.CreateInverse(session,new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid());},"Unknown own inverse");
                // Simulate lost ACK only by reading an already confirmed exact
                // fingerprint. Do not retry the original operation.
                var recovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,prepared.Intent);
                Need(SqlWriteReceipt.IsConfirmed(session,prepared.Intent,recovered)&&
                    recovered.Receipt!.Changes.SequenceEqual(history[0].Result.Receipt!.Changes),"exact durable ACK reconciliation failed");
                return history[0];
            }
            Guid Undo((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) own,long id,string field,double previous,double restored,bool cleanup=false)
            {
                var button=(Button)page.FindName("UndoButton");
                Need(Idle()&&!Unsafe()&&button.IsEnabled&&History("_scopedUndo") is [var h]&&ReferenceEquals(h.Command,own.Command),"actual own Undo unavailable");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitFor(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==0,"actual own WPF inverse",cleanup:cleanup);
                var redo=History("_scopedRedo");
                Need(!Unsafe()&&redo.Length==1&&SqlWriteReceipt.IsConfirmed(session,redo[0].Command.Intent,redo[0].Result)&&
                    redo[0].Command.Intent.Changes.Any(c=>c.Target==Target(id,field)&&c.Expected.MatchesNative(previous)&&c.Desired.MatchesNative(restored)),"missing exact own inverse receipt");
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
                Hold(A,(conn,tx)=>
                {
                    command=Enter(A,"qty","2");Held(conn,tx,command,2m,1m);
                    Mark("held",Tag(session,command.Intent.OperationId));
                    var peerOp=PeerOperation("applied");
                    VerifyJournal(peerOp,Guid.ParseExact(peerReady[0],"N"));
                    Need(Pending(command)&&NativeExact(1d,4d),"B did not commit while A's native root remained held");
                    Console.WriteLine("WPF_PEER_INDEPENDENT B_actual_receipt_before_A_ACK=True");
                });
                Need(command is not null,"A was not submitted");
                own=Confirm(command!);Observe(2m,4m,"A combined after ACK");
                Need(NativeExact(2d,4d)&&Applied()==2,"both distinct-root receipts native exact");
                Mark("applied",Tag(session,own.Command.Intent.OperationId));
                _=PeerOperation("observed"); // other actual owner saw both values
                Observe(2m,4m,"A owns current history before Undo");
                var inverse=Undo(own,A,"qty",2d,1d);
                Need(NativeExact(1d,4d),"A own inverse damaged peer B");
                Mark("inverse",Tag(session,inverse));
                var peerInverse=PeerOperation("inverse");VerifyJournal(peerInverse,Guid.ParseExact(peerReady[0],"N"));
                Observe(1m,1m,"A sees peer's own inverse");
            }
            else
            {
                _=PeerOperation("held");
                Hold(B,(conn,tx)=>{command=Enter(B,"price","4");Held(conn,tx,command,1m,4m);});
                Need(command is not null,"B was not submitted");
                own=Confirm(command!);
                Need(NativeExact(1d,4d)&&Applied()==1,"B committed independently while A was held");
                Mark("applied",Tag(session,own.Command.Intent.OperationId));
                var peerOp=PeerOperation("applied");VerifyJournal(peerOp,Guid.ParseExact(peerReady[0],"N"));
                window.Activate();Observe(2m,4m,"B sees A actual peer receipt");
                Mark("observed",Tag(session,own.Command.Intent.OperationId));
                var peerInverse=PeerOperation("inverse");VerifyJournal(peerInverse,Guid.ParseExact(peerReady[0],"N"));
                window.Activate();Observe(1m,4m,"B sees only A own inverse");
                Need(NativeExact(1d,4d),"peer undo must retain B");
                var inverse=Undo(own,B,"price",4d,1d);
                Mark("inverse",Tag(session,inverse));
            }
            Need(NativeExact(1d,1d)&&Applied()==4&&History("_scopedUndo").Length==0,"exact native restore and 4 actual own receipts");
            Mark("restored",Tag(session,own.Command.Intent.OperationId));_=PeerOperation("restored");
            Console.WriteLine($"PASS WPF_PEER role={role} session={session:N} local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=4");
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
