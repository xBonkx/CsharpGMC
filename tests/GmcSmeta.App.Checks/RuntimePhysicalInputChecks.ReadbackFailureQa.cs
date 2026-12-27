using System.Data;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Deliberate one-shot READ-only exception in the existing delayed-read
// test seam, AFTER the native Snapshot and before any model publication.
// This is a resilience regression, not a natural performance measurement.
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaReadbackFailureFlag="GMC_INPUT_FINALQA_READBACK_FAILURE";
    private const string FailureDbA="GmcSmetaPilot_Test_Dot_FinalQA_ContextReadbackFailure_20261227A";
    private static readonly Guid FailureGuidA=new("3787c5ff-392b-4964-9bb1-3b6ead5f08ae");
    private static readonly Guid FailureEpochA=new("c2aa244e-b453-46a1-ab80-79e917024c94");
    private const string FailureDeploymentA="31511f11f54c46928026053cf4fab21d";
    private const string FailureDbB="GmcSmetaPilot_Test_Dot_FinalQA_ContextReadbackFailure_20261227B";
    private static readonly Guid FailureGuidB=new("074f0521-946c-407b-a5c4-1b43669447c3");
    private static readonly Guid FailureEpochB=new("4315d90b-77fe-4b8b-8242-c49804f706c0");
    private const string FailureDeploymentB="849dc3a67a9f4f939c4e35c2316ef26b";

    private static int RunFinalQaReadbackFailure(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        bool baseline=Env(FinalQaReadbackFailureFlag)=="baseline";
        var database=baseline?FailureDbA:FailureDbB;
        var guid=baseline?FailureGuidA:FailureGuidB;
        var epoch=baseline?FailureEpochA:FailureEpochB;
        var deployment=baseline?FailureDeploymentA:FailureDeploymentB;
        var evidence=Path.Combine(@"C:\Users\user\GMC_S01_Dot_20261225",baseline?"finalqa-readback-failure-A":"finalqa-readback-failure-B");
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",FinalQaReadbackFailureFlag};
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("READBACK_FAILURE "+why);}
        Need(Env(FinalQaReadbackFailureFlag) is ("baseline" or "fixed")&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            Env("GMC_SMETA_RETENTION_ISOLATED_ACCOUNT")=="1"&&StartupTrace.Enabled&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==20066&&Env("GMC_COST_DOCUMENT")=="20066"&&Env("GMC_COST_DEPLOYMENT")==deployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var actualGuid)&&actualGuid==guid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var actualEpoch)&&actualEpoch==epoch&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==database&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active,
            "exact_one_fresh_fault_injection_fixture");
        object? State(string key)=>Member(page,key);
        object? Burst()=>State("_scopedCellBurst");
        int Count(object? items)=>items switch {System.Collections.ICollection c=>c.Count,System.Collections.IEnumerable e=>e.Cast<object>().Count(),_=>0};
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        bool Reader()=>State("_refreshing") is true||State("_reloadCancellation") is not null;
        bool Timer()=>Member(State("_reloadTimer")!,"IsEnabled") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)State(stack)!).ToArray();
        void Dump(string phase)
        {
            var cursor=State("_scopedCursor") as SqlWriteFeedCursor;
            var observed=State("_scopedFeedCursor") as SqlWriteFeedCursor;
            var burst=Burst();
            Console.WriteLine($"FAILURE_STATE {phase} mode={State("_visibleEstimateMode")} pending={page.HasUnsettledCacheWrites} reader={Reader()} timer={Timer()} readback={State("_saveAwaitingReadback")} error={State("_saveError") is not null} conflict={State("_serverConflict")} unknown={State("_scopedUnresolved") is not null} publication={State("_estimateReadbackPublicationPending")} writes={State("_pendingWrites")} queue_pending={State("ScopedQueuePending")} receipt_map={Count(State("_scopedCellReadbacks"))} burst={burst is not null} accepted={Count(burst is null?null:Member(burst,"Accepted"))} next={(burst is null?null:Member(burst,"Next"))} history={History().Length} cursor={cursor?.Version}/{observed?.Version} published_equal={Equals(State("_publishedEstimateRevision"),State("_serverRevision"))} utc={DateTime.UtcNow:O}");
        }
        bool Wait(Func<bool> done,int ms,string name)
        {
            var clock=Stopwatch.StartNew();
            Program.PumpUntil(()=>Unsafe()||done()||clock.ElapsedMilliseconds>=ms,name);
            return !Unsafe()&&done();
        }
        (SqlFinancialGraphOriginal Original,SqlWriteFeedCursor Cursor,long Journal,long Applied,int Unique,int Clients,bool Durable)
            Read(IReadOnlyCollection<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>? owns=null)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var original=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(checkpoint.Cursor.ProtocolEpoch==epoch&&!checkpoint.Cursor.IsPartial&&
                original.Identity is {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                original.Identity.ProtocolEpoch==epoch&&!original.Graph.HasOtherContract,"exact_native_TVINS");
            long journal,applied;int unique,clients;
            using(var q=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id) FROM dbo.gmc_write_operations",conn,tx))
            using(var r=q.ExecuteReader())
            {Need(r.Read(),"native_journal");journal=r.GetInt64(0);applied=r.GetInt64(1);unique=r.GetInt32(2);clients=r.GetInt32(3);}
            bool durable=true;
            foreach(var step in owns??Array.Empty<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>())
            {
                using var q=new SqlCommand("""
                    SELECT client_session_id,request_hash,receipt_version,outcome,DATALENGTH(receipt) AS receipt_length,
                        CASE WHEN DATALENGTH(receipt) BETWEEN 1 AND @max THEN receipt END AS receipt_payload,DATALENGTH(notification) AS notification_length,
                        CASE WHEN DATALENGTH(notification) BETWEEN 1 AND @max THEN HASHBYTES('SHA2_256',notification) END AS notification_hash
                    FROM dbo.gmc_write_operations WHERE operation_id=@op
                    """,conn,tx);
                q.Parameters.Add("@max",SqlDbType.Int).Value=SqlWriteReceiptCodec.MaxPayloadBytes;
                q.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=step.Command.Intent.OperationId;
                SqlWriteJournalResult recorded;
                using(var r=q.ExecuteReader(CommandBehavior.SequentialAccess))
                    recorded=SqlWriteReceiptStore.ReadLookup(r,step.Command.Intent);
                durable&=recorded.State==SqlWriteJournalState.Recorded&&recorded.Receipt is {} exact&&
                    step.Result.Receipt is {} receipt&&exact.Changes.SequenceEqual(receipt.Changes);
            }
            tx.Commit();return (original,checkpoint.Cursor,journal,applied,unique,clients,durable);
        }
        Need(Wait(Idle,30000,"normal_mainwindow_opening"),"opening_idle");
        var doc=State("_estimate") as EstimateDocument;
        var basis=State("_scopedEstimateFinancial");
        var original=Member(basis!,"Original") as SqlFinancialGraphOriginal;
        var identity=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        var session=State("_scopedSession") is Guid sid?sid:Guid.Empty;
        var opening=Read();
        Need(doc is {ContractId:20066,Locked:false,MoneyFromStages:false,SmrMode:"sum",Rows.Count:1338}&&
            original is not null&&identity is not null&&floor is not null&&session!=Guid.Empty&&
            ReferenceEquals(floor,State("_scopedIdentityCursor"))&&floor.IsSameCompletedCheckpoint(opening.Cursor)&&
            identity.Owner==original.Identity&&original.Identity==opening.Original.Identity&&identity.Nonce==nonce&&
            SqlLinkedFinancialGraph.Same(opening.Original.Graph,original.Graph)&&opening.Journal==0&&History().Length==0&&
            Equals(State("_visibleEstimateMode"),"estimate"),"mounted_owner_exact");
        const long a=57958,b=58123;long[] ids=[a,b];double[] oldPrice=[115059,6690];double[] newPrice=[321,432];
        var raw=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:true);
        var procurement=ClickCommitProcurement(connection,nonce,document,ids);
        Need(procurement.Length==2&&ids.Select((id,i)=>identity!.Rows.TryGetValue(id,out var native)&&
            native is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&!identity.HasChildren(id)&&
            SqlWriteValue.From(oldPrice[i]).MatchesNative(raw[(id,"price")])&&Equals(raw[(id,"formulas")],"{}")).All(v=>v),
            "actual_two_B1_independent_raw_roots");
        var expectedChanges=ids.Select((id,i)=>new SqlWriteChange(new(SqlWriteEntity.Position,id,"price"),
            SqlWriteValue.From(oldPrice[i]),SqlWriteValue.From(newPrice[i]))).ToArray();
        var expectedGraph=opening.Original.Graph.ProjectCells(expectedChanges);
        var grid=(DataGrid)page.FindName("EstimateGrid");var col=grid.Columns.Single(c=>c.SortMemberPath=="price"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==id);
        bool ExactStep((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,SqlWriteChange target)=>
            !step.Result.AlreadyRecorded&&SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result)&&
            step.Command.Intent.Changes.Count(c=>c.Target.Field=="price")==1&&step.Command.Intent.Changes.Contains(target)&&
            step.Command.Intent.Changes.All(c=>c.Target.Field=="price"||c.Target.Field=="formulas"&&c.Expected.Equals(c.Desired));
        bool ExactHistory((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] entries)=>
            entries.Length==2&&entries.Zip(expectedChanges).All(p=>ExactStep(p.First,p.Second));
        var admitted=(object?)null;
        SqlWriteReceipt[]? faultReceipts=null;int visits=0;bool fault=false,exactRetryOwner=false;
        using var faultScope=EstimateView.InstallDelayedReadCheck(connection,view=>
        {
            if(!ReferenceEquals(view,page))return Task.CompletedTask;
            if(admitted is null||!ReferenceEquals(Burst(),admitted)||State("_saveAwaitingReadback") is not true||
                State("_estimateReadbackPublicationPending") is true||State("_pendingWrites") is not 0||
                State("_scopedWritePending") is not false||Unsafe()||!Reader())return Task.CompletedTask;
            var current=History();
            if(!ExactHistory(current)||!ReferenceEquals(State("_estimate"),doc)||!ReferenceEquals(State("_scopedCursor"),floor)||
                Count(State("_scopedCellReadbacks"))!=2||Count(Member(admitted,"Accepted"))!=2||
                Member(admitted,"Next") is not 2||Count(Member(admitted,"Pending"))!=0)return Task.CompletedTask;
            visits++;
            if(!fault)
            {
                // Both actual positive own receipts are already retained,
                // the test seam is after the complete real native read.
                faultReceipts=current.Select(h=>h.Result.Receipt!).ToArray();
                fault=true;Dump("inject_known_prepublication_failure");
                return Task.FromException(new InvalidOperationException("QA one read-only failure before publication"));
            }
            exactRetryOwner=faultReceipts is not null&&current.Select(h=>h.Result.Receipt!).Zip(faultReceipts)
                .All(p=>ReferenceEquals(p.First,p.Second))&&Equals(State("_publishedEstimateRevision"),"");
            Dump("second_native_read_same_owner_no_replay");
            return Task.CompletedTask;
        });
        Directory.CreateDirectory(evidence);
        using(var consumed=new FileStream(Path.Combine(evidence,guid.ToString("N")+".consumed"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {using var writer=new StreamWriter(consumed,leaveOpen:true);writer.WriteLine($"session={session:D}");writer.Flush();consumed.Flush(true);}
        // Two real routed inputs back-to-back, no hold/release of SQL.
        // Set the observed burst after actual first admission, not a test fake.
        var first=new Sample(new Slot(1,"price",a,false)){Input="321"};
        bool savedA=Gesture(grid,Row(a),col,first,enterStarting:()=>{});
        admitted=Burst();
        var second=new Sample(new Slot(2,"price",b,false)){Input="432"};
        bool savedB=savedA&&admitted is not null&&Gesture(grid,Row(b),col,second,enterStarting:()=>{});
        Console.WriteLine($"FAILURE_INPUT baseline={baseline} a={savedA} b={savedB} a_enter={first.EnterMs:F2} b_enter={second.EnterMs:F2} same_burst={ReferenceEquals(admitted,Burst())}");
        Need(savedA&&savedB&&ReferenceEquals(admitted,Burst()),"actual_two_admitted_same_FIFO");
        Need(Wait(()=>fault&&!Reader(),20000,"fault_after_exact_complete_read"),"exact_current_read_fault_reached");
        Dump("after_fault");
        // Baseline must remain pending with no automatic read; the fixed
        // route must re-enter the existing reader once without any UI input.
        var observation=Stopwatch.StartNew();
        Program.PumpUntil(()=>Unsafe()||Idle()||observation.ElapsedMilliseconds>=(baseline?3500:9000),"automatic_readback_observation");
        bool autoSettled=Idle()&&!Unsafe();
        var h=History();
        var saved=Read(h);
        var rawAfter=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:true);
        bool nativeExact=saved.Journal==2&&saved.Applied==2&&saved.Unique==2&&saved.Clients==1&&saved.Durable&&ExactHistory(h)&&
            SqlLinkedFinancialGraph.Same(expectedGraph,saved.Original.Graph)&&raw.All(p=>rawAfter.TryGetValue(p.Key,out var value)&&
                (p.Key.Field=="price"?SqlWriteValue.From(p.Key.Id==a?newPrice[0]:newPrice[1]).MatchesNative(value):SqlWriteValue.From(p.Value).MatchesNative(value)))&&
            SameClickProcurement(procurement,ClickCommitProcurement(connection,nonce,document,ids));
        bool baselineRed=baseline&&fault&&visits==1&&!autoSettled&&!Unsafe()&&!Reader()&&!Timer()&&
            State("_saveAwaitingReadback") is true&&Equals(State("_publishedEstimateRevision"),"")&&nativeExact;
        bool fixedGreen=!baseline&&fault&&visits==2&&autoSettled&&exactRetryOwner&&nativeExact;
        Console.WriteLine($"FAILURE_OBSERVED baseline={baseline} fault={fault} native_exact={nativeExact} visits={visits} auto_settled={autoSettled} same_receipts={exactRetryOwner} baseline_red={baselineRed} fixed_green={fixedGreen} observation_ms={observation.Elapsed.TotalMilliseconds:F2}");
        Dump("after_automatic_window");
        bool f5=false;
        if(baselineRed&&State("_scopedUnresolved") is null&&!GridEditInteraction.HasPendingEdit(grid)&&
            Window.GetWindow(page) is MainWindow main&&PresentationSource.FromVisual(main) is {} source)
        {
            // Existing explicit user F5, read-only on a completely proved
            // positively applied prefix. No retry of any input command.
            var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.F5){RoutedEvent=Keyboard.PreviewKeyDownEvent};
            main.RaiseEvent(key);
            f5=key.Handled&&Wait(Idle,20000,"actual_user_F5_only_known_positive_prefix");
            Dump("after_baseline_F5");
        }
        if(!nativeExact||Unsafe()||!(fixedGreen||baselineRed&&f5&&visits==2&&exactRetryOwner||baseline&&autoSettled))
        {
            Console.WriteLine($"FAILURE_TERMINAL incomplete baseline_red={baselineRed} fixed_green={fixedGreen} f5={f5} no_unknown_replay=true");
            return 1;
        }
        Need(Idle()&&ExactHistory(History()),"own_forward_history_preserved_without_replay");
        faultScope.Dispose();
        var inverses=new List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>();
        for(int i=1;i>=0;i--)
        {
            Need(page.FindName("UndoButton") is Button {IsEnabled:true},"actual_own_undo_enabled_"+i);
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Need(Wait(()=>Idle()&&History().Length==i&&History("_scopedRedo").Length==2-i,20000,"actual_own_toolbar_inverse"),"confirmed_own_inverse_"+i);
            var inverse=History("_scopedRedo")[^1];var expected=expectedChanges[i];
            Need(ExactStep(inverse,new(expected.Target,expected.Desired,expected.Expected)),"exact_native_inverse_receipt_"+i);
            inverses.Add(inverse);
        }
        var final=Read(h.Concat(inverses).ToArray());var restored=ReadNative(connection,nonce,document,ids,includeNotes:true,includeCatalog:true);
        bool restoredExact=final.Journal==4&&final.Applied==4&&final.Unique==4&&final.Clients==1&&final.Durable&&
            SqlLinkedFinancialGraph.Same(opening.Original.Graph,final.Original.Graph)&&raw.Count==restored.Count&&
            raw.All(p=>restored.TryGetValue(p.Key,out var value)&&SqlWriteValue.From(p.Value).MatchesNative(value))&&
            SameClickProcurement(procurement,ClickCommitProcurement(connection,nonce,document,ids));
        Console.WriteLine($"FAILURE_TERMINAL baseline_red={baselineRed} fixed_green={fixedGreen} f5={f5} own_inverses={restoredExact} journal={final.Journal} full_restore={restoredExact} no_unknown_replay=true");
        return restoredExact&&(baseline?baselineRed&&f5:fixedGreen)?0:1;
    }
}
