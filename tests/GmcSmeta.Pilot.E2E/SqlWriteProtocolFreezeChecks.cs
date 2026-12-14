using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Owned fixture rehearsal only. No guard removal or legacy rollback.
/// Restore only the originally enabled test adapters so the remaining feed
/// checks can run; a failure leaves the disposable fixture for inspection.</summary>
internal static class SqlWriteProtocolFreezeChecks
{
    internal static string[] Run(string cs, Guid nonce, Guid epoch, int document, long row)
    {
        var token = nonce.ToString("N");
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, token);
        using var conn = SqlServerDatabase.Open(cs);
        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        string[] Enabled()
        {
            using var cmd = new SqlCommand("SELECT kind FROM dbo.gmc_write_adapters WHERE enabled=1 ORDER BY kind", conn);
            using var reader = cmd.ExecuteReader();
            var kinds = new List<string>();
            while (reader.Read()) kinds.Add(reader.GetString(0));
            return kinds.ToArray();
        }
        void LegacyMustRefuse()
        {
            try { SqlWriteClientAdmission.RequireLegacyWorkspace(conn); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Legacy workspace admitted protocol fixture.");
        }
        LegacyMustRefuse();
        Pass("s1_legacy_workspace_refuses_active_protocol");
        var enabled = Enabled();
        if (!enabled.Contains("position_note")) throw new Exception("Missing fixture note adapter.");
        var original = SqlNoteWriteBaseline.ReadOriginal(cs, document, row);
        var intent = original.CreateIntent(Guid.NewGuid(), Guid.NewGuid(), "confirmed before freeze");
        var adapter = new SqlNoteWriteAdapter(original);
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var held = Task.Run(() => SqlWriteExecutor.Execute(cs, intent,
                new SqlWriteAdmissionChecks.HeldProbeAdapter(adapter, entered, release)));
            try
            {
                if (!entered.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Freeze fixture writer did not enter.");
                // An already-open legacy client may have cached its original
                // revision. It must not be admitted beside the live scoped
                // transaction, even though its Shared barrier is compatible.
                LegacyMustRefuse();
                using (var legacy = conn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    var refused = false;
                    try { SqlWriteClientAdmission.RequireLegacyWriteAdmission(conn, legacy); }
                    catch (InvalidOperationException) { refused = true; }
                    finally { if (legacy.Connection is not null) legacy.Rollback(); }
                    if (!refused) throw new InvalidOperationException("Mixed legacy/scoped admission was accepted.");
                }
                try
                {
                    SqlWriteProtocolFreeze.FreezeOwnedFixture(cs, token, epoch, 0);
                    throw new Exception("Freeze succeeded before active scoped transaction drained.");
                }
                catch (SqlWriteScopeLockException) { }
                if (!Enabled().SequenceEqual(enabled))
                    throw new Exception("Failed freeze changed adapter admission.");
            }
            finally
            {
                release.Set();
                if (!held.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Held writer did not drain.");
            }
            if (held.Result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Pre-freeze writer did not preserve its COMMIT.");
        }
        Pass("s1_freeze_refuses_while_transaction_holds_protocol_and_preserves_enabled_kinds");
        var next = SqlNoteWriteBaseline.ReadOriginal(cs, document, row);
        var delayed = next.CreateIntent(Guid.NewGuid(), Guid.NewGuid(), "must not replay after freeze");
        try
        {
            SqlWriteProtocolFreeze.FreezeOwnedFixture(cs, token, Guid.NewGuid(), 0);
            throw new Exception("Freeze accepted wrong epoch.");
        }
        catch (SqlException ex) when (ex.Number == 51006) { }
        if (!Enabled().SequenceEqual(enabled)) throw new Exception("Wrong epoch changed adapters.");
        var frozen = SqlWriteProtocolFreeze.FreezeOwnedFixture(cs, token, epoch);
        if (frozen.DisabledKinds != enabled.Length || Enabled().Length != 0)
            throw new Exception("Incomplete freeze.");
        LegacyMustRefuse();
        using (var legacy = conn.BeginTransaction(IsolationLevel.Serializable))
        {
            var refused = false;
            try { _ = SqlServerDatabase.LockRevision(conn, legacy); }
            catch (InvalidOperationException) { refused = true; }
            finally { if (legacy.Connection is not null) legacy.Rollback(); }
            if (!refused) throw new InvalidOperationException("Frozen protocol allowed a legacy revision writer.");
        }
        var blocked = SqlWriteExecutor.Execute(cs, delayed, new SqlNoteWriteAdapter(next));
        if (blocked.State != SqlWriteExecutionState.Rejected || blocked.SqlErrorNumber != 51006)
            throw new Exception("New scoped write admitted after freeze.");
        if (SqlWriteExecutor.Reconcile(cs, intent).State != SqlWriteExecutionState.ConfirmedApplied ||
            SqlWriteExecutor.Reconcile(cs, delayed).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Freeze lost receipt or failed to fence delayed operation.");
        if (SqlWriteExecutor.Execute(cs, delayed, new SqlNoteWriteAdapter(next)).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Delayed fenced operation could replay.");
        if (!Equals(SqlNoteWriteBaseline.ReadOriginal(cs, document, row).OriginalNote.Value, "confirmed before freeze"))
            throw new Exception("Freeze changed committed business data.");
        Pass("s1_freeze_blocks_new_writes_preserves_committed_receipt_and_fences_delayed_operation");

        // Explicit fixture-only restoration, not a production resume function.
        // Leave immutable fences intact. Never run this after a failed assertion.
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, tx, new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]));
            using var cmd = new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2", conn, tx);
            var parameter = cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64);
            foreach (var kind in enabled)
            {
                parameter.Value = kind;
                if (cmd.ExecuteNonQuery() != 1) throw new Exception("Exact test adapter restore failed.");
            }
            tx.Commit();
        }
        if (!Enabled().SequenceEqual(enabled) ||
            SqlWriteExecutor.Execute(cs, delayed, new SqlNoteWriteAdapter(next)).State != SqlWriteExecutionState.ConfirmedFenced)
            throw new Exception("Fixture resume lost terminal fence.");
        Pass("s1_freeze_terminal_fence_survives_explicit_test_adapter_restoration");
        return outcomes.ToArray();
    }
}
