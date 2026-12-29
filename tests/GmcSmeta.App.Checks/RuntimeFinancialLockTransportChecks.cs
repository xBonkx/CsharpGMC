using System.Data;
using System.Diagnostics;
using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native lock-only comparison of the actual full linked financial owner used
// in the live RED. No command execution, no business DML, no journal entry.
internal static class RuntimeFinancialLockTransportChecks
{
    const string Database="GmcSmetaPilot_Test_Dot_LiveRapidNext_20261229B";
    const string Wire="Server=localhost;Initial Catalog="+Database+";Integrated Security=True;Encrypt=True;TrustServerCertificate=False;Connect Timeout=10";
    const string Deployment="16022a4f24de48389f25eea0a10df178";
    static readonly Guid GuidPin=Guid.Parse("95e54fe6-1728-4588-a096-e9e2ccc8bf13"),Epoch=Guid.Parse("5b98de0a-1c8f-421f-a5e1-377a3c748432");
    static void Need(bool b,string cause){if(!b)throw new InvalidOperationException(cause);}
    internal static int Run()
    {
        try
        {
            Need(Environment.MachineName=="WIN-PJILKU9M5U1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES","exact owned B required");
            var target=new SqlRuntimeInstallTarget(Wire,"WIN-PJILKU9M5U1",Database,GuidPin);
            using(var check=new SqlConnection(Wire)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(Wire,Deployment,Epoch,default).GetAwaiter().GetResult();
            var plan=SqlFeedSnapshot.RunOwnedSchema32Async(Wire,lease.Nonce,(conn,tx,ct)=>
            {
                target.RequireIdentity(conn,tx);var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                Need(!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost&&checkpoint.Cursor.ProtocolEpoch==Epoch,"complete exact checkpoint");
                var original=SqlFinancialGraphOriginal.Capture(conn,tx,13,lease.Nonce,allowNumberedMainPrice:true,estimateCells:true,token:ct);
                Need(original.Identity.CompanyId==2&&original.Graph.HasOtherContract,"exact linked financial graph");
                var command=SqlFinancialGraphCommand.CreateCells(original,"price",new Dictionary<long,string>{{4485,"98765"}},Guid.NewGuid(),Guid.NewGuid(),nullActPriceIsZero:true);
                var domain=command.PrepareScope(command.Intent);Need(domain.IsFinancialSelection&&domain.Requests.Count>1000,"full graph financial scope required");
                return domain.WithExecutorPrefix(command.Intent.OperationId);
            },default).GetAwaiter().GetResult();
            Console.WriteLine($"LOCK_BENCH exact domain_count={plan.Requests.Count-2}");
            string expected=JsonSerializer.Serialize(plan.Requests.Skip(2).Select(r=>new{r=r.Key.Resource,m=r.Mode==SqlWriteLockMode.Shared?"Shared":"Exclusive"}));
            double[] totals=new double[2];int comparisons=0;
            using var sql=new SqlConnection(Wire);sql.Open();target.RequireIdentity(sql);
            for(int repeat=0;repeat<3;repeat++)foreach(int variant in new[]{repeat%2,(repeat+1)%2})
            {
                using var tx=sql.BeginTransaction(IsolationLevel.ReadCommitted);target.RequireIdentity(sql,tx);
                using var cmd=new SqlCommand{Connection=sql,Transaction=tx,CommandTimeout=30};cmd.Parameters.Add("@timeout",SqlDbType.Int).Value=0;
                var build=Stopwatch.StartNew();cmd.CommandText="DECLARE @result int;\n"+(variant==0?SqlWriteScopeBatch.Bind(cmd,plan,2,plan.Requests.Count):SqlWriteScopeBatch.BindJson(cmd,plan,2,plan.Requests.Count));
                build.Stop();var watch=Stopwatch.StartNew();
                using(var r=cmd.ExecuteReader()){SqlWriteScopeLocks.ReadAcquisition(r,2,plan.Requests.Count-2,plan.RequestLimit);Need(!r.NextResult(),"extra lock result");}
                watch.Stop();totals[variant]+=watch.Elapsed.TotalMilliseconds;
                using(var check=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN APPLOCK_MODE(N'public',j.r,N'Transaction')=j.m THEN 1 END) FROM OPENJSON(@rows) WITH(r nvarchar(255) 'strict $.r',m nvarchar(32) 'strict $.m') AS j;",sql,tx))
                {
                    check.Parameters.Add("@rows",SqlDbType.NVarChar,-1).Value=expected;using var r=check.ExecuteReader();Need(r.Read()&&r.GetInt64(0)==plan.Requests.Count-2&&r.GetInt64(1)==r.GetInt64(0),"native lock mode or membership differs");
                    comparisons+=checked((int)r.GetInt64(1));
                }
                tx.Rollback();Console.WriteLine($"LOCK_BENCH transport={(variant==0?"xml":"json")} build_ms={build.Elapsed.TotalMilliseconds:F3} acquisition_ms={watch.Elapsed.TotalMilliseconds:F3}");
            }
            // Exact native contention and invalid-range checks against three
            // real canonical resources. No business rows are changed.
            string Mode(SqlTransaction tx,int index)
            {
                using var cmd=new SqlCommand("SELECT APPLOCK_MODE(N'public',@r,N'Transaction');",sql,tx);
                cmd.Parameters.Add("@r",SqlDbType.NVarChar,255).Value=plan.Requests[index].Key.Resource;return (string)cmd.ExecuteScalar();
            }
            using(var blocker=new SqlConnection(Wire))
            {
                blocker.Open();using var blockTx=blocker.BeginTransaction(IsolationLevel.ReadCommitted);target.RequireIdentity(blocker,blockTx);
                using(var hold=new SqlCommand("DECLARE @rc int; EXEC @rc=sys.sp_getapplock @Resource=@r,@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=0; SELECT @rc;",blocker,blockTx))
                {hold.Parameters.Add("@r",SqlDbType.NVarChar,255).Value=plan.Requests[3].Key.Resource;Need((int)hold.ExecuteScalar()>=0,"test contention lock not acquired");}
                using var tx=sql.BeginTransaction(IsolationLevel.ReadCommitted);using var cmd=new SqlCommand{Connection=sql,Transaction=tx};cmd.Parameters.Add("@timeout",SqlDbType.Int).Value=0;
                cmd.CommandText="DECLARE @result int;\n"+SqlWriteScopeBatch.BindJson(cmd,plan,2,5);
                bool refused=false;
                using(var reader=cmd.ExecuteReader())try{SqlWriteScopeLocks.ReadAcquisition(reader,2,3,plan.RequestLimit);}catch(SqlWriteScopeLockException ex){refused=ex.FailedIndex==3&&ex.ReturnCode==-1;}
                Need(refused&&Mode(tx,2)==(plan.Requests[2].Mode==SqlWriteLockMode.Shared?"Shared":"Exclusive")&&Mode(tx,4)=="NoLock","ordered failure or trailing lock differs");
                tx.Rollback();blockTx.Rollback();
            }
            using(var tx=sql.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                using var cmd=new SqlCommand{Connection=sql,Transaction=tx};cmd.Parameters.Add("@timeout",SqlDbType.Int).Value=0;
                cmd.CommandText="DECLARE @result int;\n"+SqlWriteScopeBatch.BindJson(cmd,plan,2,5);
                cmd.Parameters["@resourceBatch"].Value=JsonSerializer.Serialize(new[]{new{i=2,r=plan.Requests[2].Key.Resource,m=0}});
                bool refused=false;try{using var reader=cmd.ExecuteReader();while(reader.Read()){} while(reader.NextResult()){} }catch(SqlException ex){refused=ex.Number==51007;}
                Need(refused&&Mode(tx,2)=="NoLock","incomplete range should fail before first lock");tx.Rollback();
            }
            Console.WriteLine("LOCK_BENCH exact conflict index and malformed range guard PASS");
            using var journal=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",sql);Need((long)journal.ExecuteScalar()==4,"B journal changed");
            Console.WriteLine($"PASS LOCK_BENCH exact modes={comparisons} xml_ms={totals[0]:F3} json_ms={totals[1]:F3} J4 unchanged");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
