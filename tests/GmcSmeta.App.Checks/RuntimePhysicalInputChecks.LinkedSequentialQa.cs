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

// A deliberately SERIAL native prerequisite for the refused pair. The existing
// WPF writer must use A's actual authoritative postimage before preparing B.
// This is not a mixed burst admission test and does not add another writer.
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaLinkedSequentialFlag="GMC_INPUT_FINALQA_LINKED_SEQUENTIAL";
    private const string FinalQaLinkedSequentialDatabase="GmcSmetaPilot_Test_Dot_FinalQA_Context_20261227C";
    private static readonly Guid FinalQaLinkedSequentialGuid=new("dfb28c5e-5c7f-4f5f-94d4-5825b21ae9de");
    private static readonly Guid FinalQaLinkedSequentialEpoch=new("6cd437ba-3424-44f6-9091-e5f92b579aab");
    private const string FinalQaLinkedSequentialDeployment="620f0572aea34e2f87b89091b2118c6e";
    private const string FinalQaLinkedSequentialEvidence=@"C:\Users\user\GMC_S01_Dot_20261225\finalqa-context-linked-sequential-C";

    private static int RunFinalQaLinkedSequential(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",FinalQaLinkedSequentialFlag};
        FinalQaLinkedNeed(Env(FinalQaLinkedSequentialFlag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==13&&Env("GMC_COST_DOCUMENT")=="13"&&Env("GMC_COST_DEPLOYMENT")==FinalQaLinkedSequentialDeployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==FinalQaLinkedSequentialGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==FinalQaLinkedSequentialEpoch&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==FinalQaLinkedSequentialDatabase&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&
            SqlRuntimeAdmission.Active,"sequential_exact_fixture");
        // The shared runtime launcher checked GUID/server BEFORE its owned lease.
        object? State(string key)=>Member(page,key);
        object? Basis()=>State("_scopedEstimateFinancial");
        SqlFinancialGraphOriginal? Original()=>Basis() is {} b?Member(b,"Original") as SqlFinancialGraphOriginal:null;
        QuantitySeries? Series()=>Basis() is {} b?Member(b,"LinkedQuantities") as QuantitySeries:null;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)State(name)!).ToArray();
        FinalQaLinkedNative Read((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? own=null,bool witness=false)=>
            ReadFinalQaLinkedNative(connection,nonce,own,witness,FinalQaLinkedSequentialEpoch);
        bool Exact(FinalQaLinkedNative native,SqlLinkedFinancialGraph.Snapshot expected,int journal)=>
            native.Journal==journal&&native.Applied==journal&&native.Unique==journal&&
            native.Original.Identity.ProtocolEpoch==FinalQaLinkedSequentialEpoch&&SqlLinkedFinancialGraph.Same(native.Original.Graph,expected);
        bool Confirmed((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,Guid session)=>
            !step.Result.AlreadyRecorded&&SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result);
        void WaitFor(Func<bool> done,string name)
        {
            var clock=Stopwatch.StartNew();
            Program.PumpUntil(()=>Unsafe()||Idle()&&done()||clock.Elapsed>=TimeSpan.FromSeconds(35),name);
        }
        Program.PumpUntil(()=>Idle()||Unsafe(),"sequential exact opening");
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
            SqlLinkedFinancialGraph.Same(original.Graph,native.Original.Graph),"sequential_exact_mounted_opening");

        var grid=(DataGrid)page.FindName("EstimateGrid");
        EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==id);
        var colA=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        var colB=grid.Columns.Single(c=>c.SortMemberPath=="price"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        var a=Row(FinalQaLinkedA);var b=Row(FinalQaLinkedB);
        var av=original!.Graph.Cells[new(SqlWriteEntity.Position,FinalQaLinkedA,"qty")];
        var bv=original.Graph.Cells[new(SqlWriteEntity.Position,FinalQaLinkedB,"price")];
        FinalQaLinkedNeed(av.Value is double aq&&bv.Value is double bp&&double.IsFinite(aq)&&double.IsFinite(bp)&&
            Money.FromDouble(aq)==a.Source.Qty&&Money.FromDouble(bp)==b.Source.Price&&
            series!.HasRestCopy(a.Id)&&series.CanReserve(identity!,original,mounted!,floor!,a.Source),"sequential_exact_literals");
        var textA=(a.Source.Qty+1m).ToString(CultureInfo.InvariantCulture);
        var textB=(b.Source.Price+1m).ToString(CultureInfo.InvariantCulture);
        // Full graph candidate only. B has no fast independent price proof.
        var bOpening=SqlFinancialGraphCommand.CreateCells(original,"price",new Dictionary<long,string>{{b.Id,textB}},Guid.NewGuid(),session);
        FinalQaLinkedNeed(bOpening.PositionIds.ToHashSet().SetEquals([FinalQaLinkedB,native.CopyB!.Value])&&
            bOpening.Intent.Changes.All(c=>c.Target.Id==FinalQaLinkedB||c.Target.Id==native.CopyB)&&
            !bOpening.IsAddressedLinkedSale,"sequential_opening_B_exact_root_copy_selection");

        Directory.CreateDirectory(FinalQaLinkedSequentialEvidence);
        using(var consumed=new FileStream(Path.Combine(FinalQaLinkedSequentialEvidence,FinalQaLinkedSequentialGuid.ToString("N")+".consumed"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {using var writer=new StreamWriter(consumed,leaveOpen:true);writer.WriteLine($"session={session:D} rootA={a.Id} rootB={b.Id}");writer.Flush();consumed.Flush(true);}
        Window.GetWindow(page)?.Activate();

        bool enteredA=false,attemptedA=false,held=false;
        var first=new Sample(new Slot(1,"qty",a.Id,true)){Input=textA};
        try
        {
            using var lockConnection=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var hold=lockConnection.BeginTransaction(IsolationLevel.ReadCommitted);
            try
            {
                using(var lockRoot=new SqlCommand("SELECT qty FROM dbo.positions WITH(UPDLOCK,HOLDLOCK,FORCESEEK) WHERE id=@a",lockConnection,hold){CommandTimeout=5})
                {
                    lockRoot.Parameters.Add("@a",SqlDbType.BigInt).Value=a.Id;
                    FinalQaLinkedNeed(av.MatchesNative(lockRoot.ExecuteScalar()),"sequential_A_exact_physical_hold");
                }
                attemptedA=Gesture(grid,a,colA,first,()=>{},enterStarting:()=>enteredA=true);
                if(enteredA&&attemptedA)
                {
                    var clock=Stopwatch.StartNew();
                    Program.PumpUntil(()=>
                    {
                        using var poll=new SqlCommand("SELECT COUNT_BIG(*) FROM sys.dm_exec_requests WHERE database_id=DB_ID() AND blocking_session_id=@@SPID",lockConnection,hold){CommandTimeout=2};
                        held=(long)poll.ExecuteScalar()!>0;
                        return held||Unsafe()||clock.Elapsed>=TimeSpan.FromSeconds(10);
                    },"sequential observe native A lock");
                }
            }
            finally{hold.Rollback();}
        }
        catch(Exception ex){Console.WriteLine("FINALQA_SEQUENTIAL_HOLD_ERROR "+ex.GetType().Name+" no_replay=true");}
        if(enteredA)WaitFor(()=>History("_scopedUndo").Length>0,"sequential settle A");
        var history=History("_scopedUndo");
        bool ownA=enteredA&&attemptedA&&held&&Idle()&&!Unsafe()&&history is [var firstOwn]&&
            firstOwn.Command.Adapter is SqlEstimateIdentityCommand cmd&&Confirmed(firstOwn,session)&&
            series!.OwnReceipt(cmd,firstOwn.Result.Receipt!,session,identity!) is {} change&&change.Target.Id==a.Id;
        if(!ownA){Console.WriteLine("FINALQA_SEQUENTIAL_TERMINAL A_unknown_or_refused no_more_writes=true");return 1;}
        var appliedA=history[0];
        var expectedA=native.Original.Graph.ProjectCells(appliedA.Result.Receipt!.Changes.Where(c=>!c.Before.Equals(c.After))
            .Select(c=>new SqlWriteChange(c.Target,c.Before,c.After)).ToArray());
        var afterA=Read(appliedA);
        var publishedA=Original();var cursorA=State("_scopedCursor") as SqlWriteFeedCursor;
        var mountedA=State("_estimate") as EstimateDocument;
        var aRetained=Series();
        bool afterExact=Exact(afterA,expectedA,1)&&afterA.Durable&&publishedA is not null&&
            publishedA.Identity==original.Identity&&publishedA.FixtureNonce==nonce&&
            SqlLinkedFinancialGraph.Same(publishedA.Graph,afterA.Original.Graph)&&
            cursorA is not null&&cursorA.IsSameCompletedCheckpoint(afterA.Cursor)&&cursorA.IsCompletedContinuationOf(floor!)&&
            ReferenceEquals(State("_scopedIdentityCursor"),cursorA)&&mountedA is {ContractId:13,Locked:false,MoneyFromStages:true}&&
            aRetained is {FromOwnReadback:true}&&aRetained.HasRestCopy(a.Id);
        Console.WriteLine($"FINALQA_SEQUENTIAL_A actual={attemptedA} hold={held} enter_ms={first.EnterMs:F2} exact_readback={afterExact} durable={afterA.Durable} rest_retained={aRetained?.FromOwnReadback} journal={afterA.Journal}");
        if(!afterExact){Console.WriteLine("FINALQA_SEQUENTIAL_TERMINAL A_no_exact_ack no_B_no_replay=true");return 1;}
        // The B reservation was captured from the opening native graph. A's
        // exact postimage must preserve every physical B root/copy raw operand.
        var bTargets=afterA.Original.Graph.Cells.Keys.Where(t=>t.Entity==SqlWriteEntity.Position&&(t.Id==FinalQaLinkedB||t.Id==native.CopyB)).ToArray();
        FinalQaLinkedNeed(bTargets.Length>0&&bTargets.All(t=>native.Original.Graph.Cells.TryGetValue(t,out var old)&&old.Equals(afterA.Original.Graph.Cells[t])),
            "sequential_B_exact_old_root_copy");
        b=Row(FinalQaLinkedB);
        FinalQaLinkedNeed(b.Source.Qty==mounted!.PositionsInOrder.Single(r=>r.Id==FinalQaLinkedB).Qty&&
            b.Source.Price==Money.FromDouble((double)bv.Value!)&&b.Source.NativeReadValues?.MatchesSaleBefore("price",bv)==true,
            "sequential_B_exact_current_display");
        var plannedB=SqlFinancialGraphCommand.CreateCells(publishedA!,"price",new Dictionary<long,string>{{b.Id,textB}},Guid.NewGuid(),session);
        FinalQaLinkedNeed(plannedB.Intent.Changes.SequenceEqual(bOpening.Intent.Changes)&&plannedB.PositionIds.ToHashSet().SetEquals(bOpening.PositionIds),
            "sequential_B_same_exact_intent_after_A");
        var second=new Sample(new Slot(2,"price",b.Id,true)){Input=textB};
        bool enteredB=false;
        bool attemptedB=Gesture(grid,b,colB,second,()=>{},enterStarting:()=>enteredB=true);
        if(enteredB)WaitFor(()=>History("_scopedUndo").Length>1,"sequential settle B full graph");
        history=History("_scopedUndo");
        bool knownB=enteredB&&attemptedB&&Idle()&&!Unsafe()&&history is [var firstAgain,var bOwn]&&
            ReferenceEquals(firstAgain.Command,appliedA.Command)&&ReferenceEquals(firstAgain.Result,appliedA.Result)&&
            bOwn.Command.Adapter is SqlFinancialGraphCommand graph&&Confirmed(bOwn,session)&&!graph.IsAddressedLinkedSale&&
            ReferenceEquals(graph.Original,publishedA)&&graph.Intent.Changes.SequenceEqual(plannedB.Intent.Changes)&&
            graph.PositionIds.ToHashSet().SetEquals(plannedB.PositionIds)&&
            SqlLinkedFinancialGraph.Same(graph.ExpectedGraph,plannedB.ExpectedGraph);
        if(!knownB){Console.WriteLine($"FINALQA_SEQUENTIAL_TERMINAL B_unknown_or_refused entered={enteredB} accepted={attemptedB} history={history.Length} no_more_writes=true");return 1;}
        var appliedB=history[1];
        var afterB=Read(appliedB);
        var fullB=(SqlFinancialGraphCommand)appliedB.Command.Adapter;
        bool exactB=Exact(afterB,plannedB.ExpectedGraph,2)&&afterB.Durable&&fullB.MatchesReadback(afterB.Original)&&
            appliedB.Command.Intent.OperationId!=appliedA.Command.Intent.OperationId;
        Console.WriteLine($"FINALQA_SEQUENTIAL_B accepted={attemptedB} enter_ms={second.EnterMs:F2} own_full_graph={exactB} durable={afterB.Durable} journal={afterB.Journal} after_A_only=true");
        if(!exactB){Console.WriteLine("FINALQA_SEQUENTIAL_TERMINAL B_no_exact_receipt no_inverse_no_replay=true");return 1;}

        bool UndoExact(int remaining,int journal,SqlLinkedFinancialGraph.Snapshot expected,out FinalQaLinkedNative? read)
        {
            read=null;
            if(Unsafe()||!Idle()||page.FindName("UndoButton") is not Button {IsEnabled:true} undo)return false;
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>History("_scopedUndo").Length==remaining&&History("_scopedRedo").Length==2-remaining,"sequential own reverse "+journal);
            var redo=History("_scopedRedo");
            if(Unsafe()||!Idle()||History("_scopedUndo").Length!=remaining||redo.Length!=2-remaining||!Confirmed(redo[^1],session))return false;
            read=Read(redo[^1]);
            return read.Durable&&Exact(read,expected,journal);
        }
        bool undoB=UndoExact(1,3,expectedA,out var reverseB);
        Console.WriteLine($"FINALQA_SEQUENTIAL_UNDO_B exact={undoB} journal={reverseB?.Journal}");
        if(!undoB){Console.WriteLine("FINALQA_SEQUENTIAL_TERMINAL B_inverse_unverified no_A_inverse_no_replay=true");return 1;}
        bool undoA=UndoExact(0,4,native.Original.Graph,out var reverseA);
        Console.WriteLine($"FINALQA_SEQUENTIAL_TERMINAL native_sequential={undoA} full_graph_restored={undoA} own_B_inverse={undoB} own_A_inverse={undoA} journal={reverseA?.Journal} mixed_acceptance=false no_replay=true");
        return undoA?0:1;
    }
}
