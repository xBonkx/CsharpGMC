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
using CopyWitness=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedRestCopyWitness;
using PriceSeries=GmcSmeta.Core.Db.SqlFinancialGraphCommand.LinkedLiteralPriceSeries;

namespace GmcSmeta.App.Checks;

// The first rejected adjacent pair from strict final QA on the same supplied
// seed, but an independent exact database. B is NEVER committed by this
// diagnostic. No production admission call, native executor, or draft bypass.
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaLinkedFlag="GMC_INPUT_FINALQA_LINKED_MIXED";
    private const string FinalQaLinkedDatabase="GmcSmetaPilot_Test_Dot_FinalQA_Context_20261227B";
    private static readonly Guid FinalQaLinkedGuid=new("01facb18-96e3-41bf-a4d7-2c51dd4d94ca");
    private static readonly Guid FinalQaLinkedEpoch=new("53177178-4b87-4ed9-8992-206e5c3a4cb7");
    private const string FinalQaLinkedDeployment="72e58563cdb84e299661abe80d810d41";
    private const string FinalQaLinkedEvidence=@"C:\Users\user\GMC_S01_Dot_20261225\finalqa-context-linked-mixed-B";
    private const long FinalQaLinkedA=4486,FinalQaLinkedB=4485;
    private static void FinalQaLinkedNeed(bool valid,string phase)
    {
        if(!valid)throw new InvalidOperationException("Final QA linked mixed diagnostic refused: "+phase+"; no replay");
    }
    private sealed record FinalQaLinkedNative(SqlFinancialGraphOriginal Original,SqlWriteFeedCursor Cursor,
        long Journal,long Applied,int Unique,long? CopyA,long? CopyB,bool Durable);

    private static FinalQaLinkedNative ReadFinalQaLinkedNative(string connection,string nonce,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? own=null,bool witness=false,Guid? expectedEpoch=null)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default,sealLinkedRead:true);
        var original=SqlFinancialGraphOriginal.Capture(conn,tx,13,nonce,estimateCells:true,sealLinkedRead:true);
        FinalQaLinkedNeed(checkpoint.Cursor.ProtocolEpoch==(expectedEpoch??FinalQaLinkedEpoch)&&!checkpoint.Cursor.IsPartial&&
            original.Identity is {ContractId:13,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
            original.Identity.ProtocolEpoch==(expectedEpoch??FinalQaLinkedEpoch)&&original.Graph.HasOtherContract,"native_owner");
        long? Copy(long id)
        {
            var links=original.Graph.Cells.Where(x=>x.Key.Entity==SqlWriteEntity.Position&&x.Key.Field=="stage_src"&&x.Value.MatchesNative(id)).Select(x=>x.Key.Id).ToArray();
            FinalQaLinkedNeed(links.Length==1,"native_single_copy_"+id);
            return links[0];
        }
        var copyA=Copy(FinalQaLinkedA);var copyB=Copy(FinalQaLinkedB);
        FinalQaLinkedNeed(copyA!=copyB&&copyA!=FinalQaLinkedB&&copyB!=FinalQaLinkedA,"disjoint_physical_copy_ids");
        if(witness)
        {
            var a=CopyWitness.Capture(conn,tx,original,checkpoint,[FinalQaLinkedA],default);
            var b=CopyWitness.Capture(conn,tx,original,checkpoint,[FinalQaLinkedB],default);
            Console.WriteLine($"FINALQA_LINKED_NATIVE rootA={FinalQaLinkedA} copyA={copyA} rootB={FinalQaLinkedB} copyB={copyB} graph_cells={original.Graph.Cells.Count} witnessA={a is {Length:1}} witnessB={b is {Length:1}}");
            FinalQaLinkedNeed(a is {Length:1}&&a[0].Copy==copyA&&a[0].RestStage==17,"A_exact_global_copy_witness");
            // B may be individually editable only through the full graph. A
            // missing B quantity witness is evidence, not proof of no copy.
            if(b is {Length:1})FinalQaLinkedNeed(b[0].Copy==copyB,"B_exact_global_copy_witness");
        }
        long journal,applied;int unique;
        using(var q=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id) FROM dbo.gmc_write_operations",conn,tx))
        using(var r=q.ExecuteReader())
        {FinalQaLinkedNeed(r.Read(),"journal_read");journal=r.GetInt64(0);applied=r.GetInt64(1);unique=r.GetInt32(2);}
        bool durable=false;
        if(own is {} step)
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
            durable=recorded.State==SqlWriteJournalState.Recorded&&recorded.Receipt is {} ownReceipt&&
                ownReceipt.Changes.SequenceEqual(step.Result.Receipt!.Changes);
            if(step.Result.Receipt?.GeneratedIdentity is {} artifact)
                durable&=SqlWriteGeneratedIds.ReadPayload(conn,tx,step.Command.Intent,artifact.Length,default) is {} actual&&actual.AsSpan().SequenceEqual(artifact);
        }
        tx.Commit();return new(original,checkpoint.Cursor,journal,applied,unique,copyA,copyB,durable);
    }

    private static int RunFinalQaLinkedMixed(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",FinalQaLinkedFlag};
        FinalQaLinkedNeed(Env(FinalQaLinkedFlag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==13&&Env("GMC_COST_DOCUMENT")=="13"&&Env("GMC_COST_DEPLOYMENT")==FinalQaLinkedDeployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==FinalQaLinkedGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==FinalQaLinkedEpoch&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==FinalQaLinkedDatabase&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"exact_fixture");
        // RuntimeInputBurstChecks already verified the exact local database GUID
        // before opening the owned runtime lease. Do not construct an installer
        // capability after launch; the read-only owned Snapshot below rechecks
        // the pinned runtime epoch, native owner and exact current graph.
        FinalQaLinkedNeed(SqlRuntimeAdmission.Active,"owned_launch_required");
        object? State(string key)=>Member(page,key);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)State(name)!).ToArray();
        Program.PumpUntil(()=>Idle()||Unsafe(),"final QA mixed native opening");
        var mounted=State("_estimate") as EstimateDocument;
        var basis=State("_scopedEstimateFinancial");
        var original=basis is null?null:Member(basis,"Original") as SqlFinancialGraphOriginal;
        var series=basis is null?null:Member(basis,"LinkedQuantities") as QuantitySeries;
        var priceSeries=basis is null?null:Member(basis,"LinkedPriceSeries") as PriceSeries;
        var identity=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        var session=State("_scopedSession") is Guid sid?sid:Guid.Empty;
        var native=ReadFinalQaLinkedNative(connection,nonce,witness:true);
        FinalQaLinkedNeed(Idle()&&!Unsafe()&&History("_scopedUndo").Length==0&&native.Journal==0&&native.Applied==0&&
            mounted is {ContractId:13,MoneyFromStages:true,Locked:false}&&Equals(State("_visibleEstimateMode"),"estimate")&&
            original is not null&&series is not null&&identity is not null&&floor is not null&&session!=Guid.Empty&&
            ReferenceEquals(State("_scopedIdentityCursor"),floor)&&floor.IsSameCompletedCheckpoint(native.Cursor)&&
            identity.Owner==original.Identity&&original.Identity==native.Original.Identity&&identity.Nonce==nonce&&
            SqlLinkedFinancialGraph.Same(original.Graph,native.Original.Graph),"exact_mounted_native_opening");
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var colA=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        var colB=grid.Columns.Single(c=>c.SortMemberPath=="price"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        var a=grid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==FinalQaLinkedA);
        var b=grid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==FinalQaLinkedB);
        var av=original!.Graph.Cells[new(SqlWriteEntity.Position,FinalQaLinkedA,"qty")];
        var bv=original.Graph.Cells[new(SqlWriteEntity.Position,FinalQaLinkedB,"price")];
        FinalQaLinkedNeed(av.Value is double aq&&bv.Value is double bp&&double.IsFinite(aq)&&double.IsFinite(bp)&&
            Money.FromDouble(aq)==a.Source.Qty&&Money.FromDouble(bp)==b.Source.Price&&
            series!.HasRestCopy(a.Id)&&series.CanReserve(identity!,original,mounted!,floor!,a.Source),"exact_independent_physical_operands");
        var textA=(a.Source.Qty+1m).ToString(CultureInfo.InvariantCulture);
        var textB=(b.Source.Price+1m).ToString(CultureInfo.InvariantCulture);
        var cmdA=series!.Prepare(identity!,original,mounted!,floor!,a.Source,textA,Guid.NewGuid(),session);
        bool linkedPriceProof=priceSeries?.TryLiteral(original,mounted!,b.Source,textB,out _)==true;
        SqlWritePreparedCommand? preparedB=null;
        try
        {
            var candidate=linkedPriceProof?priceSeries!.Prepare(original,mounted!,b.Source,textB,Guid.NewGuid(),session):
                SqlFinancialGraphCommand.CreateCells(original,"price",new Dictionary<long,string>{{b.Id,textB}},Guid.NewGuid(),session);
            preparedB=SqlWriteExecutor.Prepare(candidate.Intent,candidate);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or ArgumentException or InvalidDataException or OverflowException)
        {Console.WriteLine("FINALQA_LINKED_B_PREPARE_REFUSED "+ex.GetType().Name);}
        var preparedA=SqlWriteExecutor.Prepare(cmdA.Intent,cmdA);
        if(preparedB is {} pb)
        {
            var overlaps=preparedA.DomainScope.Requests.Join(pb.DomainScope.Requests,x=>x.Key,y=>y.Key,(x,y)=>(x,y))
                .Where(x=>x.x.Mode==SqlWriteLockMode.Exclusive||x.y.Mode==SqlWriteLockMode.Exclusive).Select(x=>x.x.Key.Resource).ToArray();
            Console.WriteLine($"FINALQA_LINKED_SCOPES linked_price_proof={linkedPriceProof} A_domain={preparedA.DomainScope.Requests.Count} B_domain={pb.DomainScope.Requests.Count} domain_conflict={preparedA.DomainScope.ConflictsWith(pb.DomainScope)} execution_conflict={preparedA.ExecutionScope.ConflictsWith(pb.ExecutionScope)} exact_overlap_count={overlaps.Length} keys={string.Join('|',overlaps.Take(12))}");
            Console.WriteLine($"FINALQA_LINKED_INTENT A_changes={string.Join('|',cmdA.Intent.Changes.Select(c=>c.Target))} B_changes={string.Join('|',pb.Intent.Changes.Select(c=>c.Target))} shared_changed_targets={cmdA.Intent.Changes.Select(c=>c.Target).Intersect(pb.Intent.Changes.Select(c=>c.Target)).Count()} prepared_only=true");
        }
        else Console.WriteLine($"FINALQA_LINKED_SCOPES linked_price_proof={linkedPriceProof} B_prepared=false");

        // Persist before touching any cell; this exact fixture is never reused.
        Directory.CreateDirectory(FinalQaLinkedEvidence);
        using(var consumed=new FileStream(Path.Combine(FinalQaLinkedEvidence,FinalQaLinkedGuid.ToString("N")+".consumed"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {using var writer=new StreamWriter(consumed,leaveOpen:true);writer.WriteLine($"session={session:D} rootA={a.Id} rootB={b.Id}");writer.Flush();consumed.Flush(true);}
        Window.GetWindow(page)?.Activate();

        (bool Opened,bool Refused,bool Canceled,bool Clean,double Ms) Peer(string phase)
        {
            var current=grid.Items.OfType<EditableEstimateRow>().Single(r=>PhysicalId(r)==FinalQaLinkedB);
            var clock=Stopwatch.StartNew();
            var cell=ScopedEnterHarness.VisibleCell(grid,current,colB);
            if(cell is null){grid.ScrollIntoView(current,colB);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,current,colB);}
            FinalQaLinkedNeed(cell is not null,"B_visible_"+phase);
            DataGridBeginningEditEventArgs? begun=null;int commits=0;bool opened=false,refused=false,clean=false,selected=false;
            void Begin(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,current)&&ReferenceEquals(e.Column,colB))begun=e;}
            void End(object? _,DataGridCellEditEndingEventArgs e){if(ReferenceEquals(e.Row.Item,current)&&e.EditAction==DataGridEditAction.Commit)commits++;}
            grid.BeginningEdit+=Begin;grid.CellEditEnding+=End;
            double ms=0;
            try
            {
                GridEditingChecks.Click(cell!,1);
                selected=ReferenceEquals(grid.CurrentCell.Item,current)&&ReferenceEquals(grid.CurrentCell.Column,colB)&&
                    cell!.IsKeyboardFocusWithin&&!cell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null;
                var typed=GridEditingChecks.TypeAtCell(cell!,textB[..1]);
                var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                opened=selected&&typed.Handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text==textB[..1];
                refused=selected&&begun is {Cancel:true}&&editor is null&&!cell!.IsEditing;
                ms=clock.Elapsed.TotalMilliseconds;
            }
            finally
            {
                if(ReferenceEquals(grid.CurrentCell.Item,current)&&(cell!.IsEditing||GridEditInteraction.HasPendingEdit(grid)))
                {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                clean=!cell!.IsEditing&&commits==0&&!GridEditInteraction.HasPendingEdit(grid);
                grid.BeginningEdit-=Begin;grid.CellEditEnding-=End;
            }
            Console.WriteLine($"FINALQA_LINKED_B phase={phase} selected={selected} begin={begun is not null} canceled={begun?.Cancel} opened={opened} refused={refused} B_commit_events={commits} clean={clean} ms={ms:F2} linked_qty_burst={State("_scopedCellBurst") is {} burst&&Member(burst,"LinkedQuantities") is not null}");
            return(opened,refused,begun?.Cancel==true,clean,ms);
        }
        var idleB=Peer("idle");
        var beforeA=ReadFinalQaLinkedNative(connection,nonce);
        FinalQaLinkedNeed(idleB.Opened&&idleB.Clean&&Idle()&&!Unsafe()&&beforeA.Journal==0&&
            SqlLinkedFinancialGraph.Same(native.Original.Graph,beforeA.Original.Graph),"B_real_idle_offer_without_write");
        var first=new Sample(new Slot(1,"qty",a.Id,true)){Input=textA};
        bool attempted=false,entered=false,heldExact=false,blocked=false;
        (bool Opened,bool Refused,bool Canceled,bool Clean,double Ms) heldB=default;
        try
        {
            using var lockConnection=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var hold=lockConnection.BeginTransaction(IsolationLevel.ReadCommitted);
            try
            {
                using(var lockRoot=new SqlCommand("SELECT qty FROM dbo.positions WITH(UPDLOCK,HOLDLOCK,FORCESEEK) WHERE id=@a",lockConnection,hold){CommandTimeout=5})
                {
                    lockRoot.Parameters.Add("@a",SqlDbType.BigInt).Value=a.Id;
                    FinalQaLinkedNeed(av.MatchesNative(lockRoot.ExecuteScalar()),"A_exact_physical_hold");
                }
                attempted=Gesture(grid,a,colA,first,()=>{},enterStarting:()=>entered=true);
                if(entered&&attempted)
                {
                    // Immediate actual next gesture, before pumping to observe SQL.
                    heldB=Peer("A_held");
                    PrintGuardState(page,State,"Estimate","after_held_mixed_symbol",2);
                    var held=ReadFinalQaLinkedNative(connection,nonce);
                    heldExact=heldB.Clean&&held.Journal==0&&History("_scopedUndo").Length==0&&held.Cursor.IsSameCompletedCheckpoint(native.Cursor)&&
                        SqlLinkedFinancialGraph.Same(native.Original.Graph,held.Original.Graph)&&State("_scopedCellBurst") is {} burst&&
                        ReferenceEquals(Member(burst,"LinkedQuantities"),series);
                    var wait=Stopwatch.StartNew();
                    Program.PumpUntil(()=>
                    {
                        using var poll=new SqlCommand("SELECT COUNT_BIG(*) FROM sys.dm_exec_requests WHERE database_id=DB_ID() AND blocking_session_id=@@SPID",lockConnection,hold){CommandTimeout=2};
                        blocked=(long)poll.ExecuteScalar()!>0;
                        return blocked||Unsafe()||wait.Elapsed>=TimeSpan.FromSeconds(10);
                    },"observe native A lock without replay");
                }
            }
            finally{hold.Rollback();}
        }
        catch(Exception ex){Console.WriteLine("FINALQA_LINKED_HOLD_ERROR "+ex.GetType().Name+" no_replay=true");}
        Console.WriteLine($"FINALQA_LINKED_A entered={entered} immediate={attempted} ms={first.EnterMs:F2} held_exact={heldExact} native_block_observed={blocked}");
        var settle=Stopwatch.StartNew();
        if(entered)Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length>0||settle.Elapsed>=TimeSpan.FromSeconds(30),"settle only submitted A");
        var history=History("_scopedUndo");
        bool confirmed=Idle()&&!Unsafe()&&history is [var own]&&own.Command.Adapter is SqlEstimateIdentityCommand cmd&&
            !own.Result.AlreadyRecorded&&SqlWriteReceipt.IsConfirmed(session,own.Command.Intent,own.Result)&&
            series!.OwnReceipt(cmd,own.Result.Receipt!,session,identity!) is {} change&&change.Target.Id==a.Id;
        if(!confirmed){Console.WriteLine("FINALQA_LINKED_TERMINAL known_A=false no_inverse_no_replay=true");return 1;}
        var applied=history[0];
        var expected=native.Original.Graph.ProjectCells(applied.Result.Receipt!.Changes
            .Where(c=>!c.Before.Equals(c.After)).Select(c=>new SqlWriteChange(c.Target,c.Before,c.After)).ToArray());
        var after=ReadFinalQaLinkedNative(connection,nonce,applied);
        bool exact=after is {Journal:1,Applied:1,Unique:1,Durable:true}&&SqlLinkedFinancialGraph.Same(expected,after.Original.Graph);
        Console.WriteLine($"FINALQA_LINKED_ACK exact={exact} journal={after.Journal} receipt={after.Durable} settle_ms={settle.Elapsed.TotalMilliseconds:F2}");
        if(!exact||page.FindName("UndoButton") is not Button {IsEnabled:true} undo)
        {Console.WriteLine("FINALQA_LINKED_TERMINAL A_readback_or_undo_unavailable no_inverse_no_replay=true");return 1;}
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==1,"actual A own toolbar undo");
        var restored=ReadFinalQaLinkedNative(connection,nonce);
        bool restore=!Unsafe()&&Idle()&&restored is {Journal:2,Applied:2,Unique:2}&&SqlLinkedFinancialGraph.Same(native.Original.Graph,restored.Original.Graph);
        bool reproduced=entered&&attempted&&heldExact&&blocked&&idleB.Opened&&heldB.Refused&&heldB.Canceled&&heldB.Clean&&exact&&restore;
        Console.WriteLine($"FINALQA_LINKED_TERMINAL diagnostic_reproduced={reproduced} B_held_opened={heldB.Opened} B_held_refused={heldB.Refused} A_exact_own_undo={restore} journal={restored.Journal} mixed_acceptance=false no_replay=true");
        return reproduced?0:1;
    }
}
