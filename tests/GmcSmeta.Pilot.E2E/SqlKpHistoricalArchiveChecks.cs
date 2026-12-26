using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlKpArchiveCommand;

internal static class SqlKpHistoricalArchiveChecks
{
    internal static void CheckStaleOwners(SqlConnection conn, string nonce, Command restore, int parent, int peer, long agreement)
    {
        if (parent <= 0 || peer <= 0 || peer == parent || peer == restore.DocumentId || agreement <= 0) throw new ArgumentOutOfRangeException(nameof(parent));
        var prepared = SqlWriteExecutor.Prepare(restore.Intent, restore);
        foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
        {
            if (!prepared.ExecutionScope.Requests.Contains(new SqlWriteScopeRequest(
                    new(SqlWriteEntity.Contract, parent, role), SqlWriteLockMode.Shared)) ||
                !prepared.ExecutionScope.Requests.Contains(new SqlWriteScopeRequest(
                    new(SqlWriteEntity.Agreement, agreement, role), SqlWriteLockMode.Shared)))
                throw new InvalidOperationException("The retained base/card do not hold their exact read scopes.");
        }
        foreach (var mutation in new[]
        {
            "UPDATE dbo.contracts SET name=N'QA stale historical parent' WHERE id=@parent;",
            "UPDATE dbo.contracts SET locked=1 WHERE id=@parent;",
            "UPDATE dbo.agreements SET subject=N'QA stale historical card' WHERE id=@agreement;",
            "UPDATE dbo.contracts SET agreement_id=@agreement,kind=N'main',locked=1,annex_number=N'A-01' WHERE id=@peer;"
        })
        {
            using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
                if (SqlWritePreparation.Read(conn, tx, prepared.ExecutionScope, restore.Intent,
                    admitMissing: true, schema32FixtureNonce: nonce).State != SqlWriteJournalState.NotRecorded)
                    throw new InvalidOperationException("Unexpected retained restore receipt.");
                using var fault = new SqlCommand(mutation, conn, tx);
                fault.Parameters.Add("@parent", SqlDbType.BigInt).Value = parent;
                fault.Parameters.Add("@peer", SqlDbType.BigInt).Value = peer;
                fault.Parameters.Add("@agreement", SqlDbType.BigInt).Value = agreement;
                if (SqlDmlCount.Execute(fault) != 1) throw new InvalidOperationException("Missing retained owner.");
                try
                {
                    _ = restore.ApplyAndRecord(conn, tx, restore.Intent);
                    throw new InvalidOperationException("Restore accepted a changed retained owner.");
                }
                catch (SqlWriteDependencyException)
                {
                    if (SqlWriteReceiptStore.Lookup(conn, tx, restore.Intent).State != SqlWriteJournalState.NotRecorded)
                        throw new InvalidOperationException("Stale retained owner acquired a terminal receipt.");
                }
            }
            finally { tx.Rollback(); }
        }
        // The real restore now reuses the originally captured command, which
        // must still match both parent/card native postimages after each trial.
    }
}
