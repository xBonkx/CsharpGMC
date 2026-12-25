using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectArchiveCommand;

internal static class SqlObjectArchiveFamilyChecks
{
    // Only the nonce-bound disposable fixture calls this. Both the trigger and the
    // provisional journal live inside a trial transaction and must roll back together.
    internal static void RequireTerminalRollback(SqlConnection conn, string nonce, Command command, int annex)
    {
        if (annex <= 0) throw new ArgumentOutOfRangeException(nameof(annex));
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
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
        }
        finally { tx.Rollback(); }
    }
}
