using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// Opt-in, fresh nonce-owned LocalDB only. No user database or production DDL.
internal static class SqlSchema32NoteEdgeChecks
{
    internal static void Run(string cs, string nonce, int contract, long row, Guid epoch, SqlConnection conn, Action<string> pass)
    {
        static void Check(bool ok, string error) { if (!ok) throw new InvalidOperationException(error); }
        var original = SqlSchema32NoteCommand.CaptureOwned(cs, nonce, [(contract, row), (contract, row + 1)]);
        var sessions = new[] { Guid.NewGuid(), Guid.NewGuid() };
        SqlSchema32NoteCommand[] Pair() => original.Select((o, i) => SqlSchema32NoteCommand.Create(nonce, o,
            Guid.NewGuid(), sessions[i], "edge fixture " + i)).ToArray();
        Task<ContractCellSaveQueue.Receipt> Enqueue(SqlSchema32NoteCommand c)
        {
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(c.Intent.ClientSessionId, epoch,
                prepared => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs, prepared))));
            return queue.EnqueueScoped(SqlWriteExecutor.Prepare(c.Intent, c), new OrderedWriteGate().Reserve());
        }
        long Count(string table)
        {
            using var cmd = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo." + table, conn);
            return (long)cmd.ExecuteScalar()!;
        }
        void Ddl(string sql)
        {
            using var tx = conn.BeginTransaction();
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            using var cmd = new SqlCommand(sql, conn, tx);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        var audit = Count("change_log");
        var journal = Count("gmc_write_operations");
        void RequireRefusals(string shape)
        {
            var pair = Pair();
            var results = Task.WhenAll(pair.Select(Enqueue)).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
            Check(results.All(r => !r.Saved && !r.UnknownCommit &&
                r.ScopedResult is { State: SqlWriteExecutionState.Rejected, Receipt: null, Conflict: null,
                    ErrorType: nameof(SqlNoteWriteBatchAdapter.NoteSeekPlanUnavailable) } &&
                r.Error == SqlNoteWriteBatchAdapter.NoteSeekPlanUnavailable.Explanation), "Expected exact pre-DML seek refusal: " + shape);
            var current = SqlSchema32NoteCommand.CaptureOwned(cs, nonce, [(contract, row), (contract, row + 1)]);
            Check(current.Zip(original).All(p => p.First.OriginalNote.Equals(p.Second.OriginalNote)) &&
                Count("change_log") == audit && Count("gmc_write_operations") == journal, "Refusal changed evidence: " + shape);
        }
        RequireRefusals("neither");
        Ddl("CREATE INDEX qa_edge_alpha ON dbo.positions(parent_id,id);");
        RequireRefusals("parent only");
        Ddl("DROP INDEX qa_edge_alpha ON dbo.positions; CREATE INDEX qa_edge_beta ON dbo.positions(stage_src,id);");
        RequireRefusals("stage only");
        pass("s1_schema32_note_missing_either_edge_seek_refuses_both_queues_without_writes_or_receipts");

        // Deliberately nonstandard names and composite keys. Hold the first real
        // mutation open while executing the second; mere Task.WhenAll can serialize.
        Ddl("CREATE INDEX qa_edge_alpha ON dbo.positions(parent_id,id);");
        var writes = Pair();
        var left = writes[0];
        var prepared = SqlWriteExecutor.Prepare(left.Intent, left);
        SqlWriteExecutionResult rightAck;
        using (var first = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
        using (var tx = first.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(first, tx, nonce);
            var prior = SqlWritePreparation.Read(first, tx, prepared.ExecutionScope, left.Intent,
                admitMissing: true, schema32FixtureNonce: nonce);
            Check(prior.State == SqlWriteJournalState.NotRecorded, "Expected fresh left operation.");
            left.Validate(first, tx, left.Intent);
            var receipt = left.Apply(first, tx, left.Intent);
            var peer = Enqueue(writes[1]).WaitAsync(TimeSpan.FromSeconds(45)).GetAwaiter().GetResult();
            Check(peer.Saved && !peer.UnknownCommit && peer.ScopedResult is not null,
                $"Peer failed while first row was X-locked: {peer.ScopedResult?.ErrorType}/{peer.ScopedResult?.SqlErrorNumber}");
            rightAck = peer.ScopedResult!;
            SqlWriteReceiptStore.Record(first, tx, left.Intent, receipt);
            left.VerifyTerminalEstimateText(first, tx, receipt);
            tx.Commit();
            SqlWriteProtocolAdmission.Clear(first);
        }
        var acks = new[] { SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, left.Intent), rightAck };
        for (int i = 0; i < writes.Length; i++)
        {
            Check(SqlWriteReceipt.IsConfirmed(sessions[i], writes[i].Intent, acks[i]), "Missing own receipt.");
            var undo = writes[i].CreateInverse(sessions[i], acks[i], Guid.NewGuid());
            Check(SqlWriteReceipt.IsConfirmed(sessions[i], undo.Intent, SqlWriteExecutor.Execute(cs, undo.Intent, undo)),
                "Own Undo did not commit.");
        }
        var final = SqlSchema32NoteCommand.CaptureOwned(cs, nonce, [(contract, row), (contract, row + 1)]);
        Check(final.Zip(original).All(p => p.First.OriginalNote.Equals(p.Second.OriginalNote)) &&
            Count("change_log") == audit + 4 && Count("gmc_write_operations") == journal + 4, "Native state, audit or journal drifted.");
        pass("s1_schema32_note_equivalent_edge_keys_peer_commits_before_first_unlock_and_own_undo");
    }
}
