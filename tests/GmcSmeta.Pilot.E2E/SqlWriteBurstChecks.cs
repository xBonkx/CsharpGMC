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
        return outcomes.ToArray();
    }
}
