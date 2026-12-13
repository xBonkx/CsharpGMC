using System.Globalization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlHundredEditQueueChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int contract, long row)
    {
        var firstId = row + 1000;
        var ids = Enumerable.Range(0, 50).Select(i => firstId + i).ToArray();
        var notes = new Dictionary<long, SqlNoteWriteBaseline>();
        var prices = new Dictionary<long, SqlPurchasePriceOriginal>();
        foreach (var chunk in ids.Chunk(32))
        {
            foreach (var original in SqlNoteWriteBaseline.ReadOriginals(cs, chunk.Select(id => ((long)contract, id)))) notes.Add(original.PositionId, original);
            foreach (var original in SqlPurchasePriceOriginal.ReadOriginals(cs, chunk.Select(id => ((long)contract, id)))) prices.Add(original.PositionId, original);
        }
        var commands = new SqlWritePreparedCommand[100];
        for (var index = 0; index < commands.Length; index++)
        {
            var id = index < 3 ? firstId : firstId + (index - 3) / 2 + 1;
            if (index < 2 || index % 2 == 1)
            {
                var original = notes[id];
                var intent = original.CreateIntent(Guid.NewGuid(), session, "queued note " + index);
                commands[index] = SqlWriteExecutor.Prepare(intent, new SqlNoteWriteAdapter(original));
            }
            else
            {
                var command = SqlPurchasePriceKeyCommand.Create(prices[id], Guid.NewGuid(), session,
                    (9000 + index).ToString(CultureInfo.InvariantCulture));
                commands[index] = SqlWriteExecutor.Prepare(command.Intent, command);
            }
        }
        var peer = notes[firstId].CreateIntent(Guid.NewGuid(), Guid.NewGuid(), "peer before 100 queued edits");
        if (SqlWriteExecutor.Execute(cs, peer, new SqlNoteWriteAdapter(notes[firstId])).State != SqlWriteExecutionState.ConfirmedApplied)
            throw new Exception("100-edit conflict setup failed.");
        var attempted = new List<Guid>();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, command =>
        {
            attempted.Add(command.Intent.OperationId);
            return Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs, command));
        }));
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var pending = commands.Select(command => queue.EnqueueScoped(command, gate.Reserve())).ToArray();
        if (queue.PendingCount != 100 || attempted.Count != 0) throw new Exception("100 reserved inputs were not retained before FIFO release.");
        hold.Dispose();
        var receipts = Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        queue.WhenIdleAsync().GetAwaiter().GetResult();
        if (receipts[0].Saved || !receipts[0].IsolatedConflict || receipts[0].ScopedResult?.Conflict?.Current.Value is not "peer before 100 queued edits" ||
            receipts[1].Saved || receipts[1].ScopedResult is not null ||
            receipts.Skip(2).Any(r => !r.Saved || r.ScopedResult?.State != SqlWriteExecutionState.ConfirmedApplied) ||
            !queue.Blocked || queue.PendingCount != 0 || !attempted.SequenceEqual(commands.Where((_, i) => i != 1).Select(c => c.Intent.OperationId)))
            throw new Exception("100 mixed FIFO writes lost order, independent continuation or failure evidence.");
        for (var index = 0; index < commands.Length; index++)
            if (!ReferenceEquals(receipts[index].ScopedIntent, commands[index].Intent)) throw new Exception("Queued recovery input was replaced.");
        var expectedNotes = notes.ToDictionary(p => p.Key, p => p.Value.OriginalNote);
        var expectedPrices = prices.ToDictionary(p => p.Key, p => p.Value.NumericValue);
        expectedNotes[firstId] = SqlWriteValue.From("peer before 100 queued edits");
        foreach (var command in commands.Skip(2))
            foreach (var change in command.Intent.Changes)
                if (change.Target.Field == "note") expectedNotes[change.Target.Id] = change.Desired;
                else if (change.Target.Field == "purchase_price") expectedPrices[change.Target.Id] = change.Desired;
        RequireSql(expectedNotes, expectedPrices);
        var blocked = queue.EnqueueScoped(commands[^1], gate.Reserve()).GetAwaiter().GetResult();
        if (blocked.Saved || blocked.ScopedResult is not null || attempted.Count != 99 || !ReferenceEquals(blocked.ScopedIntent, commands[^1].Intent))
            throw new Exception("Conflict queue admitted new input before readback.");
        const string firstCase = "actual_fifo_100_mixed_edits_keeps_peer_and_skipped_input_and_commits_98_independent_changes";
        Console.WriteLine("PASS " + firstCase);

        // Explicit authoritative readback and new input, never a replay of the failed command.
        var reloaded = SqlNoteWriteBaseline.ReadOriginal(cs, contract, firstId);
        queue.ResumeAfterReadback();
        var recovery = reloaded.CreateIntent(Guid.NewGuid(), session, "new input after acknowledged readback");
        var recovered = queue.EnqueueScoped(SqlWriteExecutor.Prepare(recovery, new SqlNoteWriteAdapter(reloaded)), gate.Reserve()).GetAwaiter().GetResult();
        queue.WhenIdleAsync().GetAwaiter().GetResult();
        if (!recovered.Saved || queue.Blocked || attempted.Count != 100) throw new Exception("Explicit readback did not permit a fresh FIFO burst.");
        expectedNotes[firstId] = recovery.Changes[0].Desired;
        // Undo the penultimate note; its row's subsequently confirmed price must survive.
        const int undoIndex = 97;
        var source = commands[undoIndex];
        var target = source.Intent.Changes.Single().Target.Id;
        var inverse = SqlNoteWriteHistoryCommand.CreateInverse(session, [notes[target]], source.Intent,
            receipts[undoIndex].ScopedResult!, Guid.NewGuid());
        var undone = queue.EnqueueScoped(SqlWriteExecutor.Prepare(inverse.Intent, inverse), gate.Reserve()).GetAwaiter().GetResult();
        queue.WhenIdleAsync().GetAwaiter().GetResult();
        if (!undone.Saved || attempted.Count != 101) throw new Exception("Receipt-based own inverse failed in the same FIFO worker.");
        expectedNotes[target] = notes[target].OriginalNote;
        RequireSql(expectedNotes, expectedPrices);
        const string secondCase = "actual_fifo_after_100_edits_reloads_explicitly_and_undoes_only_own_note_through_same_worker";
        Console.WriteLine("PASS " + secondCase);
        return [firstCase, secondCase];

        void RequireSql(IReadOnlyDictionary<long, SqlWriteValue> expectedNote, IReadOnlyDictionary<long, SqlWriteValue> expectedPrice)
        {
            using var conn = SqlServerDatabase.Open(cs);
            using var query = new SqlCommand("SELECT id,note,purchase_price FROM dbo.positions WHERE id>=@first AND id<=@last ORDER BY id", conn);
            query.Parameters.AddWithValue("@first", ids[0]); query.Parameters.AddWithValue("@last", ids[^1]);
            using var reader = query.ExecuteReader(); var count = 0;
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                if (!expectedNote.TryGetValue(id, out var note) || !note.Equals(SqlWriteValue.From(reader.IsDBNull(1) ? null : reader.GetValue(1))) ||
                    !expectedPrice[id].Equals(SqlWriteValue.From(reader.IsDBNull(2) ? null : reader.GetValue(2))))
                    throw new Exception("Mixed FIFO SQL readback differs from the exact per-field expected state.");
                count++;
            }
            if (count != 50) throw new Exception("Mixed FIFO lost row membership.");
        }
    }
}
