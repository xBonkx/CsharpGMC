using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Uses the existing nonce-owned protocol fixture after SAFE mode checks.</summary>
internal static class SqlSystemSmrTransferChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        long otherDocument, otherRow;
        using (var read = new SqlCommand("""
            SELECT c.id,MIN(p.id) FROM dbo.contracts c JOIN dbo.systems sy ON sy.contract_id=c.id
            JOIN dbo.positions p ON p.system_id=sy.id WHERE c.id<>@document AND c.kind=N'kp' GROUP BY c.id;
            """, conn))
        {
            read.Parameters.Add("@document", SqlDbType.BigInt).Value = document;
            using var r = read.ExecuteReader();
            if (!r.Read()) throw new Exception("Second owned SMR transfer fixture missing.");
            otherDocument = SqlInteger.ReadInt64(r, 0);
            otherRow = SqlInteger.ReadInt64(r, 1);
            if (r.Read()) throw new Exception("Ambiguous SMR transfer fixture.");
        }
        using (var register = new SqlCommand("""
            INSERT dbo.gmc_write_adapters VALUES (N'smr_system_transfer',2,1),(N'smr_system_transfer_history',2,1);
            """, conn)) register.ExecuteNonQuery();
        var outcomes = new List<string>();
        var peer = Guid.NewGuid();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        SqlSystemSmrTransferOriginal Read() => SqlSystemSmrTransferOriginal.CaptureAsync(cs, otherDocument).GetAwaiter().GetResult();
        SqlSystemSmrTransferCommand Create(SqlSystemSmrTransferOriginal basis, Guid? actor = null) =>
            SqlSystemSmrTransferCommand.Create(basis, Guid.NewGuid(), actor ?? session, Guid.NewGuid());
        SqlWriteExecutionResult Execute(SqlSystemSmrTransferCommand command) => SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlWriteExecutionResult Applied(SqlWriteExecutionResult result)
        {
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("System SMR transfer failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
            return result;
        }
        void WorkSell(string input)
        {
            var command = SqlPurchasePriceKeyCommand.Create(
                SqlPurchasePriceOriginal.ReadOriginal(cs, otherDocument, otherRow, SqlPositionNumericField.WorkSell),
                Guid.NewGuid(), peer, input);
            Applied(SqlWriteExecutor.Execute(cs, command.Intent, command));
        }
        void Signed(bool old, bool next)
        {
            var intent = new SqlWriteIntent(Guid.NewGuid(), peer, "note_state_probe",
                [new(new(SqlWriteEntity.Contract, otherDocument, "locked"), SqlWriteValue.From(old), SqlWriteValue.From(next))],
                protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, intent, new SqlNoteAdapterChecks.StateProbeAdapter()));
        }
        void CheckCurrent(SqlSystemSmrTransferOriginal before, bool transferred)
        {
            var current = Read();
            if (!current.Identity.SmrMode.Equals(transferred ? SqlWriteValue.From("systems") : before.Identity.SmrMode) ||
                !before.SameSource(current))
                throw new Exception("Transfer mode/source evidence mismatch.");
            foreach (var e in current.Entries)
            {
                var old = before.Entries.Single(p => p.Id == e.Id);
                if (!e.Original.Equals(transferred ? SqlWriteValue.From((double)old.Amount) : old.Original))
                    throw new Exception("Transfer/undo system amount mismatch.");
            }
        }

        void RejectJournalMutation(SqlSystemSmrTransferOriginal before, bool alreadyTransferred)
        {
            var disturbed = Create(before);
            var system = before.Entries.Single().Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var refused = false;
            using (var fault = conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                var prepared = SqlWriteExecutor.Prepare(disturbed.Intent, disturbed);
                var prior = SqlWritePreparation.Read(conn, fault, prepared.ExecutionScope, disturbed.Intent,
                    admitMissing: true);
                if (prior.State != SqlWriteJournalState.NotRecorded)
                    throw new Exception("Fresh bulk SMR intent already had a receipt.");
                using var trigger = new SqlCommand($"""
                    CREATE TRIGGER dbo.s1_fixture_bulk_smr_journal_fault ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        UPDATE dbo.systems SET smr_amount=smr_amount+1 WHERE id={system}
                        AND EXISTS(SELECT 1 FROM inserted WHERE operation_id='{disturbed.Intent.OperationId:D}');
                    END;
                    """, conn, fault);
                trigger.ExecuteNonQuery();
                try { _ = disturbed.ApplyAndRecordBulk(conn, fault, disturbed.Intent); }
                catch (SqlWriteDependencyException ex) when
                    (ex.Message == "SMR transfer verification changed a selected system amount.")
                { refused = true; }
                finally { fault.Rollback(); }
            }
            CheckCurrent(before, alreadyTransferred);
            using var journal = new SqlCommand("SELECT COUNT(*) FROM dbo.gmc_write_operations WHERE operation_id=@operation", conn);
            journal.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = disturbed.Intent.OperationId;
            if (!refused || (int)journal.ExecuteScalar()! != 0)
                throw new Exception("Bulk SMR did not reject post-journal drift or roll back the provisional receipt.");
            Pass(alreadyTransferred ? "system_smr_transfer_noop_journal_drift_rejected"
                : "system_smr_transfer_changed_journal_drift_rejected");
        }

        var empty = Read();
        if (empty.Systems != 0 || empty.Identity.SmrMode.Value as string != "sum")
            throw new Exception("Expected unpriced second fixture after mode checks.");
        var noPriceRejected = false;
        try { _ = Create(empty); }
        catch (SqlWriteDependencyException) { noPriceRejected = true; }
        if (!noPriceRejected) throw new Exception("No-price transfer accepted.");
        Pass("system_smr_transfer_no_prices_rejects_without_write");

        WorkSell("12.5");
        var basis = Read();
        if (basis.Systems != 1 || basis.Total != 25m)
            throw new Exception("Unexpected initial system transfer source.");
        var transfer = Create(basis);
        var note = SqlNoteWriteBaseline.ReadOriginal(cs, otherDocument, otherRow);
        Applied(SqlWriteExecutor.Execute(cs, note.CreateIntent(Guid.NewGuid(), peer, "transfer independent note"),
            new SqlNoteWriteAdapter(note)));
        var foreign = SqlNoteWriteBaseline.ReadOriginal(cs, document, row);
        var foreignAdapter = new SqlNoteWriteAdapter(foreign);
        var foreignPlan = foreignAdapter.PrepareScope(foreign.CreateIntent(Guid.NewGuid(), peer, "foreign transfer scope"));
        var samePlan = new SqlNoteWriteAdapter(note).PrepareScope(note.CreateIntent(Guid.NewGuid(), peer, "same transfer scope"));
        var transferPlan = transfer.PrepareScope(transfer.Intent);
        if (!transferPlan.ConflictsWith(samePlan) || transferPlan.ConflictsWith(foreignPlan))
            throw new Exception("Transfer has wrong document scope.");
        // Compare prepared domain plans of real financial and logical
        // numeric commands, not just invented field keys. No extra DML.
        SqlWriteScopePlan Article(SqlTotalsArticle article, decimal amount)
        {
            var command = SqlTotalsArticleCommand.Create(basis.Identity, Guid.NewGuid(), peer,
                new Dictionary<SqlTotalsArticle, decimal?> { [article] = amount });
            return command.PrepareScope(command.Intent);
        }
        SqlWriteScopePlan Number(long doc, long position, SqlPositionNumericField field, string input)
        {
            var command = SqlPurchasePriceKeyCommand.Create(
                SqlPurchasePriceOriginal.ReadOriginal(cs, doc, position, field), Guid.NewGuid(), peer, input);
            return command.PrepareScope(command.Intent);
        }
        var cost = Article(SqlTotalsArticle.PnrCost, 3m);
        var otherCost = Article(SqlTotalsArticle.TransportCost, 4m);
        var sameCost = Article(SqlTotalsArticle.PnrCost, 5m);
        var amount = Article(SqlTotalsArticle.SmrAmount, 6m);
        var work = Number(otherDocument, otherRow, SqlPositionNumericField.WorkSell, "13");
        var quantity = Number(otherDocument, otherRow, SqlPositionNumericField.Quantity, "2+1");
        var foreignQuantity = Number(document, row, SqlPositionNumericField.Quantity, "2+1");
        if (cost.ConflictsWith(otherCost) || !cost.ConflictsWith(sameCost) ||
            cost.ConflictsWith(work) || amount.ConflictsWith(quantity) ||
            !transferPlan.ConflictsWith(cost) || !transferPlan.ConflictsWith(amount) ||
            !transferPlan.ConflictsWith(work) || !transferPlan.ConflictsWith(quantity) ||
            transferPlan.ConflictsWith(foreignQuantity))
            throw new Exception("Financial field independence or transfer source fence is incorrect.");
        var rev = SqlServerDatabase.Revision(conn);
        var financial = SqlFinancialArticleSnapshot.CaptureAsync(cs, checked((int)otherDocument),
            includePlanningRows: true, includeClientAmounts: true).GetAwaiter().GetResult();
        var gate = new SqlNoteFeedPublicationGate(financial.View, financial.Cursor);
        RejectJournalMutation(basis, alreadyTransferred: false);
        var ack = Applied(Execute(transfer));
        CheckCurrent(basis, true);
        if (ack.Receipt?.Changes.Count != 2 || SqlServerDatabase.Revision(conn) != rev ||
            !Applied(Execute(transfer)).AlreadyRecorded)
            throw new Exception("Transfer receipt/idempotency/revision failure.");
        var full = SqlServerCostTotals.SummaryAndTotals(conn, checked((int)otherDocument));
        if (full.Summary.DocumentTotals?.Smr != basis.Total)
            throw new Exception("Transfer not reflected in canonical document totals.");
        var ticket = gate.TryBegin()!;
        var refresh = financial.ReadNextAsync(cs, ticket).GetAwaiter().GetResult();
        if (refresh.Next is not null || refresh.Readback.State != SqlNoteFeedRefreshState.RequiresResync ||
            !gate.Reject(refresh.Readback) || !ReferenceEquals(gate.Cursor, financial.Cursor))
            throw new Exception("System transfer must invalidate old financial mode snapshot.");
        gate.Close();
        Pass("system_smr_transfer_atomic_mode_and_amount_receipt_no_revision_and_financial_resync");

        RejectJournalMutation(Read(), alreadyTransferred: true);
        var repeat = Create(Read());
        var repeatAck = Applied(Execute(repeat));
        if (repeatAck.Receipt!.Changes.Any(c => !c.Before.Equals(c.After)))
            throw new Exception("Repeat transfer changed a value.");
        var noOpUndoRejected = false;
        try { _ = repeat.CreateInverse(session, repeatAck, Guid.NewGuid()); }
        catch (InvalidOperationException) { noOpUndoRejected = true; }
        if (!noOpUndoRejected) throw new Exception("Repeat no-op created Undo.");
        var inverse = transfer.CreateInverse(session, ack, Guid.NewGuid());
        var undone = Applied(Execute(inverse));
        CheckCurrent(basis, false);
        var redo = inverse.CreateInverse(session, undone, Guid.NewGuid());
        var redone = Applied(Execute(redo));
        CheckCurrent(basis, true);
        if (!redo.MatchesReadbackScope(Read()))
            throw new Exception("Own transfer readback rejected its exact source.");
        var staleUndo = redo.CreateInverse(session, redone, Guid.NewGuid());
        WorkSell("13");
        if (redo.MatchesReadbackScope(Read()))
            throw new Exception("Transfer readback accepted a changed aggregate source.");
        var peerBasis = Read();
        var staleUndoResult = Execute(staleUndo);
        var afterRejectedUndo = Read();
        if (staleUndoResult.State != SqlWriteExecutionState.Rejected ||
            staleUndoResult.ErrorType != nameof(SqlWriteDependencyException) ||
            staleUndoResult.Receipt is not null ||
            !peerBasis.SameSource(afterRejectedUndo) ||
            !peerBasis.Identity.SmrMode.Equals(afterRejectedUndo.Identity.SmrMode) ||
            !peerBasis.Entries.SequenceEqual(afterRejectedUndo.Entries))
            throw new Exception("Stale transfer inverse overwrote the peer source or changed part of the transfer.");
        if (SqlWriteExecutor.Reconcile(cs, staleUndo.Intent).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Rejected transfer inverse did not prove absence of COMMIT.");
        WorkSell("12.5");
        if (Execute(staleUndo).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("A fenced stale inverse was replayed after its dependency was restored.");
        if (!redo.MatchesReadbackScope(Read()))
            throw new Exception("Transfer readback rejected restored aggregate source.");
        Applied(Execute(redo.CreateInverse(session, redone, Guid.NewGuid())));
        CheckCurrent(basis, false);
        Pass("system_smr_transfer_repeat_noop_and_own_atomic_undo_redo");

        var stale = Create(Read());
        WorkSell("13");
        var rejected = Execute(stale);
        if (rejected.State != SqlWriteExecutionState.Rejected ||
            rejected.ErrorType != nameof(SqlWriteDependencyException))
            throw new Exception("Changed work_sell source did not reject stale transfer.");
        if (SqlWriteExecutor.Reconcile(cs, stale.Intent).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Rejected transfer could not be fenced.");
        WorkSell("12.5");
        if (Execute(stale).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Fenced stale transfer replayed.");
        CheckCurrent(basis, false);
        Pass("system_smr_transfer_changed_source_rejected_and_fenced");

        var lostRace = Create(Read());
        var peerTransfer = Create(Read(), peer);
        var peerAck = Applied(Execute(peerTransfer));
        var lost = Execute(lostRace);
        if (lost.State != SqlWriteExecutionState.Rejected || lost.Conflict is not { Isolated: false } ||
            Read().Identity.SmrMode.Value as string != "systems")
            throw new Exception("Stale target transfer overwrote peer result.");
        Applied(Execute(peerTransfer.CreateInverse(peer, peerAck, Guid.NewGuid())));
        CheckCurrent(basis, false);
        Pass("system_smr_transfer_peer_target_conflict_is_nonisolated_atomic");

        var signed = Create(Read());
        Signed(false, true);
        try
        {
            if (Execute(signed).State != SqlWriteExecutionState.Rejected)
                throw new Exception("Signed transfer accepted.");
        }
        finally { Signed(true, false); }
        CheckCurrent(basis, false);
        WorkSell("");
        Pass("system_smr_transfer_signed_guard_preserves_amounts_and_mode");
        return outcomes.ToArray();
    }
}
