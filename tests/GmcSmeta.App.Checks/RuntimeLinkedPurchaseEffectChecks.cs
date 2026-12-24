using System.Data;
using System.Diagnostics;
using System.Globalization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

/// <summary>Original financial graph oracle on a disposable actual linked KP. No alternate writer or modified guard.</summary>
internal static class RuntimeLinkedPurchaseEffectChecks
{
    internal static int Run()
    {
        try
        {
            string Env(string n)=>Environment.GetEnvironmentVariable(n)??throw new InvalidOperationException("Missing "+n);
            if(Env("GMC_INPUT_DISPOSABLE_COPY")!="YES") throw new InvalidOperationException("Explicit disposable test copy required");
            var cs=Env("GMC_SMETA_SQL_CONNECTION"); var builder=new SqlConnectionStringBuilder(cs);
            if(!builder.InitialCatalog.StartsWith("GmcSmetaPilot_TxMeasure_",StringComparison.Ordinal) &&
               !builder.InitialCatalog.StartsWith("GmcSmetaPilot_Test_",StringComparison.Ordinal)) throw new InvalidOperationException("Use a disposable local measurement database");
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,builder.InitialCatalog,Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")));
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            var deployment=Env("GMC_COST_DEPLOYMENT"); var epoch=Guid.Parse(Env("GMC_COST_EPOCH")); var document=int.Parse(Env("GMC_COST_DOCUMENT"));
            var positions=Env("GMC_PURCHASE_EFFECT_POSITIONS").Split(',').Select(long.Parse).ToArray();
            if(positions.Length is <1 or >4 || positions.Any(id=>id<=0) || positions.Distinct().Count()!=positions.Length) throw new InvalidOperationException("Choose 1–4 exact distinct test positions");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
            if(!lease.Documents.Any(d=>d.Id==document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest)) throw new InvalidOperationException("Exact ordinary KP required");
            SqlFinancialGraphOriginal Read()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                var original=SqlFinancialGraphOriginal.Capture(conn,tx,document,lease.Nonce,estimateCells:true);
                tx.Commit();return original;
            }
            (SqlFinancialGraphOriginal Graph,SqlFinancialGraphCommand.AddressedPurchase Proof) ReadAddressed(long position)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                var original=SqlFinancialGraphOriginal.Capture(conn,tx,document,lease.Nonce,estimateCells:true);
                var proof=SqlFinancialGraphCommand.AddressedPurchase.Capture(conn,tx,original,position)
                    ??throw new InvalidOperationException("Position outside reviewed addressed proof");
                tx.Commit();return (original,proof);
            }
            var session=Guid.NewGuid();
            bool peerOnly=Environment.GetEnvironmentVariable("GMC_PURCHASE_EFFECT_PEER_ONLY")=="YES";
            if(peerOnly && positions.Length<2)throw new InvalidOperationException("Peer check requires two positions");
            foreach(var position in peerOnly?Array.Empty<long>():positions)
            {
                var original=Read();
                if(original.Identity.CompanyId is not >0 || original.Identity.Locked || !SqlFinancialGraphCommand.SupportsCell(original,position,"purchase_price"))
                    throw new InvalidOperationException("Expected unlocked company KP and admitted purchase cell");
                var key=new SqlWriteTarget(SqlWriteEntity.Position,position,"purchase_price");
                var raw=original.Graph.Cells[key].Value;
                double newValue=raw is double d?d+1.25:17.25;
                var command=SqlFinancialGraphCommand.CreateCells(original,"purchase_price",new Dictionary<long,string>{{position,newValue.ToString("R",CultureInfo.InvariantCulture)}},Guid.NewGuid(),session);
                var effect=SqlLinkedFinancialGraph.Changes(original.Graph,command.ExpectedGraph);
                if(effect.Count==0 || effect.Any(c=>c.Target.Entity!=SqlWriteEntity.Position || c.Target.Id!=position || c.Target.Field is not ("purchase_price" or "formulas")))
                    throw new InvalidOperationException("Purchase affects nonlocal native fields; keep graph fallback");
                Console.WriteLine($"ORACLE position={position} native_graph_cells={original.Graph.Cells.Count} scope={command.PrepareScope(command.Intent).Requests.Count} changed={string.Join(',',effect.Select(c=>c.Target.Field))} intents={command.Intent.Changes.Count}");
                var sw=Stopwatch.StartNew();var result=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(command.Intent,command));
                if(result.State!=SqlWriteExecutionState.ConfirmedApplied) throw new InvalidOperationException($"Oracle write {result.State}; no replay or inverse of uncertain result");
                Console.WriteLine($"FORWARD position={position} ms={sw.Elapsed.TotalMilliseconds:F1}");
                var after=Read();
                if(!SqlLinkedFinancialGraph.Same(after.Graph,command.ExpectedGraph)) throw new InvalidOperationException("Actual graph postimage diverges from original projection");
                var inverse=command.CreateInverse(session,result,Guid.NewGuid());
                sw.Restart();var undone=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(inverse.Intent,inverse));
                if(undone.State!=SqlWriteExecutionState.ConfirmedApplied) throw new InvalidOperationException($"Oracle inverse {undone.State}; no replay");
                var restored=Read();
                if(!SqlLinkedFinancialGraph.Same(original.Graph,restored.Graph)) throw new InvalidOperationException("Own inverse did not restore exact native graph");
                Console.WriteLine($"PASS position={position} after exact, inverse exact; inverse_and_read_ms={sw.Elapsed.TotalMilliseconds:F1}");
                var (addressedOriginal,proof)=ReadAddressed(position);
                if(!SqlLinkedFinancialGraph.Same(original.Graph,addressedOriginal.Graph)) throw new InvalidOperationException("Oracle changed before addressed proof");
                var addressed=SqlFinancialGraphCommand.CreateAddressedPurchase(addressedOriginal,proof,newValue.ToString("R",CultureInfo.InvariantCulture),Guid.NewGuid(),session);
                var count=addressed.PrepareScope(addressed.Intent).Requests.Count;
                if(count>=100 || !SqlLinkedFinancialGraph.Same(command.ExpectedGraph,addressed.ExpectedGraph) ||
                    !command.Intent.Changes.SequenceEqual(addressed.Intent.Changes)) throw new InvalidOperationException("Addressed scope or exact intent differs from the original financial operation");
                sw.Restart();var fast=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(addressed.Intent,addressed));
                if(fast.State!=SqlWriteExecutionState.ConfirmedApplied) throw new InvalidOperationException($"Addressed write {fast.State}; no replay or inverse of uncertain result: {fast.ErrorType}");
                Console.WriteLine($"ADDRESSED position={position} scope={count} forward_ms={sw.Elapsed.TotalMilliseconds:F1}");
                if(!SqlLinkedFinancialGraph.Same(Read().Graph,command.ExpectedGraph)) throw new InvalidOperationException("Addressed native postimage differs from oracle");
                var back=addressed.CreateInverse(session,fast,Guid.NewGuid());
                sw.Restart();var backResult=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(back.Intent,back));
                if(backResult.State!=SqlWriteExecutionState.ConfirmedApplied) throw new InvalidOperationException($"Addressed inverse {backResult.State}; no replay");
                Console.WriteLine($"ADDRESSED_UNDO position={position} ms={sw.Elapsed.TotalMilliseconds:F1}");
                if(!SqlLinkedFinancialGraph.Same(Read().Graph,original.Graph)) throw new InvalidOperationException("Addressed own inverse differs from oracle");
                Console.WriteLine($"PASS addressed native effect and own inverse: {position}");
            }
            if(positions.Length>=2)
            {
                SqlFinancialGraphOriginal baseline;
                SqlFinancialGraphCommand.AddressedPurchase proofA,proofB;
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
                using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
                {
                    baseline=SqlFinancialGraphOriginal.Capture(conn,tx,document,lease.Nonce,estimateCells:true);
                    proofA=SqlFinancialGraphCommand.AddressedPurchase.Capture(conn,tx,baseline,positions[0])??throw new InvalidOperationException("Missing A proof");
                    proofB=SqlFinancialGraphCommand.AddressedPurchase.Capture(conn,tx,baseline,positions[1])??throw new InvalidOperationException("Missing B proof");
                    tx.Commit();
                }
                string Input(long id,double plus)=>(baseline.Graph.Cells[new(SqlWriteEntity.Position,id,"purchase_price")].Value is double v?v+plus:plus).ToString("R",CultureInfo.InvariantCulture);
                var sessionA=Guid.NewGuid();var sessionB=Guid.NewGuid();
                var a=SqlFinancialGraphCommand.CreateAddressedPurchase(baseline,proofA,Input(positions[0],1.25),Guid.NewGuid(),sessionA);
                var b=SqlFinancialGraphCommand.CreateAddressedPurchase(baseline,proofB,Input(positions[1],2.25),Guid.NewGuid(),sessionB);
                var stale=SqlFinancialGraphCommand.CreateAddressedPurchase(baseline,proofA,Input(positions[0],3.25),Guid.NewGuid(),sessionB);
                var preparedA=SqlWriteExecutor.Prepare(a.Intent,a);var preparedB=SqlWriteExecutor.Prepare(b.Intent,b);
                var concurrent=Stopwatch.StartNew();
                var aTask=Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,preparedA));
                var bTask=Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,preparedB));
                Task.WaitAll(aTask,bTask);var ra=aTask.Result;var rb=bTask.Result;
                if(ra.State!=SqlWriteExecutionState.ConfirmedApplied || rb.State!=SqlWriteExecutionState.ConfirmedApplied)
                    throw new InvalidOperationException($"Independent sessions did not both confirm: A={ra.State}/{ra.ErrorType}/{ra.SqlErrorNumber}, B={rb.State}/{rb.ErrorType}/{rb.SqlErrorNumber}; no replay");
                Console.WriteLine($"PASS two concurrent SQL sessions, distinct native roots, ms={concurrent.Elapsed.TotalMilliseconds:F1}");
                var combined=SqlLinkedFinancialGraph.ProjectPlanned(baseline.Graph,a.Intent.Changes.Concat(b.Intent.Changes).ToArray(),true,false);
                if(!SqlLinkedFinancialGraph.Same(Read().Graph,combined)) throw new InvalidOperationException("Concurrent writes lost a native value");
                var conflict=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(stale.Intent,stale));
                if(conflict.State!=SqlWriteExecutionState.Rejected) throw new InvalidOperationException($"Overlapping stale write was not definitively rejected: {conflict.State}; no replay");
                if(!SqlLinkedFinancialGraph.Same(Read().Graph,combined)) throw new InvalidOperationException("Rejected overlap modified the graph");
                bool foreignRefused=false;try{_=a.CreateInverse(sessionB,ra,Guid.NewGuid());}catch(InvalidOperationException){foreignRefused=true;}
                if(!foreignRefused) throw new InvalidOperationException("Foreign session acquired Undo");
                var own=a.CreateInverse(sessionA,ra,Guid.NewGuid());
                if(SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(own.Intent,own)).State!=SqlWriteExecutionState.ConfirmedApplied)
                    throw new InvalidOperationException("Own inverse A failed; do not retry");
                if(!SqlLinkedFinancialGraph.Same(Read().Graph,b.ExpectedGraph)) throw new InvalidOperationException("Own inverse rewound independent B");
                var ownB=b.CreateInverse(sessionB,rb,Guid.NewGuid());
                if(SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(ownB.Intent,ownB)).State!=SqlWriteExecutionState.ConfirmedApplied)
                    throw new InvalidOperationException("Own inverse B failed; do not retry");
                if(!SqlLinkedFinancialGraph.Same(Read().Graph,baseline.Graph)) throw new InvalidOperationException("Two own inverses did not restore baseline");
                Console.WriteLine("PASS stale overlap rejected, foreign Undo refused, independent peer remains through own Undo, both exact restored");
            }
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
