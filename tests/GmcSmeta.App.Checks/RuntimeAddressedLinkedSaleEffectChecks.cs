using System.Data;
using System.Diagnostics;
using System.Globalization;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A real differential on the explicitly GUID-pinned disposable linked KP.
// The only mutations are the two production financial routes and their own
// confirmed inverse. A refused/unknown write is never replayed.
internal static class RuntimeAddressedLinkedSaleEffectChecks
{
    internal static int Run()
    {
        try
        {
            string Env(string n)=>Environment.GetEnvironmentVariable(n)??throw new InvalidOperationException("Missing "+n);
            if(Env("GMC_INPUT_DISPOSABLE_COPY")!="YES")throw new InvalidOperationException("Explicit disposable test copy required");
            var cs=Env("GMC_SMETA_SQL_CONNECTION");
            var builder=new SqlConnectionStringBuilder(cs);
            if(!builder.InitialCatalog.StartsWith("GmcSmetaPilot_TxMeasure_",StringComparison.Ordinal) &&
                !builder.InitialCatalog.StartsWith("GmcSmetaPilot_Test_",StringComparison.Ordinal))
                throw new InvalidOperationException("Use a disposable local measurement database");
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")));
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            var deployment=Env("GMC_COST_DEPLOYMENT");var epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
            var document=int.Parse(Env("GMC_COST_DOCUMENT"),CultureInfo.InvariantCulture);
            if(document!=13)throw new InvalidOperationException("This reviewed test is only on disposable linked KP 13");
            var positions=Env("GMC_LINKED_SALE_EFFECT_POSITIONS").Split(',').Select(s=>long.Parse(s,CultureInfo.InvariantCulture)).ToArray();
            if(positions.Length is <2 or >4 || positions.Any(id=>id<=0) || positions.Distinct().Count()!=positions.Length)
                throw new InvalidOperationException("Choose 2-4 exact distinct zero-copy test positions");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
            if(!lease.Documents.Any(d=>d.Id==document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest))
                throw new InvalidOperationException("Exact ordinary full KP required");

            (SqlFinancialGraphOriginal Graph,SqlFinancialGraphCommand.AddressedLinkedSale.Indexes? Indexes) Read(bool withIndexes)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                var graph=SqlFinancialGraphOriginal.Capture(conn,tx,document,lease.Nonce,estimateCells:true);
                if(graph.Identity.ProtocolEpoch!=epoch || graph.Identity.ContractId!=document ||
                    graph.Identity.CompanyId is not >0 || graph.Identity.Locked || !graph.Graph.HasOtherContract)
                    throw new InvalidOperationException("Unexpected unlocked linked company KP graph");
                var indexes=withIndexes?SqlFinancialGraphCommand.AddressedLinkedSale.Indexes.Capture(conn,tx):null;
                if(withIndexes && indexes is null)throw new InvalidOperationException("Missing exact native leading seek indexes; no alternate DML");
                tx.Commit();
                return (graph,indexes);
            }
            SqlFinancialGraphOriginal Native()=>Read(false).Graph;
            SqlWriteTarget Price(long id)=>new(SqlWriteEntity.Position,id,"price");
            string Input(SqlFinancialGraphOriginal basis,long id,decimal delta)
            {
                if(!SqlFinancialGraphCommand.SupportsCell(basis,id,"price") ||
                    !basis.Graph.Cells.TryGetValue(Price(id),out var old) || old.Value is not (null or double))
                    throw new InvalidOperationException($"Position {id} has no admitted native sale price");
                decimal value=old.Value is double d?Convert.ToDecimal(d):0m;
                decimal desired=value+delta;
                if(desired>NumberText.MaxNumber)desired=value-delta;
                if(desired<0m || desired==value)throw new InvalidOperationException($"Position {id}: cannot choose exact changed literal");
                return desired.ToString("0.############################",CultureInfo.InvariantCulture);
            }

            SqlFinancialGraphCommand Narrow(SqlFinancialGraphOriginal original,SqlFinancialGraphCommand.AddressedLinkedSale.Indexes? indexes,
                long id,string input,Guid session)
            {
                var command=SqlFinancialGraphCommand.CreateAddressedLinkedSaleOrFull(original,indexes,id,input,Guid.NewGuid(),session);
                var mapTarget=new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas");
                var beforeMap=original.Graph.Cells[mapTarget];
                var nextMap=SqlServerDatabase.PrepareScopedPurchasePrice(original.Graph.Cells[Price(id)],beforeMap,input,"price").Formulas;
                if(!command.IsAddressedLinkedSale ||
                    command.Intent.Changes.Count!=2 ||
                    command.Intent.Changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Position || c.Target.Id!=id ||
                        c.Target.Field is not ("price" or "formulas")) ||
                    !command.Intent.Changes.Any(c=>c.Target==Price(id) && !c.Expected.Equals(c.Desired)) ||
                    !command.Intent.Changes.Any(c=>c.Target==mapTarget && c.Expected.Equals(beforeMap) && c.Desired.Equals(nextMap)))
                    throw new InvalidOperationException($"Position {id}: linked sale outside zero-copy proof; no alternate DML");
                return command;
            }

            (SqlFinancialGraphCommand Full,SqlFinancialGraphCommand Narrow,SqlWritePreparedCommand FullPrepared,
                SqlWritePreparedCommand NarrowPrepared,double FullMs,double NarrowMs) Pair(
                SqlFinancialGraphOriginal graph,SqlFinancialGraphCommand.AddressedLinkedSale.Indexes? indexes,
                long id,string input,Guid session)
            {
                var sw=Stopwatch.StartNew();
                var full=SqlFinancialGraphCommand.CreateCells(graph,"price",new Dictionary<long,string>{{id,input}},Guid.NewGuid(),session);
                var fp=SqlWriteExecutor.Prepare(full.Intent,full);
                var fullMs=sw.Elapsed.TotalMilliseconds;sw.Restart();
                var narrow=Narrow(graph,indexes,id,input,session);
                var np=SqlWriteExecutor.Prepare(narrow.Intent,narrow);
                var narrowMs=sw.Elapsed.TotalMilliseconds;
                var fc=full.PrepareScope(full.Intent).Requests.Count;
                var nc=narrow.PrepareScope(narrow.Intent).Requests.Count;
                if(nc>512 || (long)nc*4>=fc || !full.Intent.Changes.SequenceEqual(narrow.Intent.Changes) ||
                    !SqlLinkedFinancialGraph.Same(full.ExpectedGraph,narrow.ExpectedGraph))
                    throw new InvalidOperationException($"Position {id}: scope {fc}->{nc} or canonical receipt effects diverged");
                return (full,narrow,fp,np,fullMs,narrowMs);
            }

            SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand command,SqlWriteExecutionResult result,Guid session,string operation)
            {
                if(result.State==SqlWriteExecutionState.Unconfirmed)
                {
                    // Recovery uses the same durable operation fingerprint only.
                    // Never ExecutePrepared again after an uncertain result.
                    result=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,command.Intent);
                    Console.WriteLine($"RECONCILE {operation}: {result.State}, no replay");
                }
                if(!SqlWriteReceipt.IsConfirmed(session,command.Intent,result))
                    throw new InvalidOperationException($"{operation}: {result.State}/{result.ErrorType}/{result.SqlErrorNumber}; no replay or inverse");
                return result;
            }

            void Same(SqlLinkedFinancialGraph.Snapshot expected,string step)
            {
                var actual=Native();
                if(!SqlLinkedFinancialGraph.Same(expected,actual.Graph))
                    throw new InvalidOperationException(step+": actual complete native graph differs from oracle");
            }

            var session=Guid.NewGuid();
            // Fail on any unproven candidate before even the first oracle write.
            var preflight=Read(true);
            foreach(long id in positions)
            {
                var p=Pair(preflight.Graph,preflight.Indexes,id,Input(preflight.Graph,id,1.25m),session);
                Console.WriteLine($"PREFLIGHT position={id} native_graph_cells={preflight.Graph.Graph.Cells.Count} scope={p.Full.PrepareScope(p.Full.Intent).Requests.Count}->{p.Narrow.PrepareScope(p.Narrow.Intent).Requests.Count}");
            }

            foreach(long id in positions)
            {
                var initial=Read(true);
                string input=Input(initial.Graph,id,1.25m);
                var pair=Pair(initial.Graph,initial.Indexes,id,input,session);
                var sw=Stopwatch.StartNew();
                var fullResult=Confirm(pair.Full,SqlWriteExecutor.ExecutePrepared(cs,pair.FullPrepared),session,"oracle forward");
                var fullMs=sw.Elapsed.TotalMilliseconds;
                Same(pair.Full.ExpectedGraph,$"Oracle forward {id}");
                var fullUndo=pair.Full.CreateInverse(session,fullResult,Guid.NewGuid());
                var fullUndoPrepared=SqlWriteExecutor.Prepare(fullUndo.Intent,fullUndo);
                sw.Restart();
                _=Confirm(fullUndo,SqlWriteExecutor.ExecutePrepared(cs,fullUndoPrepared),session,"oracle inverse");
                var fullUndoMs=sw.Elapsed.TotalMilliseconds;
                Same(initial.Graph.Graph,$"Oracle inverse {id}");

                // Capture actual restored root and index witness, not a synthetic
                // baseline advanced without a native read.
                var restored=Read(true);
                if(!SqlLinkedFinancialGraph.Same(initial.Graph.Graph,restored.Graph.Graph))
                    throw new InvalidOperationException("Oracle changed the initial graph before addressed sale");
                var narrowPreparedAt=Stopwatch.StartNew();
                var narrow=Narrow(restored.Graph,restored.Indexes,id,input,session);
                var prepared=SqlWriteExecutor.Prepare(narrow.Intent,narrow);
                var narrowPrepareMs=narrowPreparedAt.Elapsed.TotalMilliseconds;
                if(!pair.Full.Intent.Changes.SequenceEqual(narrow.Intent.Changes) ||
                    !SqlLinkedFinancialGraph.Same(pair.Full.ExpectedGraph,narrow.ExpectedGraph))
                    throw new InvalidOperationException("Restored addressed proof differs from full canonical operation");
                sw.Restart();
                var result=Confirm(narrow,SqlWriteExecutor.ExecutePrepared(cs,prepared),session,"addressed forward");
                var narrowMs=sw.Elapsed.TotalMilliseconds;
                Same(pair.Full.ExpectedGraph,$"Addressed forward {id}");
                var inverse=narrow.CreateInverse(session,result,Guid.NewGuid());
                if(!inverse.IsAddressedLinkedSale)throw new InvalidOperationException("Addressed own inverse lost its proof");
                var inversePrepared=SqlWriteExecutor.Prepare(inverse.Intent,inverse);
                sw.Restart();
                _=Confirm(inverse,SqlWriteExecutor.ExecutePrepared(cs,inversePrepared),session,"addressed inverse");
                var inverseMs=sw.Elapsed.TotalMilliseconds;
                Same(initial.Graph.Graph,$"Addressed inverse {id}");
                Console.WriteLine($"PASS differential position={id} scope={pair.Full.PrepareScope(pair.Full.Intent).Requests.Count}->{narrow.PrepareScope(narrow.Intent).Requests.Count} prepare_ms={pair.FullMs:F1}/{narrowPrepareMs:F1} forward_ms={fullMs:F1}/{narrowMs:F1} undo_ms={fullUndoMs:F1}/{inverseMs:F1}");
            }

            var baseline=Read(true);
            var sessionA=Guid.NewGuid();var sessionB=Guid.NewGuid();
            long aId=positions[0],bId=positions[1];
            var a=Narrow(baseline.Graph,baseline.Indexes,aId,Input(baseline.Graph,aId,1.25m),sessionA);
            var b=Narrow(baseline.Graph,baseline.Indexes,bId,Input(baseline.Graph,bId,2.25m),sessionB);
            var stale=Narrow(baseline.Graph,baseline.Indexes,aId,Input(baseline.Graph,aId,3.25m),sessionB);
            if(a.PrepareScope(a.Intent).ConflictsWith(b.PrepareScope(b.Intent)))
                throw new InvalidOperationException("Independent roots have conflicting logical scope");
            var preparedA=SqlWriteExecutor.Prepare(a.Intent,a);var preparedB=SqlWriteExecutor.Prepare(b.Intent,b);
            using var ready=new CountdownEvent(2);using var go=new ManualResetEventSlim(false);int abort=0;
            Task<(SqlWriteExecutionResult Result,double Ms)> Dispatch(SqlWritePreparedCommand prepared)=>Task.Run(()=>
            {
                ready.Signal();
                if(!go.Wait(TimeSpan.FromSeconds(30)) || Volatile.Read(ref abort)!=0)
                    throw new TimeoutException("Concurrent test start fence did not open");
                var watch=Stopwatch.StartNew();
                return (SqlWriteExecutor.ExecutePrepared(cs,prepared),watch.Elapsed.TotalMilliseconds);
            });
            var at=Dispatch(preparedA);var bt=Dispatch(preparedB);
            if(!ready.Wait(TimeSpan.FromSeconds(30)))
            { Interlocked.Exchange(ref abort,1);go.Set();Task.WaitAll(at,bt);throw new TimeoutException("Concurrent test clients did not arrive"); }
            var concurrent=Stopwatch.StartNew();go.Set();Task.WaitAll(at,bt);var concurrentMs=concurrent.Elapsed.TotalMilliseconds;
            var ra=Confirm(a,at.Result.Result,sessionA,"concurrent A");
            var rb=Confirm(b,bt.Result.Result,sessionB,"concurrent B");
            var combined=SqlLinkedFinancialGraph.ProjectPlanned(baseline.Graph.Graph,
                a.Intent.Changes.Concat(b.Intent.Changes).ToArray(),true,true,new HashSet<long>{aId,bId});
            Same(combined,"Two concurrent distinct roots");
            Console.WriteLine($"PASS two concurrent native sessions scope={a.PrepareScope(a.Intent).Requests.Count}/{b.PrepareScope(b.Intent).Requests.Count} ms={at.Result.Ms:F1}/{bt.Result.Ms:F1} total_ms={concurrentMs:F1}");

            var conflict=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(stale.Intent,stale));
            if(conflict.State==SqlWriteExecutionState.Unconfirmed)conflict=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,stale.Intent);
            if(!SqlWriteReceipt.IsConfirmedNonApplication(sessionB,stale.Intent,conflict,journalOnly:false))
                throw new InvalidOperationException($"Stale overlap not definitively refused: {conflict.State}; no replay");
            Same(combined,"Rejected stale overlap");
            bool RefusesInverse(Guid owner,SqlWriteExecutionResult result)
            {
                try{_=a.CreateInverse(owner,result,Guid.NewGuid());return false;}
                catch(InvalidOperationException){return true;}
            }
            if(!RefusesInverse(sessionB,ra))throw new InvalidOperationException("Foreign session acquired Undo");

            // Simulate a lost ACK on a genuinely committed operation. The
            // caller must query the durable journal, not execute its DML again.
            if(!RefusesInverse(sessionA,new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed)))
                throw new InvalidOperationException("An unconfirmed result acquired Undo");
            var recovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,a.Intent);
            if(!SqlWriteReceipt.IsConfirmed(sessionA,a.Intent,recovered) ||
                !recovered.Receipt!.Changes.SequenceEqual(ra.Receipt!.Changes))
                throw new InvalidOperationException("Lost ACK did not reconcile to exact committed receipt; no replay");
            var ownA=a.CreateInverse(sessionA,recovered,Guid.NewGuid());
            _=Confirm(ownA,SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(ownA.Intent,ownA)),sessionA,"own inverse A");
            Same(b.ExpectedGraph,"Undo A preserves independent B");
            var ownB=b.CreateInverse(sessionB,rb,Guid.NewGuid());
            _=Confirm(ownB,SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(ownB.Intent,ownB)),sessionB,"own inverse B");
            Same(baseline.Graph.Graph,"Both own inverses restore exact graph");

            // Unknown but NOT committed: reconcile the never-submitted exact
            // intent to a terminal fence. Do not dispatch it after the fence.
            var missing=Narrow(baseline.Graph,baseline.Indexes,aId,Input(baseline.Graph,aId,4.25m),sessionA);
            var fence=SqlWriteExecutor.ReconcileOwnedSchema32(cs,lease.Nonce,missing.Intent);
            if(fence.State!=SqlWriteExecutionState.ConfirmedFenced ||
                !SqlWriteReceipt.IsConfirmedNonApplication(sessionA,missing.Intent,fence,journalOnly:true))
                throw new InvalidOperationException($"Missing unknown operation not fenced: {fence.State}; no replay");
            Same(baseline.Graph.Graph,"Missing unknown operation fenced without DML");
            Console.WriteLine("PASS stale overlap denied, foreign Undo denied, unknown ACK recovered without replay, independent peer preserved, missing operation fenced");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
