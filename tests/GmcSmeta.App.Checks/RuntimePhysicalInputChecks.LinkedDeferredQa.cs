using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using QuantitySeries=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedQuantitySeries;

namespace GmcSmeta.App.Checks;

// Actual B physical input while A's native SQL remains blocked. Only the common
// deferred reservation may transfer after the exact A publication. Do NOT
// type B again after release: both actual own receipts must come from these two
// gestures. Parent aggregate preview is deliberately not claimed by this check.
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaLinkedDeferredFlag="GMC_INPUT_FINALQA_LINKED_DEFERRED";
    private const string FinalQaLinkedDeferredDiagnosticFlag="GMC_INPUT_FINALQA_LINKED_DEFERRED_DIAGNOSTIC";
    private const string FinalQaLinkedDeferredFixedFlag="GMC_INPUT_FINALQA_LINKED_DEFERRED_FIXED";
    private const string FinalQaLinkedFixedDatabase="GmcSmetaPilot_Test_Dot_FinalQA_Context_20261227F";
    private static readonly Guid FinalQaLinkedFixedGuid=new("de18542e-f63b-4079-b96c-fdd7f5b6946d");
    private static readonly Guid FinalQaLinkedFixedEpoch=new("c58fee76-0808-4cad-a325-71f1bcecdaab");
    private const string FinalQaLinkedFixedDeployment="bef8cc2b3959409986c7e10dcb041ec2";
    private const string FinalQaLinkedFixedEvidence=@"C:\Users\user\GMC_S01_Dot_20261225\finalqa-context-linked-deferred-F";
    private const string FinalQaLinkedDiagnosticDatabase="GmcSmetaPilot_Test_Dot_FinalQA_Context_20261227E";
    private static readonly Guid FinalQaLinkedDiagnosticGuid=new("7662571c-24be-4fdf-a83d-e5367a02fbab");
    private static readonly Guid FinalQaLinkedDiagnosticEpoch=new("af32768c-882d-4579-91e1-c3a2fd472de9");
    private const string FinalQaLinkedDiagnosticDeployment="523d06c4154249feb8ccd5f4aa67b80b";
    private const string FinalQaLinkedDiagnosticEvidence=@"C:\Users\user\GMC_S01_Dot_20261225\finalqa-context-linked-deferred-E";
    private const string FinalQaLinkedDeferredDatabase="GmcSmetaPilot_Test_Dot_FinalQA_Context_20261227D";
    private static readonly Guid FinalQaLinkedDeferredGuid=new("6f49d140-cb29-47fa-9c97-83a5259723c7");
    private static readonly Guid FinalQaLinkedDeferredEpoch=new("25d3d08f-3f69-4875-bcb8-f24956b0efcc");
    private const string FinalQaLinkedDeferredDeployment="20558c056dc64b158e20d2e15652649f";
    private const string FinalQaLinkedDeferredEvidence=@"C:\Users\user\GMC_S01_Dot_20261225\finalqa-context-linked-deferred-D";

    private static int RunFinalQaLinkedDeferred(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        bool diagnostic=Env(FinalQaLinkedDeferredDiagnosticFlag)=="1";
        bool fixedRun=Env(FinalQaLinkedDeferredFixedFlag)=="1";
        var flag=fixedRun?FinalQaLinkedDeferredFixedFlag:diagnostic?FinalQaLinkedDeferredDiagnosticFlag:FinalQaLinkedDeferredFlag;
        var targetGuid=fixedRun?FinalQaLinkedFixedGuid:diagnostic?FinalQaLinkedDiagnosticGuid:FinalQaLinkedDeferredGuid;
        var targetEpoch=fixedRun?FinalQaLinkedFixedEpoch:diagnostic?FinalQaLinkedDiagnosticEpoch:FinalQaLinkedDeferredEpoch;
        var targetDeploy=fixedRun?FinalQaLinkedFixedDeployment:diagnostic?FinalQaLinkedDiagnosticDeployment:FinalQaLinkedDeferredDeployment;
        var targetDatabase=fixedRun?FinalQaLinkedFixedDatabase:diagnostic?FinalQaLinkedDiagnosticDatabase:FinalQaLinkedDeferredDatabase;
        var evidence=fixedRun?FinalQaLinkedFixedEvidence:diagnostic?FinalQaLinkedDiagnosticEvidence:FinalQaLinkedDeferredEvidence;
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",flag};
        FinalQaLinkedNeed(Env(flag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==13&&Env("GMC_COST_DOCUMENT")=="13"&&Env("GMC_COST_DEPLOYMENT")==targetDeploy&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==targetGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==targetEpoch&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==targetDatabase&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&
            SqlRuntimeAdmission.Active,"deferred_exact_fixture");
        // The shared runtime launcher checked GUID/server BEFORE its owned lease.
        object? State(string key)=>Member(page,key);
        object? Basis()=>State("_scopedEstimateFinancial");
        SqlFinancialGraphOriginal? Original()=>Basis() is {} b?Member(b,"Original") as SqlFinancialGraphOriginal:null;
        QuantitySeries? Series()=>Basis() is {} b?Member(b,"LinkedQuantities") as QuantitySeries:null;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)State(name)!).ToArray();
        FinalQaLinkedNative Read((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? own=null,bool witness=false)=>
            ReadFinalQaLinkedNative(connection,nonce,own,witness,targetEpoch);
        bool Exact(FinalQaLinkedNative native,SqlLinkedFinancialGraph.Snapshot expected,int journal)=>
            native.Journal==journal&&native.Applied==journal&&native.Unique==journal&&
            native.Original.Identity.ProtocolEpoch==targetEpoch&&SqlLinkedFinancialGraph.Same(native.Original.Graph,expected);
        bool Confirmed((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,Guid session)=>
            !step.Result.AlreadyRecorded&&SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result);
        void WaitFor(Func<bool> done,string name)
        {
            var clock=Stopwatch.StartNew();
            Program.PumpUntil(()=>Unsafe()||Idle()&&done()||clock.Elapsed>=TimeSpan.FromSeconds(35),name);
        }
        Program.PumpUntil(()=>Idle()||Unsafe(),"deferred exact opening");
        var mounted=State("_estimate") as EstimateDocument;
        var original=Original();var series=Series();
        var identity=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        var session=State("_scopedSession") is Guid sid?sid:Guid.Empty;
        var native=Read(witness:true);
        FinalQaLinkedNeed(Idle()&&!Unsafe()&&History("_scopedUndo").Length==0&&Exact(native,native.Original.Graph,0)&&
            mounted is {ContractId:13,MoneyFromStages:true,Locked:false}&&Equals(State("_visibleEstimateMode"),"estimate")&&
            original is not null&&series is not null&&identity is not null&&floor is not null&&session!=Guid.Empty&&
            ReferenceEquals(State("_scopedIdentityCursor"),floor)&&floor.IsSameCompletedCheckpoint(native.Cursor)&&
            identity.Owner==original.Identity&&original.Identity==native.Original.Identity&&identity.Nonce==nonce&&
            SqlLinkedFinancialGraph.Same(original.Graph,native.Original.Graph),"deferred_exact_mounted_opening");

        var grid=(DataGrid)page.FindName("EstimateGrid");
        EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==id);
        var colA=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        var colB=grid.Columns.Single(c=>c.SortMemberPath=="price"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        var a=Row(FinalQaLinkedA);var b=Row(FinalQaLinkedB);
        var av=original!.Graph.Cells[new(SqlWriteEntity.Position,FinalQaLinkedA,"qty")];
        var bv=original.Graph.Cells[new(SqlWriteEntity.Position,FinalQaLinkedB,"price")];
        FinalQaLinkedNeed(av.Value is double aq&&bv.Value is double bp&&double.IsFinite(aq)&&double.IsFinite(bp)&&
            Money.FromDouble(aq)==a.Source.Qty&&Money.FromDouble(bp)==b.Source.Price&&
            series!.HasRestCopy(a.Id)&&series.CanReserve(identity!,original,mounted!,floor!,a.Source),"deferred_exact_literals");
        var textA=(a.Source.Qty+1m).ToString(CultureInfo.InvariantCulture);
        var textB=(b.Source.Price+1m).ToString(CultureInfo.InvariantCulture);
        // Full graph candidate only. B has no fast independent price proof.
        var offer=SqlFinancialGraphCommand.DeferredFullGraphCell.Capture(original,mounted!,b.Source,a.Id);
        FinalQaLinkedNeed(offer is not null&&offer.Reserve(textB) is not null&&
            offer.Reserve(b.Source.Price.ToString(CultureInfo.InvariantCulture)) is null&&
            SqlFinancialGraphCommand.DeferredFullGraphCell.Capture(original,mounted!,a.Source,a.Id) is null&&
            SqlFinancialGraphCommand.DeferredFullGraphCell.Capture(original with {Identity=original.Identity with {Locked=true}},mounted!,b.Source,a.Id) is null&&
            SqlFinancialGraphCommand.DeferredFullGraphCell.Capture(original with {Identity=original.Identity with {ContractId=original.Identity.ContractId+1}},mounted!,b.Source,a.Id) is null,
            "deferred_native_offer_and_noop_same_root_signed_foreign_controls");
        var bOpening=SqlFinancialGraphCommand.CreateCells(original,"price",new Dictionary<long,string>{{b.Id,textB}},Guid.NewGuid(),session);
        FinalQaLinkedNeed(bOpening.PositionIds.ToHashSet().SetEquals([FinalQaLinkedB,native.CopyB!.Value])&&
            bOpening.Intent.Changes.All(c=>c.Target.Id==FinalQaLinkedB||c.Target.Id==native.CopyB)&&
            !bOpening.IsAddressedLinkedSale,"deferred_opening_B_exact_root_copy_selection");

        Directory.CreateDirectory(evidence);
        using(var consumed=new FileStream(Path.Combine(evidence,targetGuid.ToString("N")+".consumed"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {using var writer=new StreamWriter(consumed,leaveOpen:true);writer.WriteLine($"session={session:D} rootA={a.Id} rootB={b.Id}");writer.Flush();consumed.Flush(true);}
        Window.GetWindow(page)?.Activate();

        bool enteredA=false,attemptedA=false,held=false,enteredB=false,attemptedB=false,bPreview=false,preAck=false;
        bool peerBlocked=false,postHandoff=false,oldPreviewObserved=false;
        SqlConnection? peerConnection=null;
        SqlTransaction? peerHold=null;
        void ObserveOldPreview(object? sender,System.ComponentModel.PropertyChangedEventArgs e)
        {
            if(e.PropertyName==nameof(EditableEstimateRow.PreviewPriceText)&&attemptedB&&grid.Items.Contains(b)&&
                b.PreviewPriceText==EstimateVisualPolicy.Money(b.Source.Price))oldPreviewObserved=true;
        }
        b.PropertyChanged+=ObserveOldPreview;
        var first=new Sample(new Slot(1,"qty",a.Id,true)){Input=textA};
        var second=new Sample(new Slot(2,"price",b.Id,true)){Input=textB};
        try
        {
            using var lockConnection=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var hold=lockConnection.BeginTransaction(IsolationLevel.ReadCommitted);
            try
            {
                using(var lockRoot=new SqlCommand("SELECT qty FROM dbo.positions WITH(UPDLOCK,HOLDLOCK,FORCESEEK) WHERE id=@a",lockConnection,hold){CommandTimeout=5})
                {
                    lockRoot.Parameters.Add("@a",SqlDbType.BigInt).Value=a.Id;
                    FinalQaLinkedNeed(av.MatchesNative(lockRoot.ExecuteScalar()),"deferred_A_exact_physical_hold");
                }
                attemptedA=Gesture(grid,a,colA,first,()=>{},enterStarting:()=>enteredA=true);
                if(enteredA&&attemptedA)
                {
                    // Actual next click/first digit/remainder/Enter before A ACK.
                    attemptedB=Gesture(grid,b,colB,second,()=>{},enterStarting:()=>enteredB=true);
                    bPreview=attemptedB&&b.PreviewPriceText==EstimateVisualPolicy.Money(b.Source.Price+1m)&&
                        b.DisplayAmount==Money.Amount(b.Source.Qty,b.Source.Price+1m)&&b.Source.Price==Money.FromDouble((double)bv.Value!);
                    var still=Read();
                    preAck=enteredB&&attemptedB&&bPreview&&Exact(still,native.Original.Graph,0)&&
                        still.Cursor.IsSameCompletedCheckpoint(native.Cursor)&&History("_scopedUndo").Length==0&&
                        State("_scopedCellBurst") is {} burst&&Member(burst,"DeferredFinancial") is not null;
                    Console.WriteLine($"FINALQA_DEFERRED_HELD A_enter_ms={first.EnterMs:F2} B_ready={second.Ready} B_enter_ms={second.EnterMs:F2} B_entered={enteredB} B_accepted={attemptedB} B_row_exact={bPreview} preack_exact={preAck} journal={still.Journal}");
                    var clock=Stopwatch.StartNew();
                    Program.PumpUntil(()=>
                    {
                        using var poll=new SqlCommand("SELECT COUNT_BIG(*) FROM sys.dm_exec_requests WHERE database_id=DB_ID() AND blocking_session_id=@@SPID",lockConnection,hold){CommandTimeout=2};
                        held=(long)poll.ExecuteScalar()!>0;
                        return held||Unsafe()||clock.Elapsed>=TimeSpan.FromSeconds(10);
                    },"deferred observe native A lock");
                    if(preAck&&held)
                    {
                        // Hold B separately to observe the new owner after A's
                        // real ACK, not merely the original optimistic label.
                        peerConnection=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                        peerHold=peerConnection.BeginTransaction(IsolationLevel.ReadCommitted);
                        using var lockB=new SqlCommand("SELECT price FROM dbo.positions WITH(UPDLOCK,HOLDLOCK,FORCESEEK) WHERE id=@b",peerConnection,peerHold){CommandTimeout=5};
                        lockB.Parameters.Add("@b",SqlDbType.BigInt).Value=b.Id;
                        FinalQaLinkedNeed(bv.MatchesNative(lockB.ExecuteScalar()),"deferred_B_exact_physical_hold");
                    }
                }
            }
            finally{hold.Rollback();}
            if(peerHold is not null&&peerConnection is not null)
            {
                var clock=Stopwatch.StartNew();
                Program.PumpUntil(()=>
                {
                    using var poll=new SqlCommand("SELECT COUNT_BIG(*) FROM sys.dm_exec_requests WHERE database_id=DB_ID() AND blocking_session_id=@@SPID",peerConnection,peerHold){CommandTimeout=2};
                    peerBlocked=(long)poll.ExecuteScalar()!>0;
                    return peerBlocked||Unsafe()||clock.Elapsed>=TimeSpan.FromSeconds(15);
                },"deferred watch actual B native handoff");
                if(peerBlocked&&!Unsafe())
                {
                    var current=Row(FinalQaLinkedB);
                    var currentHistory=History("_scopedUndo");
                    if(currentHistory is [var aOwn]&&Confirmed(aOwn,session))
                    {
                        var intermediate=Read(aOwn);
                        var expected=native.Original.Graph.ProjectCells(aOwn.Result.Receipt!.Changes.Where(c=>!c.Before.Equals(c.After))
                            .Select(c=>new SqlWriteChange(c.Target,c.Before,c.After)).ToArray());
                        postHandoff=intermediate.Durable&&Exact(intermediate,expected,1)&&
                            current.PreviewPriceText==EstimateVisualPolicy.Money(Money.FromDouble((double)bv.Value!)+1m)&&
                            current.DisplayAmount==Money.Amount(current.Source.Qty,Money.FromDouble((double)bv.Value!)+1m);
                        Console.WriteLine($"FINALQA_DEFERRED_HANDOFF blocked_B={peerBlocked} B_row_exact={postHandoff} journal={intermediate.Journal} old_value_notification={oldPreviewObserved}");
                    }
                }
            }
        }
        catch(Exception ex){Console.WriteLine("FINALQA_DEFERRED_HOLD_ERROR "+ex.GetType().Name+" no_replay=true");}
        finally
        {
            try{peerHold?.Rollback();}finally{peerHold?.Dispose();peerConnection?.Dispose();b.PropertyChanged-=ObserveOldPreview;}
            Console.WriteLine($"FINALQA_DEFERRED_POSTHANDOFF observed={peerBlocked} row_exact={postHandoff} old_value_notification={oldPreviewObserved}");
        }
        if(enteredA)WaitFor(()=>History("_scopedUndo").Length>=(enteredB&&attemptedB?2:1),"deferred settle actual accepted inputs");
        var history=History("_scopedUndo");
        bool ownA=enteredA&&attemptedA&&held&&Idle()&&!Unsafe()&&history.Length>=1&&
            history[0].Command.Adapter is SqlEstimateIdentityCommand cmd&&Confirmed(history[0],session)&&
            series!.OwnReceipt(cmd,history[0].Result.Receipt!,session,identity!) is {} change&&change.Target.Id==a.Id;
        if(!ownA){Console.WriteLine("FINALQA_DEFERRED_TERMINAL A_unknown_or_refused no_more_writes=true");return 1;}
        var appliedA=history[0];
        var expectedA=native.Original.Graph.ProjectCells(appliedA.Result.Receipt!.Changes.Where(c=>!c.Before.Equals(c.After))
            .Select(c=>new SqlWriteChange(c.Target,c.Before,c.After)).ToArray());
        var aRecord=Read(appliedA);
        if(!preAck||history.Length!=2||!aRecord.Durable)
        {
            Console.WriteLine($"FINALQA_DEFERRED_TERMINAL B_not_settled_or_no_preack entered={enteredB} accepted={attemptedB} visible={bPreview} history={history.Length} journal={aRecord.Journal} no_more_writes=true");
            if(diagnostic||fixedRun)
            {
                PrintGuardState(page,State,"Estimate","deferred_terminal",2);
                var ledger=State("_cellRecovery") as CellEditRecoveryLedger;
                var failures=ledger?.Snapshot()??[];
                foreach(var failure in failures)
                    Console.WriteLine($"FINALQA_DEFERRED_RECOVERY unknown={failure.UnknownCommit} field={failure.Edit.Field} positions={failure.Edit.PositionIds.Count} error={failure.Error}");
                // This is a consumed disposable fixture, not the user's editor.
                // Preserve the actual error in the log, then explicitly close
                // only the known unsubmitted test B report. A remains applied;
                // do not hide an unknown outcome or alter any native operation.
                bool exactUnsentB=Idle()&&!Unsafe()&&history.Length==1&&aRecord.Durable&&Exact(aRecord,expectedA,1)&&
                    failures is [var lost]&&!lost.UnknownCommit&&lost.Edit.Field=="price"&&
                    lost.Edit.PositionIds.SequenceEqual([FinalQaLinkedB])&&lost.Edit.Input==textB;
                if(exactUnsentB)
                {
                    ledger!.Acknowledge(failures);
                    Console.WriteLine("FINALQA_DEFERRED_RECOVERY known_unsent_B_captured_and_test_report_closed=true");
                }
            }
            return 1;
        }
        var appliedB=history[1];
        bool knownB=enteredB&&attemptedB&&Idle()&&!Unsafe()&&
            appliedB.Command.Adapter is SqlFinancialGraphCommand graph&&Confirmed(appliedB,session)&&!graph.IsAddressedLinkedSale&&
            SqlLinkedFinancialGraph.Same(graph.Original.Graph,expectedA)&&graph.Original.Identity==original.Identity&&
            graph.Intent.Changes.SequenceEqual(bOpening.Intent.Changes)&&graph.PositionIds.ToHashSet().SetEquals(bOpening.PositionIds);
        if(!knownB){Console.WriteLine("FINALQA_DEFERRED_TERMINAL B_wrong_native_predecessor no_more_writes=true");return 1;}
        var fullB=(SqlFinancialGraphCommand)appliedB.Command.Adapter;
        var aDelta=series!.OwnReceipt((SqlEstimateIdentityCommand)appliedA.Command.Adapter,appliedA.Result.Receipt!,session,identity!)!;
        var bToken=offer!.Reserve(textB)!;
        var oldB=new SqlWriteTarget(SqlWriteEntity.Position,b.Id,"price");
        var stale=fullB.Original with {Graph=fullB.Original.Graph.ProjectCell(new(oldB,bv,SqlWriteValue.From((double)bv.Value!+2d)))};
        FinalQaLinkedNeed(!bToken.MatchesRebase(stale,mounted!,b.Source,aDelta)&&
            !bToken.MatchesRebase(original,mounted!,b.Source,aDelta),"deferred_stale_B_and_unadvanced_A_refused");
        var plannedB=SqlFinancialGraphCommand.CreateCells(fullB.Original,"price",new Dictionary<long,string>{{b.Id,textB}},Guid.NewGuid(),session);
        var afterB=Read(appliedB);
        bool exactB=Exact(afterB,plannedB.ExpectedGraph,2)&&afterB.Durable&&fullB.MatchesReadback(afterB.Original)&&
            fullB.Intent.Changes.SequenceEqual(plannedB.Intent.Changes)&&SqlLinkedFinancialGraph.Same(fullB.ExpectedGraph,plannedB.ExpectedGraph)&&
            aRecord.Journal==2&&aRecord.Applied==2&&aRecord.Unique==2&&
            appliedB.Command.Intent.OperationId!=appliedA.Command.Intent.OperationId;
        Console.WriteLine($"FINALQA_DEFERRED_ACK A_own={aRecord.Durable} B_own={afterB.Durable} exact_A_then_B={exactB} journal={afterB.Journal} no_B_retry=true");
        if(!exactB){Console.WriteLine("FINALQA_DEFERRED_TERMINAL B_no_exact_receipt no_inverse_no_replay=true");return 1;}

        bool UndoExact(int remaining,int journal,SqlLinkedFinancialGraph.Snapshot expected,out FinalQaLinkedNative? read)
        {
            read=null;
            if(Unsafe()||!Idle()||page.FindName("UndoButton") is not Button {IsEnabled:true} undo)return false;
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>History("_scopedUndo").Length==remaining&&History("_scopedRedo").Length==2-remaining,"deferred own reverse "+journal);
            var redo=History("_scopedRedo");
            if(Unsafe()||!Idle()||History("_scopedUndo").Length!=remaining||redo.Length!=2-remaining||!Confirmed(redo[^1],session))return false;
            read=Read(redo[^1]);
            return read.Durable&&Exact(read,expected,journal);
        }
        bool undoB=UndoExact(1,3,expectedA,out var reverseB);
        Console.WriteLine($"FINALQA_DEFERRED_UNDO_B exact={undoB} journal={reverseB?.Journal}");
        if(!undoB){Console.WriteLine("FINALQA_DEFERRED_TERMINAL B_inverse_unverified no_A_inverse_no_replay=true");return 1;}
        bool undoA=UndoExact(0,4,native.Original.Graph,out var reverseA);
        bool continuity=postHandoff&&!oldPreviewObserved;
        Console.WriteLine($"FINALQA_DEFERRED_TERMINAL deferred_mixed={undoA} full_graph_restored={undoA} own_B_inverse={undoB} own_A_inverse={undoA} journal={reverseA?.Journal} mixed_acceptance={undoA} row_only_preack={bPreview} row_overlay_continuity={continuity} full_canonical_preack_not_claimed=true no_replay=true");
        return undoA&&(!fixedRun||continuity)?0:1;
    }
}
