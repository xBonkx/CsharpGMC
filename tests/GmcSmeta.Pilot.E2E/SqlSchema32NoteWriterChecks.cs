using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>First real write-path rehearsal on a synthetic schema32-shaped
/// fixture. Never uses the actual AGR10 migration or a restored database.</summary>
internal static class SqlSchema32NoteWriterChecks
{
    internal static string[] Run(string cs, string nonce, int contract, long row, int otherContract, long otherRow)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        var results = new List<string>();
        void Pass(string name) { results.Add(name); Console.WriteLine("PASS " + name); }
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        void Exec(string sql, SqlTransaction? tx = null)
        {
            using var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = 30 };
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = otherContract;
            cmd.ExecuteNonQuery();
        }
        object? Scalar(string sql)
        {
            using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.Add("@row", SqlDbType.BigInt).Value = row;
            return cmd.ExecuteScalar();
        }
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            tx.Rollback();
        }
        // Database options are fixture-only and must be applied outside a
        // transaction. The exact catalog name was checked above.
        var catalog = conn.Database;
        using (var master = new SqlConnection(new SqlConnectionStringBuilder(cs)
            { InitialCatalog = "master", Pooling = false }.ConnectionString))
        {
            master.Open();
            using var cmd = new SqlCommand("ALTER DATABASE [" + catalog + "] SET ALLOW_SNAPSHOT_ISOLATION ON; " +
                "ALTER DATABASE [" + catalog + "] SET CHANGE_TRACKING = ON (CHANGE_RETENTION=2 DAYS,AUTO_CLEANUP=ON);", master);
            cmd.ExecuteNonQuery();
        }
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            Exec(SqlSchema32ReviewChecks.SyntheticShapeDdl, tx);
            // The other contract is deliberately linked. It must not be
            // admitted merely because its row has an otherwise valid identity.
            Exec("""
                INSERT dbo.agreements(object_id) SELECT object_id FROM dbo.contracts WHERE id=@contract;
                UPDATE dbo.contracts SET agreement_id=CONVERT(bigint,SCOPE_IDENTITY()) WHERE id=@contract;
                """, tx);
            Exec(SqlWriteProtocolSchema.JournalDdl, tx);
            Exec("ALTER TABLE dbo.gmc_write_operations ENABLE CHANGE_TRACKING;", tx);
            tx.Commit();
        }
        var rev = SqlServerDatabase.Revision(conn);
        var epoch = SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32Fixture(cs, nonce);
        Check(Equals(Scalar("SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE enabled=1"),0),
            "Fixture installer must leave note admission disabled.");
        try
        {
            SqlWriteClientAdmission.RequireLegacyWorkspace(conn);
            throw new Exception("Legacy startup admitted the schema32 protocol.");
        }
        catch (InvalidOperationException) { }
        try
        {
            using var legacy = SqlServerDatabase.Open(cs);
            throw new Exception("Ordinary schema32 opener accepted the synthetic catalog.");
        }
        catch (InvalidOperationException) { }
        // A direct legacy UPDATE must also be refused by server guards,
        // even if an old executable never performs the new startup check.
        try
        {
            using var raw = new SqlCommand("UPDATE dbo.positions SET note=N'legacy bypass' WHERE id=@row;", conn);
            raw.Parameters.Add("@row", SqlDbType.BigInt).Value = row;
            raw.ExecuteNonQuery();
            throw new Exception("Server guard admitted a legacy write.");
        }
        catch (SqlException ex) when (ex.Number == 51005) { }
        Pass("s1_schema32_note_fixture_installs_disabled_and_refuses_legacy_startup_and_dml");

        // A self-consistent manifest for an older guard must not admit writes
        // or a new authoritative read. Alter only a fresh owned fixture inside
        // a rolled-back transaction; do not make a lasting guard downgrade.
        var positionTableId = (int)(Scalar("SELECT OBJECT_ID(N'dbo.positions',N'U')") ??
            throw new InvalidOperationException("Missing position table."));
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            var older = SqlWriteProtocolSchema.GuardDdl("positions",positionTableId)
                .Replace("CREATE TRIGGER","ALTER TRIGGER",StringComparison.Ordinal)
                .Replace(SqlWriteProtocolSchema.BusinessGuardGeneration,"GMC_SQL_WRITE_GUARD_V2",StringComparison.Ordinal);
            using (var alter = new SqlCommand(older,conn,tx)) alter.ExecuteNonQuery();
            using (var refreshHash = new SqlCommand("""
                UPDATE dbo.gmc_write_guard_manifest
                SET definition_hash=HASHBYTES('SHA2_256',CONVERT(varbinary(max),OBJECT_DEFINITION(trigger_object_id)))
                WHERE table_object_id=@table;
                """,conn,tx))
            {
                refreshHash.Parameters.Add("@table",SqlDbType.Int).Value=positionTableId;
                Check(refreshHash.ExecuteNonQuery()==1,"Missing fixture guard manifest row.");
            }
            using (var check = new SqlCommand("SELECT CASE WHEN " +
                SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate + " THEN 1 ELSE 0 END;",conn,tx))
                Check(Equals(check.ExecuteScalar(),0),"Older self-consistent guard generation was admitted.");
            tx.Rollback();
        }
        Check(Equals(Scalar("SELECT CASE WHEN " + SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate +
            " THEN 1 ELSE 0 END;"),1),"Rollback did not restore the exact current guard generation.");
        Pass("s1_schema32_old_guard_generation_rejected_even_with_matching_hash");

        var session = Guid.NewGuid();
        var peer = Guid.NewGuid();
        SqlNoteWriteBaseline Capture(long target) => SqlSchema32NoteCommand.CaptureOwned(cs, nonce, [(contract,target)])[0];
        SqlSchema32NoteCommand Make(SqlNoteWriteBaseline basis, Guid owner, string value) =>
            SqlSchema32NoteCommand.Create(nonce,basis,Guid.NewGuid(),owner,value);
        SqlWriteExecutionResult Execute(SqlSchema32NoteCommand c) => SqlWriteExecutor.Execute(cs,c.Intent,c);
        var original = Capture(row);
        Check(original.ProtocolEpoch == epoch && original.Schema32Fixture, "Incorrect schema32 original.");
        var disabled = Make(original,session,"disabled");
        Check(Execute(disabled).State == SqlWriteExecutionState.Rejected,
            "Disabled fixture adapter accepted a new operation.");
        try
        {
            _ = SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(otherContract,otherRow)]);
            throw new Exception("Linked agreement contract admitted a note original.");
        }
        catch (SqlWriteDependencyException) { }
        Pass("s1_schema32_note_refuses_disabled_adapter_and_linked_contract");

        // Explicit enable of the single reviewed test adapter, not an installer
        // feature and never a production route.
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            Exec("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=N'fixture32_position_note' AND protocol_version=2;",tx);
            tx.Commit();
        }
        // A caller holding only an operation lock cannot bypass the shared
        // barrier used by freeze, even with apparently valid session context.
        void RequireRawGuardRefusal(bool sharedProtocol, string kind)
        {
            using var raw = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
            using var tx = raw.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(raw, tx, nonce);
            var operation = Guid.NewGuid();
            var requests = new List<SqlWriteScopeRequest>
            {
                new(SqlWriteScopeKey.ForOperation(operation), SqlWriteLockMode.Exclusive)
            };
            if (sharedProtocol) requests.Add(new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Shared));
            SqlWriteScopeLocks.Acquire(raw, tx, new(requests));
            using var cmd = new SqlCommand("""
                EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Protocol',@value=2;
                EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Operation',@value=@operation;
                EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Session',@value=@session;
                EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Epoch',@value=@epoch;
                EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Kind',@value=@kind;
                UPDATE dbo.positions SET note=N'raw bypass must never persist' WHERE id=@row;
                """, raw, tx);
            cmd.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operation;
            cmd.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value = session;
            cmd.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
            cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = kind;
            cmd.Parameters.Add("@row", SqlDbType.BigInt).Value = row;
            try
            {
                cmd.ExecuteNonQuery();
                throw new Exception("Raw mutation bypassed protocol barrier or adapter admission.");
            }
            catch (SqlException ex) when (ex.Number == 51005) { }
            // Never commit; disposal rolls back if the trigger did not already do so.
            // Non-pooled owned transport cannot retain this deliberately constructed context.
        }
        RequireRawGuardRefusal(false, SqlSchema32NoteCommand.CommandKind);
        RequireRawGuardRefusal(true, "unregistered_fixture_kind");
        Check(Equals(Capture(row).OriginalNote,original.OriginalNote),
            "Raw guard refusal changed the original note.");
        Pass("s1_schema32_guard_requires_shared_protocol_and_registered_adapter");

        // A live shared owner must prevent an exclusive freeze; a timed-out
        // attempt may not change the enabled set or epoch.
        using (var held = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using (var tx = held.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(held,tx,nonce);
            SqlWriteScopeLocks.Acquire(held,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Shared)]));
            try
            {
                SqlWriteProtocolFreeze.FreezeOwnedSchema32Fixture(cs,nonce,epoch,0);
                throw new Exception("Freeze succeeded before a shared owner drained.");
            }
            catch (SqlWriteScopeLockException) { }
            Check(Equals(Scalar("SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE enabled=1"),1) &&
                Equals(Scalar("SELECT epoch FROM dbo.gmc_write_protocol WHERE id=1"),epoch),
                "Timed-out freeze changed adapter admission or epoch.");
            tx.Rollback();
        }
        Pass("s1_schema32_freeze_waits_for_shared_protocol_owner");

        var originals = SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(contract,row),(contract,row+1)]);
        var left = Make(originals[0],session,"schema32 left");
        var right = Make(originals[1],peer,"schema32 right");
        // Preserve the same existing FIFO and exact prepared commands.
        var leftGate = new OrderedWriteGate(); var rightGate = new OrderedWriteGate();
        var leftQueue = new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,
            c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs,c))));
        var rightQueue = new ContractCellSaveQueue(new SqlWriteQueueMode(peer,epoch,
            c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs,c))));
        var first = leftQueue.EnqueueScoped(SqlWriteExecutor.Prepare(left.Intent,left),leftGate.Reserve());
        var second = rightQueue.EnqueueScoped(SqlWriteExecutor.Prepare(right.Intent,right),rightGate.Reserve());
        var resultsPair = Task.WhenAll(first,second).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(resultsPair.All(r => r.Saved) && Equals(Capture(row).OriginalNote.Value,"schema32 left") &&
            Equals(Capture(row+1).OriginalNote.Value,"schema32 right"),"Independent schema32 writes failed.");
        Pass("s1_schema32_note_two_independent_fifo_sessions_commit");

        var stale = Make(originals[0],peer,"stale peer");
        var rejected = Execute(stale);
        Check(rejected.State == SqlWriteExecutionState.Rejected &&
            Equals(Capture(row).OriginalNote.Value,"schema32 left"),"Overlapping write overwrote confirmed note.");
        var prior = SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,left.Intent);
        Check(SqlWriteReceipt.IsConfirmed(session,left.Intent,prior) && prior.AlreadyRecorded,
            "Exact schema32 acknowledgement was lost.");
        var missing = Make(Capture(row),session,"must never replay");
        Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,missing.Intent).State == SqlWriteExecutionState.ConfirmedFenced &&
            Execute(missing).State == SqlWriteExecutionState.ConfirmedFenced,"Fenced schema32 operation replayed.");
        Check(SqlServerDatabase.Revision(conn) == rev, "Scoped notes touched the global revision.");
        Check(Equals(Scalar("SELECT note FROM dbo.positions WHERE id=@row"),"schema32 left"),"Authoritative note changed.");
        Pass("s1_schema32_note_overlap_ack_reconciliation_and_fence_preserve_meta_rev");

        // Seal both existing FIFO owners before the server-side freeze. Do
        // not restore adapter admission or remove guards on this fixture.
        Task.WhenAll(leftQueue.SealScopedAndDrainAsync(),rightQueue.SealScopedAndDrainAsync())
            .WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        var afterStop = Make(Capture(row),session,"must not save after stop");
        var stopped = SqlWriteProtocolFreeze.FreezeOwnedSchema32Fixture(cs,nonce,epoch);
        Check(stopped.DisabledKinds == 1 && Equals(Scalar("SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE enabled=1"),0),
            "Schema32 freeze did not close the only new writer.");
        Check(Execute(afterStop).State == SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,left.Intent,SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,left.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,afterStop.Intent).State == SqlWriteExecutionState.ConfirmedFenced &&
            Execute(afterStop).State == SqlWriteExecutionState.ConfirmedFenced,
            "Freeze did not preserve terminal evidence or block delayed submission.");
        RequireRawGuardRefusal(true, SqlSchema32NoteCommand.CommandKind);
        var repeatedStop = SqlWriteProtocolFreeze.FreezeOwnedSchema32Fixture(cs,nonce,epoch);
        Check(repeatedStop.DisabledKinds == 0 && repeatedStop.Epoch == epoch,
            "Repeated fixture stop did not preserve the epoch and disabled state.");
        Check(SqlServerDatabase.Revision(conn) == rev &&
            Equals(Capture(row).OriginalNote.Value,"schema32 left") &&
            Equals(Capture(row+1).OriginalNote.Value,"schema32 right"),
            "Freeze changed confirmed business data.");
        Pass("s1_schema32_note_fifo_drain_freeze_and_receipt_preservation");
        Pass("s1_schema32_frozen_guard_refuses_raw_dml_and_repeat_stop_preserves_epoch");
        return results.ToArray();
    }
}
