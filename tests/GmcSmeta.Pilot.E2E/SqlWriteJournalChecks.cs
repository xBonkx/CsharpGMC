using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Journal/reconciliation checks on the caller's freshly created synthetic fixture only.</summary>
internal static class SqlWriteJournalChecks
{
    internal static string[] Run(string cs, Guid session, int document, long row)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        using (var ddl = new SqlCommand(SqlWriteProtocolSchema.JournalDdl, conn)) ddl.ExecuteNonQuery();
        using (var track = new SqlCommand("ALTER TABLE dbo.gmc_write_operations ENABLE CHANGE_TRACKING", conn)) track.ExecuteNonQuery();
        using (var noCount = new SqlCommand("SET NOCOUNT ON", conn)) noCount.ExecuteNonQuery();
        SqlWriteIntent Intent(string before, string after, Guid? id = null, Guid? owner = null) =>
            new(id ?? Guid.NewGuid(), owner ?? session, "note", [new(new(SqlWriteEntity.Position, row, "note"),
                SqlWriteValue.From(before), SqlWriteValue.From(after))]);
        SqlWriteScopePlan Plan(SqlWriteIntent intent) => new([
            new(SqlWriteScopeKey.ForOperation(intent.OperationId), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Contract, document, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Position, row, SqlWriteScopeRole.Field, "note"), SqlWriteLockMode.Exclusive)]);
        var results = new List<string>();
        void Pass(string name) { results.Add(name); Console.WriteLine("PASS " + name); }
        var intent = Intent("", "journal note");
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, tx, Plan(intent), 0);
            if (SqlWriteReceiptStore.Lookup(conn, tx, intent).State != SqlWriteJournalState.NotRecorded) throw new InvalidOperationException("Fresh operation already exists.");
            SqlWriteReceiptStore.Record(conn, tx, intent, ApplyNote(conn, tx, intent));
            tx.Commit(); // Deliberately discard the in-memory receipt, as after lost ACK.
        }
        using var observer = new SqlConnection(cs);
        observer.Open();
        using (var noCount = new SqlCommand("SET NOCOUNT ON", observer)) noCount.ExecuteNonQuery();
        using (var tx = observer.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(observer, tx, Plan(intent), 0);
            var reconciled = SqlWriteReceiptStore.Lookup(observer, tx, intent);
            if (reconciled.Receipt?.Changes.Single().After.Value is not "journal note") throw new InvalidOperationException("Committed receipt not reconciled.");
            tx.Commit();
        }
        Pass("committed_receipt_reconciled_without_replaying_update");
        foreach (var changed in new[] { Intent("changed original", "journal note", intent.OperationId),
                     Intent("", "journal note", intent.OperationId, Guid.NewGuid()) })
        {
            using var tx = observer.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteScopeLocks.Acquire(observer, tx, Plan(changed), 0);
            try
            {
                SqlWriteReceiptStore.Lookup(observer, tx, changed);
                throw new InvalidOperationException("Operation identity reused for another request/session.");
            }
            catch (InvalidDataException) { }
            finally { tx.Rollback(); }
        }
        Pass("operation_reuse_with_changed_original_or_owner_rejected");
        using (var tx = observer.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteReceiptStore.Lookup(observer, tx, intent);
                throw new InvalidOperationException("Unfenced journal absence check admitted.");
            }
            catch (SqlException ex) when (ex.Number == 51002) { }
            finally { tx.Rollback(); }
        }
        Pass("journal_lookup_requires_exclusive_operation_lock");

        var pending = Intent("journal note", "pending note");
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, tx, Plan(pending), 0);
            SqlWriteReceiptStore.Record(conn, tx, pending, ApplyNote(conn, tx, pending));
            using (var peerTx = observer.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                try
                {
                    SqlWriteScopeLocks.Acquire(observer, peerTx, Plan(pending), 0);
                    throw new InvalidOperationException("Pending operation incorrectly treated as absent.");
                }
                catch (SqlWriteScopeLockException ex) when (ex.ReturnCode == -1) { }
                finally { peerTx.Rollback(); }
            }
            tx.Commit();
        }
        using (var tx = observer.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(observer, tx, Plan(pending), 0);
            if (SqlWriteReceiptStore.Lookup(observer, tx, pending).State != SqlWriteJournalState.Recorded) throw new InvalidOperationException("Late outcome not found.");
            tx.Commit();
        }
        Pass("pending_commit_cannot_be_mistaken_for_missing_operation");
        var rejected = Intent("pending note", "rollback note");
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, tx, Plan(rejected), 0);
            SqlWriteReceiptStore.Record(conn, tx, rejected, ApplyNote(conn, tx, rejected));
            tx.Rollback();
        }
        using (var tx = observer.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(observer, tx, Plan(rejected), 0);
            if (SqlWriteReceiptStore.Lookup(observer, tx, rejected).State != SqlWriteJournalState.NotRecorded) throw new InvalidOperationException("Rolled back receipt persisted.");
            tx.Commit();
        }
        using (var actual = new SqlCommand("SELECT note FROM dbo.positions WHERE id=@id", observer))
        {
            actual.Parameters.Add("@id", SqlDbType.BigInt).Value = row;
            if (!Equals(actual.ExecuteScalar(), "pending note")) throw new InvalidOperationException("Rollback did not restore actual field.");
        }
        Pass("mutation_and_receipt_rollback_together");
        using (var tx = observer.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(observer, tx, Plan(rejected), 0);
            if (SqlWriteReceiptStore.FenceIfUnrecorded(observer, tx, rejected).State != SqlWriteJournalState.Fenced)
                throw new InvalidOperationException("Missing operation not fenced.");
            tx.Commit();
        }
        // Simulates the original attempt arriving only AFTER reconciliation fenced its operation ID.
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(conn, tx, Plan(rejected), 0);
            if (SqlWriteReceiptStore.Lookup(conn, tx, rejected).State != SqlWriteJournalState.Fenced)
                throw new InvalidOperationException("Delayed writer bypassed terminal fence.");
            if (SqlWriteReceiptStore.FenceIfUnrecorded(conn, tx, rejected).State != SqlWriteJournalState.Fenced)
                throw new InvalidOperationException("Repeated fence did not preserve terminal outcome.");
            tx.Commit();
        }
        Pass("late_original_attempt_rejected_by_durable_terminal_fence");
        using (var tx = observer.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteScopeLocks.Acquire(observer, tx, Plan(intent), 0);
            if (SqlWriteReceiptStore.FenceIfUnrecorded(observer, tx, intent).State != SqlWriteJournalState.Recorded)
                throw new InvalidOperationException("Committed operation overwritten by cancellation fence.");
            tx.Commit();
        }
        Pass("terminal_fence_never_overwrites_committed_receipt");
        using (var tx = observer.BeginTransaction(IsolationLevel.Snapshot))
        {
            try
            {
                SqlWriteReceiptStore.Lookup(observer, tx, intent);
                throw new InvalidOperationException("Stale Snapshot reconciliation accepted.");
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("Journal reconciliation requires", StringComparison.Ordinal)) { }
            finally { tx.Rollback(); }
        }
        Pass("snapshot_journal_lookup_rejected_before_stale_absence");

        // Deliberately malformed synthetic terminal rows, not business writes.
        // Generate the oversized LOB on the server to exercise the native length
        // guard without allocating or uploading it in the test client.
        foreach (var size in new[] { 0, SqlWriteReceiptCodec.MaxPayloadBytes + 1 })
        {
            var corrupt = Intent("pending note", "malformed evidence");
            using var tx = observer.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteScopeLocks.Acquire(observer, tx, Plan(corrupt), 0);
            using (var insert = new SqlCommand("""
                INSERT dbo.gmc_write_operations
                  (operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,notification)
                VALUES(@id,@session,@hash,@version,1,
                  CONVERT(varbinary(max),REPLICATE(CONVERT(varchar(max),'x'),@length)),0x01);
                """, observer, tx))
            {
                insert.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = corrupt.OperationId;
                insert.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value = corrupt.ClientSessionId;
                insert.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = Convert.FromHexString(corrupt.RequestFingerprint);
                insert.Parameters.Add("@version", SqlDbType.Int).Value = SqlWriteReceiptCodec.Version;
                insert.Parameters.Add("@length", SqlDbType.Int).Value = size;
                insert.ExecuteNonQuery();
            }
            try
            {
                SqlWriteReceiptStore.Lookup(observer, tx, corrupt);
                throw new InvalidOperationException("Malformed terminal receipt was accepted.");
            }
            catch (InvalidDataException ex) when (ex.Message == "Invalid receipt payload length.") { }
            finally { tx.Rollback(); }
        }
        Pass("journal_rejects_empty_and_oversized_receipt_before_client_payload_allocation");

        // A correct receipt with a malformed, empty or oversized invalidation
        // cannot become confirmed evidence. SQL computes only a bounded digest.
        foreach (var size in new[] { 0, SqlWriteReceiptCodec.MaxPayloadBytes + 1, 88 })
        {
            var corrupt = Intent("pending note", "malformed notification");
            var receipt = SqlWriteReceiptCodec.Encode(new SqlWriteReceipt(corrupt,
                corrupt.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
            using var tx = observer.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteScopeLocks.Acquire(observer, tx, Plan(corrupt), 0);
            using (var insert = new SqlCommand("""
                INSERT dbo.gmc_write_operations
                  (operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,notification)
                VALUES(@id,@session,@hash,@version,1,@receipt,
                  CONVERT(varbinary(max),REPLICATE(CONVERT(varchar(max),'x'),@length)));
                """, observer, tx))
            {
                insert.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = corrupt.OperationId;
                insert.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value = corrupt.ClientSessionId;
                insert.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = Convert.FromHexString(corrupt.RequestFingerprint);
                insert.Parameters.Add("@version", SqlDbType.Int).Value = SqlWriteReceiptCodec.Version;
                insert.Parameters.Add("@receipt", SqlDbType.VarBinary, -1).Value = receipt;
                insert.Parameters.Add("@length", SqlDbType.Int).Value = size;
                insert.ExecuteNonQuery();
            }
            try
            {
                SqlWriteReceiptStore.Lookup(observer, tx, corrupt);
                throw new InvalidOperationException("Malformed terminal notification was accepted.");
            }
            catch (InvalidDataException ex) when (ex.Message is "Invalid terminal notification budget." or
                "Terminal notification differs from the recorded receipt.") { }
            finally { tx.Rollback(); }
        }
        Pass("journal_refuses_malformed_notification_with_valid_receipt");
        return results.ToArray();
    }

    private static SqlWriteReceipt ApplyNote(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        var change = intent.Changes.Single();
        using var command = new SqlCommand("UPDATE dbo.positions SET note=@after OUTPUT deleted.note,inserted.note " +
            "WHERE id=@id AND note COLLATE Latin1_General_100_BIN2=@before COLLATE Latin1_General_100_BIN2 " +
            "AND DATALENGTH(note)=DATALENGTH(@before)", conn, tx);
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = change.Target.Id;
        command.Parameters.Add("@before", SqlDbType.NVarChar, -1).Value = change.Expected.Value!;
        command.Parameters.Add("@after", SqlDbType.NVarChar, -1).Value = change.Desired.Value!;
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Synthetic note CAS rejected.");
        return new SqlWriteReceipt(intent, [new(change.Target, SqlWriteValue.From(reader.GetString(0)), SqlWriteValue.From(reader.GetString(1)))]);
    }
}
