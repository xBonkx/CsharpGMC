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
        Check(SqlServerDatabase.Revision(conn) == rev &&
            Equals(Capture(row).OriginalNote.Value,"schema32 left") &&
            Equals(Capture(row+1).OriginalNote.Value,"schema32 right"),
            "Freeze changed confirmed business data.");
        Pass("s1_schema32_note_fifo_drain_freeze_and_receipt_preservation");
        return results.ToArray();
    }
}
