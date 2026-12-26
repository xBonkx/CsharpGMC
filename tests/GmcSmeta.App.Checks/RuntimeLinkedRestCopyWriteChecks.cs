using System.Data;
using System.Diagnostics;
using System.IO;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Series=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedQuantitySeries;
using Witness=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedRestCopyWitness;

namespace GmcSmeta.App.Checks;

// One reviewed disposable copy, two exact separate native operations and
// their own inverses. No WPF admission, direct DML, retry or synthetic receipt.
internal static class RuntimeLinkedRestCopyWriteChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_LinkedRestWriteProofNight_20261227";
    private static readonly Guid DatabaseGuid=new("063243a8-fcab-4dd0-8042-dec16c9f7faa");
    private const string Deployment="93c57fd964b64242b665e03ee1208516";
    private static readonly Guid Epoch=new("53968242-6e83-4dcf-bc00-26c57c04a8e8");
    private const int Document=13;
    private const long A=4496,AC=7852,B=4489,BC=7849;
    private const string Evidence=@"C:\Users\user\GMC_S01_Dot_20261225\smr062-night\linked-rest-write-proof-stage";
    private static void Need(bool condition,string phase)
    {
        if(!condition)throw new InvalidOperationException("Linked mutable-copy writer proof refused: "+phase);
    }
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static long Journal(SqlConnection conn,SqlTransaction tx,bool applied=false)
    {
        using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations"+(applied?" WHERE outcome=1":""),conn,tx);
        return (long)cmd.ExecuteScalar()!;
    }
    private sealed record Captured(SqlFinancialGraphOriginal Basis,SqlEstimateIdentityOriginal Identity,EstimateDocument Document,
        SqlWriteFeedCursor Floor,Series Proof,Witness AWitness,EstimateRow A,EstimateRow B);
    private static Captured Read(SqlConnection conn,SqlTransaction tx,string nonce)
    {
        Need(Journal(conn,tx)==0,"pristine_journal");
        var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default,sealLinkedRead:true);
        var saleRead=new EstimateReader.OrdinarySalesRead(tx);
        var identityRead=new SqlEstimateIdentityOriginal.DisplayRead(tx,Document,nonce,checkpoint.Cursor);
        var (document,metadata)=EstimateReader.ReadSqlDocumentAsync(conn,Document,default,tx,includeDiscount:true,
            captureNativeSectionOrders:true,withMetadata:true,saleRead:saleRead,identityRead:identityRead).GetAwaiter().GetResult();
        Need(metadata is {Kind:"kp",StageRest:false,IsKpArchived:false,Locked:false},"actual_display_owner");
        var basis=SqlFinancialGraphOriginal.Capture(conn,tx,Document,nonce,estimateCells:true,sealLinkedRead:true);
        var displayed=identityRead.Complete(conn,tx,document,metadata!,basis.Identity,checkpoint.Cursor,default);
        var identity=displayed??SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,basis.Identity,default,estimateCells:true);
        Need(basis.Identity.CompanyId==2&&basis.Identity.ProtocolEpoch==Epoch&&checkpoint.Cursor.ProtocolEpoch==Epoch&&basis.IsLinkedReadIn(tx),"actual_canonical_basis");
        var proof=Witness.Capture(conn,tx,basis,checkpoint,[A,B],default);
        Need(proof is {Length:2}&&proof[0].Copy==AC&&proof[1].Copy==BC&&proof.All(p=>p.RestStage==17&&p.FixedStage==14),"exact_global_pairs");
        Need(basis.Graph.Cells.ContainsKey(P(6361,"qty"))&&Witness.Capture(conn,tx,basis,checkpoint,[6361],default) is null,"protected_or_nonrest_control");
        var series=Series.CaptureRestCopies(conn,tx,identity,basis,document,checkpoint,proof!,default);
        var a=document.PositionsInOrder.Single(r=>r.Id==A);var b=document.PositionsInOrder.Single(r=>r.Id==B);
        Console.WriteLine($"LINKED_COPY_WRITE_PREFLIGHT roots={proof?.Length} typed={series is not null} A_native={a.NativeReadValues is not null} B_native={b.NativeReadValues is not null} A_purchase_proof={basis.AddressedPurchases?.ContainsKey(A)} B_purchase_proof={basis.AddressedPurchases?.ContainsKey(B)} money_from_stages={document.MoneyFromStages} mode={document.SmrMode}");
        Need(series is not null&&series.HasRestCopies&&a.Qty==1m&&b.Qty==2m&&a.SystemId==591&&b.SystemId==590&&
            basis.Graph.Cells[P(AC,"qty")].Equals(V(1d))&&basis.Graph.Cells[P(BC,"qty")].Equals(V(2d)),"exact_native_and_displayed_quantity_series");
        Console.WriteLine($"LINKED_COPY_WRITE_CAPTURE owner={Document} epoch={Epoch:D} checkpoint={checkpoint.Cursor.Version} graph={basis.Graph.Cells.Count} rows={document.Positions} identity_from_display={displayed is not null} protected_refused=true");
        return new(basis,identity,document,checkpoint.Cursor,series!,proof![0],a,b);
    }
    private static void Consume(Guid sessionA,Guid sessionB,params SqlEstimateIdentityCommand[] commands)
    {
        var path=Path.Combine(Evidence,$"{DatabaseGuid:N}-{Epoch:N}-13-copy-write.consumed");
        using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var data=System.Text.Encoding.UTF8.GetBytes($"sessionA={sessionA:D} sessionB={sessionB:D}\n"+
            string.Join("\n",commands.Select(c=>$"op={c.Intent.OperationId:D} session={c.Intent.ClientSessionId:D} fingerprint={c.Intent.RequestFingerprint}")));
        file.Write(data);file.Flush(flushToDisk:true);
    }
    private static SqlWriteReceipt Durable(SqlConnection conn,SqlTransaction tx,SqlEstimateIdentityCommand command,SqlWriteExecutionResult result)
    {
        using var q=new SqlCommand("""
            SELECT client_session_id,request_hash,receipt_version,outcome,DATALENGTH(receipt) AS receipt_length,
                CASE WHEN DATALENGTH(receipt) BETWEEN 1 AND @max THEN receipt END AS receipt_payload,
                DATALENGTH(notification) AS notification_length,
                CASE WHEN DATALENGTH(notification) BETWEEN 1 AND @max THEN HASHBYTES('SHA2_256',notification) END AS notification_hash
            FROM dbo.gmc_write_operations WHERE operation_id=@op;
            """,conn,tx);
        q.Parameters.Add("@max",SqlDbType.Int).Value=SqlWriteReceiptCodec.MaxPayloadBytes;
        q.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=command.Intent.OperationId;
        SqlWriteJournalResult recorded;
        using(var reader=q.ExecuteReader(CommandBehavior.SequentialAccess))
        {
            recorded=SqlWriteReceiptStore.ReadLookup(reader,command.Intent);
            Need(!reader.NextResult()&&recorded.State==SqlWriteJournalState.Recorded&&recorded.Receipt is {} own&&
                SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId,command.Intent,new(SqlWriteExecutionState.ConfirmedApplied,own))&&
                own.Changes.SequenceEqual(result.Receipt!.Changes),"durable_receipt_payload_exact");
        }
        // ReceiptCodec deliberately excludes the separately protected generated
        // identity artifact. Read it by the same immutable op/session/hash and
        // exact length, using the existing native artifact decoder.
        var ackArtifact=result.Receipt!.GeneratedIdentity;
        Need(ackArtifact?.Length==SqlWriteGeneratedIds.PayloadBytes(1)+2*sizeof(long),"ack_catalog_artifact_exact_size");
        var artifact=SqlWriteGeneratedIds.ReadPayload(conn,tx,command.Intent,ackArtifact!.Length,default);
        Need(artifact is not null&&artifact.AsSpan().SequenceEqual(ackArtifact),"durable_catalog_artifact_bytes_exact");
        var catalog=command.DecodeProof(artifact!,new(command.Intent));
        Need(command.MatchesCompanyQuantityArtifact(result.Receipt,catalog)&&catalog.Count==1,"durable_catalog_artifact_rows_exact");
        Console.WriteLine($"LINKED_COPY_WRITE_DURABLE op={command.Intent.OperationId:D} catalog_artifact_bytes={artifact!.Length} root={catalog.Keys.Single()} own_payload_exact=true immutable_artifact_exact=true");
        return recorded.Receipt!;
    }
    internal static int Run()
    {
        try
        {
            string Env(string n)=>Environment.GetEnvironmentVariable(n)??throw new InvalidOperationException("Missing "+n);
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==DatabaseGuid&&
                Env("GMC_COST_DEPLOYMENT")==Deployment&&Guid.Parse(Env("GMC_COST_EPOCH"))==Epoch&&Env("GMC_COST_DOCUMENT")=="13","exact_fixture");
            string cs=Env("GMC_SMETA_SQL_CONNECTION");Need(new SqlConnectionStringBuilder(cs).InitialCatalog==Database,"catalog");
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,Database,DatabaseGuid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==Document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest),"owner");
            Captured baseline;
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot)){baseline=Read(conn,tx,lease.Nonce);tx.Commit();}
            var sessionA=Guid.NewGuid();var sessionB=Guid.NewGuid();
            SqlEstimateIdentityCommand Prepare(EstimateRow row,string input,Guid session)=>baseline.Proof.Prepare(baseline.Identity,baseline.Basis,baseline.Document,baseline.Floor,row,input,Guid.NewGuid(),session);
            var a=Prepare(baseline.A,"2",sessionA);var b=Prepare(baseline.B,"3",sessionB);var stale=Prepare(baseline.A,"3",sessionB);
            var pa=SqlWriteExecutor.Prepare(a.Intent,a);var pb=SqlWriteExecutor.Prepare(b.Intent,b);var ps=SqlWriteExecutor.Prepare(stale.Intent,stale);
            Need(a.IsLinkedRestCopyQuantity&&b.IsLinkedRestCopyQuantity&&!pa.DomainScope.ConflictsWith(pb.DomainScope)&&pa.DomainScope.ConflictsWith(ps.DomainScope)&&
                pa.DomainScope.Requests.Concat(pb.DomainScope.Requests).All(r=>r.Mode!=SqlWriteLockMode.Exclusive||
                    !new long[]{13,14,17}.Any(id=>new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Identity}
                        .Any(role=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Contract,id,role))))&&
                a.Intent.Expectations.Any(e=>e.Target==P(AC,"qty")&&e.Expected.Equals(V(1d)))&&b.Intent.Expectations.Any(e=>e.Target==P(BC,"qty")&&e.Expected.Equals(V(2d))),"actual_typed_scopes");
            Console.WriteLine($"LINKED_COPY_WRITE_SCOPES A={pa.DomainScope.Requests.Count} B={pb.DomainScope.Requests.Count} pair_conflict=false same_root_conflict=true contract_exclusive=false");
            Consume(sessionA,sessionB,a,b,stale);
            SqlWriteExecutionResult Confirm(SqlEstimateIdentityCommand command,SqlWriteExecutionResult result,SqlEstimateIdentityOriginal display,string label)
            {
                // No unknown mutation is retried or blindly inverted.
                Console.WriteLine($"LINKED_COPY_WRITE_RESULT {label} state={result.State} error={result.ErrorType} sql={result.SqlErrorNumber}");
                Need(SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId,command.Intent,result)&&
                    command.OwnLiteralCompanyQuantity(result.Receipt!,command.Intent.ClientSessionId,display) is not null,label+" exact confirmation");
                return result;
            }
            Task<SqlWriteExecutionResult>? taskA=null,taskB=null;SqlWriteExecutionResult? resultB=null;
            var sw=Stopwatch.StartNew();double bMs=0;
            using(var holder=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var held=holder.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                try
                {
                    using(var lockRoot=new SqlCommand("SELECT qty FROM dbo.positions WITH(UPDLOCK,HOLDLOCK,FORCESEEK) WHERE id=@a",holder,held))
                    {lockRoot.Parameters.Add("@a",SqlDbType.BigInt).Value=A;Need(Equals(lockRoot.ExecuteScalar(),1d),"A_exact_held_root");}
                    Need(Witness.ReadLockedCurrent(holder,held,[baseline.AWitness],default),"A_exact_global_ranges_held");
                    using(var locks=new SqlCommand("SELECT COUNT_BIG(*) FROM sys.dm_tran_locks WHERE request_session_id=@@SPID AND resource_database_id=DB_ID() AND request_mode=N'RangeS-S' AND request_status=N'GRANT'",holder,held))
                    {
                        var ranges=(long)locks.ExecuteScalar()!;Need(ranges>0,"actual_A_shared_key_ranges");
                        Console.WriteLine($"LINKED_COPY_WRITE_A_RANGES shared_key_ranges={ranges} exact_A_root_and_copy_only=true");
                    }
                    taskA=Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,pa));
                    bool observed=false;sw.Restart();
                    while(sw.Elapsed<TimeSpan.FromSeconds(10)&&!taskA.IsCompleted)
                    {
                        using var poll=new SqlCommand("SELECT COUNT_BIG(*) FROM sys.dm_exec_requests WHERE database_id=DB_ID() AND blocking_session_id=@@SPID",holder,held){CommandTimeout=2};
                        if((long)poll.ExecuteScalar()!>0){observed=true;break;}Thread.Sleep(10);
                    }
                    Need(observed&&!taskA.IsCompleted,"actual_A_blocked_before_B");
                    taskB=Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,pb));sw.Restart();
                    Need(taskB.Wait(TimeSpan.FromSeconds(10)),"B_commit_while_A_held_timeout");bMs=sw.Elapsed.TotalMilliseconds;
                    resultB=Confirm(b,taskB.Result,baseline.Identity,"B while A held");
                    Need(!taskA.IsCompleted,"A_still_blocked_after_B_ACK");
                    Console.WriteLine($"LINKED_COPY_WRITE_HELD B_before_A_release=true B_ms={bMs:F3} A_actual_blocked=true");
                }
                finally
                {
                    // Always release the held range and obtain any started
                    // native result before ending; never launch another edit.
                    held.Rollback();
                    foreach(var task in new[]{taskA,taskB})if(task is not null)
                    {
                        try{if(task.Wait(TimeSpan.FromSeconds(90)))Console.WriteLine($"LINKED_COPY_WRITE_SETTLED state={task.Result.State} error={task.Result.ErrorType} sql={task.Result.SqlErrorNumber}");
                            else Console.Error.WriteLine("LINKED_COPY_WRITE_SETTLEMENT_UNKNOWN_NO_REPLAY");}
                        catch(Exception ex){Console.Error.WriteLine("LINKED_COPY_WRITE_SETTLEMENT_ERROR_NO_REPLAY "+ex.Message);}
                    }
                }
            }
            Need(taskA is {IsCompletedSuccessfully:true}&&resultB is not null,"both_results_known");
            var resultA=Confirm(a,taskA!.Result,baseline.Identity,"A after release");
            var refused=SqlWriteExecutor.ExecutePrepared(cs,ps);
            Console.WriteLine($"LINKED_COPY_WRITE_STALE state={refused.State} error={refused.ErrorType} sql={refused.SqlErrorNumber}");
            Need(SqlWriteReceipt.IsConfirmedNonApplication(sessionB,stale.Intent,refused,journalOnly:false),"foreign_stale_A_definitive_refusal");
            SqlEstimateIdentityOriginal afterIdentity;
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                var current=SqlFinancialGraphOriginal.Capture(conn,tx,Document,lease.Nonce,estimateCells:true);
                var expected=baseline.Basis.Graph.ProjectCells([new(P(A,"qty"),V(1d),V(2d)),new(P(B,"qty"),V(2d),V(3d))]);
                Need(SqlLinkedFinancialGraph.Same(expected,current.Graph)&&Journal(conn,tx,applied:true)==2,"only_exact_roots_changed");
                Durable(conn,tx,a,resultA);Durable(conn,tx,b,resultB!);
                afterIdentity=SqlEstimateIdentityOriginal.Capture(conn,tx,lease.Nonce,current.Identity,default,estimateCells:true);tx.Commit();
            }
            // Inverse ownership is immutable. A stale/foreign client cannot
            // create an inverse for either of these confirmed commands.
            bool wrongSessionRejected=false;
            try{_ = a.CreateInverse(sessionB,resultA,Guid.NewGuid());}catch(InvalidOperationException){wrongSessionRejected=true;}
            Need(wrongSessionRejected,"foreign_inverse_refused");
            var undoA=a.CreateInverse(sessionA,resultA,Guid.NewGuid());var undoB=b.CreateInverse(sessionB,resultB!,Guid.NewGuid());
            var ra=Confirm(undoA,SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(undoA.Intent,undoA)),afterIdentity,"A own Undo");
            var rb=Confirm(undoB,SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(undoB.Intent,undoB)),afterIdentity,"B own Undo");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                var restored=SqlFinancialGraphOriginal.Capture(conn,tx,Document,lease.Nonce,estimateCells:true);
                Need(SqlLinkedFinancialGraph.Same(baseline.Basis.Graph,restored.Graph)&&Journal(conn,tx,applied:true)==4,"full_native_restore");
                foreach(var (cmd,result) in new[]{(a,resultA),(b,resultB!),(undoA,ra),(undoB,rb)})Durable(conn,tx,cmd,result);
                Console.WriteLine($"LINKED_COPY_WRITE_RESTORE cells={restored.Graph.Cells.Count} applied_receipts=4 journal_rows={Journal(conn,tx)} exact_native_restore=true copy_unchanged=true foreign_stale_refused=true");tx.Commit();
            }
            Console.WriteLine("PASS native typed mutable-copy quantity: independent B committed before held A ACK, exact separate roots/copies and four durable own forward/Undo receipts. App admission remains disabled.");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
