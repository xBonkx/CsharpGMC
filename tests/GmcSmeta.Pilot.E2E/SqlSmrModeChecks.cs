using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Only the existing nonce-owned two-contract protocol fixture.
/// The second synthetic contract has zero work prices and stored SMR.</summary>
internal static class SqlSmrModeChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using var peerConn = new SqlConnection(cs);
        peerConn.Open();
        long otherDocument, otherRow;
        using (var read = new SqlCommand("""
            SELECT c.id,MIN(p.id) FROM dbo.contracts c
            JOIN dbo.systems sy ON sy.contract_id=c.id
            JOIN dbo.positions p ON p.system_id=sy.id
            WHERE c.id<>@document AND c.kind=N'kp' GROUP BY c.id;
            """, conn))
        {
            read.Parameters.Add("@document", SqlDbType.BigInt).Value = document;
            using var r = read.ExecuteReader();
            if (!r.Read()) throw new Exception("Second owned SMR fixture missing.");
            otherDocument = SqlInteger.ReadInt64(r, 0);
            otherRow = SqlInteger.ReadInt64(r, 1);
            if (r.Read()) throw new Exception("Ambiguous second SMR fixture.");
        }
        using (var register = new SqlCommand("""
            INSERT dbo.gmc_write_adapters VALUES (N'smr_mode_safe',2,1),(N'smr_mode_safe_history',2,1);
            """, conn)) register.ExecuteNonQuery();

        var results = new List<string>();
        var peer = Guid.NewGuid();
        void Pass(string name) { results.Add(name); Console.WriteLine("PASS " + name); }
        SqlSmrModeOriginal Read() => SqlSmrModeOriginal.CaptureAsync(cs, otherDocument).GetAwaiter().GetResult();
        SqlWriteExecutionResult Execute(SqlSmrModeCommand command) => SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlWriteExecutionResult Applied(SqlWriteExecutionResult result)
        {
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("SMR operation failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
            return result;
        }
        void Article(SqlTotalsArticle field, decimal? amount)
        {
            var original = SqlTotalsArticleOriginal.CaptureAsync(cs, otherDocument).GetAwaiter().GetResult();
            var command = SqlTotalsArticleCommand.Create(original, Guid.NewGuid(), peer,
                new Dictionary<SqlTotalsArticle, decimal?> { [field] = amount });
            Applied(SqlWriteExecutor.Execute(cs, command.Intent, command));
        }
        void Note(long contract, long id, string input)
        {
            var original = SqlNoteWriteBaseline.ReadOriginal(cs, contract, id);
            Applied(SqlWriteExecutor.Execute(cs, original.CreateIntent(Guid.NewGuid(), peer, input), new SqlNoteWriteAdapter(original)));
        }
        // First result set is the same exact narrow KP guard as the standalone
        // article read. A missing target must fail before returning any preview.
        try
        {
            _ = SqlSmrModeOriginal.CaptureAsync(cs, long.MaxValue).GetAwaiter().GetResult();
            throw new Exception("Missing document returned scoped SMR evidence.");
        }
        catch (SqlWriteDependencyException) { }
        using (var ordinary = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                _ = SqlSmrModeOriginal.Capture(conn, ordinary, otherDocument);
                throw new Exception("SMR preview accepted a non-Snapshot transaction.");
            }
            catch (InvalidOperationException) { }
            ordinary.Rollback();
        }
        Pass("smr_mode_batched_capture_requires_existing_narrow_document_and_snapshot");
        var original = Read();
        if (original.ProtocolEpoch != epoch || original.Snapshot.CurrentMode != "sum" || !original.Preview("pos").Allowed ||
            original.Snapshot.StoredSmrAmount != 0m || original.Snapshot.PositionSmrAmount != 0m)
            throw new Exception("Second fixture is not the expected zero-money SAFE mode case.");
        var switchToPos = SqlSmrModeCommand.Create(original, Guid.NewGuid(), session, "pos");
        var modePlan = switchToPos.PrepareScope(switchToPos.Intent);
        var sameRow = SqlNoteWriteBaseline.ReadOriginal(cs, otherDocument, otherRow);
        var sameAdapter = new SqlNoteWriteAdapter(sameRow);
        var samePlan = sameAdapter.PrepareScope(sameRow.CreateIntent(Guid.NewGuid(), peer, "same contract probe"));
        var foreignRow = SqlNoteWriteBaseline.ReadOriginal(cs, document, row);
        var foreignAdapter = new SqlNoteWriteAdapter(foreignRow);
        var foreignPlan = foreignAdapter.PrepareScope(foreignRow.CreateIntent(Guid.NewGuid(), peer, "foreign contract probe"));
        if (!modePlan.ConflictsWith(samePlan) || modePlan.ConflictsWith(foreignPlan))
            throw new Exception("SMR mode scope has wrong contract dependency boundary.");
        using (var hold = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, hold, modePlan, 0);
            using (var independent = peerConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteScopeLocks.Acquire(peerConn, independent, foreignPlan, 0);
                independent.Rollback();
            }
            using (var blocked = peerConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                try
                {
                    SqlWriteScopeLocks.Acquire(peerConn, blocked, samePlan, 0);
                    throw new Exception("Same contract write acquired scope during mode switch.");
                }
                catch (SqlWriteScopeLockException ex) when (ex.ReturnCode == -1) { }
                finally { blocked.Rollback(); }
            }
            hold.Rollback();
        }
        Pass("smr_mode_contract_scope_excludes_same_document_not_foreign_document");

        // A peer may change an irrelevant note or article after the preview.
        // The SAFE evidence, not the global revision or whole document, governs.
        Note(otherDocument, otherRow, "mode independent note");
        Article(SqlTotalsArticle.OtherCost, 117m);
        var beforeRevision = SqlServerDatabase.Revision(conn);
        var ack = Applied(Execute(switchToPos));
        if (Read().Snapshot.CurrentMode != "pos" || ack.Receipt?.Changes.Count != 1 ||
            SqlServerDatabase.Revision(conn) != beforeRevision)
            throw new Exception("Scoped mode switch altered global revision or receipt scope.");
        var duplicate = Applied(Execute(switchToPos));
        if (!duplicate.AlreadyRecorded) throw new Exception("Duplicate mode switch reapplied.");
        var history = switchToPos.CreateInverse(session, ack, Guid.NewGuid());
        var undone = Applied(Execute(history));
        if (Read().Snapshot.CurrentMode != "sum") throw new Exception("Own mode inverse failed.");
        Applied(Execute(history.CreateInverse(session, undone, Guid.NewGuid())));
        if (Read().Snapshot.CurrentMode != "pos" ||
            !SqlTotalsArticleOriginal.CaptureAsync(cs, otherDocument).GetAwaiter().GetResult()
                .Value(SqlTotalsArticle.OtherCost).Equals(SqlWriteValue.From(117d)))
            throw new Exception("Mode redo lost independent article.");
        var restore = SqlSmrModeCommand.Create(Read(), Guid.NewGuid(), session, "sum");
        Applied(Execute(restore));
        Pass("smr_mode_safe_write_receipt_duplicate_undo_redo_preserve_independent_data");

        // A mode-only operation must reject collateral native changes made
        // by business/audit triggers, even if its own mode receipt is exact.
        // Install the fault AFTER normal admission, only inside a rollback-only
        // transaction in the existing owned protocol fixture.
        SqlSmrModeOriginal ReadCollateral()
        {
            using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
            var captured = SqlSmrModeOriginal.Read(conn, tx, otherDocument, captureCollateral: true);
            tx.Rollback();
            return captured;
        }
        foreach (var witness in new[] { "discount", "system", "material", "vat" })
        {
            var before = ReadCollateral();
            var attempt = SqlSmrModeCommand.Create(Read(), Guid.NewGuid(), session, "pos");
            var prepared = SqlWriteExecutor.Prepare(attempt.Intent, attempt);
            using (var faultConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, session.ToString("N")))
            using (var faultTx = faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                try
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(faultConn, faultTx, session.ToString("N"));
                    var prior = SqlWritePreparation.Read(faultConn, faultTx, prepared.ExecutionScope, attempt.Intent, admitMissing: true);
                    if (prior.State != SqlWriteJournalState.NotRecorded)
                        throw new InvalidOperationException("Mode collateral fault requires absent evidence.");
                    var fault = witness switch
                    {
                        "system" => "UPDATE sy SET smr_amount=ISNULL(sy.smr_amount,0)+1 FROM dbo.systems sy JOIN inserted i ON i.contract_id=sy.contract_id WHERE i.entity=N'contract';",
                        "material" => "UPDATE p SET price=ISNULL(p.price,0)+1 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=" + otherDocument.ToString(System.Globalization.CultureInfo.InvariantCulture) + " AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0;",
                        "vat" => "UPDATE dbo.contracts SET vat_rate=vat_rate+1 WHERE id=" + otherDocument.ToString(System.Globalization.CultureInfo.InvariantCulture) + ";",
                        _ => "UPDATE c SET discount_percent=ISNULL(c.discount_percent,0)+1 FROM dbo.contracts c JOIN inserted i ON i.contract_id=c.id WHERE i.entity=N'contract';"
                    };
                    var journalFault = witness is "material" or "vat";
                    var triggerTable = journalFault ? "dbo.gmc_write_operations" : "dbo.change_log";
                    var guardedFault = journalFault
                        ? $"IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{attempt.Intent.OperationId:D}') BEGIN {fault} END;"
                        : fault;
                    using var trigger = new SqlCommand(
                        "CREATE TRIGGER dbo.s1_fixture_mode_collateral ON " + triggerTable +
                        " AFTER INSERT AS BEGIN SET NOCOUNT ON; " + guardedFault + " END;",
                        faultConn, faultTx);
                    trigger.ExecuteNonQuery();
                    var refused = false;
                    try
                    {
                        attempt.Validate(faultConn, faultTx, attempt.Intent);
                        _ = attempt.ApplyAndRecord(faultConn, faultTx, attempt.Intent);
                    }
                    catch (SqlWriteDependencyException ex) when (ex.Message ==
                        "SAFE SMR verification changed native mode or protected financial evidence.")
                    {
                        refused = SqlWriteReceiptStore.Lookup(faultConn, faultTx, attempt.Intent).State ==
                            SqlWriteJournalState.Recorded;
                    }
                    if (!refused) throw new InvalidOperationException("Mode write accepted collateral native financial drift.");
                }
                finally
                {
                    if (faultTx.Connection is not null) faultTx.Rollback();
                    SqlWriteProtocolAdmission.Clear(faultConn);
                }
            }
            var restored = ReadCollateral();
            if (!before.SameEvidence(restored) || !before.SameCollateral(restored) ||
                restored.Snapshot.CurrentMode != "sum")
                throw new InvalidOperationException("Rejected mode fault did not restore native evidence.");
        }
        Pass("smr_mode_rejects_audit_drift_and_post_journal_root_material_price_or_vat_drift");

        var stale = SqlSmrModeCommand.Create(Read(), Guid.NewGuid(), session, "pos");
        Article(SqlTotalsArticle.SmrAmount, 99m);
        var rejection = Execute(stale);
        if (rejection.State != SqlWriteExecutionState.Rejected ||
            rejection.ErrorType != nameof(SqlWriteDependencyException) || Read().Snapshot.CurrentMode != "sum" ||
            Read().Preview("pos").Allowed)
            throw new Exception("Stale monetary evidence accepted for mode switch.");
        if (SqlWriteExecutor.Reconcile(cs, stale.Intent).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Rejected mode switch could not be fenced.");
        Article(SqlTotalsArticle.SmrAmount, 0m);
        if (Execute(stale).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Fenced stale switch replayed after money restored.");
        Pass("smr_mode_stale_financial_evidence_rejects_and_fences_replay");

        var pending = SqlSmrModeCommand.Create(Read(), Guid.NewGuid(), session, "pos");
        void Signed(bool old, bool next)
        {
            var intent = new SqlWriteIntent(Guid.NewGuid(), peer, "note_state_probe",
                [new(new(SqlWriteEntity.Contract, otherDocument, "locked"), SqlWriteValue.From(old), SqlWriteValue.From(next))],
                protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, intent, new SqlNoteAdapterChecks.StateProbeAdapter()));
        }
        Signed(false, true);
        try
        {
            if (Execute(pending).State != SqlWriteExecutionState.Rejected || Read().Preview("pos").Allowed)
                throw new Exception("Signed mode switch admitted.");
            var noOp = SqlSmrModeCommand.Create(Read(), Guid.NewGuid(), session, "sum");
            var noOpAck = Applied(Execute(noOp));
            if (noOpAck.Receipt!.Changes.Any(c => !c.Before.Equals(c.After)))
                throw new Exception("Same-mode signed no-op mutated data.");
            try
            {
                _ = noOp.CreateInverse(session, noOpAck, Guid.NewGuid());
                throw new Exception("Same-mode no-op created an Undo step.");
            }
            catch (InvalidOperationException) { }
        }
        finally { Signed(true, false); }
        Pass("smr_mode_signed_transition_refused_but_true_noop_allowed");

        var financial = SqlFinancialArticleSnapshot.CaptureAsync(cs, checked((int)otherDocument),
            includePlanningRows: true, includeClientAmounts: true).GetAwaiter().GetResult();
        var gate = new SqlNoteFeedPublicationGate(financial.View, financial.Cursor);
        var live = SqlSmrModeCommand.Create(Read(), Guid.NewGuid(), session, "pos");
        Applied(Execute(live));
        var ticket = gate.TryBegin()!;
        var refresh = financial.ReadNextAsync(cs, ticket).GetAwaiter().GetResult();
        if (refresh.Next is not null || refresh.Readback.State != SqlNoteFeedRefreshState.RequiresResync ||
            !gate.Reject(refresh.Readback) || !ReferenceEquals(gate.Cursor, financial.Cursor))
            throw new Exception("Mode dependency did not force complete financial resync.");
        gate.Close();
        Applied(Execute(SqlSmrModeCommand.Create(Read(), Guid.NewGuid(), session, "sum")));
        Pass("smr_mode_financial_feed_forces_resync_without_advancing_cursor");
        return results.ToArray();
    }
}
