using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSummaryPlanningChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var register = new SqlCommand("""
            INSERT dbo.gmc_write_adapters VALUES
              (N'position_work_cost_scalar',2,1),(N'position_work_cost_scalar_history',2,1),
              (N'position_work_sell_scalar',2,1),(N'position_work_sell_scalar_history',2,1)
            """, conn)) register.ExecuteNonQuery();
        var id = row + 46;
        var peer = Guid.NewGuid();
        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        SqlPurchasePriceOriginal Read(long target, SqlPositionNumericField field) =>
            SqlPurchasePriceOriginal.ReadOriginal(cs, document, target, field);
        SqlPurchasePriceKeyCommand Create(SqlPurchasePriceOriginal original, string input, Guid? actor = null) =>
            SqlPurchasePriceKeyCommand.Create(original, Guid.NewGuid(), actor ?? session, input);
        SqlWriteExecutionResult Execute(SqlPurchasePriceKeyCommand command) =>
            SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlWriteExecutionResult Applied(SqlWriteExecutionResult result)
        {
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Planning command failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
            return result;
        }
        void Value(long target, SqlPositionNumericField field, object? expected)
        {
            var original = Read(target, field);
            if (!original.NumericValue.Equals(SqlWriteValue.From(expected)) ||
                original.Formulas.Value is not null || original.FormulaEvidence.Value is not null)
                throw new Exception("Planning original retained unrelated formula or wrong value.");
        }

        var original = Read(id, SqlPositionNumericField.WorkCost);
        var cost = Create(original, "-12*2");
        var sell = Create(Read(id, SqlPositionNumericField.WorkSell), "40", peer);
        Applied(Execute(sell));
        var quantity = Create(Read(id, SqlPositionNumericField.Quantity), "5*7", peer);
        Applied(Execute(quantity));
        var formulas = Read(id, SqlPositionNumericField.Quantity).Formulas;
        var ack = Applied(Execute(cost));
        if (ack.Receipt?.Changes.Count != 1 || ack.Receipt.Changes[0].Target.Field != "work_cost" ||
            cost.PrepareScope(cost.Intent).Requests.Any(r => r.Key.Resource.EndsWith("/Field/formulas", StringComparison.Ordinal)))
            throw new Exception("Planning scalar claims foreign formula scope or receipt.");
        Value(id, SqlPositionNumericField.WorkCost, -24d);
        Value(id, SqlPositionNumericField.WorkSell, 40d);
        if (!Read(id, SqlPositionNumericField.Quantity).Formulas.Equals(formulas))
            throw new Exception("Planning write modified raw formulas.");
        Applied(Execute(cost.CreateInverse(session, ack, Guid.NewGuid())));
        Value(id, SqlPositionNumericField.WorkCost, original.NumericValue.Value);
        Value(id, SqlPositionNumericField.WorkSell, 40d);
        if (!Read(id, SqlPositionNumericField.Quantity).Formulas.Equals(formulas))
            throw new Exception("Planning inverse modified foreign formulas.");
        Pass("summary_planning_scalar_and_inverse_preserve_peer_work_sell_and_formulas");

        Applied(Execute(Create(Read(id, SqlPositionNumericField.WorkCost), "22")));
        var basis = Read(id, SqlPositionNumericField.WorkCost);
        var stale = Create(basis, "23");
        var independent = Create(Read(id, SqlPositionNumericField.WorkSell), "44");
        Applied(Execute(Create(basis, "24", peer)));
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch,
            prepared => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs, prepared))));
        var first = queue.EnqueueScoped(SqlWriteExecutor.Prepare(stale.Intent, stale), gate.Reserve());
        var second = queue.EnqueueScoped(SqlWriteExecutor.Prepare(independent.Intent, independent), gate.Reserve());
        hold.Dispose();
        var results = Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        queue.WhenIdleAsync().GetAwaiter().GetResult();
        if (!results[0].IsolatedConflict || !results[1].Saved || !queue.Blocked)
            throw new Exception("Planning conflict blocked independent scalar.");
        Value(id, SqlPositionNumericField.WorkCost, 24d);
        Value(id, SqlPositionNumericField.WorkSell, 44d);
        Pass("summary_planning_fifo_continues_independent_scalar_after_conflict");

        var beforeSign = Create(Read(id, SqlPositionNumericField.WorkSell), "45");
        void Sign(bool before, bool after)
        {
            var intent = new SqlWriteIntent(Guid.NewGuid(), peer, "note_state_probe",
                [new(new(SqlWriteEntity.Contract, document, "locked"), SqlWriteValue.From(before), SqlWriteValue.From(after))],
                protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, intent, new SqlNoteAdapterChecks.StateProbeAdapter()));
        }
        Sign(false, true);
        try
        {
            if (Execute(beforeSign).State != SqlWriteExecutionState.Rejected)
                throw new Exception("Signed work sell accepted stale command.");
            try { _ = Read(id, SqlPositionNumericField.WorkSell); throw new Exception("Signed work sell original exposed."); }
            catch (SqlWriteDependencyException) { }
            var clear = Create(Read(id, SqlPositionNumericField.WorkCost), "");
            Applied(Execute(clear));
            Value(id, SqlPositionNumericField.WorkCost, null);
        }
        finally { Sign(true, false); }
        Value(id, SqlPositionNumericField.WorkSell, 44d);
        Pass("summary_planning_signed_cost_clear_allowed_but_work_sell_protected");

        var targets = Enumerable.Range(46, 8).Select(i => ((long)document, row + i)).ToArray();
        var originals = SqlPurchasePriceOriginal.ReadOriginals(cs, targets, SqlPositionNumericField.WorkCost);
        var group = SqlPurchasePriceKeyCommand.CreateGroup(originals.Reverse(), Guid.NewGuid(), session,
            originals.ToDictionary(o => o.PositionId, _ => "60*2"), Guid.NewGuid());
        var groupAck = Applied(Execute(group));
        if (groupAck.Receipt?.Changes.Count != 8) throw new Exception("Planning group receipt count.");
        foreach (var target in targets) Value(target.Item2, SqlPositionNumericField.WorkCost, 120d);
        Applied(Execute(group.CreateInverse(session, groupAck, Guid.NewGuid())));
        for (var i = 0; i < originals.Count; i++) Value(originals[i].PositionId, SqlPositionNumericField.WorkCost, originals[i].NumericValue.Value);
        Pass("summary_planning_atomic_group_uses_scalar_receipts_and_exact_inverse");

        SqlWriteFeedCursor cursor;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            cursor = SqlWriteNotificationFeed.CaptureCursor(conn, snapshot);
            _ = SqlPurchasePriceOriginal.ReadOriginals(conn, snapshot, [(document, id)], SqlPositionNumericField.WorkCost);
            snapshot.Commit();
        }
        var publication = new SqlNoteFeedPublicationGate(new(document, [id], SqlPositionFeedFields.All), cursor);
        publication.SetPending(id, SqlPositionFeedFields.Quantity, true);
        Applied(Execute(Create(Read(id, SqlPositionNumericField.WorkCost), "73", peer)));
        Applied(Execute(Create(Read(id, SqlPositionNumericField.WorkSell), "95", peer)));
        var ticket = publication.TryBegin() ?? throw new Exception("Missing planning refresh ticket.");
        SqlNoteFeedRefreshResult refresh;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            refresh = SqlNoteFeedReadback.Read(conn, snapshot, ticket);
            snapshot.Commit();
        }
        if (refresh.State != SqlNoteFeedRefreshState.Ready || refresh.NumericOriginals.Count != 2 ||
            refresh.NumericOriginals.Any(o => o.Formulas.Value is not null || SqlPositionNumericPolicy.HasFormula(o.Field)) ||
            !publication.ConfirmPublished(refresh))
            throw new Exception("Planning refresh read unrelated formula or touched pending quantity.");
        publication.Close();
        Pass("summary_planning_mixed_refresh_only_reads_requested_scalars");
        outcomes.AddRange(SqlCostGroupMarkupChecks.Run(cs, epoch, session, document, row));
        return outcomes.ToArray();
    }
}
