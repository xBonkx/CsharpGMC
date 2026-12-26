using System.Data;
using System.Diagnostics;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Explicit isolated native concurrency acceptance: 3 clients in one KP,
// 2 in another, then two stale contenders on one cell. Not a benchmark or
// a substitute for the historical generic pair, WPF, or network acceptance.
internal static class SqlR66EstimateScalarFive
{
    internal sealed record Attempt(string Phase,int Client,long Document,long Position,Guid Session,Guid Operation,
        string State,string? ErrorType,int? SqlErrorNumber,bool AlreadyRecorded,bool Confirmed,bool Conflict,
        long RequestStart,long RequestEnd);
    // Written only after both native readbacks and journal checks. Only the known
    // synthetic note markers in this isolated fixture are captured, never a project row.
    internal sealed record VerifiedCycle(Guid Mutation,Guid Undo,string Before,string After,
        string UndoBefore,string UndoAfter,long MutationVerifiedAt,long UndoVerifiedAt);
    private sealed record Work(int Client,SqlNoteWriteBaseline Original,Guid Session,SqlSchema32NoteCommand Command);
    private sealed record Outcome(Work Work,SqlWriteExecutionResult Result,long Start,long End);

    internal static void Run(string connection,string nonce,SqlConnection seed,Action<Attempt> observe,
        Action<VerifiedCycle> observeCycle,Action<string> check,Action<string?> setTracePhase)
    {
        var docs=SqlR66OwnedPairedNote.PrepareTargets(connection,nonce,seed,scoped:true,out _);
        var cs=new SqlConnectionStringBuilder(connection){Pooling=false,Enlist=false,ConnectRetryCount=0}.ConnectionString;
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        (long ContractId,long PositionId)[] targets;
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var select=new SqlCommand("""
                SELECT r.client,sy.contract_id,p.id FROM
                (VALUES(0,@left,1),(1,@left,2),(2,@left,3),(3,@right,1),(4,@right,2)) r(client,doc,seq)
                JOIN dbo.systems sy ON sy.contract_id=r.doc
                JOIN dbo.positions p ON p.system_id=sy.id AND p.[order]=r.seq
                WHERE p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
                  AND p.name=N'Row '+CONVERT(nvarchar(16),r.seq) AND DATALENGTH(p.note)=0
                ORDER BY r.client;
                """,conn,tx);
            select.Parameters.Add("@left",SqlDbType.BigInt).Value=docs[0].ContractId;
            select.Parameters.Add("@right",SqlDbType.BigInt).Value=docs[1].ContractId;
            using(var reader=select.ExecuteReader())
            {
                var rows=new List<(long,long)>();
                while(reader.Read())
                {
                    Require(reader.GetInt32(0)==rows.Count && rows.Count<5,"Unexpected scalar fixture root.");
                    rows.Add((SqlInteger.ReadInt64(reader,1),SqlInteger.ReadInt64(reader,2)));
                }
                targets=rows.ToArray();
            }
            Require(targets.Length==5 && targets.Select(t=>t.PositionId).Distinct().Count()==5 &&
                targets.Take(3).All(t=>t.ContractId==docs[0].ContractId) &&
                targets.Skip(3).All(t=>t.ContractId==docs[1].ContractId),"Exact 3+2 distinct roots required.");
            tx.Commit();
        }
        SqlNoteWriteBaseline[] Read() => SqlSchema32NoteCommand.CaptureOwned(cs,nonce,targets,estimateScalarOnly:true).ToArray();
        // Each client captures its own displayed original through a separate owned connection.
        var originals=targets.Select(target=>SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[target],estimateScalarOnly:true).Single()).ToArray();
        Require(originals.Length==5 && originals.All(o=>o.EstimateScalarOnly && o.OriginalNote.Equals(SqlWriteValue.From(""))),
            "Exact empty current scalar originals required.");
        var sessions=Enumerable.Range(0,7).Select(_=>Guid.NewGuid()).ToArray();
        Work Build(int client,SqlNoteWriteBaseline original,string value) => new(client,original,sessions[client],
            SqlSchema32NoteCommand.Create(nonce,original,Guid.NewGuid(),sessions[client],value));
        var independent=originals.Select((o,i)=>Build(i,o,FormattableString.Invariant($"scalar-five-{i}"))).ToArray();
        var saved=Parallel("independent",independent);
        Require(saved.All(Confirmed),"An independent scalar edit was not freshly confirmed; no retry or Undo.");
        Require(Overlap(saved),"Five request intervals did not overlap.");
        var expected=independent.Select(w=>w.Command.Intent.Changes.Single().Desired).ToArray();
        VerifyAll(expected,saved);
        RequireAllJournal(saved);
        var savedVerifiedAt=Stopwatch.GetTimestamp();
        check("5 fresh confirmed receipts, native postimages and journals; 3+2 same-time edits");
        for(int i=0;i<saved.Length;i++)
        {
            var undo=Undo("independent-undo",saved[i]);
            expected[i]=originals[i].OriginalNote;
            VerifyAll(expected,[undo]);
            RequireAllJournal([undo]);
            RecordCycle(saved[i],undo,savedVerifiedAt);
        }
        check("5 own Undo operations restore exact originals and preserve every peer value");

        // Both intents are captured from precisely the same restored native original.
        var same=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[targets[0]],estimateScalarOnly:true).Single();
        var peer=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[targets[0]],estimateScalarOnly:true).Single();
        Require(SqlPlainPositionRead.SameIdentity(same,peer) && same.OriginalNote.Equals(peer.OriginalNote),"Exact same-field predecessor differs.");
        var contested=Parallel("same-field",[Build(5,same,"scalar-conflict-left"),Build(6,peer,"scalar-conflict-right")]);
        Require(Overlap(contested),"Same-field requests did not overlap.");
        var winners=contested.Where(Confirmed).ToArray();
        var losers=contested.Where(o=>o.Result.State==SqlWriteExecutionState.Rejected && o.Result.Conflict is {Isolated:true} &&
            SqlWriteReceipt.IsConfirmedNonApplication(o.Work.Session,o.Work.Command.Intent,o.Result,journalOnly:false)).ToArray();
        Require(winners.Length==1 && losers.Length==1,"Same-field conflict did not produce one receipt and one definite refusal; no retry or Undo.");
        var winner=winners.Single(); var loser=losers.Single();
        var winningValue=winner.Work.Command.Intent.Changes.Single().Desired;
        Require(loser.Result.Conflict!.Current.Equals(winningValue),"Refusal did not identify exact winning native value.");
        expected[0]=winningValue;
        VerifyAll(expected,[winner]);
        RequireAllJournal([winner]);
        RequireJournal(loser,false);
        var winnerVerifiedAt=Stopwatch.GetTimestamp();
        check("One fresh same-field receipt and one exact conflict with no terminal write for loser");
        var restore=Undo("same-field-undo",winner);
        expected[0]=same.OriginalNote;
        VerifyAll(expected,[restore]);
        RequireAllJournal([restore]);
        RecordCycle(winner,restore,winnerVerifiedAt);
        check("Winner own Undo restores exact original; all other roots remain unchanged");

        void RecordCycle(Outcome forward,Outcome inverse,long mutationVerifiedAt)
        {
            var a=forward.Result.Receipt!;
            var b=inverse.Result.Receipt!;
            var x=a.Changes.Single(); var y=b.Changes.Single();
            Require(a.ClientSessionId==b.ClientSessionId && a.OperationId!=b.OperationId &&
                x.Target==y.Target && x.Before.Equals(y.After) && x.After.Equals(y.Before),
                "Own Undo receipts do not form an exact inverse.");
            observeCycle(new(a.OperationId,b.OperationId,(string)x.Before.Value!,(string)x.After.Value!,
                (string)y.Before.Value!,(string)y.After.Value!,mutationVerifiedAt,Stopwatch.GetTimestamp()));
        }
        Outcome[] Parallel(string phase,Work[] work)
        {
            Require(work.Select(w=>w.Session).Distinct().Count()==work.Length,"Distinct client sessions required.");
            using var barrier=new Barrier(work.Length);
            var tasks=work.Select(w=>Task.Factory.StartNew(()=>
            {
                if(!barrier.SignalAndWait(TimeSpan.FromSeconds(30))) throw new TimeoutException("Scalar worker rendezvous failed.");
                return Execute(phase,w);
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default)).ToArray();
            // Wait even after any failure; do not abandon an in-flight write.
            return Task.WhenAll(tasks).GetAwaiter().GetResult();
        }
        Outcome Execute(string phase,Work work)
        {
            setTracePhase(FormattableString.Invariant($"r66_scalar_five/{phase}/{work.Client}"));
            var start=Stopwatch.GetTimestamp();
            try
            {
                var result=SqlWriteExecutor.Execute(cs,work.Command.Intent,work.Command);
                var end=Stopwatch.GetTimestamp();
                var outcome=new Outcome(work,result,start,end);
                observe(new(phase,work.Client,work.Original.ContractId,work.Original.PositionId,work.Session,
                    work.Command.Intent.OperationId,result.State.ToString(),result.ErrorType,result.SqlErrorNumber,
                    result.AlreadyRecorded,Confirmed(outcome),result.Conflict is not null,start,end));
                return outcome;
            }
            catch(Exception e)
            {
                observe(new(phase,work.Client,work.Original.ContractId,work.Original.PositionId,work.Session,
                    work.Command.Intent.OperationId,"Thrown",e.GetType().Name,e is SqlException sql?sql.Number:null,
                    false,false,false,start,Stopwatch.GetTimestamp()));
                throw;
            }
            finally {setTracePhase(null);}
        }
        Outcome Undo(string phase,Outcome outcome)
        {
            Require(Confirmed(outcome),"Own inverse requires confirmed receipt.");
            var undo=outcome.Work.Command.CreateInverse(outcome.Work.Session,outcome.Result,Guid.NewGuid());
            var undone=Execute(phase,outcome.Work with {Command=undo});
            Require(Confirmed(undone),"Own Undo not confirmed; stop without retry.");
            return undone;
        }
        void VerifyAll(SqlWriteValue[] values,Outcome[] changed)
        {
            var current=Read();
            Require(current.Length==5 && current.Zip(values).All(pair=>pair.First.OriginalNote.Equals(pair.Second)) &&
                current.Zip(originals).All(pair=>SqlPlainPositionRead.SameIdentity(pair.Second,pair.First)),
                "Native note values or unaffected peers differ.");
            foreach(var result in changed)
            {
                var row=current.Single(o=>o.PositionId==result.Work.Original.PositionId);
                Require(result.Work.Command.MatchesEstimateTextReadback(result.Result.Receipt!,row),"Exact native receipt identity differs.");
            }
        }
        void RequireAllJournal(Outcome[] outcomes)
        {
            foreach(var o in outcomes) RequireJournal(o,true);
        }
        void RequireJournal(Outcome outcome,bool applied)
        {
            using var read=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=read.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(read,tx,nonce);
            using var command=new SqlCommand("""
                SELECT client_session_id,outcome,request_hash FROM dbo.gmc_write_operations WHERE operation_id=@operation;
                """,read,tx);
            command.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=outcome.Work.Command.Intent.OperationId;
            using(var r=command.ExecuteReader())
            {
                Require(r.Read()==applied,"Exact operation journal presence differs.");
                if(applied) Require(r.GetGuid(0)==outcome.Work.Session && r.GetByte(1)==1 &&
                    ((byte[])r.GetValue(2)).SequenceEqual(Convert.FromHexString(outcome.Work.Command.Intent.RequestFingerprint)) && !r.Read(),
                    "Exact operation journal identity differs.");
            }
            tx.Commit();
        }
    }

    private static bool Confirmed(Outcome o)=>!o.Result.AlreadyRecorded &&
        SqlWriteReceipt.IsConfirmed(o.Work.Session,o.Work.Command.Intent,o.Result);
    private static bool Overlap(Outcome[] outcomes)=>outcomes.Max(o=>o.Start)<outcomes.Min(o=>o.End);
    private static void Require(bool condition,string message)
    { if(!condition) throw new InvalidOperationException(message); }
}
