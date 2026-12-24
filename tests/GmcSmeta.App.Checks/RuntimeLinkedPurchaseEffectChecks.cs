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
            var session=Guid.NewGuid();
            foreach(var position in positions)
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
            }
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
