using System.Data;
using System.Text.Json.Nodes;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlPurchasePriceChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row, Action<string?>? setPhase)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var register = new SqlCommand("INSERT dbo.gmc_write_adapters VALUES(N'position_purchase_price',2,1),(N'position_purchase_price_history',2,1),(N'formula_probe',2,1),(N'position_purchase_price_key',2,1),(N'position_purchase_price_key_history',2,1)", conn))
            register.ExecuteNonQuery();
        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        var id = row + 45;
        SqlPurchasePriceOriginal Read(long target) => SqlPurchasePriceOriginal.ReadOriginal(cs, document, target);
        SqlWriteExecutionResult Execute(SqlPurchasePriceWriteCommand command) =>
            SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlPurchasePriceWriteCommand Create(SqlPurchasePriceOriginal original, string input, Guid? actor = null) =>
            SqlPurchasePriceWriteCommand.Create(original, Guid.NewGuid(), actor ?? session, input);
        void Applied(SqlWriteExecutionResult result)
        {
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Scoped purchase command failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
        }
        void SeedFormula(long target, string map)
        {
            var original = Read(target);
            var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "formula_probe",
                [new(new(SqlWriteEntity.Position, target, "formulas"), original.Formulas, SqlWriteValue.From(map))], protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, intent, new FormulaProbe()));
        }
        void Note(long target, string value)
        {
            var original = SqlNoteWriteBaseline.ReadOriginal(cs, document, target);
            var intent = original.CreateIntent(Guid.NewGuid(), Guid.NewGuid(), value);
            Applied(SqlWriteExecutor.Execute(cs, intent, new SqlNoteWriteAdapter(original)));
        }
        long Logs(long first, long last)
        {
            using var query = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'position' AND entity_id BETWEEN @first AND @last", conn);
            query.Parameters.AddWithValue("@first", first);
            query.Parameters.AddWithValue("@last", last);
            return (long)query.ExecuteScalar()!;
        }

        SeedFormula(id, """ { "qty":"=2*3", "unknown":{"value":true} } """);
        var initial = Read(id);
        var command = Create(initial, "12*1,15");
        Note(id, "foreign before purchase");
        var applied = Execute(command);
        Applied(applied);
        var advanced = command.AdvanceConfirmed(applied);
        var map = JsonNode.Parse((string)advanced.Formulas.Value!)!.AsObject();
        if (!advanced.Price.Equals(SqlWriteValue.From(13.8d)) ||
            map["qty"]?.GetValue<string>() != "=2*3" || map["purchase_price"]?.GetValue<string>() != "=12*1,15" ||
            map["unknown"]?["value"]?.GetValue<bool>() != true ||
            SqlNoteWriteBaseline.ReadOriginal(cs, document, id).OriginalNote.Value is not "foreign before purchase")
            throw new Exception("Price formula or independent foreign note was lost.");
        Pass("purchase_price_preserves_foreign_note_and_unrelated_formula_keys");

        Note(id, "foreign after purchase");
        var inverse = command.CreateInverse(session, applied, Guid.NewGuid());
        var undone = Execute(inverse);
        Applied(undone);
        var restored = Read(id);
        if (!restored.Price.Equals(initial.Price) || !restored.Formulas.Equals(initial.Formulas) ||
            SqlNoteWriteBaseline.ReadOriginal(cs, document, id).OriginalNote.Value is not "foreign after purchase")
            throw new Exception("Exact purchase inverse did not restore raw originals or overwrote foreign note.");
        var redo = inverse.CreateInverse(session, undone, Guid.NewGuid());
        Applied(Execute(redo));
        if (!Read(id).Price.Equals(advanced.Price) || !Read(id).Formulas.Equals(advanced.Formulas))
            throw new Exception("Purchase redo differed from own receipt.");
        Pass("purchase_history_restores_exact_raw_map_and_price_preserving_foreign_note");

        var sameMap = Read(id);
        var stale = Create(sameMap, "20");
        // A foreign formula edit is a dependency conflict; no silent replacement of the raw map.
        SeedFormula(id, """{"qty":"=3*3","purchase_price":"=12*1,15"}""");
        var failed = Execute(stale);
        if (failed.State != SqlWriteExecutionState.Rejected || failed.Conflict is not null ||
            failed.ErrorType != nameof(SqlWriteDependencyException) ||
            !Read(id).Price.Equals(sameMap.Price))
            throw new Exception("Foreign formula dependency was not protected.");
        Pass("purchase_price_rejects_changed_formula_map_without_overwriting_other_key");

        var basePlain = Create(Read(id), "100");
        Applied(Execute(basePlain));
        var common = Read(id);
        var a = Create(common, "101");
        var b = Create(common, "102", Guid.NewGuid());
        Applied(Execute(b));
        var conflict = Execute(a);
        if (conflict.State != SqlWriteExecutionState.Rejected || conflict.Conflict is not { Isolated: true } evidence ||
            !evidence.Expected.Equals(common.Price) || !evidence.Current.Equals(SqlWriteValue.From(102d)) ||
            !evidence.Entered.Equals(SqlWriteValue.From(101d)))
            throw new Exception("Same price conflict did not return exact original/current/input.");
        Pass("purchase_price_same_cell_conflict_is_exact_when_formula_map_unchanged");

        void Sign(bool before, bool after)
        {
            var sign = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note_state_probe",
                [new(new(SqlWriteEntity.Contract, document, "locked"), SqlWriteValue.From(before), SqlWriteValue.From(after))],
                protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, sign, new SqlNoteAdapterChecks.StateProbeAdapter()));
        }
        var unsignedNote = SqlNoteWriteBaseline.ReadOriginal(cs, document, id);
        Sign(false, true);
        try
        {
            var signed = Create(Read(id), "");
            Applied(Execute(signed));
            if (Read(id).Price.Value is not null) throw new Exception("Signed purchase clear lost SQL NULL.");
            var note = unsignedNote.CreateIntent(Guid.NewGuid(), session, "must reject");
            if (SqlWriteExecutor.Execute(cs, note, new SqlNoteWriteAdapter(unsignedNote)).State != SqlWriteExecutionState.Rejected)
                throw new Exception("Purchase signed exception accidentally enabled notes.");
        }
        finally { Sign(true, false); }
        Pass("purchase_price_signed_exception_keeps_null_clear_and_note_protection");

        var targets = Enumerable.Range(45, 32).Select(i => ((long)document, row + i)).ToArray();
        setPhase?.Invoke("purchase_group/original32");
        var originals = SqlPurchasePriceOriginal.ReadOriginals(cs, targets);
        setPhase?.Invoke(null);
        var inputs = originals.ToDictionary(o => o.PositionId, _ => "40*2");
        SqlPurchasePriceWriteCommand Group(IReadOnlyList<SqlPurchasePriceOriginal> basis, IReadOnlyDictionary<long, string> desired) =>
            SqlPurchasePriceWriteCommand.CreateGroup(basis, Guid.NewGuid(), session, desired, Guid.NewGuid());
        try { _ = Group([originals[0], originals[0]], inputs); throw new Exception("Duplicate group accepted."); }
        catch (ArgumentException) { }
        try { _ = Group(originals.Concat([originals[0]]).ToArray(), inputs); throw new Exception("Oversized group accepted."); }
        catch (ArgumentException) { }
        var group = Group(originals.Reverse().ToArray(), inputs);
        var beforeLogs = Logs(targets[0].Item2, targets[^1].Item2);
        setPhase?.Invoke("purchase_group/write32");
        var groupResult = Execute(group);
        setPhase?.Invoke(null);
        Applied(groupResult);
        if (groupResult.Receipt?.Changes.Count != 64 || Logs(targets[0].Item2, targets[^1].Item2) != beforeLogs + 32)
            throw new Exception("Atomic purchase group missing receipts or audit.");
        var next = group.AdvanceConfirmedMany(groupResult);
        if (next.Any(o => !o.Price.Equals(SqlWriteValue.From(80d))))
            throw new Exception("Atomic purchase group missed a value.");
        var duplicate = Execute(group);
        if (!duplicate.AlreadyRecorded || duplicate.State != SqlWriteExecutionState.ConfirmedApplied ||
            Logs(targets[0].Item2, targets[^1].Item2) != beforeLogs + 32)
            throw new Exception("Atomic purchase duplicate replayed.");
        Pass("purchase_price_atomic32_set_based_receipts_audits_and_idempotence");

        var noop = Group(next, inputs);
        var unchanged = Execute(noop);
        Applied(unchanged);
        if (unchanged.Receipt is not { } exact || exact.Changes.Any(c => !c.Before.Equals(c.After)) ||
            Logs(targets[0].Item2, targets[^1].Item2) != beforeLogs + 32)
            throw new Exception("Purchase no-op group created audit or false change.");
        Pass("purchase_price_atomic32_noop_has_exact_receipts_without_audit");

        var undoGroup = group.CreateInverse(session, groupResult, Guid.NewGuid());
        var undoResult = Execute(undoGroup);
        Applied(undoResult);
        var actual = SqlPurchasePriceOriginal.ReadOriginals(cs, targets);
        if (actual.Where((o, i) => !o.Price.Equals(originals[i].Price) || !o.Formulas.Equals(originals[i].Formulas)).Any())
            throw new Exception("Atomic purchase undo lost exact original.");
        var groupRedo = undoGroup.CreateInverse(session, undoResult, Guid.NewGuid());
        Applied(Execute(groupRedo));
        Pass("purchase_price_atomic32_undo_and_redo_preserve_exact_originals");

        var staleGroup = Group(groupRedo.AdvanceConfirmedMany(SqlWriteExecutor.Reconcile(cs, groupRedo.Intent)),
            originals.ToDictionary(o => o.PositionId, _ => "90"));
        // A changed formula map in one member must reject the entire group.
        SeedFormula(id, """{"qty":"=9+9","purchase_price":"=40*2"}""");
        var beforeReject = Logs(targets[0].Item2, targets[^1].Item2);
        var rejectGroup = Execute(staleGroup);
        if (rejectGroup.State != SqlWriteExecutionState.Rejected || rejectGroup.Conflict is not null ||
            Logs(targets[0].Item2, targets[^1].Item2) != beforeReject ||
            SqlPurchasePriceOriginal.ReadOriginals(cs, targets).Any(o => !o.Price.Equals(SqlWriteValue.From(80d))))
            throw new Exception("Atomic purchase group leaked partial updates.");
        Pass("purchase_price_atomic32_dependency_conflict_rolls_back_whole_group");

        // A proven isolated purchase conflict can drain an independent note on the
        // same position (different field), using the existing FIFO and exact scopes.
        Applied(Execute(Create(Read(id), "100")));
        var queueOriginal = Read(id);
        var stalePrice = Create(queueOriginal, "101");
        Applied(Execute(Create(queueOriginal, "102", Guid.NewGuid())));
        var noteOriginal = SqlNoteWriteBaseline.ReadOriginal(cs, document, id);
        var noteIntent = noteOriginal.CreateIntent(Guid.NewGuid(), session, "independent queued note");
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch,
            prepared => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs, prepared))));
        var pendingPrice = queue.EnqueueScoped(SqlWriteExecutor.Prepare(stalePrice.Intent, stalePrice), gate.Reserve());
        var pendingNote = queue.EnqueueScoped(SqlWriteExecutor.Prepare(noteIntent, new SqlNoteWriteAdapter(noteOriginal)), gate.Reserve());
        hold.Dispose();
        var receipts = Task.WhenAll(pendingPrice, pendingNote).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        queue.WhenIdleAsync().GetAwaiter().GetResult();
        if (!receipts[0].IsolatedConflict || !receipts[1].Saved || !queue.Blocked ||
            !Read(id).Price.Equals(SqlWriteValue.From(102d)) ||
            SqlNoteWriteBaseline.ReadOriginal(cs, document, id).OriginalNote.Value is not "independent queued note")
            throw new Exception("Scoped FIFO serialized independent fields after price conflict.");
        Pass("purchase_price_conflict_preserves_independent_same_row_note_in_existing_fifo");

        SqlWriteFeedCursor cursor;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            cursor = SqlWriteNotificationFeed.CaptureCursor(conn, snapshot);
            _ = SqlNoteWriteBaseline.ReadOriginals(conn, snapshot, [(document, id), (document, id + 1)]);
            _ = SqlPurchasePriceOriginal.ReadOriginals(conn, snapshot, [(document, id), (document, id + 1)]);
            snapshot.Commit();
        }
        var view = new SqlNoteFeedView(document, [id, id + 1],
            SqlPositionFeedFields.Note | SqlPositionFeedFields.PurchasePrice);
        var publication = new SqlNoteFeedPublicationGate(view, cursor);
        publication.SetPending(id, SqlPositionFeedFields.Note, true);
        Applied(Execute(Create(Read(id), "120", Guid.NewGuid())));
        Applied(Execute(Create(Read(id), "60*2", Guid.NewGuid())));
        Note(id + 1, "other visible note");
        Note(id + 2, "outside visible note");

        SqlNoteFeedRefreshResult Refresh()
        {
            var ticket = publication.TryBegin() ?? throw new Exception("Missing mixed feed ticket.");
            using var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot);
            var result = SqlNoteFeedReadback.Read(conn, snapshot, ticket);
            snapshot.Commit();
            return result;
        }
        var refreshed = Refresh();
        if (refreshed.State != SqlNoteFeedRefreshState.Ready ||
            refreshed.Originals.Count != 1 || refreshed.Originals[0].PositionId != id + 1 ||
            refreshed.PurchasePrices.Count != 1 || refreshed.PurchasePrices[0].PositionId != id ||
            !refreshed.PurchasePrices[0].Price.Equals(SqlWriteValue.From(120d)) ||
            !publication.ConfirmPublished(refreshed))
            throw new Exception("Mixed refresh overwrote pending note or failed to coalesce price/formula addresses.");
        Pass("purchase_feed_refreshes_independent_price_and_other_note_without_touching_pending_note");

        publication.SetPending(id, SqlPositionFeedFields.Note, false);
        publication.SetPending(id, SqlPositionFeedFields.PurchasePrice, true);
        SeedFormula(id, """{"purchase_price":"=30*4"}""");
        var deferred = Refresh();
        var heldCursor = publication.Cursor;
        if (deferred.State != SqlNoteFeedRefreshState.DeferredPendingInput ||
            deferred.PurchasePrices.Count != 0 || !publication.Reject(deferred) ||
            !ReferenceEquals(heldCursor, publication.Cursor))
            throw new Exception("Formula-only notification advanced a pending price.");
        publication.SetPending(id, SqlPositionFeedFields.PurchasePrice, false);
        var retry = Refresh();
        if (retry.State != SqlNoteFeedRefreshState.Ready || retry.PurchasePrices.Count != 1 ||
            retry.Originals.Count != 0 ||
            !retry.PurchasePrices[0].Formulas.Equals(SqlWriteValue.From("""{"purchase_price":"=30*4"}""")) ||
            !publication.ConfirmPublished(retry))
            throw new Exception("Deferred formula-only change was lost.");
        publication.Close();
        Pass("purchase_feed_defers_formula_only_change_during_price_edit_and_replays_afterward");
        outcomes.AddRange(SqlPurchasePriceKeyChecks.Run(cs, epoch, session, document, row, setPhase));
        outcomes.AddRange(SqlPositionNumericChecks.Run(cs, epoch, session, document, row));
        return outcomes.ToArray();
    }

    internal sealed class FormulaProbe : ISqlWriteAdapter
    {
        public string Kind => "formula_probe";
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => new([
            new(new(SqlWriteEntity.Position, intent.Changes.Single().Target.Id, SqlWriteScopeRole.Field, "formulas"), SqlWriteLockMode.Exclusive)]);
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) { }
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
        {
            var change = intent.Changes.Single();
            using var cmd = new SqlCommand("""
                DECLARE @actual TABLE(b nvarchar(max),a nvarchar(max));
                UPDATE dbo.positions SET formulas=@after OUTPUT deleted.formulas,inserted.formulas INTO @actual
                WHERE id=@id AND ((formulas COLLATE Latin1_General_100_BIN2=@before COLLATE Latin1_General_100_BIN2
                 AND DATALENGTH(formulas)=DATALENGTH(@before)) OR (formulas IS NULL AND @before IS NULL));
                SELECT b,a FROM @actual;
                """, connection, transaction);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = change.Target.Id;
            cmd.Parameters.Add("@before", SqlDbType.NVarChar, -1).Value = change.Expected.Value ?? DBNull.Value;
            cmd.Parameters.Add("@after", SqlDbType.NVarChar, -1).Value = change.Desired.Value ?? DBNull.Value;
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) throw new InvalidOperationException("Formula fixture CAS failed.");
            return new(intent, [new(change.Target, SqlWriteValue.From(reader.IsDBNull(0) ? null : reader.GetValue(0)),
                SqlWriteValue.From(reader.IsDBNull(1) ? null : reader.GetValue(1)))]);
        }
    }
}
