using System.Data;
using System.Diagnostics;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Reconciliation must wait for the real in-flight transaction, never fence it prematurely.</summary>
internal static class SqlLateOutcomeQueueChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int contract, long row)
    {
        using var observer = new SqlConnection(cs);
        observer.Open();
        var passed = new List<string>();
        foreach (var rollback in new[] { false, true })
        {
            var original = SqlNoteWriteBaseline.ReadOriginal(cs, contract, row + (rollback ? 2301 : 2300));
            var intent = original.CreateIntent(Guid.NewGuid(), session, rollback ? "late rollback" : "late commit");
            var trailingOriginal = SqlNoteWriteBaseline.ReadOriginal(cs, contract, row + (rollback ? 2311 : 2310));
            var trailingIntent = trailingOriginal.CreateIntent(Guid.NewGuid(), session, "not sent during late outcome");
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var adapter = new HeldAfterDml(new SqlNoteWriteAdapter(original), entered, release, rollback);
            var prepared = SqlWriteExecutor.Prepare(intent, adapter);
            var later = SqlWriteExecutor.Prepare(trailingIntent, new SqlNoteWriteAdapter(trailingOriginal));
            var attempted = new List<Guid>();
            SqlWriteExecutionResult? actual = null;
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, command =>
            {
                attempted.Add(command.Intent.OperationId);
                actual = SqlWriteExecutor.ExecutePrepared(cs, command);
                // In the successful case the original COMMIT completes late and its ACK is lost.
                return Task.FromResult(rollback ? actual :
                    new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed, errorType: "LostLateCommitAck"));
            }));
            var gate = new OrderedWriteGate();
            using var hold = gate.Reserve();
            var pending = new[] { queue.EnqueueScoped(prepared, gate.Reserve()), queue.EnqueueScoped(later, gate.Reserve()) };
            hold.Dispose();
            Task<SqlWriteExecutionResult>? reconciliation = null;
            try
            {
                if (!entered.Wait(TimeSpan.FromSeconds(10))) throw Fail("Late-outcome worker did not reach actual DML.");
                reconciliation = Task.Run(() => SqlWriteExecutor.Reconcile(cs, intent));
                // SQL itself proves that reconciliation reached the operation lock and waits on this worker.
                // Merely observing an incomplete Task would not prove it had even reached the server.
                var deadline = Stopwatch.StartNew();
                var waiting = false;
                while (deadline.Elapsed < TimeSpan.FromSeconds(5))
                {
                    using var query = new SqlCommand("""
                        SELECT COUNT_BIG(*) FROM sys.dm_exec_requests r JOIN sys.dm_tran_locks l
                          ON l.request_session_id=r.session_id
                        WHERE r.blocking_session_id=@worker AND r.database_id=DB_ID()
                          AND l.resource_type=N'APPLICATION' AND l.request_status=N'WAIT' AND l.request_mode=N'X'
                        """, observer);
                    query.Parameters.Add("@worker", SqlDbType.Int).Value = adapter.WorkerSpid;
                    if (Equals(query.ExecuteScalar(), 1L)) { waiting = true; break; }
                    if (reconciliation.IsCompleted) break;
                    Thread.Sleep(20);
                }
                if (!waiting || reconciliation.IsCompleted || pending.Any(task => task.IsCompleted) || adapter.ApplyCount != 1)
                    throw Fail("Reconciliation did not wait for the live writer's operation lock.");
            }
            finally { release.Set(); }
            var receipts = Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            var found = reconciliation!.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            queue.WhenIdleAsync().GetAwaiter().GetResult();
            if (!queue.Blocked || receipts[0].Saved || receipts[1].Saved || receipts[1].ScopedResult is not null ||
                !ReferenceEquals(receipts[0].ScopedIntent, intent) || !ReferenceEquals(receipts[1].ScopedIntent, trailingIntent) ||
                !attempted.SequenceEqual(new[] { intent.OperationId }) || adapter.ApplyCount != 1 ||
                !SqlNoteWriteBaseline.ReadOriginal(cs, contract, trailingOriginal.PositionId).OriginalNote.Equals(trailingOriginal.OriginalNote))
                throw Fail("Late outcome dispatched trailing input or changed the retained original intent.");
            var current = SqlNoteWriteBaseline.ReadOriginal(cs, contract, original.PositionId).OriginalNote;
            if (rollback)
            {
                if (actual?.State != SqlWriteExecutionState.Rejected || receipts[0].UnknownCommit ||
                    found.State != SqlWriteExecutionState.ConfirmedFenced || !current.Equals(original.OriginalNote) ||
                    SqlWriteExecutor.ExecutePrepared(cs, prepared).State != SqlWriteExecutionState.ConfirmedFenced || adapter.ApplyCount != 1)
                    throw Fail("Late rollback was not authoritatively fenced after releasing its transaction.");
            }
            else
            {
                if (actual?.State != SqlWriteExecutionState.ConfirmedApplied || !receipts[0].UnknownCommit ||
                    found.State != SqlWriteExecutionState.ConfirmedApplied || !found.AlreadyRecorded ||
                    !current.Equals(intent.Changes[0].Desired) || found.Receipt is not { } receipt ||
                    !receipt.Changes[0].Before.Equals(original.OriginalNote) ||
                    !receipt.Changes[0].After.Equals(actual.Receipt!.Changes[0].After) ||
                    SqlWriteExecutor.Reconcile(cs, intent).State != SqlWriteExecutionState.ConfirmedApplied)
                    throw Fail("Late COMMIT was fenced or lost instead of returning its exact durable receipt.");
            }
            var name = "actual_fifo_reconcile_waits_for_live_transaction_then_proves_late_" + (rollback ? "rollback" : "commit");
            passed.Add(name); Console.WriteLine("PASS " + name);
        }
        return passed.ToArray();
    }

    private sealed class HeldAfterDml(ISqlWriteAdapter inner, ManualResetEventSlim entered,
        ManualResetEventSlim release, bool rollback) : ISqlWriteAdapter
    {
        public string Kind => inner.Kind;
        internal int WorkerSpid { get; private set; }
        internal int ApplyCount { get; private set; }
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => inner.PrepareScope(intent);
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) => inner.Validate(connection, transaction, intent);
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
        {
            ApplyCount++;
            var receipt = inner.Apply(connection, transaction, intent);
            using (var identity = new SqlCommand("SELECT CONVERT(int,@@SPID)", connection, transaction))
                WorkerSpid = (int)identity.ExecuteScalar()!;
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Late outcome release.");
            if (rollback) throw new InvalidOperationException("Synthetic rollback after real DML.");
            return receipt;
        }
    }

    private static Exception Fail(string message)
    {
        Console.Error.WriteLine("ASSERT " + message);
        return new Exception(message);
    }
}
