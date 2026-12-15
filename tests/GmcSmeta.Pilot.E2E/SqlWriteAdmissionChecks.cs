using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Installs the candidate guards ONLY in the caller's newly created, nonce-checked protocol fixture.</summary>
internal static class SqlWriteAdmissionChecks
{
    internal static string[] Run(string cs, Guid session, int document, long row, Action<string?>? setPhase = null)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        var results = new List<string>();
        void Pass(string name) { results.Add(name); Console.WriteLine("PASS " + name); }
        var nonce = session.ToString("N");
        // A separate nonpooled transport keeps the deliberately weak isolation
        // from affecting the subsequent legacy and scoped checks.
        using (var probe = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
        {
            using (var tx = probe.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(probe, tx, nonce);
                tx.Rollback();
            }
            using (var tx = probe.BeginTransaction(IsolationLevel.ReadUncommitted))
            {
                var refused = false;
                try { SqlWriteClientAdmission.RequireOwnedFixture(probe, tx, nonce); }
                catch (InvalidOperationException ex) when (ex.Message ==
                    "Owned fixture identity requires committed transaction isolation.") { refused = true; }
                if (!refused) throw new InvalidOperationException("Dirty-read fixture admission was not refused.");
                tx.Rollback();
            }
        }
        Pass("s1_owned_fixture_refuses_dirty_read_provenance");
        // The journal exists from the preceding probe; this partial footprint
        // must already refuse the ordinary workspace.
        var refusedPartial = false;
        try { SqlWriteClientAdmission.RequireLegacyWorkspace(conn); }
        catch (InvalidOperationException) { refusedPartial = true; }
        if (!refusedPartial) throw new Exception("Legacy workspace admitted partial protocol footprint.");
        Pass("s1_legacy_workspace_refuses_partial_journal_footprint");

        // A protocol test may inspect the retained marker as evidence, not as
        // admission to a legacy business path. The preceding journal already
        // makes ordinary revision readers ineligible.
        string ReadRetainedRevision()
        {
            using var query = new SqlCommand(SqlServerDatabase.RevisionSql, conn);
            return query.ExecuteScalar() as string
                ?? throw new InvalidOperationException("Missing retained fixture revision.");
        }
        void RequireLegacyReadRefused()
        {
            foreach (var read in new Func<string>[]
            {
                () => SqlServerDatabase.Revision(conn),
                () => SqlServerDatabase.RevisionAsync(conn, default).GetAwaiter().GetResult()
            })
            {
                var refused = false;
                try { _ = read(); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("протокол S-1", StringComparison.Ordinal))
                { refused = true; }
                if (!refused) throw new InvalidOperationException("Legacy revision reader admitted protocol footprint.");
            }
        }
        RequireLegacyReadRefused();
        var beforeRevision = ReadRetainedRevision();
        var beforeNote = ReadScalar(row, "note");
        // An unknown enabled business trigger must refuse installation before
        // metadata/guards are created. Test-only trigger on the owned fixture.
        using (var extra = new SqlCommand("CREATE TRIGGER dbo.s1_install_probe ON dbo.positions AFTER UPDATE AS BEGIN SET NOCOUNT ON; END;", conn))
            extra.ExecuteNonQuery();
        try
        {
            var refused = false;
            try { SqlWriteProtocolFixtureInstaller.InstallOwnedFixture(cs, nonce); }
            catch (InvalidOperationException) { refused = true; }
            if (!refused) throw new Exception("Installer accepted an unreviewed trigger.");
            using var check = new SqlCommand("SELECT COUNT(*) FROM sys.objects WHERE schema_id=SCHEMA_ID(N'dbo') AND " +
                "(name IN (N'gmc_write_protocol',N'gmc_write_guard_manifest',N'gmc_write_adapters') OR name LIKE N'gmc[_]v2[_]guard[_]%')", conn);
            if (!Equals(check.ExecuteScalar(), 0)) throw new Exception("Refused installer left a partial protocol.");
        }
        finally
        {
            using var remove = new SqlCommand("DROP TRIGGER dbo.s1_install_probe;", conn);
            remove.ExecuteNonQuery();
        }
        Pass("s1_additive_install_unreviewed_trigger_refuses_without_partial_metadata");
        var epoch = SqlWriteProtocolFixtureInstaller.InstallOwnedFixture(cs, nonce);
        using (var verify = new SqlCommand("SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE enabled=1", conn))
            if (!Equals(verify.ExecuteScalar(), 0)) throw new Exception("Installer enabled a business adapter.");
        RequireLegacyReadRefused();
        if (ReadRetainedRevision() != beforeRevision || !ReadScalar(row, "note").Equals(beforeNote))
            throw new Exception("Additive installer altered fixture business data or legacy revision.");
        Pass("s1_additive_install_keeps_adapters_disabled_and_business_original_unchanged");
        CheckSchema28RuntimePrincipalAdmission(conn, nonce);
        Pass("s1_schema28_runtime_principal_requires_exact_fixture_or_restricted_rights");
        // Explicit owned-fixture-only probe admission, outside the installer.
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, tx, new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]));
            using var enable = new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE " +
                "kind IN (N'note_probe',N'purchase_probe') AND protocol_version=2 AND enabled=0", conn, tx);
            if (enable.ExecuteNonQuery() != 2) throw new Exception("Probe registration mismatch.");
            tx.Commit();
        }
        try
        {
            SqlWriteProtocolFixtureInstaller.InstallOwnedFixture(cs, nonce);
            throw new Exception("Repeated installation did not refuse.");
        }
        catch (InvalidOperationException) { }
        using (var verify = new SqlCommand("SELECT epoch FROM dbo.gmc_write_protocol WHERE id=1", conn))
            if (!Equals(verify.ExecuteScalar(), epoch)) throw new Exception("Repeat installer changed the epoch.");
        Pass("s1_additive_fixture_install_repeated_install_refused_without_epoch_change");
        SqlWriteIntent Intent(string before, string after, Guid? requestEpoch = null, string kind = "note_probe") =>
            new(Guid.NewGuid(), session, kind, [new(new(SqlWriteEntity.Position, row, "note"),
                SqlWriteValue.From(before), SqlWriteValue.From(after))], protocolEpoch: requestEpoch ?? epoch);
        var adapter = new NoteProbeAdapter(document);
        var intent = Intent("pending note", "executor note");
        var applied = SqlWriteExecutor.Execute(cs, intent, adapter);
        if (applied.State != SqlWriteExecutionState.ConfirmedApplied || applied.AlreadyRecorded || adapter.ApplyCount != 1)
            throw new InvalidOperationException("Admitted executor did not confirm exact mutation: " + applied.ErrorType + "/" + applied.SqlErrorNumber);
        Pass("admitted_executor_commits_actual_receipt");
        // A separate connection holds the exact business scope. Already
        // committed evidence must not wait for or acquire that scope again.
        using (var hold = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, hold, adapter.PrepareScope(intent), 0);
            var duplicate = SqlWriteExecutor.Execute(cs, intent, adapter);
            if (duplicate.State != SqlWriteExecutionState.ConfirmedApplied || !duplicate.AlreadyRecorded || adapter.ApplyCount != 1)
                throw new InvalidOperationException("Duplicate operation waited for the business scope or reapplied mutation.");
            hold.Rollback();
        }
        var reconciled = SqlWriteExecutor.Reconcile(cs, intent);
        if (reconciled.State != SqlWriteExecutionState.ConfirmedApplied || !reconciled.AlreadyRecorded)
            throw new InvalidOperationException("Executor reconciliation lost committed receipt.");
        Pass("executor_duplicate_and_reconciliation_do_not_reapply");
        // Even a committed operation can temporarily be inaccessible to its
        // duplicate request. Rollback of that request cannot reject the original.
        using (var hold = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, hold, new([
                new(SqlWriteScopeKey.ForOperation(intent.OperationId), SqlWriteLockMode.Exclusive)]), 0);
            var blocked = SqlWriteExecutor.Execute(cs, intent, adapter);
            if (blocked.State != SqlWriteExecutionState.Unconfirmed || blocked.Receipt is not null ||
                blocked.ErrorType != nameof(SqlWriteScopeLockException) || adapter.ApplyCount != 1)
                throw new InvalidOperationException("Operation-lock timeout falsely rejected or reapplied a committed write.");
            hold.Rollback();
        }
        var afterTimeout = SqlWriteExecutor.Reconcile(cs, intent);
        if (afterTimeout.State != SqlWriteExecutionState.ConfirmedApplied || !afterTimeout.AlreadyRecorded ||
            adapter.ApplyCount != 1 || !ReadScalar(row, "note").Equals(SqlWriteValue.From("executor note")))
            throw new InvalidOperationException("Committed receipt could not be recovered after operation-lock timeout.");
        Pass("executor_operation_lock_timeout_preserves_unknown_prior_outcome_without_replay");
        using (var disableAdapter = new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=0 WHERE kind=N'note_probe'", conn))
            disableAdapter.ExecuteNonQuery();
        try
        {
            var known = SqlWriteExecutor.Execute(cs, intent, adapter);
            if (known.State != SqlWriteExecutionState.ConfirmedApplied || !known.AlreadyRecorded || adapter.ApplyCount != 1)
                throw new InvalidOperationException("Recorded evidence incorrectly required renewed adapter admission.");
            var fresh = SqlWriteExecutor.Execute(cs, Intent("executor note", "disabled attempt"), adapter);
            if (fresh.State != SqlWriteExecutionState.Rejected || fresh.SqlErrorNumber != 51006 || adapter.ApplyCount != 1)
                throw new InvalidOperationException("Trailing admission error was ignored after the empty journal result.");
        }
        finally
        {
            using var enableAdapter = new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=N'note_probe'", conn);
            enableAdapter.ExecuteNonQuery();
        }
        Pass("batched_preparation_reads_terminal_evidence_but_propagates_late_admission_error");
        var reused = new SqlWriteIntent(intent.OperationId, session, intent.Kind,
            [new(new(SqlWriteEntity.Position, row, "note"), SqlWriteValue.From("pending note"), SqlWriteValue.From("changed request"))], protocolEpoch: epoch);
        var reusedResult = SqlWriteExecutor.Execute(cs, reused, adapter);
        if (reusedResult.State != SqlWriteExecutionState.Rejected || reusedResult.ErrorType != nameof(InvalidDataException) || adapter.ApplyCount != 1)
            throw new InvalidOperationException("Batched preparation accepted operation reuse with different content.");
        Pass("batched_preparation_rejects_reused_operation_before_domain_mutation");

        // A matching terminal row with an unreadable receipt is not a failed
        // new write. The original outcome remains unknown even after rollback
        // of the current lookup. Synthetic evidence only on this owned fixture.
        foreach (var corruption in new[] { "receipt", "version", "notification" })
        {
            var corrupt = Intent("executor note", "malformed durable evidence");
            var actual = new SqlWriteReceipt(corrupt,
                corrupt.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
            var payload = SqlWriteReceiptCodec.Encode(actual);
            var notification = SqlWriteNotificationCodec.Encode(actual, corrupt.ProtocolEpoch);
            if (corruption == "receipt") payload = payload[..^1];
            // Same-length damage to the terminal notification must also block
            // replay/confirmation even though its receipt is perfectly valid.
            if (corruption == "notification") notification[^1] ^= 1;
            using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteScopeLocks.Acquire(conn, tx, new([
                    new(SqlWriteScopeKey.ForOperation(corrupt.OperationId), SqlWriteLockMode.Exclusive)]));
                using var insert = new SqlCommand("""
                    INSERT dbo.gmc_write_operations
                      (operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,notification)
                    VALUES(@id,@session,@hash,@version,1,@payload,@notification);
                    """, conn, tx);
                insert.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = corrupt.OperationId;
                insert.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value = corrupt.ClientSessionId;
                insert.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = Convert.FromHexString(corrupt.RequestFingerprint);
                insert.Parameters.Add("@version", SqlDbType.Int).Value = SqlWriteReceiptCodec.Version + (corruption == "version" ? 1 : 0);
                insert.Parameters.Add("@payload", SqlDbType.VarBinary, -1).Value = payload;
                insert.Parameters.Add("@notification", SqlDbType.VarBinary, -1).Value = notification;
                insert.ExecuteNonQuery();
                tx.Commit();
            }
            var before = adapter.ApplyCount;
            var duplicate = SqlWriteExecutor.Execute(cs, corrupt, adapter);
            var recovered = SqlWriteExecutor.Reconcile(cs, corrupt);
            if (duplicate.State != SqlWriteExecutionState.Unconfirmed || duplicate.Receipt is not null ||
                recovered.State != SqlWriteExecutionState.Unconfirmed || recovered.Receipt is not null ||
                adapter.ApplyCount != before || !ReadScalar(row, "note").Equals(SqlWriteValue.From("executor note")))
                throw new InvalidOperationException("Unreadable matching journal evidence was misclassified or replayed.");
        }
        Pass("executor_unreadable_matching_terminal_evidence_remains_unconfirmed_without_replay");


        var missing = Intent("executor note", "delayed note");
        if (SqlWriteExecutor.Reconcile(cs, missing).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new InvalidOperationException("Missing operation was not fenced.");
        using (var hold = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, hold, adapter.PrepareScope(missing), 0);
            if (SqlWriteExecutor.Execute(cs, missing, adapter).State != SqlWriteExecutionState.ConfirmedFenced || adapter.ApplyCount != 1)
                throw new InvalidOperationException("Delayed command waited for the business scope or bypassed terminal fence.");
            hold.Rollback();
        }
        Pass("executor_reconcile_fences_never_started_attempt");

        // Test the shared terminal writer itself, after admission, rather
        // than the earlier rejection of unreviewed triggers. Rollback-only
        // in this owned fixture; both an applied receipt and a fence must
        // refuse wrong persisted bytes even when INSERT appears successful.
        foreach (var fence in new[] { false, true })
        {
            var faultIntent = Intent("executor note", "terminal fault must rollback");
            var faultAdapter = new NoteProbeAdapter(document);
            var prepared = SqlWriteExecutor.Prepare(faultIntent, faultAdapter);
            var faultPlan = fence ? new SqlWriteScopePlan([
                new(SqlWriteScopeKey.ForOperation(faultIntent.OperationId), SqlWriteLockMode.Exclusive),
                new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Shared)]) : prepared.ExecutionScope;
            using (var faultConn = new SqlConnection(cs))
            {
                faultConn.Open();
                using var faultTx = faultConn.BeginTransaction(IsolationLevel.ReadCommitted);
                try
                {
                    var prior = SqlWritePreparation.Read(faultConn, faultTx, faultPlan, faultIntent, admitMissing: !fence);
                    if (prior.State != SqlWriteJournalState.NotRecorded)
                        throw new InvalidOperationException("Terminal fault probe requires absent evidence.");
                    SqlWriteReceipt? receipt = null;
                    if (!fence)
                    {
                        faultAdapter.Validate(faultConn, faultTx, faultIntent);
                        receipt = faultAdapter.Apply(faultConn, faultTx, faultIntent);
                    }
                    using var trigger = new SqlCommand("""
                        CREATE TRIGGER dbo.s1_fixture_terminal_collateral ON dbo.gmc_write_operations INSTEAD OF INSERT AS
                        BEGIN
                          SET NOCOUNT ON;
                          INSERT dbo.gmc_write_operations(operation_id,client_session_id,request_hash,
                              receipt_version,outcome,receipt,notification)
                          SELECT operation_id,client_session_id,request_hash,receipt_version,1,0x01,0x02 FROM inserted;
                        END;
                        """, faultConn, faultTx);
                    trigger.ExecuteNonQuery();
                    var refused = false;
                    try
                    {
                        if (fence) _ = SqlWriteReceiptStore.FenceKnownMissing(faultConn, faultTx, faultIntent);
                        else SqlWriteReceiptStore.Record(faultConn, faultTx, faultIntent, receipt!);
                    }
                    catch (SqlException ex) when (ex.Number == 51009) { refused = true; }
                    if (!refused) throw new InvalidOperationException("Wrong persisted terminal payload was accepted.");
                }
                finally
                {
                    if (faultTx.Connection is not null) faultTx.Rollback();
                    SqlWriteProtocolAdmission.Clear(faultConn);
                }
            }
            if (!ReadScalar(row, "note").Equals(SqlWriteValue.From("executor note")) ||
                SqlWriteExecutor.Reconcile(cs, faultIntent).State != SqlWriteExecutionState.ConfirmedFenced ||
                SqlWriteExecutor.Execute(cs, faultIntent, faultAdapter).State != SqlWriteExecutionState.ConfirmedFenced ||
                faultAdapter.ApplyCount != (fence ? 0 : 1))
                throw new InvalidOperationException("Terminal verification rollback lost data, fence or replay protection.");
        }
        Pass("executor_terminal_insert_verifies_exact_persisted_receipt_and_fence");

        var oldRevision = ReadRetainedRevision();
        var legacyRefused = false;
        try
        {
            _ = SqlServerDatabase.SaveCell(cs, row, "note", "legacy overwrite", oldRevision, document);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("протокол S-1", StringComparison.Ordinal))
        { legacyRefused = true; }
        if (!legacyRefused)
            throw new InvalidOperationException("Legacy global revision writer bypassed the client admission guard.");
        // Simulate an older binary which never calls the new client gate:
        // the database trigger must still reject actual business DML.
        using (var raw = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            var rawRefused = false;
            try
            {
                using var bypass = new SqlCommand("UPDATE dbo.positions SET note=N'legacy overwrite' WHERE id=@id", conn, raw);
                bypass.Parameters.Add("@id", SqlDbType.BigInt).Value = row;
                bypass.ExecuteNonQuery();
            }
            catch (SqlException ex) when (ex.Number == 51005) { rawRefused = true; }
            finally
            {
                if (raw.Connection is not null) raw.Rollback();
            }
            if (!rawRefused) throw new InvalidOperationException("Unadmitted raw business DML bypassed the SQL trigger.");
        }
        using (var verify = new SqlCommand("SELECT note FROM dbo.positions WHERE id=@id", conn))
        {
            verify.Parameters.Add("@id", SqlDbType.BigInt).Value = row;
            if (!Equals(verify.ExecuteScalar(), "executor note")) throw new InvalidOperationException("Legacy rejection did not preserve data.");
        }
        Pass("legacy_writer_rejected_without_overwriting_new_data");
        CheckRestrictedLegacyDmlAndBulk(conn, nonce);
        Pass("legacy_restricted_principal_cannot_bypass_guards_with_insert_update_delete_or_bulk");
        var rejected = SqlWriteExecutor.Execute(cs, Intent("executor note", "wrong epoch", Guid.NewGuid()), adapter);
        if (rejected.State != SqlWriteExecutionState.Rejected || adapter.ApplyCount != 1)
            throw new InvalidOperationException("Wrong epoch reached the domain adapter.");
        if (SqlWriteExecutor.Reconcile(cs, Intent("executor note", "expired", Guid.NewGuid())).State != SqlWriteExecutionState.Unconfirmed)
            throw new InvalidOperationException("Expired missing history was falsely declared not committed.");
        Pass("wrong_or_expired_epoch_cannot_execute_or_invent_noncommit");
        var unregistered = new NoteProbeAdapter(document, "unregistered_probe");
        if (SqlWriteExecutor.Execute(cs, Intent("executor note", "unregistered", kind: unregistered.Kind), unregistered).State != SqlWriteExecutionState.Rejected || unregistered.ApplyCount != 0)
            throw new InvalidOperationException("Unregistered writer admitted.");
        Pass("unregistered_domain_adapter_rejected_before_mutation");

        var failed = new NoteProbeAdapter(document) { FailAfterUpdate = true };
        if (SqlWriteExecutor.Execute(cs, Intent("executor note", "must rollback"), failed).State != SqlWriteExecutionState.Rejected)
            throw new InvalidOperationException("Precommit adapter error not rolled back conclusively.");
        using (var verify = new SqlCommand("SELECT note FROM dbo.positions WHERE id=@id", conn))
        {
            verify.Parameters.Add("@id", SqlDbType.BigInt).Value = row;
            if (!Equals(verify.ExecuteScalar(), "executor note")) throw new InvalidOperationException("Failed adapter leaked its field change.");
        }
        Pass("executor_domain_failure_rolls_back_mutation");

        string positionGuard;
        using (var name = new SqlCommand("SELECT N'gmc_v2_guard_'+CONVERT(nvarchar(16),OBJECT_ID(N'dbo.positions'))", conn))
            positionGuard = (string)name.ExecuteScalar()!;
        using (var disable = new SqlCommand("DISABLE TRIGGER dbo.[" + positionGuard + "] ON dbo.positions", conn)) disable.ExecuteNonQuery();
        try
        {
            if (SqlWriteExecutor.Execute(cs, Intent("executor note", "unsafe guard"), adapter).State != SqlWriteExecutionState.Rejected || adapter.ApplyCount != 1)
                throw new InvalidOperationException("Disabled business guard not detected before mutation.");
        }
        finally
        {
            using var enable = new SqlCommand("ENABLE TRIGGER dbo.[" + positionGuard + "] ON dbo.positions", conn);
            enable.ExecuteNonQuery();
        }
        Pass("missing_or_disabled_guard_blocks_new_writer");
        RunOverlap("executor_different_rows_progress_while_peer_holds_scope", row + 1, "note", "overlap row two");
        RunOverlap("executor_same_row_different_fields_progress_while_peer_holds_scope", row, "purchase_price", 321.5d);
        var originalNote = ReadScalar(row, "note");
        using (var barrier = new Barrier(2))
        {
            var competitors = Enumerable.Range(0, 2).Select(client => Task.Run(() =>
            {
                var command = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note_probe",
                    [new(new(SqlWriteEntity.Position, row, "note"), originalNote, SqlWriteValue.From("winner " + client))], protocolEpoch: epoch);
                if (!barrier.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException("CAS competitor barrier.");
                return SqlWriteExecutor.Execute(cs, command, new NoteProbeAdapter(document));
            })).ToArray();
            Task.WaitAll(competitors);
            if (competitors.Count(t => t.Result.State == SqlWriteExecutionState.ConfirmedApplied) != 1 ||
                competitors.Count(t => t.Result.State == SqlWriteExecutionState.Rejected) != 1)
                throw new InvalidOperationException("Concurrent same-cell CAS did not produce one accepted write and one conflict.");
            var winner = competitors.Single(t => t.Result.State == SqlWriteExecutionState.ConfirmedApplied).Result;
            if (!ReadScalar(row, "note").Equals(winner.Receipt!.Changes.Single().After))
                throw new InvalidOperationException("Same-cell winner was overwritten.");
        }
        Pass("executor_same_cell_cas_rejects_one_without_lost_update");
        using (var extra = new SqlCommand("CREATE TRIGGER dbo.unadmitted_note_probe ON dbo.positions AFTER UPDATE AS SET NOCOUNT ON", conn))
            extra.ExecuteNonQuery();
        try
        {
            var unexpectedTrigger = SqlWriteExecutor.Execute(cs, Intent((string)ReadScalar(row, "note").Value!, "unreviewed trigger"), adapter);
            if (unexpectedTrigger.State != SqlWriteExecutionState.Rejected || unexpectedTrigger.SqlErrorNumber != 51006)
                throw new InvalidOperationException("Unknown business trigger admitted without side-effect review.");
        }
        finally
        {
            using var drop = new SqlCommand("DROP TRIGGER dbo.unadmitted_note_probe", conn);
            drop.ExecuteNonQuery();
        }
        Pass("unreviewed_business_trigger_rejected_before_receipt_can_misstate_actual_after");
        results.AddRange(SqlNoteAdapterChecks.Run(cs, epoch, session, document, row, setPhase));
        results.AddRange(SqlNoteBatchChecks.Run(cs, epoch, session, document, row, setPhase));
        results.AddRange(SqlWriteBurstChecks.Run(cs, epoch, session, document, row));
        results.AddRange(SqlNoteHistoryChecks.Run(cs, epoch, session, document, row));
        // Optional Windows dispatcher check on two untouched synthetic rows,
        // before any tracking reset. Never start the normal legacy MainWindow.
        if (Environment.GetEnvironmentVariable("GMC_S1_WPF_CHECK_EXE") is { Length: > 0 } wpfExe)
        {
            SqlScopedWpfChildCheck.Run(wpfExe, cs, session, document, row + 2000, row + 2001);
            Pass("s1_wpf_note_owner_independent_conflict_pending_readback_and_detach");
        }
        results.AddRange(SqlPurchasePriceChecks.Run(cs, epoch, session, document, row, setPhase));
        results.AddRange(SqlProcurementFieldChecks.Run(cs, epoch, session, document, row));
        results.AddRange(SqlTotalsArticleChecks.Run(cs, epoch, session, document, row));
        results.AddRange(SqlSmrModeChecks.Run(cs, epoch, session, document, row));
        results.AddRange(SqlSystemSmrTransferChecks.Run(cs, epoch, session, document, row));
        results.AddRange(SqlSectionRenameChecks.Run(cs, epoch, session, document, row));
        results.AddRange(SqlSeparateProcessChecks.Run(cs, session, document, row));
        results.AddRange(SqlHundredEditQueueChecks.Run(cs, epoch, session, document, row));
        // The feed checks end with a tracking generation reset that requires protocol readmission again.
        results.AddRange(SqlUnknownCommitQueueChecks.Run(cs, epoch, session, document, row));
        results.AddRange(SqlTransportFailureQueueChecks.Run(cs, epoch, session, document, row));
        results.AddRange(SqlLateOutcomeQueueChecks.Run(cs, epoch, session, document, row));
        results.AddRange(SqlWriteProtocolFreezeChecks.Run(cs, session, epoch, document, row + 2010));
        results.AddRange(SqlWriteFeedChecks.Run(cs, epoch, session, document, row));
        return results.ToArray();

        SqlWriteValue ReadScalar(long target, string field)
        {
            if (field is not ("note" or "purchase_price")) throw new ArgumentException("Probe field.");
            using var query = new SqlCommand("SELECT [" + field + "] FROM dbo.positions WHERE id=@id", conn);
            query.Parameters.Add("@id", SqlDbType.BigInt).Value = target;
            var value = query.ExecuteScalar();
            return SqlWriteValue.From(value is DBNull ? null : value);
        }

        void RunOverlap(string name, long secondRow, string secondField, object desired)
        {
            var firstIntent = new SqlWriteIntent(Guid.NewGuid(), session, "note_probe",
                [new(new(SqlWriteEntity.Position, row, "note"), ReadScalar(row, "note"), SqlWriteValue.From(name))], protocolEpoch: epoch);
            var secondKind = secondField == "note" ? "note_probe" : "purchase_probe";
            var secondIntent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), secondKind,
                [new(new(SqlWriteEntity.Position, secondRow, secondField), ReadScalar(secondRow, secondField), SqlWriteValue.From(desired))], protocolEpoch: epoch);
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var first = Task.Run(() => SqlWriteExecutor.Execute(cs, firstIntent,
                new HeldProbeAdapter(new NoteProbeAdapter(document), entered, release)));
            Task<SqlWriteExecutionResult>? peer = null;
            try
            {
                if (!entered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Held writer did not reach validated scope.");
                peer = Task.Run(() => SqlWriteExecutor.Execute(cs, secondIntent, new NoteProbeAdapter(document, secondKind, secondField)));
                if (!peer.Wait(TimeSpan.FromSeconds(5)) || peer.Result.State != SqlWriteExecutionState.ConfirmedApplied)
                {
                    if (peer.IsCompleted) Console.WriteLine("DIAGNOSTIC " + name + ": " + peer.Result.State + "/" + peer.Result.ErrorType + "/" + peer.Result.SqlErrorNumber);
                    throw new InvalidOperationException("Independent writer could not commit while peer held its logical scope.");
                }
            }
            finally
            {
                release.Set();
                if (!first.Wait(TimeSpan.FromSeconds(10)) || peer is not null && !peer.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Probe writer did not finish after release.");
            }
            if (first.Result.State != SqlWriteExecutionState.ConfirmedApplied ||
                !ReadScalar(row, "note").Equals(firstIntent.Changes[0].Desired) ||
                !ReadScalar(secondRow, secondField).Equals(secondIntent.Changes[0].Desired))
                throw new InvalidOperationException("Independent SQL values were not preserved.");
            Pass(name);
        }
    }

    // The only elevated path is an exact owned synthetic transport. These
    // probes do not grant rights or change the retained fixture provenance.
    private static void CheckSchema28RuntimePrincipalAdmission(SqlConnection conn, string nonce)
    {
        void Refuse(SqlCommand command)
        {
            try { command.ExecuteNonQuery(); }
            catch (SqlException ex) when (ex.Number == 51006) { return; }
            throw new InvalidOperationException("Runtime principal admission accepted an unproved identity.");
        }
        // Separate rollback-only transactions: a failed THROW cannot
        // invalidate the transaction used for the positive control.
        using (var ordinaryTx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn, ordinaryTx, nonce);
            using var ordinary = new SqlCommand();
            // Select the ordinary SQL guard before assigning the fixture
            // connection. Its elevated owner must not pass that guard.
            SqlWriteProtocolAdmission.AppendRequireSchema28RuntimePrincipal(ordinary);
            ordinary.Connection = conn;
            ordinary.Transaction = ordinaryTx;
            Refuse(ordinary);
            if (ordinaryTx.Connection is not null) ordinaryTx.Rollback();
        }
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            using (var exact = new SqlCommand { Connection = conn, Transaction = tx })
            {
                SqlWriteProtocolAdmission.AppendRequireSchema28RuntimePrincipal(exact);
                exact.ExecuteNonQuery();
            }
            // Mutate only this owned provenance row inside the rollback-only
            // transaction. Matching the transport name is insufficient.
            using (var mismatch = new SqlCommand(
                "UPDATE dbo.__pilot_provenance SET database_name=N'wrong_fixture' WHERE token=@nonce", conn, tx))
            {
                mismatch.Parameters.Add("@nonce", SqlDbType.NVarChar, 40).Value = nonce;
                if (mismatch.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("Expected one owned provenance row.");
            }
            using (var forged = new SqlCommand { Connection = conn, Transaction = tx })
            {
                SqlWriteProtocolAdmission.AppendRequireSchema28RuntimePrincipal(forged);
                Refuse(forged);
            }
            if (tx.Connection is not null) tx.Rollback();
        }
    }

    // The trigger is a protocol fence, not a privilege boundary. Exercise
    // a non-owner business writer on the same disposable owned fixture,
    // with real INSERT/UPDATE/DELETE grants but no ALTER or CONTROL.
    private static void CheckRestrictedLegacyDmlAndBulk(SqlConnection conn, string nonce)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(conn.ConnectionString, nonce);
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            tx.Rollback();
        }

        const string user = "s1_legacy_bulk_probe";
        var key = "s1probe_" + Guid.NewGuid().ToString("N")[..16];
        void Execute(string sql)
        {
            using var command = new SqlCommand(sql, conn) { CommandTimeout = 5 };
            command.ExecuteNonQuery();
        }
        void Refuse(Action<SqlTransaction> attempt, params int[] expectedErrors)
        {
            using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
            var refused = false;
            try { attempt(tx); }
            catch (SqlException ex) when (ex.Errors.Cast<SqlError>().Any(error => expectedErrors.Contains(error.Number)))
            { refused = true; }
            finally { if (tx.Connection is not null) tx.Rollback(); }
            if (!refused) throw new InvalidOperationException("Restricted legacy DML unexpectedly reached a protected table.");
        }
        void Direct(string sql, params int[] expectedErrors) => Refuse(tx =>
        {
            using var command = new SqlCommand(sql, conn, tx) { CommandTimeout = 5 };
            command.Parameters.Add("@key", SqlDbType.NVarChar, 32).Value = key;
            command.ExecuteNonQuery();
        }, expectedErrors);
        void Bulk(SqlBulkCopyOptions options, params int[] expectedErrors) => Refuse(tx =>
        {
            using var table = new DataTable();
            table.Columns.Add("key", typeof(string));
            table.Rows.Add(key);
            using var copy = new SqlBulkCopy(conn, options, tx)
            {
                DestinationTableName = "dbo.tags", BatchSize = 1, BulkCopyTimeout = 5
            };
            copy.ColumnMappings.Add("key", "key");
            copy.WriteToServer(table);
        }, expectedErrors);

        bool RestrictedDatabaseRights()
        {
            using var command = new SqlCommand("SELECT CASE WHEN " +
                SqlWriteSchemaReview.RuntimeDatabasePrivilegesPredicate + " THEN 1 ELSE 0 END;", conn);
            return Equals(command.ExecuteScalar(), 1);
        }
        void CheckProbeRights(bool expected)
        {
            Execute("EXECUTE AS USER = '" + user + "';");
            try
            {
                if (RestrictedDatabaseRights() != expected)
                    throw new InvalidOperationException("Runtime database privilege review did not classify effective rights.");
            }
            finally { Execute("REVERT;"); }
        }

        if (RestrictedDatabaseRights())
            throw new InvalidOperationException("Fixture owner was incorrectly described as a restricted runtime principal.");
        Execute("CREATE USER [" + user + "] WITHOUT LOGIN;");
        try
        {
            Execute("GRANT SELECT, INSERT, UPDATE, DELETE ON OBJECT::dbo.tags TO [" + user + "];");
            CheckProbeRights(false); // Metadata is not visible yet.
            Execute("GRANT VIEW DEFINITION TO [" + user + "];");
            CheckProbeRights(true);
            Execute("ALTER ROLE [db_datawriter] ADD MEMBER [" + user + "];");
            CheckProbeRights(false);
            Execute("ALTER ROLE [db_datawriter] DROP MEMBER [" + user + "];");
            CheckProbeRights(true);
            Execute("GRANT ALTER ON OBJECT::dbo.tags TO [" + user + "];");
            CheckProbeRights(false);
            Execute("REVOKE ALTER ON OBJECT::dbo.tags FROM [" + user + "];");
            CheckProbeRights(true);
            Execute("GRANT UPDATE ON OBJECT::dbo.gmc_write_adapters (enabled) TO [" + user + "];");
            CheckProbeRights(false);
            Execute("REVOKE UPDATE ON OBJECT::dbo.gmc_write_adapters (enabled) FROM [" + user + "];");
            CheckProbeRights(true);
            Execute("EXECUTE AS USER = '" + user + "';");
            try
            {
                using (var rights = new SqlCommand("""
                    SELECT CASE WHEN HAS_PERMS_BY_NAME(N'dbo.tags',N'OBJECT',N'INSERT')=1
                        AND HAS_PERMS_BY_NAME(N'dbo.tags',N'OBJECT',N'UPDATE')=1
                        AND HAS_PERMS_BY_NAME(N'dbo.tags',N'OBJECT',N'DELETE')=1
                        AND HAS_PERMS_BY_NAME(N'dbo.tags',N'OBJECT',N'ALTER')=0
                        AND HAS_PERMS_BY_NAME(N'dbo.tags',N'OBJECT',N'CONTROL')=0
                        THEN 1 ELSE 0 END;
                    """, conn))
                    if (!Equals(rights.ExecuteScalar(), 1))
                        throw new InvalidOperationException("Probe principal does not have the intended restricted DML permissions.");

                // Even statements affecting zero rows invoke the statement-level
                // guard. A valid insert tests actual rows without relying on FK errors.
                Direct("INSERT dbo.tags([key]) VALUES(@key);", 51005);
                Direct("UPDATE dbo.tags SET note=N'legacy' WHERE [key]=@key;", 51005);
                Direct("DELETE dbo.tags WHERE [key]=@key;", 51005);
                // Old SqlBulkCopy skipped triggers; SQL Server must require
                // ALTER TABLE for that option. FireTriggers must reach the guard.
                Bulk(SqlBulkCopyOptions.CheckConstraints, 5301, 5304);
                Bulk(SqlBulkCopyOptions.CheckConstraints | SqlBulkCopyOptions.FireTriggers, 51005);
            }
            finally { Execute("REVERT;"); }

            using var verify = new SqlCommand("SELECT COUNT(*) FROM dbo.tags WHERE [key]=@key", conn);
            verify.Parameters.Add("@key", SqlDbType.NVarChar, 32).Value = key;
            if (!Equals(verify.ExecuteScalar(), 0))
                throw new InvalidOperationException("Restricted legacy attempt left business data.");
        }
        finally { Execute("DROP USER [" + user + "];"); }
    }

    internal sealed class HeldProbeAdapter(ISqlWriteAdapter inner, ManualResetEventSlim entered, ManualResetEventSlim release) : ISqlWriteAdapter
    {
        public string Kind => inner.Kind;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => inner.PrepareScope(intent);
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
        {
            inner.Validate(connection, transaction, intent);
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Held probe release.");
        }
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) => inner.Apply(connection, transaction, intent);
    }

    internal sealed class NoteProbeAdapter(int document, string kind = "note_probe", string field = "note") : ISqlWriteAdapter
    {
        public string Kind => kind;
        internal int ApplyCount { get; private set; }
        internal bool FailAfterUpdate { get; init; }
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => new([
            new(new(SqlWriteEntity.Contract, document, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Position, intent.Changes.Single().Target.Id, SqlWriteScopeRole.Field, field), SqlWriteLockMode.Exclusive)]);
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
        {
            // Probe-only known fixture, not the full product permissions/identity/dependency validator.
            using var query = new SqlCommand("SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id " +
                "JOIN dbo.contracts c ON c.id=s.contract_id JOIN dbo.objects o ON o.id=c.object_id " +
                "WHERE p.id=@id AND c.id=@document AND c.locked=0 AND o.archived=0", connection, transaction);
            query.Parameters.Add("@id", SqlDbType.BigInt).Value = intent.Changes.Single().Target.Id;
            query.Parameters.Add("@document", SqlDbType.BigInt).Value = document;
            if (Convert.ToInt32(query.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 1)
                throw new InvalidOperationException("Synthetic note scope rejected.");
        }
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
        {
            ApplyCount++;
            var change = intent.Changes.Single();
            if (field is not ("note" or "purchase_price")) throw new ArgumentException("Probe field.");
            var sqlType = field == "note" ? "nvarchar(max)" : "float";
            var predicate = field == "note"
                ? "((note COLLATE Latin1_General_100_BIN2=@before COLLATE Latin1_General_100_BIN2 AND DATALENGTH(note)=DATALENGTH(@before)) OR (note IS NULL AND @before IS NULL))"
                : "((purchase_price=@before) OR (purchase_price IS NULL AND @before IS NULL)) AND ISNULL(formulas,N'') IN (N'',N'{}')";
            using var command = new SqlCommand("DECLARE @actual TABLE(before_value " + sqlType + ",after_value " + sqlType + "); " +
                "UPDATE dbo.positions SET [" + field + "]=@after OUTPUT deleted.[" + field + "],inserted.[" + field + "] INTO @actual " +
                "WHERE id=@id AND " + predicate + "; SELECT before_value,after_value FROM @actual", connection, transaction);
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = change.Target.Id;
            if (field == "note")
            {
                command.Parameters.Add("@before", SqlDbType.NVarChar, -1).Value = change.Expected.Value ?? DBNull.Value;
                command.Parameters.Add("@after", SqlDbType.NVarChar, -1).Value = change.Desired.Value ?? DBNull.Value;
            }
            else
            {
                command.Parameters.Add("@before", SqlDbType.Float).Value = change.Expected.Value ?? DBNull.Value;
                command.Parameters.Add("@after", SqlDbType.Float).Value = change.Desired.Value ?? DBNull.Value;
            }
            SqlWriteReceipt receipt;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read()) throw new InvalidOperationException("Synthetic note conflict.");
                receipt = new(intent, [new(change.Target, SqlWriteValue.From(reader.IsDBNull(0) ? null : reader.GetValue(0)),
                    SqlWriteValue.From(reader.IsDBNull(1) ? null : reader.GetValue(1)))]);
            }
            if (FailAfterUpdate) throw new InvalidOperationException("Synthetic precommit failure.");
            return receipt;
        }
    }
}
