using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectArchiveCommand;

internal static class SqlObjectArchiveFamilyChecks
{
    // Independent native evidence of the full archived folder and a foreign
    // folder. The owner archive bit/date are checked separately by the caller.
    // Agreement/card fields, signed act and positions, registered-file hashes
    // and KS-3 ledgers must remain byte/scalar exact through archive and return.
    internal static SqlWriteValue[] ReadProtectedGroup(SqlConnection conn, string nonce, int owner, int peer, long agreement)
    {
        if (owner <= 0 || peer <= 0 || owner == peer || agreement <= 0)
            throw new ArgumentOutOfRangeException(nameof(owner));
        using var snapshotConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(conn.ConnectionString, nonce);
        using var tx = snapshotConn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(snapshotConn, tx, nonce);
        using var cmd = new SqlCommand("""
            SELECT o.* FROM dbo.objects o WHERE o.id=@peer;
            SELECT a.* FROM dbo.agreements a WHERE a.object_id IN(@owner,@peer) ORDER BY a.id;
            SELECT c.* FROM dbo.contracts c WHERE c.object_id IN(@owner,@peer) ORDER BY c.id;
            SELECT s.* FROM dbo.systems s JOIN dbo.contracts c ON c.id=s.contract_id
                WHERE c.object_id IN(@owner,@peer) ORDER BY s.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id JOIN dbo.contracts c ON c.id=s.contract_id
                WHERE c.object_id IN(@owner,@peer) ORDER BY p.id;
            SELECT a.* FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
                WHERE c.object_id IN(@owner,@peer) ORDER BY a.id;
            SELECT l.* FROM dbo.act_lines l JOIN dbo.acts a ON a.id=l.act_id JOIN dbo.contracts c ON c.id=a.contract_id
                WHERE c.object_id IN(@owner,@peer) ORDER BY l.id;
            SELECT f.* FROM dbo.agreement_files f JOIN dbo.agreements a ON a.id=f.agreement_id
                WHERE a.object_id IN(@owner,@peer) ORDER BY f.id;
            SELECT m.* FROM dbo.agreement_migration_links m JOIN dbo.contracts c ON c.id=m.document_id
                WHERE c.object_id IN(@owner,@peer) ORDER BY m.document_id;
            SELECT a.* FROM dbo.attachments a JOIN dbo.contracts c ON c.id=a.contract_id
                WHERE c.object_id IN(@owner,@peer) ORDER BY a.id;
            SELECT [key],[value] FROM dbo.meta WHERE [key] IN(@initial,@groups,@order,@deductions) ORDER BY [key];
            """, snapshotConn, tx);
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = owner;
        cmd.Parameters.Add("@peer", SqlDbType.BigInt).Value = peer;
        cmd.Parameters.Add("@initial", SqlDbType.NVarChar, 512).Value = SqlServerKsInitialCosts.Key(agreement);
        cmd.Parameters.Add("@groups", SqlDbType.NVarChar, 512).Value = SqlServerKsExplicitGroups.Key(agreement);
        cmd.Parameters.Add("@order", SqlDbType.NVarChar, 512).Value = SqlServerKsExplicitGroups.OrderKey(agreement);
        cmd.Parameters.Add("@deductions", SqlDbType.NVarChar, 512).Value = SqlServerKsExplicitGroups.OptionalDeductionsKey(agreement);
        var witness = new List<SqlWriteValue>();
        void Add(object? value) => witness.Add(SqlWriteValue.From(value is byte[] bytes ? Convert.ToHexString(bytes) : value));
        using (var reader = cmd.ExecuteReader())
        {
            do
            {
                Add(reader.FieldCount);
                for (var i = 0; i < reader.FieldCount; i++)
                { Add(reader.GetName(i)); Add(reader.GetDataTypeName(i)); }
                while (reader.Read())
                {
                    Add(true);
                    for (var i = 0; i < reader.FieldCount; i++) Add(reader.IsDBNull(i) ? null : reader.GetValue(i));
                }
                Add(false);
            } while (reader.NextResult());
        }
        tx.Rollback();
        return witness.ToArray();
    }

    // Only the nonce-bound disposable fixture calls this. Both the trigger and the
    // provisional journal live inside a trial transaction and must roll back together.
    internal static void RequireTerminalRollback(SqlConnection conn, string nonce, Command command, int annex)
    {
        if (annex <= 0) throw new ArgumentOutOfRangeException(nameof(annex));
        SqlWriteValue[] ReadAnnex(SqlTransaction read)
        {
            using var cmd = new SqlCommand(
                "SELECT locked_by,form,declared_total,locked FROM dbo.contracts WHERE id=@annex;",
                read.Connection ?? throw new InvalidOperationException("Missing read transaction."), read);
            cmd.Parameters.Add("@annex", SqlDbType.BigInt).Value = annex;
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) throw new InvalidOperationException("Missing protected appendix.");
            var fields = Enumerable.Range(0, reader.FieldCount).Select(i =>
                SqlWriteValue.From(reader.IsDBNull(i) ? null : reader.GetValue(i))).ToArray();
            if (reader.Read() || reader.NextResult()) throw new InvalidOperationException("Ambiguous protected appendix.");
            return fields;
        }
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        SqlWriteValue[] original;
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            original = ReadAnnex(tx);
            if (SqlWritePreparation.Read(conn, tx, prepared.ExecutionScope, command.Intent,
                    admitMissing: true, schema32FixtureNonce: nonce).State != SqlWriteJournalState.NotRecorded)
                throw new InvalidOperationException("Archive trial requires an unrecorded operation.");
            using var fault = new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_archive_annex_fault ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{command.Intent.OperationId:D}')
                    BEGIN
                        UPDATE dbo.contracts SET locked_by=N'wrong signer',form=N'',declared_total=NULL WHERE id={annex};
                        IF @@ROWCOUNT<>1 THROW 51007,'Missing special appendix for archive fault',1;
                    END;
                END;
                """, conn, tx);
            fault.ExecuteNonQuery();
            try
            {
                _ = command.ApplyAndRecord(conn, tx, command.Intent);
                throw new InvalidOperationException("Archive committed a changed protected appendix header.");
            }
            catch (DBConcurrencyException)
            {
                if (SqlWriteReceiptStore.Lookup(conn, tx, command.Intent).State != SqlWriteJournalState.Recorded)
                    throw new InvalidOperationException("Expected discrepancy after, not before, the provisional journal.");
            }
            // The installed business guard normally refuses a business
            // UPDATE as soon as the provisional journal exists. This exact
            // rejection is the expected earlier layer of the same rollback.
            // Other SQL/admission/trigger errors must still fail the test.
            catch (SqlException error) when (error.Number == 51005 &&
                error.Message.Contains("Missing operation ownership or terminal operation", StringComparison.Ordinal))
            { }
        }
        finally { tx.Rollback(); }
        // Rollback released the trial's exclusive operation lock. The
        // journal lookup deliberately requires that lock even for absence.
        // Observe through a fresh owned session and the same canonical
        // operation/protocol prefix, without entering a writer or retrying DML.
        using var readerConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(conn.ConnectionString, nonce);
        using var check = readerConn.BeginTransaction(IsolationLevel.ReadCommitted);
        SqlWriteClientAdmission.RequireOwnedFixture(readerConn, check, nonce);
        SqlWriteScopeLocks.Acquire(readerConn, check, new SqlWriteScopePlan(
            prepared.ExecutionScope.Requests.Take(SqlWriteScopeLocks.ReservedExecutorRequests)));
        if (!original.SequenceEqual(ReadAnnex(check)) ||
            SqlWriteReceiptStore.Lookup(readerConn, check, command.Intent).State != SqlWriteJournalState.NotRecorded)
            throw new InvalidOperationException("Archive fault retained a changed appendix or terminal receipt.");
        check.Rollback();
    }
}
