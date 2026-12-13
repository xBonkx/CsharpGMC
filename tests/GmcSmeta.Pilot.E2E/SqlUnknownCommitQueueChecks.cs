using System.Globalization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>
/// Lost COMMIT outcome through the actual scoped FIFO and the durable journal. A fault is injected
/// only after a real COMMIT (executor result seam) or instead of the dispatch (delegate fault seam);
/// no physical network loss is simulated.
/// </summary>
internal static class SqlUnknownCommitQueueChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int contract, long row)
    {
        var ids = Enumerable.Range(0, 20).Select(i => row + 2000 + i).ToArray();
        var notes = new Dictionary<long, SqlNoteWriteBaseline>();
        var prices = new Dictionary<long, SqlPurchasePriceOriginal>();
        foreach (var chunk in ids.Chunk(32))
        {
            foreach (var original in SqlNoteWriteBaseline.ReadOriginals(cs, chunk.Select(id => ((long)contract, id)))) notes.Add(original.PositionId, original);
            foreach (var original in SqlPurchasePriceOriginal.ReadOriginals(cs, chunk.Select(id => ((long)contract, id)))) prices.Add(original.PositionId, original);
        }
        var expectedNotes = notes.ToDictionary(p => p.Key, p => p.Value.OriginalNote);
        var expectedPrices = prices.ToDictionary(p => p.Key, p => p.Value.NumericValue);
        SqlWritePreparedCommand Note(long id, string input) =>
            SqlWriteExecutor.Prepare(notes[id].CreateIntent(Guid.NewGuid(), session, input), new SqlNoteWriteAdapter(notes[id]));
        SqlWritePreparedCommand Price(long id, string input)
        {
            var command = SqlPurchasePriceKeyCommand.Create(prices[id], Guid.NewGuid(), session, input);
            return SqlWriteExecutor.Prepare(command.Intent, command);
        }
        Task<SqlWriteExecutionResult> Plain(SqlWritePreparedCommand command) => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs, command));
        object Scalar(string sql, string name, object value)
        {
            using var conn = SqlServerDatabase.Open(cs);
            using var query = new SqlCommand(sql, conn);
            query.Parameters.AddWithValue(name, value);
            return query.ExecuteScalar()!;
        }
        long Audits(long position) => Convert.ToInt64(Scalar(
            "SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'position' AND entity_id=@id AND action=N'update'", "@id", position), CultureInfo.InvariantCulture);
        // 0 = absent from the journal, 1 = recorded, 2 = fenced.
        long Outcome(Guid operation) => Convert.ToInt64(Scalar(
            "SELECT ISNULL(MAX(CONVERT(int,outcome)),0) FROM dbo.gmc_write_operations WHERE operation_id=@operation", "@operation", operation), CultureInfo.InvariantCulture);
        string Recorded(Guid operation) => Convert.ToString(Scalar(
            "SELECT CONVERT(varchar(33),created_at,126) FROM dbo.gmc_write_operations WHERE operation_id=@operation", "@operation", operation), CultureInfo.InvariantCulture) ?? "";
        void Applied(params SqlWritePreparedCommand[] commands)
        {
            foreach (var command in commands)
                foreach (var change in command.Intent.Changes)
                {
                    if (change.Target.Field == "note") expectedNotes[change.Target.Id] = change.Desired;
                    else if (change.Target.Field == "purchase_price") expectedPrices[change.Target.Id] = change.Desired;
                }
        }
        void RequireSql()
        {
            using var conn = SqlServerDatabase.Open(cs);
            using var query = new SqlCommand("SELECT id,note,purchase_price FROM dbo.positions WHERE id>=@first AND id<=@last ORDER BY id", conn);
            query.Parameters.AddWithValue("@first", ids[0]); query.Parameters.AddWithValue("@last", ids[^1]);
            using var reader = query.ExecuteReader(); var count = 0;
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                if (!expectedNotes.TryGetValue(id, out var note) || !note.Equals(SqlWriteValue.From(reader.IsDBNull(1) ? null : reader.GetValue(1))) ||
                    !expectedPrices[id].Equals(SqlWriteValue.From(reader.IsDBNull(2) ? null : reader.GetValue(2))))
                    throw Fail("Unknown-COMMIT SQL readback differs from the exact per-field expected state.");
                count++;
            }
            if (count != ids.Length) throw Fail("Unknown-COMMIT fixture lost row membership.");
        }
        var gate = new OrderedWriteGate();
        ContractCellSaveQueue.Receipt[] Drain(ContractCellSaveQueue queue, params SqlWritePreparedCommand[] commands)
        {
            using var hold = gate.Reserve();
            var pending = commands.Select(command => queue.EnqueueScoped(command, gate.Reserve())).ToArray();
            hold.Dispose();
            var receipts = Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
            queue.WhenIdleAsync().GetAwaiter().GetResult();
            for (var index = 0; index < commands.Length; index++)
                if (!ReferenceEquals(receipts[index].ScopedIntent, commands[index].Intent)) throw Fail("Queue recovery input was replaced.");
            return receipts;
        }

        // Twelve mixed edits. The fifth one really commits; only its acknowledgement is lost.
        var burst = Enumerable.Range(0, 12).Select(i => i % 2 == 0 ? Note(ids[i], "lost-ack burst " + i) :
            Price(ids[i], (7000 + i).ToString(CultureInfo.InvariantCulture))).ToArray();
        var lost = burst[4];
        SqlWriteExecutionResult? committed = null;
        var attempted = new List<Guid>();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, command =>
        {
            attempted.Add(command.Intent.OperationId);
            var result = SqlWriteExecutor.ExecutePrepared(cs, command);
            if (command.Intent.OperationId != lost.Intent.OperationId) return Task.FromResult(result);
            committed = result;
            return Task.FromResult(new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed, errorType: "LostAckInjection"));
        }));
        var receipts = Drain(queue, burst);
        if (committed?.State != SqlWriteExecutionState.ConfirmedApplied ||
            receipts.Take(4).Any(r => !r.Saved || r.ScopedResult?.State != SqlWriteExecutionState.ConfirmedApplied) ||
            receipts[4].Saved || !receipts[4].UnknownCommit || receipts[4].ScopedResult?.State != SqlWriteExecutionState.Unconfirmed ||
            receipts.Skip(5).Any(r => r.Saved || r.UnknownCommit || r.ScopedResult is not null) ||
            !queue.Blocked || queue.PendingCount != 0 || queue.FirstFailure?.UnknownCommit != true ||
            !ReferenceEquals(queue.FirstFailure.Value.ScopedIntent, lost.Intent) ||
            !attempted.SequenceEqual(burst.Take(5).Select(c => c.Intent.OperationId)) ||
            burst.Take(5).Any(c => Outcome(c.Intent.OperationId) != 1) || burst.Skip(5).Any(c => Outcome(c.Intent.OperationId) != 0))
            throw Fail("Lost COMMIT acknowledgement did not stop the actual FIFO burst with exact unsent inputs.");
        Applied(burst.Take(5).ToArray());
        RequireSql();
        var early = Note(ids[18], "not sent before reconciliation");
        var premature = queue.EnqueueScoped(early, gate.Reserve()).GetAwaiter().GetResult();
        if (premature.Saved || premature.ScopedResult is not null || attempted.Count != 5 || !ReferenceEquals(premature.ScopedIntent, early.Intent))
            throw Fail("Unknown outcome admitted new SQL dispatch.");
        try { queue.ResumeAfterReadback(); throw Fail("A plain reload cleared an unknown COMMIT."); }
        catch (InvalidOperationException) { }
        const string firstCase = "actual_fifo_lost_commit_ack_stops_burst_retains_unsent_inputs_and_blocks_reload_resume";
        Console.WriteLine("PASS " + firstCase);

        // Exact journal reconciliation proves the lost COMMIT; the mutation is not replayed.
        var victim = ids[4];
        var audits = Audits(victim);
        var recorded = Recorded(lost.Intent.OperationId);
        var reconciled = SqlWriteExecutor.Reconcile(cs, lost.Intent);
        if (reconciled.State != SqlWriteExecutionState.ConfirmedApplied || !reconciled.AlreadyRecorded || reconciled.Receipt?.Changes.Count != 1 ||
            !reconciled.Receipt.Changes[0].Before.Equals(notes[victim].OriginalNote) ||
            !reconciled.Receipt.Changes[0].After.Equals(committed!.Receipt!.Changes[0].After) ||
            Audits(victim) != audits || Recorded(lost.Intent.OperationId) != recorded)
            throw Fail("Journal reconciliation did not prove the lost COMMIT without replaying its mutation.");
        try { queue.ResumeAfterReadback(); throw Fail("Reconciliation revived the stopped queue context."); }
        catch (InvalidOperationException) { }
        // Another session changes an independent field of the same row while this client recovers.
        var peerCommand = SqlPurchasePriceKeyCommand.Create(prices[victim], Guid.NewGuid(), Guid.NewGuid(), "4321");
        var peer = SqlWriteExecutor.Prepare(peerCommand.Intent, peerCommand);
        if (SqlWriteExecutor.ExecutePrepared(cs, peer).State != SqlWriteExecutionState.ConfirmedApplied) throw Fail("Peer independent field write failed.");
        Applied(peer);
        // The owner creates a new queue context only after the exact reconciliation and an explicit readback.
        var fresh = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, Plain));
        if (!SqlNoteWriteBaseline.ReadOriginal(cs, contract, victim).OriginalNote.Equals(committed!.Receipt!.Changes[0].After))
            throw Fail("Authoritative readback differs from the reconciled receipt.");
        var inverse = SqlNoteWriteHistoryCommand.CreateInverse(session, [notes[victim]], lost.Intent, reconciled, Guid.NewGuid());
        var reentered = Note(ids[6], "re-entered unsent input after reconciliation");
        var resumed = Drain(fresh, reentered, SqlWriteExecutor.Prepare(inverse.Intent, inverse));
        if (resumed.Any(r => !r.Saved || r.UnknownCommit) || fresh.Blocked || fresh.FirstFailure is not null)
            throw Fail("New queue context did not resume after exact journal reconciliation.");
        Applied(reentered);
        expectedNotes[victim] = notes[victim].OriginalNote;
        RequireSql();
        const string secondCase = "journal_reconcile_proves_lost_commit_without_replay_and_new_queue_context_undoes_only_own_note";
        Console.WriteLine("PASS " + secondCase);

        // The server never received this COMMIT. The client cannot tell and must not retry blindly.
        const string thirdCase = "uncommitted_unknown_outcome_is_fenced_without_late_mutation_and_recovers_only_as_new_input";
        foreach (var (seam, offset) in new[] { ("unconfirmed_result", 12), ("delegate_fault", 15) })
        {
            var later = Enumerable.Range(0, 3).Select(i => Note(ids[offset + i], seam + " " + i)).ToArray();
            var never = later[1];
            var target = never.Intent.Changes[0].Target.Id;
            var sent = 0;
            var uncertain = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, command =>
            {
                if (command.Intent.OperationId == never.Intent.OperationId)
                    return seam == "unconfirmed_result"
                        ? Task.FromResult(new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed, errorType: "LostConnectionInjection"))
                        : throw new IOException("Injected transport fault.");
                sent++;
                return Plain(command);
            }));
            var unknown = Drain(uncertain, later);
            if (!unknown[0].Saved || unknown[1].Saved || !unknown[1].UnknownCommit ||
                unknown[1].ScopedResult?.State != (seam == "unconfirmed_result" ? SqlWriteExecutionState.Unconfirmed : (SqlWriteExecutionState?)null) ||
                unknown[2].Saved || unknown[2].UnknownCommit || unknown[2].ScopedResult is not null ||
                !uncertain.Blocked || sent != 1 || Outcome(never.Intent.OperationId) != 0)
                throw Fail(seam + ": unknown outcome without a COMMIT did not stop the actual FIFO burst.");
            Applied(later[0]);
            var targetAudits = Audits(target);
            if (SqlWriteExecutor.Reconcile(cs, never.Intent).State != SqlWriteExecutionState.ConfirmedFenced ||
                SqlWriteExecutor.Reconcile(cs, never.Intent).State != SqlWriteExecutionState.ConfirmedFenced ||
                // A delayed original attempt cannot mutate behind the terminal fence.
                SqlWriteExecutor.ExecutePrepared(cs, never).State != SqlWriteExecutionState.ConfirmedFenced ||
                Outcome(never.Intent.OperationId) != 2 || Audits(target) != targetAudits)
                throw Fail(seam + ": never-committed operation was not fenced against a late original attempt.");
            RequireSql();
            var retry = Note(target, "re-entered after fence " + seam);
            if (!Drain(fresh, retry)[0].Saved) throw Fail(seam + ": fenced input did not recover as a new explicit command.");
            Applied(retry);
            RequireSql();
        }
        Console.WriteLine("PASS " + thirdCase);
        return [firstCase, secondCase, thirdCase];
    }

    // The harness reports only the exception type; this assertion text carries no SQL or connection payload.
    private static Exception Fail(string why)
    {
        Console.Error.WriteLine("ASSERT " + why);
        return new Exception(why);
    }
}
