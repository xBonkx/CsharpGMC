using System.Data;
using System.Text.Json.Nodes;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlPositionNumericChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var register = new SqlCommand("""
            INSERT dbo.gmc_write_adapters VALUES
              (N'position_qty_key',2,1),(N'position_qty_key_history',2,1),
              (N'position_price_key',2,1),(N'position_price_key_history',2,1),
              (N'position_work_price_key',2,1),(N'position_work_price_key_history',2,1)
            """, conn)) register.ExecuteNonQuery();

        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        var id = row + 46;
        var peer = Guid.NewGuid();
        SqlPurchasePriceOriginal Read(long target, SqlPositionNumericField field) =>
            SqlPurchasePriceOriginal.ReadOriginal(cs, document, target, field);
        SqlPurchasePriceKeyCommand Create(SqlPurchasePriceOriginal original, string input, Guid? actor = null) =>
            SqlPurchasePriceKeyCommand.Create(original, Guid.NewGuid(), actor ?? session, input);
        SqlWriteExecutionResult Execute(SqlPurchasePriceKeyCommand command) =>
            SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlWriteExecutionResult Applied(SqlWriteExecutionResult result)
        {
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Numeric command failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
            return result;
        }
        void RequireValue(long target, SqlPositionNumericField field, double expected, string? formula)
        {
            var original = Read(target, field);
            if (!original.Price.Equals(SqlWriteValue.From(expected)))
                throw new Exception("Numeric value mismatch: " + field);
            var map = JsonNode.Parse((string)original.Formulas.Value!)!.AsObject();
            if (map[SqlPositionNumericPolicy.Column(field)]?.GetValue<string>() != formula)
                throw new Exception("Numeric formula mismatch: " + field);
        }

        // Two real numeric adapters use the same displayed SQL state. The peer
        // changes a different numeric field before the queued command dispatches.
        var quantity = Create(Read(id, SqlPositionNumericField.Quantity), "2*3");
        var sale = Create(Read(id, SqlPositionNumericField.SalePrice), "7*8", peer);
        Applied(Execute(sale));
        var quantityAck = Applied(Execute(quantity));
        RequireValue(id, SqlPositionNumericField.Quantity, 6, "=2*3");
        RequireValue(id, SqlPositionNumericField.SalePrice, 56, "=7*8");
        Applied(Execute(Create(Read(id, SqlPositionNumericField.WorkPrice), "5*6", peer)));
        Applied(Execute(quantity.CreateInverse(session, quantityAck, Guid.NewGuid())));
        RequireValue(id, SqlPositionNumericField.SalePrice, 56, "=7*8");
        RequireValue(id, SqlPositionNumericField.WorkPrice, 30, "=5*6");
        Pass("numeric_real_quantity_sale_and_work_commands_preserve_foreign_fields_on_save_and_undo");

        // A proven single-field conflict stops new admissions but must not stop
        // an already-reserved independent numeric key on the same row.
        Applied(Execute(Create(Read(id, SqlPositionNumericField.Quantity), "10")));
        var originalQty = Read(id, SqlPositionNumericField.Quantity);
        var rejected = Create(originalQty, "11");
        var independent = Create(Read(id, SqlPositionNumericField.SalePrice), "60");
        Applied(Execute(Create(originalQty, "12", peer)));
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch,
            prepared => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs, prepared))));
        var first = queue.EnqueueScoped(SqlWriteExecutor.Prepare(rejected.Intent, rejected), gate.Reserve());
        var second = queue.EnqueueScoped(SqlWriteExecutor.Prepare(independent.Intent, independent), gate.Reserve());
        hold.Dispose();
        var receipts = Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        queue.WhenIdleAsync().GetAwaiter().GetResult();
        if (!receipts[0].IsolatedConflict || !receipts[1].Saved || !queue.Blocked)
            throw new Exception("Logical numeric FIFO did not drain independent field after confirmed conflict.");
        RequireValue(id, SqlPositionNumericField.Quantity, 12, null);
        RequireValue(id, SqlPositionNumericField.SalePrice, 60, null);
        Pass("numeric_fifo_continues_different_formula_key_after_confirmed_same_row_conflict");

        // Same physical JSON lock remains required at SQL execution, and raw-map
        // candidates cannot exploit the logical dependency exemption.
        var priceOriginal = Read(id, SqlPositionNumericField.PurchasePrice);
        var raw = SqlPurchasePriceWriteCommand.Create(priceOriginal, Guid.NewGuid(), session, "111");
        var logical = Create(Read(id, SqlPositionNumericField.Quantity), "13");
        if (!raw.PrepareScope(raw.Intent).ConflictsWith(logical.PrepareScope(logical.Intent)))
            throw new Exception("Numeric and raw adapters lost physical serialization scope.");
        var proof = new SqlWriteBurstPolicy(session, epoch);
        using var one = gate.Reserve();
        using var two = gate.Reserve();
        var old = SqlWriteExecutor.Prepare(rejected.Intent, rejected);
        if (proof.BeforeNext(old, one) != SqlWriteBurstDecision.Dispatch)
            throw new Exception("Policy fixture admission failed.");
        proof.Observe(old, new(SqlWriteExecutionState.Rejected,
            conflict: new(new(SqlWriteEntity.Position, id, "qty"), SqlWriteValue.From(10d),
                SqlWriteValue.From(12d), SqlWriteValue.From(11d), true)));
        if (proof.BeforeNext(SqlWriteExecutor.Prepare(raw.Intent, raw), two) != SqlWriteBurstDecision.PreserveOverlappingInput)
            throw new Exception("Raw map bypassed logical continuation guard.");
        Pass("numeric_fifo_never_relaxes_raw_map_or_physical_sql_lock");

        // Signed documents preserve only the existing purchase-price exception.
        var staleUnsigned = Create(Read(id, SqlPositionNumericField.WorkPrice), "31");
        void Sign(bool before, bool after)
        {
            var sign = new SqlWriteIntent(Guid.NewGuid(), peer, "note_state_probe",
                [new(new(SqlWriteEntity.Contract, document, "locked"), SqlWriteValue.From(before), SqlWriteValue.From(after))],
                protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, sign, new SqlNoteAdapterChecks.StateProbeAdapter()));
        }
        Sign(false, true);
        try
        {
            if (Execute(staleUnsigned).State != SqlWriteExecutionState.Rejected)
                throw new Exception("Signed work price accepted stale unsigned command.");
            foreach (var field in new[] { SqlPositionNumericField.Quantity, SqlPositionNumericField.SalePrice, SqlPositionNumericField.WorkPrice })
            {
                try { _ = Read(id, field); throw new Exception("Signed numeric baseline was exposed: " + field); }
                catch (SqlWriteDependencyException) { }
            }
            Applied(Execute(Create(Read(id, SqlPositionNumericField.PurchasePrice), "121")));
        }
        finally { Sign(true, false); }
        Pass("numeric_signed_gate_preserves_purchase_price_exception_only");

        // Coalesced mixed projection: one row, one shared raw map, three numeric originals.
        SqlPositionFeedBootstrap bootstrap;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            bootstrap = SqlPositionFeedBootstrap.Capture(conn, snapshot, document, [id], SqlPositionFeedFields.All);
            snapshot.Commit();
        }
        if (bootstrap.Notes.Count != 1 || bootstrap.NumericOriginals.Count != 6 ||
            bootstrap.Notes[0].PositionId != id ||
            bootstrap.NumericOriginals.Any(o => o.PositionId != id || o.ProtocolEpoch != bootstrap.Cursor.ProtocolEpoch) ||
            bootstrap.NumericOriginals.Select(o => o.Field).Distinct().Count() != 6 ||
            !bootstrap.NumericOriginals.Single(o => o.Field == SqlPositionNumericField.Quantity).Price.Equals(SqlWriteValue.From(12d)))
            throw new Exception("Mixed bootstrap did not capture all exact displayed originals.");
        Pass("position_bootstrap_captures_note_six_numeric_fields_and_cursor_together");
        var publication = new SqlNoteFeedPublicationGate(bootstrap.View, bootstrap.Cursor);
        publication.SetPending(id, SqlPositionFeedFields.Quantity, true);
        Applied(Execute(Create(Read(id, SqlPositionNumericField.SalePrice), "65", peer)));
        Applied(Execute(Create(Read(id, SqlPositionNumericField.WorkPrice), "7*9", peer)));
        Applied(Execute(Create(Read(id, SqlPositionNumericField.PurchasePrice), "15*9", peer)));
        var ticket = publication.TryBegin() ?? throw new Exception("Missing mixed numeric ticket.");
        SqlNoteFeedRefreshResult refresh;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            refresh = SqlNoteFeedReadback.Read(conn, snapshot, ticket);
            snapshot.Commit();
        }
        if (refresh.State != SqlNoteFeedRefreshState.Ready || refresh.Originals.Count != 0 ||
            refresh.NumericOriginals.Count != 3 || refresh.NumericOriginals.Any(o => o.Field == SqlPositionNumericField.Quantity) ||
            refresh.NumericOriginals.Any(o => !ReferenceEquals(o.Formulas, refresh.NumericOriginals[0].Formulas)) ||
            !publication.ConfirmPublished(refresh))
            throw new Exception("Mixed numeric projection duplicated map or overwrote pending quantity.");
        publication.Close();
        Pass("numeric_mixed_feed_reads_one_shared_map_and_preserves_pending_quantity");

        // A signed narrow KP permits purchase-only bootstrap, but a mixed
        // projection must not quietly expose the prohibited unsigned fields.
        Sign(false, true);
        try
        {
            var signed = SqlPositionFeedBootstrap.CaptureAsync(cs, document, [id],
                SqlPositionFeedFields.PurchasePrice).GetAwaiter().GetResult();
            if (signed.Notes.Count != 0 || signed.NumericOriginals.Count != 1 ||
                signed.NumericOriginals[0].Field != SqlPositionNumericField.PurchasePrice)
                throw new Exception("Signed purchase-only projection incomplete.");
            try
            {
                _ = SqlPositionFeedBootstrap.CaptureAsync(cs, document, [id],
                    SqlPositionFeedFields.Note | SqlPositionFeedFields.PurchasePrice).GetAwaiter().GetResult();
                throw new Exception("Signed mixed projection was exposed.");
            }
            catch (SqlWriteDependencyException) { }
        }
        finally { Sign(true, false); }
        Pass("position_bootstrap_signed_purchase_only_and_mixed_rejection");

        var empty = SqlPositionFeedBootstrap.CaptureAsync(cs, document, [],
            SqlPositionFeedFields.All).GetAwaiter().GetResult();
        if (empty.Notes.Count != 0 || empty.NumericOriginals.Count != 0 || empty.Cursor.ProtocolEpoch != epoch)
            throw new Exception("Empty position bootstrap lost validated cursor.");
        Pass("position_bootstrap_empty_view_keeps_validated_cursor_without_original_query");

        // A 2500-row synthetic fixture supplies enough ordinary positions for
        // a real multi-batch projection; choose a region outside the small probes.
        var largeIds = new List<long>();
        using (var select = new SqlCommand("""
            SELECT TOP(300) p.id FROM dbo.positions p
            JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@document AND p.id>=@first AND p.parent_id IS NULL
              AND p.stage_src IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)
            ORDER BY p.id;
            """, conn))
        {
            select.Parameters.Add("@document", SqlDbType.Int).Value = document;
            select.Parameters.Add("@first", SqlDbType.BigInt).Value = row + 100;
            using var reader = select.ExecuteReader();
            while (reader.Read()) largeIds.Add(SqlInteger.ReadInt64(reader, 0));
        }
        if (largeIds.Count != 300) throw new Exception("Large position fixture insufficient.");
        var large = SqlPositionFeedBootstrap.CaptureLargeAsync(cs, document, largeIds,
            SqlPositionFeedFields.Note | SqlPositionFeedFields.PurchasePrice).GetAwaiter().GetResult();
        if (!large.Notes.Select(o => o.PositionId).SequenceEqual(largeIds) ||
            !large.NumericOriginals.Select(o => o.PositionId).SequenceEqual(largeIds) ||
            large.NumericOriginals.Any(o => o.ProtocolEpoch != large.Cursor.ProtocolEpoch))
            throw new Exception("Multi-batch bootstrap lost identity, order or epoch.");
        var lastOriginal = large.NumericOriginals[^1];
        var desired = Equals(lastOriginal.Price.Value, 4321d) ? "4322" : "4321";
        Applied(Execute(Create(lastOriginal, desired, peer)));
        var largeGate = new SqlNoteFeedPublicationGate(large.View, large.Cursor);
        var largeTicket = largeGate.TryBegin() ?? throw new Exception("Missing large-view ticket.");
        SqlNoteFeedRefreshResult largeRefresh;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            largeRefresh = SqlNoteFeedReadback.Read(conn, snapshot, largeTicket);
            snapshot.Commit();
        }
        if (largeRefresh.State != SqlNoteFeedRefreshState.Ready ||
            largeRefresh.Originals.Count != 0 || largeRefresh.NumericOriginals.Count != 1 ||
            largeRefresh.NumericOriginals[0].PositionId != largeIds[^1] ||
            largeRefresh.NumericOriginals[0].Price.Equals(lastOriginal.Price) ||
            !largeGate.ConfirmPublished(largeRefresh))
            throw new Exception("Large-view refresh did not stay scoped to the peer's changed field.");
        largeGate.Close();
        Pass("position_large_bootstrap_and_one_field_scoped_peer_refresh");

        try
        {
            _ = SqlPositionFeedBootstrap.CaptureLargeAsync(cs, document,
                largeIds.Take(128).Append(long.MaxValue),
                SqlPositionFeedFields.Note | SqlPositionFeedFields.PurchasePrice).GetAwaiter().GetResult();
            throw new Exception("Later missing row produced a partial bootstrap.");
        }
        catch (SqlWriteDependencyException) { }
        Pass("position_large_bootstrap_missing_later_batch_rejects_entire_projection");

        var targets = Enumerable.Range(46, 8).Select(i => ((long)document, row + i)).ToArray();
        var originals = SqlPurchasePriceOriginal.ReadOriginals(cs, targets, SqlPositionNumericField.WorkPrice);
        var group = SqlPurchasePriceKeyCommand.CreateGroup(originals.Reverse(), Guid.NewGuid(), session,
            originals.ToDictionary(o => o.PositionId, _ => "9*9"), Guid.NewGuid());
        var groupAck = Applied(Execute(group));
        if (groupAck.Receipt?.Changes.Count != 16) throw new Exception("Numeric batch receipt incomplete.");
        foreach (var target in targets) RequireValue(target.Item2, SqlPositionNumericField.WorkPrice, 81, "=9*9");
        Applied(Execute(group.CreateInverse(session, groupAck, Guid.NewGuid())));
        var restored = SqlPurchasePriceOriginal.ReadOriginals(cs, targets, SqlPositionNumericField.WorkPrice);
        if (restored.Where((o, i) => !o.Price.Equals(originals[i].Price) ||
            !SqlFormulaKeyEvidence.Read(o.Formulas, "work_price").Equals(SqlFormulaKeyEvidence.Read(originals[i].Formulas, "work_price"))).Any())
            throw new Exception("Numeric group inverse failed.");
        Pass("numeric_work_group_uses_shared_set_based_writer_and_own_inverse");

        // A linked/structural change after display must fail closed instead of
        // applying the narrow scalar adapter to an area/child calculation.
        var staleQty = Create(Read(id, SqlPositionNumericField.Quantity), "99");
        var beforeQty = Read(id, SqlPositionNumericField.Quantity).Price;
        void Children(bool before, bool after)
        {
            var intent = new SqlWriteIntent(Guid.NewGuid(), peer, "note_state_probe",
                [new(new(SqlWriteEntity.Position, id, "has_children"), SqlWriteValue.From(before), SqlWriteValue.From(after))],
                protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, intent, new SqlNoteAdapterChecks.StateProbeAdapter()));
        }
        Children(false, true);
        try
        {
            var refusal = Execute(staleQty);
            if (refusal.State != SqlWriteExecutionState.Rejected || refusal.Conflict is not null)
                throw new Exception("New area/child scope was treated as independent quantity edit.");
            try { _ = Read(id, SqlPositionNumericField.Quantity); throw new Exception("Linked original exposed."); }
            catch (SqlWriteDependencyException) { }
        }
        finally { Children(true, false); }
        if (!Read(id, SqlPositionNumericField.Quantity).Price.Equals(beforeQty))
            throw new Exception("Rejected structural change modified quantity.");
        Pass("numeric_new_child_dependency_rejects_stale_quantity_without_mutation");

        // Real concurrent connections: while one transaction holds row A's
        // physical map scope, another field of A can wait, but B must progress.
        var heldQty = Create(Read(id, SqlPositionNumericField.Quantity), "11*2");
        var sameRowSale = Create(Read(id, SqlPositionNumericField.SalePrice), "12*3", peer);
        var otherRowWork = Create(Read(id + 1, SqlPositionNumericField.WorkPrice), "13*4", Guid.NewGuid());
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var held = Task.Run(() => SqlWriteExecutor.Execute(cs, heldQty.Intent,
                new SqlWriteAdmissionChecks.HeldProbeAdapter(heldQty, entered, release)));
            Task<SqlWriteExecutionResult>? same = null;
            Task<SqlWriteExecutionResult>? other = null;
            try
            {
                if (!entered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Numeric held scope was not acquired.");
                same = Task.Run(() => Execute(sameRowSale));
                other = Task.Run(() => Execute(otherRowWork));
                if (!other.Wait(TimeSpan.FromSeconds(5)) || other.Result.State != SqlWriteExecutionState.ConfirmedApplied)
                    throw new Exception("Held numeric row blocked unrelated row.");
            }
            finally
            {
                release.Set();
                if (!held.Wait(TimeSpan.FromSeconds(10)) || same is not null && !same.Wait(TimeSpan.FromSeconds(10)) ||
                    other is not null && !other.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Concurrent numeric tasks did not complete.");
            }
            Applied(held.Result);
            Applied(same!.Result);
        }
        RequireValue(id, SqlPositionNumericField.Quantity, 22, "=11*2");
        RequireValue(id, SqlPositionNumericField.SalePrice, 36, "=12*3");
        RequireValue(id + 1, SqlPositionNumericField.WorkPrice, 52, "=13*4");
        Pass("numeric_concurrent_connections_preserve_both_same_row_keys_and_progress_other_row");
        outcomes.AddRange(SqlSummaryPlanningChecks.Run(cs, epoch, session, document, row));
        return outcomes.ToArray();
    }
}
