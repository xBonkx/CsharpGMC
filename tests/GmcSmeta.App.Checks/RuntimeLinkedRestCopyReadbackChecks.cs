using System.Data;
using System.Diagnostics;
using System.IO;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Series=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedQuantitySeries;
using Witness=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedRestCopyWitness;

namespace GmcSmeta.App.Checks;

// One disposable native own-only receipt/retention chain; no live App
// admission or synthetic native data, no raw DML, no unknown replay.
internal static class RuntimeLinkedRestCopyReadbackChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_LinkedRestReadbackNight_20261227";
    private static readonly Guid DatabaseGuid=new("75d7aaa8-3d84-41f6-924f-890502bbf0e0");
    private const string Deployment="aa769b97c1484855a3fc6b7cf45bc20b";
    private static readonly Guid Epoch=new("f87507e3-7854-46f8-a458-03f21a1b39c2");
    private const int Document=13;
    private const long A=4496,AC=7852,B=4489,BC=7849;
    private const string Evidence=@"C:\Users\user\GMC_S01_Dot_20261225\smr062-night\linked-rest-readback-stage";
    private static void Need(bool condition,string phase)
    {if(!condition)throw new InvalidOperationException("Linked copied readback proof refused: "+phase);}
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static long Journal(SqlConnection conn,SqlTransaction tx,bool applied=false)
    {using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations"+(applied?" WHERE outcome=1":""),conn,tx);return (long)cmd.ExecuteScalar()!;}
    private static long Trips(SqlConnection conn)=>Convert.ToInt64(conn.RetrieveStatistics()["ServerRoundtrips"]);
    private sealed record State(SqlFinancialGraphOriginal Basis,SqlEstimateIdentityOriginal Identity,EstimateDocument Document,
        SqlWriteFeedCursor Floor,IReadOnlySet<string> Kinds,Series Series)
    {
        internal EstimateRow Row(long id)=>Document.PositionsInOrder.Single(r=>r.Id==id);
        internal SqlEstimateIdentityCommand Prepare(long id,string value,Guid session)=>Series.Prepare(Identity,Basis,Document,Floor,Row(id),value,Guid.NewGuid(),session);
    }
    private static State Open(SqlConnection conn,SqlTransaction tx,string nonce)
    {
        Need(Journal(conn,tx)==0,"pristine_journal");
        var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default,sealLinkedRead:true);
        var identityRead=new SqlEstimateIdentityOriginal.DisplayRead(tx,Document,nonce,checkpoint.Cursor);
        var (document,metadata)=EstimateReader.ReadSqlDocumentAsync(conn,Document,default,tx,includeDiscount:true,captureNativeSectionOrders:true,
            withMetadata:true,saleRead:new EstimateReader.OrdinarySalesRead(tx),identityRead:identityRead).GetAwaiter().GetResult();
        Need(metadata is {Kind:"kp",StageRest:false,IsKpArchived:false,Locked:false},"actual_display_owner");
        var basis=SqlFinancialGraphOriginal.Capture(conn,tx,Document,nonce,estimateCells:true,sealLinkedRead:true);
        var identity=identityRead.Complete(conn,tx,document,metadata!,basis.Identity,checkpoint.Cursor,default);
        Need(identity is not null&&basis.Identity.CompanyId==2&&basis.Identity.ProtocolEpoch==Epoch&&checkpoint.Cursor.ProtocolEpoch==Epoch,"actual_shared_display_identity");
        var proof=Witness.Capture(conn,tx,basis,checkpoint,[A,B],default);
        Need(proof is {Length:2}&&proof[0].Copy==AC&&proof[1].Copy==BC&&proof.All(p=>p.RestStage==17&&p.FixedStage==14),"exact_global_pairs");
        Need(Witness.Capture(conn,tx,basis,checkpoint,[6361],default) is null,"protected_control");
        var series=Series.CaptureRestCopies(conn,tx,identity!,basis,document,checkpoint,proof!,default);
        Need(series is not null&&series.HasRestCopies&&document.MoneyFromStages&&document.PositionsInOrder.Single(r=>r.Id==A).Qty==1m&&
            document.PositionsInOrder.Single(r=>r.Id==B).Qty==2m&&basis.Graph.Cells[P(AC,"qty")].Equals(V(1d))&&basis.Graph.Cells[P(BC,"qty")].Equals(V(2d)),"exact_opening_series");
        Console.WriteLine($"LINKED_COPY_READBACK_OPEN owner={Document} row_count={document.Positions} graph={basis.Graph.Cells.Count} checkpoint={checkpoint.Cursor.Version} protected_refused=true");
        return new(basis,identity!,document,checkpoint.Cursor,checkpoint.EnabledKinds,series!);
    }
    private static void Consume(Guid session,params SqlEstimateIdentityCommand[] initial)
    {
        var path=Path.Combine(Evidence,$"{DatabaseGuid:N}-{Epoch:N}-13-copy-readback.consumed");
        using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        var data=System.Text.Encoding.UTF8.GetBytes($"session={session:D}\n"+string.Join("\n",initial.Select(c=>$"op={c.Intent.OperationId:D} fingerprint={c.Intent.RequestFingerprint}")));
        file.Write(data);file.Flush(flushToDisk:true);
    }
    private static State Readback(string cs,string nonce,State state,Guid session,
        (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[] writes,string label)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);conn.StatisticsEnabled=true;
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default,probeCursor:state.Floor,probeKinds:state.Kinds,
            retainedDisplayed:state.Floor,sealLinkedRead:true);
        Need(checkpoint.Window is {} page&&page.ProvesCellWrites(state.Floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true),label+" own_complete_cursor");
        conn.ResetStatistics();
        Need(state.Series.ProjectRestCopyReadback(tx,state.Identity,state.Basis,state.Document,checkpoint,writes,Guid.NewGuid()) is null&&
            state.Series.ProjectRestCopyReadback(tx,state.Identity,state.Basis,state.Document,checkpoint with {},writes,session) is null&&
            state.Series.ProjectRestCopyReadback(tx,state.Identity,state.Basis with {},state.Document,checkpoint,writes,session) is null&&Trips(conn)==0,label+" foreign_cloned_refused_before_SQL");
        var projected=state.Series.ProjectRestCopyReadback(tx,state.Identity,state.Basis,state.Document,checkpoint,writes,session);
        Need(projected is not null&&projected.Changes.Count==writes.Length&&Trips(conn)==0,label+" exact_projected_delta");
        var currentOwner=SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,Document,default);
        Need(currentOwner==state.Identity.Owner&&SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,Document,default,renameAndOrder:true)==currentOwner,label+" exact_current_owner");
        var metadata=Workspace.ReadDocumentMetadata(conn,Document,default,tx);
        Need(metadata is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,CompanyId:>0,BaseContractId:null}&&
            metadata.Id==Document&&metadata.ObjectId==currentOwner.ObjectId&&metadata.CompanyId==currentOwner.CompanyId&&metadata.Title==state.Document.Title,label+" metadata");
        var ids=projected!.Changes.Keys.ToHashSet();var rows=new Dictionary<long,(SqlEstimateIdentityOriginal.Row Row,SqlWriteValue Sale)>();
        var doc=EstimateReader.ReadSparseSqlAsync(conn,Document,state.Document,ids,default,tx,null,identityReady:(r,sale)=>rows.Add(r.Id,(r,sale))).GetAwaiter().GetResult();
        Need(doc is {MoneyFromStages:true}&&rows.Count==ids.Count&&ids.All(id=>rows.TryGetValue(id,out var row)&&
            projected.Graph.Cells[P(id,"price")].Equals(row.Sale)),label+" actual_sparse_display_native");
        var native=state.Identity.AfterOwnCompanyQuantities(nonce,currentOwner,ids.Select(id=>(rows[id].Row,projected.Changes[id])).ToArray());
        Need(native is not null,label+" actual_native_advanced");
        conn.ResetStatistics();var watch=Stopwatch.StartNew();
        var publication=projected.Confirm(conn,tx,native!,doc!,currentOwner,default);watch.Stop();long trips=Trips(conn);
        Need(publication is {} accepted&&trips==2&&accepted.Confirmations.Count==writes.Length&&
            accepted.Confirmations.Select(x=>x.Receipt.OperationId).SequenceEqual(writes.Select(x=>x.Receipt.OperationId))&&
            accepted.Series.FromOwnReadback&&accepted.Series.HasRestCopies&&ReferenceEquals(accepted.Original.Graph,projected.Graph)&&
            !accepted.Original.Graph.HasCompleteNativeSnapshot,label+" exact_two_packet_terminal_and_retained_series");
        var next=new State(publication!.Original,native!,doc!,checkpoint.Cursor,checkpoint.EnabledKinds,publication.Series);
        Need(new[]{A,B}.All(id=>next.Series.CanReserve(next.Identity,next.Basis,next.Document,next.Floor,next.Row(id)))&&
            next.Basis.Graph.Cells[P(AC,"qty")].Equals(V(1d))&&next.Basis.Graph.Cells[P(BC,"qty")].Equals(V(2d)),label+" both_next_roots_and_copies");
        conn.ResetStatistics();Need(projected.Confirm(conn,tx,native!,doc!,currentOwner,default) is null&&Trips(conn)==0,label+" terminal_proof_one_use");
        Console.WriteLine($"LINKED_COPY_READBACK_TERMINAL label={label} roots={ids.Count} pair_rows={2*ids.Count} term_and_pair_packets=1 artifact_packets=1 roundtrips={trips} proof_ms={watch.Elapsed.TotalMilliseconds:F3} next_checkpoint={next.Floor.Version} retained=true no_native_seal=true foreign_cloned_refused_before_sql=true");
        tx.Commit();return next;
    }
    private static void Durable(SqlConnection conn,SqlTransaction tx,SqlEstimateIdentityCommand command,SqlWriteExecutionResult result)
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
        using(var reader=q.ExecuteReader(CommandBehavior.SequentialAccess))
        {
            var recorded=SqlWriteReceiptStore.ReadLookup(reader,command.Intent);
            Need(!reader.NextResult()&&recorded.State==SqlWriteJournalState.Recorded&&recorded.Receipt is {} own&&
                own.Changes.SequenceEqual(result.Receipt!.Changes),"mixed_durable_payload");
        }
        var ackArtifact=result.Receipt!.GeneratedIdentity;
        Need(ackArtifact?.Length==SqlWriteGeneratedIds.PayloadBytes(1)+2*sizeof(long),"mixed_durable_artifact_size");
        var artifact=SqlWriteGeneratedIds.ReadPayload(conn,tx,command.Intent,ackArtifact!.Length,default);
        Need(artifact is not null&&artifact.AsSpan().SequenceEqual(ackArtifact)&&
            command.MatchesCompanyQuantityArtifact(result.Receipt,command.DecodeProof(artifact!,new(command.Intent))),"mixed_durable_artifact");
    }

    internal static int Run()
    {
        try
        {
            string Env(string n)=>Environment.GetEnvironmentVariable(n)??throw new InvalidOperationException("Missing "+n);
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==DatabaseGuid&&Env("GMC_COST_DEPLOYMENT")==Deployment&&
                Guid.Parse(Env("GMC_COST_EPOCH"))==Epoch&&Env("GMC_COST_DOCUMENT")=="13","exact_fixture");
            string cs=Env("GMC_SMETA_SQL_CONNECTION");Need(new SqlConnectionStringBuilder(cs).InitialCatalog==Database,"catalog");
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,Database,DatabaseGuid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            State initial;
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot)){initial=Open(conn,tx,lease.Nonce);tx.Commit();}
            Guid session=Guid.NewGuid();var a=initial.Prepare(A,"2",session);var b=initial.Prepare(B,"3",session);
            Need(!a.PrepareScope(a.Intent).ConflictsWith(b.PrepareScope(b.Intent)),"independent_own_pair");Consume(session,a,b);
            SqlWriteExecutionResult Execute(SqlEstimateIdentityCommand command,string label)
            {
                var result=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(command.Intent,command));
                Console.WriteLine($"LINKED_COPY_READBACK_WRITE label={label} op={command.Intent.OperationId:D} state={result.State} error={result.ErrorType} sql={result.SqlErrorNumber}");
                Need(SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId,command.Intent,result),label+" confirmed_no_replay");return result;
            }
            var ra=Execute(a,"A");var rb=Execute(b,"B");
            var state=Readback(cs,lease.Nonce,initial,session,[(a,ra.Receipt!),(b,rb.Receipt!)],"A+B");
            Need(state.Row(A).Qty==2m&&state.Row(B).Qty==3m,"own_two_visible_values");
            var nextIndependent=state.Prepare(A,"4",session);Need(nextIndependent.IsLinkedRestCopyQuantity&&nextIndependent.Intent.Changes.Any(c=>c.Target==P(A,"qty")&&c.Expected.Equals(V(2d))),"retained_next_command");
            State History(State current,SqlEstimateIdentityCommand prior,SqlWriteExecutionResult priorAck,string label,out SqlEstimateIdentityCommand inverse,out SqlWriteExecutionResult ack)
            {
                inverse=prior.CreateInverse(session,priorAck,Guid.NewGuid());ack=Execute(inverse,label);
                return Readback(cs,lease.Nonce,current,session,[(inverse,ack.Receipt!)],label);
            }
            state=History(state,a,ra,"A Undo",out var undoA,out var undoAckA);Need(state.Row(A).Qty==1m&&state.Row(B).Qty==3m,"A inverse_does_not_change_B");
            state=History(state,b,rb,"B Undo",out _,out _);Need(state.Row(A).Qty==1m&&state.Row(B).Qty==2m,"B inverse");
            state=History(state,undoA,undoAckA,"A Redo",out var redo,out var redoAck);Need(state.Row(A).Qty==2m&&state.Row(B).Qty==2m,"retained_redo");
            state=History(state,redo,redoAck,"A restore",out _,out _);
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                var native=SqlFinancialGraphOriginal.Capture(conn,tx,Document,lease.Nonce,estimateCells:true);
                Need(SqlLinkedFinancialGraph.Same(initial.Basis.Graph,native.Graph)&&SqlLinkedFinancialGraph.Same(state.Basis.Graph,native.Graph)&&
                    state.Row(A).Qty==1m&&state.Row(B).Qty==2m&&Journal(conn,tx,applied:true)==6&&Journal(conn,tx)==6,"full_native_restore_six_receipts");
                Console.WriteLine($"LINKED_COPY_READBACK_RESTORE graph_cells={native.Graph.Cells.Count} journal=6 applied=6 raw_restore=true copy_unchanged=true next_series=true");tx.Commit();
            }
            // Real mixed client window: even though both typed scopes are
            // individually safe, an own-only retained graph may not advance
            // through a foreign durable notification. No speculative reuse.
            Guid peer=Guid.NewGuid();var mixedA=state.Prepare(A,"2",session);var mixedB=state.Prepare(B,"3",peer);
            var ma=Execute(mixedA,"mixed A own");var mb=Execute(mixedB,"mixed B foreign");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default,probeCursor:state.Floor,probeKinds:state.Kinds,
                    retainedDisplayed:state.Floor,sealLinkedRead:true);
                Need(cp.Window is {} mixed&&mixed.Notifications.Count==2&&mixed.Notifications.Any(n=>n.OperationId==mixedA.Intent.OperationId&&n.ClientSessionId==session)&&
                    mixed.Notifications.Any(n=>n.OperationId==mixedB.Intent.OperationId&&n.ClientSessionId==peer),"real_mixed_notifications");
                conn.StatisticsEnabled=true;conn.ResetStatistics();
                Need(state.Series.ProjectRestCopyReadback(tx,state.Identity,state.Basis,state.Document,cp,[(mixedA,ma.Receipt!)],session) is null&&
                    state.Series.ProjectRestCopyReadback(tx,state.Identity,state.Basis,state.Document,cp,[(mixedA,ma.Receipt!),(mixedB,mb.Receipt!)],session) is null&&Trips(conn)==0,
                    "real_mixed_own_only_refused_before_SQL");
                var actual=SqlFinancialGraphOriginal.Capture(conn,tx,Document,lease.Nonce,estimateCells:true);
                var expected=state.Basis.Graph.ProjectCells([new(P(A,"qty"),V(1d),V(2d)),new(P(B,"qty"),V(2d),V(3d))]);
                Need(SqlLinkedFinancialGraph.Same(expected,actual.Graph)&&Journal(conn,tx)==8,"mixed_authoritative_native_graph");
                Durable(conn,tx,mixedA,ma);Durable(conn,tx,mixedB,mb);tx.Commit();
                Console.WriteLine("LINKED_COPY_READBACK_MIXED actual_own_and_foreign=2 own_only_refused_before_SQL=true native_graph_exact=true");
            }
            // No loan of the refused sparse proof. Each original typed writer
            // owns its own exact confirmed artifact and inverse, independently.
            var mixedUndoA=mixedA.CreateInverse(session,ma,Guid.NewGuid());var mixedUndoB=mixedB.CreateInverse(peer,mb,Guid.NewGuid());
            var mua=Execute(mixedUndoA,"mixed own Undo");var mub=Execute(mixedUndoB,"mixed foreign own Undo");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                var native=SqlFinancialGraphOriginal.Capture(conn,tx,Document,lease.Nonce,estimateCells:true);
                Need(SqlLinkedFinancialGraph.Same(initial.Basis.Graph,native.Graph)&&Journal(conn,tx,applied:true)==10&&Journal(conn,tx)==10,"mixed_exact_restore");
                Durable(conn,tx,mixedUndoA,mua);Durable(conn,tx,mixedUndoB,mub);tx.Commit();
                Console.WriteLine($"LINKED_COPY_READBACK_FINAL graph_cells={native.Graph.Cells.Count} journal=10 applied=10 exact_restore=true own_only_mixed_refused=true");
            }
            Console.WriteLine("PASS native copied own-only readback: exact A+B, targeted pair+terms/artifact, retained next input, Undo/Redo/restore, real mixed foreign refusal and ten durable receipts; App admission disabled.");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
