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
        var epoch = InstallFixtureGuards(conn);
        var results = new List<string>();
        void Pass(string name) { results.Add(name); Console.WriteLine("PASS " + name); }
        SqlWriteIntent Intent(string before, string after, Guid? requestEpoch = null, string kind = "note_probe") =>
            new(Guid.NewGuid(), session, kind, [new(new(SqlWriteEntity.Position, row, "note"),
                SqlWriteValue.From(before), SqlWriteValue.From(after))], protocolEpoch: requestEpoch ?? epoch);
        var adapter = new NoteProbeAdapter(document);
        var intent = Intent("pending note", "executor note");
        var applied = SqlWriteExecutor.Execute(cs, intent, adapter);
        if (applied.State != SqlWriteExecutionState.ConfirmedApplied || applied.AlreadyRecorded || adapter.ApplyCount != 1)
            throw new InvalidOperationException("Admitted executor did not confirm exact mutation: " + applied.ErrorType + "/" + applied.SqlErrorNumber);
        Pass("admitted_executor_commits_actual_receipt");
        var duplicate = SqlWriteExecutor.Execute(cs, intent, adapter);
        if (duplicate.State != SqlWriteExecutionState.ConfirmedApplied || !duplicate.AlreadyRecorded || adapter.ApplyCount != 1)
            throw new InvalidOperationException("Duplicate operation reapplied domain mutation.");
        var reconciled = SqlWriteExecutor.Reconcile(cs, intent);
        if (reconciled.State != SqlWriteExecutionState.ConfirmedApplied || !reconciled.AlreadyRecorded)
            throw new InvalidOperationException("Executor reconciliation lost committed receipt.");
        Pass("executor_duplicate_and_reconciliation_do_not_reapply");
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

        var missing = Intent("executor note", "delayed note");
        if (SqlWriteExecutor.Reconcile(cs, missing).State != SqlWriteExecutionState.ConfirmedFenced ||
            SqlWriteExecutor.Execute(cs, missing, adapter).State != SqlWriteExecutionState.ConfirmedFenced || adapter.ApplyCount != 1)
            throw new InvalidOperationException("Delayed command bypassed executor terminal fence.");
        Pass("executor_reconcile_fences_never_started_attempt");

        var oldRevision = SqlServerDatabase.Revision(conn);
        try
        {
            SqlServerDatabase.SaveCell(cs, row, "note", "legacy overwrite", oldRevision, document);
            throw new InvalidOperationException("Legacy global revision writer bypassed SQL protocol guards.");
        }
        catch (SqlException ex) when (ex.Number == 51005) { }
        using (var verify = new SqlCommand("SELECT note FROM dbo.positions WHERE id=@id", conn))
        {
            verify.Parameters.Add("@id", SqlDbType.BigInt).Value = row;
            if (!Equals(verify.ExecuteScalar(), "executor note")) throw new InvalidOperationException("Legacy rejection did not preserve data.");
        }
        Pass("legacy_writer_rejected_without_overwriting_new_data");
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

    private static Guid InstallFixtureGuards(SqlConnection conn)
    {
        var epoch = Guid.NewGuid();
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        SqlWriteScopeLocks.Acquire(conn, tx, new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]), 0);
        using (var ddl = new SqlCommand(SqlWriteProtocolSchema.MetadataDdl, conn, tx)) ddl.ExecuteNonQuery();
        using (var marker = new SqlCommand("INSERT dbo.gmc_write_protocol SELECT 1,2,@epoch,object_id,begin_version FROM sys.change_tracking_tables WHERE object_id=OBJECT_ID(N'dbo.gmc_write_operations'); " +
                   "INSERT dbo.gmc_write_adapters VALUES(N'note_probe',2,1),(N'purchase_probe',2,1)", conn, tx))
        {
            marker.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
            marker.ExecuteNonQuery();
        }
        var tables = new List<(int Id, string Name)>();
        using (var query = new SqlCommand("SELECT t.object_id,t.name FROM sys.tables t WHERE " + SqlWriteProtocolSchema.ProtectedTablePredicate, conn, tx))
        using (var reader = query.ExecuteReader())
            while (reader.Read()) tables.Add((reader.GetInt32(0), reader.GetString(1)));
        foreach (var table in tables)
        {
            using (var trigger = new SqlCommand(table.Name == "gmc_write_operations" ? SqlWriteProtocolSchema.JournalGuardDdl(table.Id) : SqlWriteProtocolSchema.GuardDdl(table.Name, table.Id), conn, tx)) trigger.ExecuteNonQuery();
            using var manifest = new SqlCommand("INSERT dbo.gmc_write_guard_manifest " +
                "SELECT @table,OBJECT_ID(@trigger),HASHBYTES('SHA2_256',CONVERT(varbinary(max),OBJECT_DEFINITION(OBJECT_ID(@trigger))))", conn, tx);
            manifest.Parameters.Add("@table", SqlDbType.Int).Value = table.Id;
            manifest.Parameters.Add("@trigger", SqlDbType.NVarChar, 128).Value = "dbo." + SqlWriteProtocolSchema.TriggerName(table.Id);
            manifest.ExecuteNonQuery();
        }
        tx.Commit();
        return epoch;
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
