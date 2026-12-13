using GmcSmeta.Core.Db;

internal static class SqlWriteBurstChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row)
    {
        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        var originals = SqlNoteWriteBaseline.ReadOriginals(cs,
            [((long)document, row + 2), ((long)document, row + 3), ((long)document, row + 4), ((long)document, row + 40)]);
        SqlWritePreparedCommand Group(params SqlNoteWriteBaseline[] targets)
        {
            var adapter = new SqlNoteWriteBatchAdapter(targets);
            var input = targets.ToDictionary(o => o.PositionId, o => "own burst " + o.PositionId);
            return SqlWriteExecutor.Prepare(adapter.CreateIntent(Guid.NewGuid(), session, input, Guid.NewGuid()), adapter);
        }
        SqlWritePreparedCommand Single(SqlNoteWriteBaseline original) =>
            SqlWriteExecutor.Prepare(original.CreateIntent(Guid.NewGuid(), session, "own single " + original.PositionId),
                new SqlNoteWriteAdapter(original));
        var rejected = Group(originals[0], originals[1]);
        var skipped = Group(originals[1], originals[2]);
        var dependent = Single(originals[2]);
        var independent = Single(originals[3]);
        var foreign = originals[0].CreateIntent(Guid.NewGuid(), Guid.NewGuid(), "foreign before burst");
        if (SqlWriteExecutor.Execute(cs, foreign, new SqlNoteWriteAdapter(originals[0])).State != SqlWriteExecutionState.ConfirmedApplied)
            throw new Exception("Burst conflict setup failed.");

        var gate = new OrderedWriteGate();
        using var first = gate.Reserve();
        using var second = gate.Reserve();
        using var third = gate.Reserve();
        using var fourth = gate.Reserve();
        var policy = new SqlWriteBurstPolicy(session, epoch);
        first.WaitAsync().GetAwaiter().GetResult();
        if (policy.BeforeNext(rejected, first) != SqlWriteBurstDecision.Dispatch) throw new Exception("Initial burst rejected.");
        var failure = SqlWriteExecutor.ExecutePrepared(cs, rejected);
        policy.Observe(rejected, failure);
        if (failure.State != SqlWriteExecutionState.Rejected || failure.Conflict is not { Isolated: true } ||
            policy.AcceptNewSubmissions)
            throw new Exception("Isolated rejected group did not close new admissions.");
        first.Dispose();

        if (policy.BeforeNext(skipped, second) != SqlWriteBurstDecision.PreserveOverlappingInput)
            throw new Exception("Failed atomic group's other target was not protected.");
        second.Dispose();
        if (policy.BeforeNext(dependent, third) != SqlWriteBurstDecision.PreserveOverlappingInput)
            throw new Exception("Skipped atomic group's dependency was lost.");
        third.Dispose();

        fourth.WaitAsync().GetAwaiter().GetResult();
        if (policy.BeforeNext(independent, fourth) != SqlWriteBurstDecision.Dispatch)
            throw new Exception("Independent contiguous operation was blocked.");
        var confirmed = SqlWriteExecutor.ExecutePrepared(cs, independent);
        policy.Observe(independent, confirmed);
        fourth.Dispose();
        if (confirmed.State != SqlWriteExecutionState.ConfirmedApplied || policy.AcceptNewSubmissions)
            throw new Exception("Independent continuation was not confirmed or reopened admission.");
        var actual = SqlNoteWriteBaseline.ReadOriginals(cs, originals.Select(o => (o.ContractId, o.PositionId)));
        if (!actual[0].OriginalNote.Equals(SqlWriteValue.From("foreign before burst")) ||
            !actual[1].OriginalNote.Equals(originals[1].OriginalNote) ||
            !actual[2].OriginalNote.Equals(originals[2].OriginalNote) ||
            !actual[3].OriginalNote.Equals(independent.Intent.Changes[0].Desired))
            throw new Exception("Burst continuation lost original, foreign or confirmed data.");
        Pass("scoped_burst_preserves_entire_rejected_and_skipped_groups_and_dispatches_independent_row");

        var gapPolicy = new SqlWriteBurstPolicy(session, epoch);
        using var beforeGap = gate.Reserve();
        using var nonCell = gate.Reserve();
        using var afterGap = gate.Reserve();
        if (gapPolicy.BeforeNext(rejected, beforeGap) != SqlWriteBurstDecision.Dispatch)
            throw new Exception("Gap fixture first operation not accepted.");
        // Reuse already observed rollback evidence as a policy-only fixture, no retry.
        gapPolicy.Observe(rejected, failure);
        beforeGap.Dispose();
        nonCell.Dispose();
        if (gapPolicy.BeforeNext(independent, afterGap) != SqlWriteBurstDecision.StopForReconciliation)
            throw new Exception("Non-cell reservation gap allowed unsafe continuation.");
        Pass("scoped_burst_never_crosses_noncell_fifo_reservation_after_conflict");

        // Exercise the real existing queue, not just its policy in isolation.
        var fresh = SqlNoteWriteBaseline.ReadOriginals(cs, originals.Select(o => (o.ContractId, o.PositionId)));
        var failedGroup = Group(fresh[0], fresh[1]);
        var skippedGroup = Group(fresh[1], fresh[2]);
        var skippedSingle = Single(fresh[2]);
        var successful = SqlWriteExecutor.Prepare(
            fresh[3].CreateIntent(Guid.NewGuid(), session, "actual FIFO independent change"),
            new SqlNoteWriteAdapter(fresh[3]));
        var foreignAgain = fresh[0].CreateIntent(Guid.NewGuid(), Guid.NewGuid(), "foreign before queue");
        if (SqlWriteExecutor.Execute(cs, foreignAgain, new SqlNoteWriteAdapter(fresh[0])).State != SqlWriteExecutionState.ConfirmedApplied)
            throw new Exception("Queue conflict setup failed.");
        var queueGate = new OrderedWriteGate();
        using var hold = queueGate.Reserve();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch,
            command => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs, command))));
        var pending = new[] { failedGroup, skippedGroup, skippedSingle, successful }
            .Select(command => queue.EnqueueScoped(command, queueGate.Reserve())).ToArray();
        if (queue.PendingCount != 4) throw new Exception("Queue did not keep all reserved inputs.");
        hold.Dispose();
        var receipts = Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        queue.WhenIdleAsync().GetAwaiter().GetResult();
        if (receipts[0].Saved || !receipts[0].IsolatedConflict || receipts[0].ScopedResult?.Conflict is not { Isolated: true } ||
            receipts[1].Saved || receipts[1].ScopedResult is not null || !ReferenceEquals(receipts[1].ScopedIntent, skippedGroup.Intent) ||
            receipts[2].Saved || receipts[2].ScopedResult is not null || !ReferenceEquals(receipts[2].ScopedIntent, skippedSingle.Intent) ||
            !receipts[3].Saved || receipts[3].ScopedResult?.State != SqlWriteExecutionState.ConfirmedApplied ||
            !queue.Blocked || queue.PendingCount != 0)
            throw new Exception("Actual FIFO did not preserve failed inputs or confirm independent operation.");
        var afterQueue = SqlNoteWriteBaseline.ReadOriginals(cs, fresh.Select(o => (o.ContractId, o.PositionId)));
        if (!afterQueue[0].OriginalNote.Equals(SqlWriteValue.From("foreign before queue")) ||
            !afterQueue[1].OriginalNote.Equals(fresh[1].OriginalNote) ||
            !afterQueue[2].OriginalNote.Equals(fresh[2].OriginalNote) ||
            !afterQueue[3].OriginalNote.Equals(successful.Intent.Changes[0].Desired))
            throw new Exception("Actual FIFO lost an original or overwrote foreign input.");
        queue.ResumeAfterReadback();
        Pass("existing_fifo_scoped_mode_preserves_rejected_and_skipped_intents_and_confirms_independent_sql");
        return outcomes.ToArray();
    }
}
