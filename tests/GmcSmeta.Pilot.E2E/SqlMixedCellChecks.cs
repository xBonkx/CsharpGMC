using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlMixedCellChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row, long procurementRow)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var register = new SqlCommand("""
            INSERT dbo.gmc_write_adapters VALUES (N'mixed_existing_cells',2,1),(N'mixed_existing_cells_history',2,1)
            """, conn)) register.ExecuteNonQuery();
        var outcomes = new List<string>();
        var id = row + 500;
        var peer = Guid.NewGuid();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        SqlNoteWriteBaseline Note(long target) => SqlNoteWriteBaseline.ReadOriginal(cs, document, target);
        SqlPurchasePriceOriginal Number(long target, SqlPositionNumericField field) =>
            SqlPurchasePriceOriginal.ReadOriginal(cs, document, target, field);
        SqlProcurementFieldOriginal Procurement(SqlProcurementField field) =>
            SqlProcurementFieldOriginal.ReadOriginals(cs, [(document, procurementRow)], field).Single();
        SqlWriteExecutionResult Execute(SqlMixedCellWriteCommand command) =>
            SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlWriteExecutionResult Applied(SqlWriteExecutionResult result)
        {
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Mixed cell operation failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
            return result;
        }
        void PeerNumber(long target, SqlPositionNumericField field, string input)
        {
            var command = SqlPurchasePriceKeyCommand.Create(Number(target, field), Guid.NewGuid(), peer, input);
            Applied(SqlWriteExecutor.Execute(cs, command.Intent, command));
        }
        void PeerNote(long target, string input)
        {
            var basis = Note(target);
            Applied(SqlWriteExecutor.Execute(cs, basis.CreateIntent(Guid.NewGuid(), peer, input), new SqlNoteWriteAdapter(basis)));
        }
        long Journal(Guid operation)
        {
            using var query = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@operation", conn);
            query.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operation;
            return (long)query.ExecuteScalar()!;
        }
        long NoteAudit(long target)
        {
            using var query = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'position' AND entity_id=@id", conn);
            query.Parameters.Add("@id", SqlDbType.BigInt).Value = target;
            return (long)query.ExecuteScalar()!;
        }

        // Capture every displayed original in one read-only snapshot before input.
        SqlMixedCellWriteCommand Initial()
        {
            using var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot);
            var position = SqlPositionFeedBootstrap.Capture(conn, snapshot, document, [id],
                SqlPositionFeedFields.Note | SqlPositionFeedFields.PurchasePrice);
            var procurement = SqlProcurementFeedBootstrap.Capture(conn, snapshot, document, [procurementRow],
                SqlPositionFeedFields.FactCost | SqlPositionFeedFields.InvoiceRef);
            snapshot.Commit();
            return SqlMixedCellWriteCommand.Create(Guid.NewGuid(), session, Guid.NewGuid(),
                [new(position.Notes.Single(), "mixed note")],
                [new(position.NumericOriginals.Single(), "12*3")],
                [new(procurement.Originals.Single(o => o.Field == SqlProcurementField.FactCost), "789,5"),
                 new(procurement.Originals.Single(o => o.Field == SqlProcurementField.InvoiceRef), "mixed invoice")]);
        }
        var originalNote = Note(id).OriginalNote;
        var originalPrice = Number(id, SqlPositionNumericField.PurchasePrice);
        var originalCost = Procurement(SqlProcurementField.FactCost).Value;
        var originalInvoice = Procurement(SqlProcurementField.InvoiceRef).Value;
        var group = Initial();
        SqlWriteFeedCursor cursor;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            cursor = SqlWriteNotificationFeed.CaptureCursor(conn, snapshot);
            snapshot.Commit();
        }
        var ack = Applied(Execute(group));
        if (ack.Receipt?.Changes.Count != 5 || Journal(group.Intent.OperationId) != 1 ||
            Note(id).OriginalNote.Value is not "mixed note" ||
            !Equals(Number(id, SqlPositionNumericField.PurchasePrice).Price.Value, 36d) ||
            !Equals(Procurement(SqlProcurementField.FactCost).Value.Value, 789.5d) ||
            Procurement(SqlProcurementField.InvoiceRef).Value.Value is not "mixed invoice")
            throw new Exception("Mixed group did not record one complete receipt.");
        var duplicate = Applied(Execute(group));
        if (!duplicate.AlreadyRecorded || Journal(group.Intent.OperationId) != 1)
            throw new Exception("Mixed group replay was not idempotent.");
        Pass("mixed_cell_one_outer_journal_and_duplicate_confirmation");

        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            var feed = SqlWriteNotificationFeed.Read(conn, snapshot, cursor);
            snapshot.Commit();
            if (feed.RequiresResync || feed.MoreInWindow || feed.Notifications.Count != 1 ||
                feed.Notifications[0].OperationId != group.Intent.OperationId ||
                !feed.Notifications[0].Targets.ToHashSet().SetEquals(ack.Receipt!.Changes
                    .Where(change => !change.Before.Equals(change.After)).Select(change => change.Target)))
                throw new Exception("Mixed commit did not publish one exact atomic invalidation.");
        }
        var reconciled = SqlWriteExecutor.Reconcile(cs, group.Intent);
        if (reconciled.State != SqlWriteExecutionState.ConfirmedApplied || !reconciled.AlreadyRecorded ||
            reconciled.Receipt?.Changes.Count != ack.Receipt!.Changes.Count)
            throw new Exception("Mixed group reconciliation lost committed evidence.");
        Pass("mixed_cell_atomic_notification_and_reconciliation_use_outer_operation");

        PeerNumber(id, SqlPositionNumericField.Quantity, "8*9");
        var undo = group.CreateInverse(session, ack, Guid.NewGuid());
        var undone = Applied(Execute(undo));
        var restoredPrice = Number(id, SqlPositionNumericField.PurchasePrice);
        if (!Note(id).OriginalNote.Equals(originalNote) || !restoredPrice.Price.Equals(originalPrice.Price) ||
            !restoredPrice.FormulaEvidence.Equals(originalPrice.FormulaEvidence) ||
            !Procurement(SqlProcurementField.FactCost).Value.Equals(originalCost) ||
            !Procurement(SqlProcurementField.InvoiceRef).Value.Equals(originalInvoice) ||
            !Equals(Number(id, SqlPositionNumericField.Quantity).Price.Value, 72d))
            throw new Exception("Mixed undo lost own exact values or a peer's formula key.");
        var redo = undo.CreateInverse(session, undone, Guid.NewGuid());
        Applied(Execute(redo));
        if (Note(id).OriginalNote.Value is not "mixed note" ||
            !Equals(Number(id, SqlPositionNumericField.Quantity).Price.Value, 72d))
            throw new Exception("Mixed redo did not preserve peer field.");
        Pass("mixed_cell_atomic_undo_redo_preserves_foreign_formula_key");

        // Numeric conflict occurs in Apply after the note DML was attempted.
        // The entire transaction including note audit must roll back.
        var stale = SqlMixedCellWriteCommand.Create(Guid.NewGuid(), session, Guid.NewGuid(),
            [new(Note(id), "must roll back")],
            [new(Number(id, SqlPositionNumericField.PurchasePrice), "44")]);
        PeerNumber(id, SqlPositionNumericField.PurchasePrice, "55");
        var auditBefore = NoteAudit(id);
        var rejected = Execute(stale);
        if (rejected.State != SqlWriteExecutionState.Rejected || rejected.Conflict is not { Isolated: false } ||
            Note(id).OriginalNote.Value is not "mixed note" || NoteAudit(id) != auditBefore ||
            !Equals(Number(id, SqlPositionNumericField.PurchasePrice).Price.Value, 55d) || Journal(stale.Intent.OperationId) != 0)
            throw new Exception("Mixed late conflict leaked an earlier mutation, audit or journal.");
        Pass("mixed_cell_late_numeric_conflict_rolls_back_earlier_note_and_audit");

        if (SqlWriteExecutor.Reconcile(cs, stale.Intent).State != SqlWriteExecutionState.ConfirmedFenced ||
            Execute(stale).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Rejected mixed group was replayed after its terminal fence.");
        Pass("mixed_cell_reconciled_missing_operation_cannot_be_replayed");

        // An unchanged constituent remains a guard in the inverse, not its own
        // standalone undo record. A foreign change to it rejects the whole undo.
        PeerNote(id, "unchanged guard");
        var noopPart = SqlMixedCellWriteCommand.Create(Guid.NewGuid(), session, Guid.NewGuid(),
            [new(Note(id), "unchanged guard")],
            [new(Number(id, SqlPositionNumericField.PurchasePrice), "66")]);
        var noopAck = Applied(Execute(noopPart));
        var guardedInverse = noopPart.CreateInverse(session, noopAck, Guid.NewGuid());
        PeerNote(id, "peer changed guard");
        var guardRefusal = Execute(guardedInverse);
        if (guardRefusal.State != SqlWriteExecutionState.Rejected ||
            !Equals(Number(id, SqlPositionNumericField.PurchasePrice).Price.Value, 66d) ||
            Note(id).OriginalNote.Value is not "peer changed guard")
            throw new Exception("Unchanged subguard was lost by mixed inverse.");
        Pass("mixed_cell_inverse_retains_unchanged_constituent_guard");

        // Admission is checked for each constituent, even if the outer kind is
        // enabled. Recorded outcomes remain readable after disable.
        var disabled = SqlMixedCellWriteCommand.Create(Guid.NewGuid(), session, Guid.NewGuid(),
            [new(Note(id), "not admitted")],
            [new(Number(id, SqlPositionNumericField.PurchasePrice), "77")]);
        void SetEnabled(bool enabled)
        {
            using var update = new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@enabled WHERE kind=N'position_purchase_price_key'", conn);
            update.Parameters.Add("@enabled", SqlDbType.Bit).Value = enabled;
            if (update.ExecuteNonQuery() != 1) throw new Exception("Missing fixture adapter.");
        }
        SetEnabled(false);
        try
        {
            if (Execute(disabled).State != SqlWriteExecutionState.Rejected ||
                Journal(disabled.Intent.OperationId) != 0 || Note(id).OriginalNote.Value is not "peer changed guard" ||
                !Applied(Execute(noopPart)).AlreadyRecorded)
                throw new Exception("Constituent admission or recorded-evidence path was bypassed.");
        }
        finally { SetEnabled(true); }
        Pass("mixed_cell_disabled_constituent_rejects_new_group_but_keeps_existing_evidence");

        try
        {
            _ = SqlMixedCellWriteCommand.Create(Guid.NewGuid(), session, Guid.NewGuid(),
                numbers: [new(Number(id, SqlPositionNumericField.Quantity), "2"),
                    new(Number(id, SqlPositionNumericField.SalePrice), "3")]);
            throw new Exception("Overlapping physical formula scope accepted.");
        }
        catch (ArgumentException) { }
        try
        {
            _ = SqlMixedCellWriteCommand.Create(Guid.NewGuid(), session, Guid.NewGuid(),
                procurements: [new(Procurement(SqlProcurementField.OrderRef), "overlap"),
                    new(Procurement(SqlProcurementField.Stage), "plan")]);
            throw new Exception("Overlapping procurement companion accepted.");
        }
        catch (ArgumentException) { }
        Pass("mixed_cell_physical_formula_and_companion_overlap_rejected_before_sql");

        var ids = Enumerable.Range(510, 16).Select(i => row + i).ToArray();
        SqlPositionFeedBootstrap batchBasis;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            batchBasis = SqlPositionFeedBootstrap.Capture(conn, snapshot, document, ids,
                SqlPositionFeedFields.Note | SqlPositionFeedFields.PurchasePrice);
            snapshot.Commit();
        }
        var batch = SqlMixedCellWriteCommand.Create(Guid.NewGuid(), session, Guid.NewGuid(),
            batchBasis.Notes.Select(o => new SqlMixedCellWriteCommand.NoteEdit(o, "mixed32 " + o.PositionId)),
            batchBasis.NumericOriginals.Select(o => new SqlMixedCellWriteCommand.NumericEdit(o, "123")));
        var batchAck = Applied(Execute(batch));
        if (batchAck.Receipt?.Changes.Count != 48 || Journal(batch.Intent.OperationId) != 1)
            throw new Exception("32-cell mixed paste receipt incomplete.");
        Applied(Execute(batch.CreateInverse(session, batchAck, Guid.NewGuid())));
        if (batchBasis.Notes.Any(o => !Note(o.PositionId).OriginalNote.Equals(o.OriginalNote)) ||
            batchBasis.NumericOriginals.Any(o => !Number(o.PositionId, o.Field).Price.Equals(o.Price)))
            throw new Exception("32-cell mixed paste inverse incomplete.");
        Pass("mixed_cell_32_logical_cells_share_one_atomic_receipt_and_inverse");

        // Use the existing FIFO consumer and the real reservations, not a second
        // queue. A mixed conflict is conservative until full isolation is proven.
        var queueGroup = SqlMixedCellWriteCommand.Create(Guid.NewGuid(), session, Guid.NewGuid(),
            [new(Note(id), "queued mixed")],
            [new(Number(id, SqlPositionNumericField.PurchasePrice), "88")]);
        PeerNumber(id, SqlPositionNumericField.PurchasePrice, "99");
        var laterOriginal = Note(id + 1);
        var later = laterOriginal.CreateIntent(Guid.NewGuid(), session, "retain queued independent input");
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch,
            prepared => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs, prepared))));
        var first = queue.EnqueueScoped(SqlWriteExecutor.Prepare(queueGroup.Intent, queueGroup), gate.Reserve());
        var second = queue.EnqueueScoped(SqlWriteExecutor.Prepare(later, new SqlNoteWriteAdapter(laterOriginal)), gate.Reserve());
        hold.Dispose();
        var receipts = Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        queue.WhenIdleAsync().GetAwaiter().GetResult();
        if (receipts.Any(receipt => receipt.Saved || receipt.UnknownCommit) || !queue.Blocked ||
            !ReferenceEquals(receipts[0].ScopedIntent, queueGroup.Intent) ||
            !ReferenceEquals(receipts[1].ScopedIntent, later) ||
            !Note(id + 1).OriginalNote.Equals(laterOriginal.OriginalNote))
            throw new Exception("Mixed queue conflict allowed unproven continuation.");
        Pass("mixed_cell_existing_fifo_stops_conservatively_after_unproven_conflict");
        return outcomes.ToArray();
    }
}
