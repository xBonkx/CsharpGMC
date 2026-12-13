using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Explicit atomic note groups on the caller's retained, guarded synthetic fixture.</summary>
internal static class SqlNoteBatchChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row, Action<string?>? setPhase)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var register = new SqlCommand("INSERT dbo.gmc_write_adapters VALUES(N'position_notes',2,1)", conn))
            register.ExecuteNonQuery();
        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        var targets = Enumerable.Range(2, 32).Select(i => ((long)document, row + i)).ToArray();
        setPhase?.Invoke("real_note_batch/original32");
        var originals = SqlNoteWriteBaseline.ReadOriginals(cs, targets);
        setPhase?.Invoke(null);
        var adapter = new SqlNoteWriteBatchAdapter(originals.Reverse());
        try { _ = new SqlNoteWriteBatchAdapter([]); throw new Exception("Empty group accepted."); }
        catch (ArgumentException) { }
        try { _ = new SqlNoteWriteBatchAdapter([originals[0], originals[0]]); throw new Exception("Duplicate original accepted."); }
        catch (ArgumentException) { }
        try { _ = SqlNoteWriteBaseline.ReadOriginals(cs, targets.Concat([((long)document, row + 34)])); throw new Exception("Oversized read accepted."); }
        catch (ArgumentException) { }
        try { _ = new SqlNoteWriteBatchAdapter(originals.Concat([originals[0]])); throw new Exception("Oversized group accepted."); }
        catch (ArgumentException) { }
        var input = originals.ToDictionary(o => o.PositionId, o => "batch " + o.PositionId);
        try { _ = adapter.CreateIntent(Guid.NewGuid(), session, new Dictionary<long, string>()); throw new Exception("Missing inputs accepted."); }
        catch (ArgumentException) { }
        var intent = adapter.CreateIntent(Guid.NewGuid(), session, input, Guid.NewGuid());
        if (adapter.PrepareScope(intent).Requests.Count > 998) throw new Exception("Group exceeds reserved scope budget.");
        Pass("note_batch_bounds_duplicates_inputs_and_scope_budget_checked_before_sql");
        var logBefore = Logs();
        setPhase?.Invoke("real_note_batch/write32");
        var applied = SqlWriteExecutor.Execute(cs, intent, adapter);
        setPhase?.Invoke(null);
        if (applied.State != SqlWriteExecutionState.ConfirmedApplied || applied.Receipt?.Changes.Count != 32 || Logs() - logBefore != 32)
            throw new InvalidOperationException("Atomic batch did not produce all exact receipts/audits: " + applied.ErrorType + "/" + applied.SqlErrorNumber);
        RequireValues(input);
        var advanced = adapter.AdvanceConfirmed(intent, applied);
        if (originals.Any(o => Equals(o.OriginalNote.Value, input[o.PositionId])) ||
            advanced.Any(o => !Equals(o.OriginalNote.Value, input[o.PositionId])))
            throw new Exception("Group advancement replaced originals or missed own receipt.");
        Pass("note_batch_32_changes_one_atomic_receipt_and_own_original_advance");
        var duplicate = SqlWriteExecutor.Execute(cs, intent, adapter);
        if (duplicate.State != SqlWriteExecutionState.ConfirmedApplied || !duplicate.AlreadyRecorded || Logs() - logBefore != 32)
            throw new Exception("Atomic group replayed audit or mutation.");
        Pass("note_batch_duplicate_confirms_without_reapplying_any_row");

        var staleAdapter = new SqlNoteWriteBatchAdapter(advanced);
        var foreignIntent = advanced[0].CreateIntent(Guid.NewGuid(), Guid.NewGuid(), "foreign batch cell");
        if (SqlWriteExecutor.Execute(cs, foreignIntent, new SqlNoteWriteAdapter(advanced[0])).State != SqlWriteExecutionState.ConfirmedApplied)
            throw new Exception("Foreign setup failed.");
        input[advanced[0].PositionId] = "foreign batch cell";
        var attempted = advanced.ToDictionary(o => o.PositionId, _ => "must not overwrite group");
        var staleIntent = staleAdapter.CreateIntent(Guid.NewGuid(), session, attempted);
        var beforeReject = Logs();
        var rejected = SqlWriteExecutor.Execute(cs, staleIntent, staleAdapter);
        if (rejected.State != SqlWriteExecutionState.Rejected || rejected.Conflict is not { Isolated: true } ||
            rejected.Conflict.Current.Value is not "foreign batch cell" || Logs() != beforeReject)
            throw new Exception("Batch conflict lost evidence or leaked partial writes.");
        RequireValues(input);
        try { _ = staleAdapter.AdvanceConfirmed(staleIntent, rejected); throw new Exception("Rejected group advanced originals."); }
        catch (InvalidOperationException) { }
        Pass("note_batch_one_stale_cell_rejects_entire_explicit_group_preserving_inputs_and_sql");

        string oldName;
        using (var nameQuery = new SqlCommand("SELECT name FROM dbo.positions WHERE id=@id", conn))
        {
            nameQuery.Parameters.AddWithValue("@id", advanced[^1].PositionId);
            oldName = (string)nameQuery.ExecuteScalar()!;
        }
        void Rename(string before, string after)
        {
            var rename = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note_state_probe",
                [new(new(SqlWriteEntity.Position, advanced[^1].PositionId, "name"), SqlWriteValue.From(before), SqlWriteValue.From(after))], protocolEpoch: epoch);
            if (SqlWriteExecutor.Execute(cs, rename, new SqlNoteAdapterChecks.StateProbeAdapter()).State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Synthetic rename failed.");
        }
        Rename(oldName, "foreign identity");
        try
        {
            var dependency = SqlWriteExecutor.Execute(cs, staleAdapter.CreateIntent(Guid.NewGuid(), session, attempted), staleAdapter);
            if (dependency.State != SqlWriteExecutionState.Rejected || dependency.Conflict is not null ||
                dependency.ErrorType != nameof(SqlWriteDependencyException) || Logs() != beforeReject)
                throw new Exception("Earlier cell conflict concealed a later group dependency change.");
        }
        finally { Rename("foreign identity", oldName); }
        Pass("note_batch_checks_all_dependencies_before_reporting_an_isolated_cell_conflict");

        var fresh = SqlNoteWriteBaseline.ReadOriginals(cs, targets);
        var freshAdapter = new SqlNoteWriteBatchAdapter(fresh);
        var failedIntent = freshAdapter.CreateIntent(Guid.NewGuid(), session, attempted);
        var failed = SqlWriteExecutor.Execute(cs, failedIntent, new FailAfterApply(freshAdapter));
        if (failed.State != SqlWriteExecutionState.Rejected || Logs() != beforeReject)
            throw new Exception("Failure after group DML did not roll back all data and audit.");
        RequireValues(input);
        if (SqlWriteExecutor.Reconcile(cs, failedIntent).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Rolled back group leaked a recorded success.");
        Pass("note_batch_failure_after_all_dml_rolls_back_every_row_audit_and_receipt");

        var mixedInput = new Dictionary<long, string>(input);
        mixedInput[fresh[^1].PositionId] = "one changed in noop group";
        var mixedIntent = freshAdapter.CreateIntent(Guid.NewGuid(), session, mixedInput);
        var mixed = SqlWriteExecutor.Execute(cs, mixedIntent, freshAdapter);
        if (mixed.State != SqlWriteExecutionState.ConfirmedApplied || mixed.Receipt?.Changes.Count != 32 || Logs() != beforeReject + 1)
            throw new Exception("Mixed no-op group created false audits or omitted actual receipt rows.");
        RequireValues(mixedInput);
        var mixedAdvanced = freshAdapter.AdvanceConfirmed(mixedIntent, mixed);
        if (!ReferenceEquals(fresh[0], mixedAdvanced[0]) || ReferenceEquals(fresh[^1], mixedAdvanced[^1]))
            throw new Exception("Mixed no-op group replaced unchanged originals.");
        Pass("note_batch_mixed_noops_keep_exact_receipts_without_false_audit_or_original_copy");

        var peerOriginal = SqlNoteWriteBaseline.ReadOriginal(cs, document, row + 40);
        var heldAdapter = new SqlNoteWriteBatchAdapter(mixedAdvanced);
        var heldIntent = heldAdapter.CreateIntent(Guid.NewGuid(), session, mixedInput);
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var held = Task.Run(() => SqlWriteExecutor.Execute(cs, heldIntent,
                new SqlWriteAdmissionChecks.HeldProbeAdapter(heldAdapter, entered, release)));
            Task<SqlWriteExecutionResult>? peer = null;
            try
            {
                if (!entered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Atomic group did not acquire scopes.");
                var peerIntent = peerOriginal.CreateIntent(Guid.NewGuid(), Guid.NewGuid(), "peer outside atomic group");
                peer = Task.Run(() => SqlWriteExecutor.Execute(cs, peerIntent, new SqlNoteWriteAdapter(peerOriginal)));
                if (!peer.Wait(TimeSpan.FromSeconds(5)) || peer.Result.State != SqlWriteExecutionState.ConfirmedApplied)
                    throw new Exception("32-row group serialized an independent row in the same document.");
            }
            finally
            {
                release.Set();
                if (!held.Wait(TimeSpan.FromSeconds(10)) || peer is not null && !peer.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Atomic group overlap did not terminate.");
            }
            if (held.Result.State != SqlWriteExecutionState.ConfirmedApplied) throw new Exception("Held atomic group failed.");
        }
        Pass("note_batch_32_rows_do_not_hold_exclusive_document_lock_against_independent_peer");
        var singleOriginals = SqlNoteWriteBaseline.ReadOriginals(cs, targets);
        setPhase?.Invoke("real_note_batch/write32_singles");
        foreach (var single in singleOriginals)
        {
            var singleIntent = single.CreateIntent(Guid.NewGuid(), session, "individual series " + single.PositionId);
            if (SqlWriteExecutor.Execute(cs, singleIntent, new SqlNoteWriteAdapter(single)).State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Comparable 32-single write series failed.");
        }
        setPhase?.Invoke(null);
        RequireValues(singleOriginals.ToDictionary(o => o.PositionId, o => "individual series " + o.PositionId));
        Pass("note_batch_comparison_32_individual_writes_same_targets_confirmed");

        var allNoopOriginals = SqlNoteWriteBaseline.ReadOriginals(cs, targets);
        var allNoopAdapter = new SqlNoteWriteBatchAdapter(allNoopOriginals);
        var noopInputs = allNoopOriginals.ToDictionary(o => o.PositionId, o => "individual series " + o.PositionId);
        var noopLogCount = Logs();
        var allNoopIntent = allNoopAdapter.CreateIntent(Guid.NewGuid(), session, noopInputs);
        var allNoop = SqlWriteExecutor.Execute(cs, allNoopIntent, allNoopAdapter);
        if (allNoop.State != SqlWriteExecutionState.ConfirmedApplied || allNoop.Receipt is not { } exactReceipt ||
            exactReceipt.Changes.Count != 32 || exactReceipt.Changes.Any(c => !c.Before.Equals(c.After)) || Logs() != noopLogCount)
            throw new Exception("Set-based all-noop group produced mutation/audit or omitted actual receipt.");
        RequireValues(noopInputs);
        Pass("note_batch_set_based_all_noop_group_keeps_all_exact_receipts_without_audit");
        return outcomes.ToArray();

        long Logs()
        {
            using var command = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'position' AND entity_id>=@first AND entity_id<=@last", conn);
            command.Parameters.AddWithValue("@first", targets[0].Item2);
            command.Parameters.AddWithValue("@last", targets[^1].Item2);
            return (long)command.ExecuteScalar()!;
        }
        void RequireValues(IReadOnlyDictionary<long, string> expected)
        {
            using var command = new SqlCommand("SELECT id,note FROM dbo.positions WHERE id>=@first AND id<=@last ORDER BY id", conn);
            command.Parameters.AddWithValue("@first", targets[0].Item2);
            command.Parameters.AddWithValue("@last", targets[^1].Item2);
            using var reader = command.ExecuteReader();
            var count = 0;
            while (reader.Read())
            {
                if (!expected.TryGetValue(reader.GetInt64(0), out var value) || reader.IsDBNull(1) || reader.GetString(1) != value)
                    throw new Exception("Atomic group SQL differs from exact expected values.");
                count++;
            }
            if (count != expected.Count) throw new Exception("Atomic group target disappeared.");
        }
    }

    private sealed class FailAfterApply(ISqlWriteAdapter adapter) : ISqlWriteAdapter
    {
        public string Kind => adapter.Kind;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => adapter.PrepareScope(intent);
        public void Validate(SqlConnection c, SqlTransaction t, SqlWriteIntent intent) => adapter.Validate(c, t, intent);
        public SqlWriteReceipt Apply(SqlConnection c, SqlTransaction t, SqlWriteIntent intent)
        {
            _ = adapter.Apply(c, t, intent);
            throw new InvalidOperationException("Test-only failure after complete group DML.");
        }
    }
}
