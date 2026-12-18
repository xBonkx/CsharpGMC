using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Rehearsal-only server-side admission stop. Takes the exclusive protocol
/// lock used by every scoped executor and journal reconciliation. It waits for
/// their transactions, then disables NEW business admissions without removing
/// guards, rotating the epoch, deleting receipts or restoring business data.
/// The caller must separately quiesce client queues and resolve unknown COMMITs.
/// No enable, migration or legacy rollback API is provided.
/// </summary>
internal static class SqlWriteProtocolFreeze
{
    internal sealed record Result(Guid Epoch, int DisabledKinds);

    internal static Result FreezeOwnedFixture(string connectionString, string nonce, Guid epoch,
        int lockTimeoutMs = 15000) =>
        FreezeCore(connectionString, nonce, epoch, lockTimeoutMs, schema32: false);

    internal static Result FreezeOwnedSchema32Fixture(string connectionString, string nonce, Guid epoch,
        int lockTimeoutMs = 15000) =>
        FreezeCore(connectionString, nonce, epoch, lockTimeoutMs, schema32: true);

    private static Result FreezeCore(string connectionString, string nonce, Guid epoch,
        int lockTimeoutMs, bool schema32)
    {
        if (SqlRuntimeAdmission.Active)
            throw new InvalidOperationException("Fixture freeze is unavailable in the runtime process.");
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, nonce);
        if (epoch == Guid.Empty) throw new ArgumentException("Exact protocol epoch required.", nameof(epoch));
        if (lockTimeoutMs is < 0 or > 15000) throw new ArgumentOutOfRangeException(nameof(lockTimeoutMs));
        using var conn = schema32 ? SqlWriteClientAdmission.OpenOwnedFixtureTransport(connectionString, nonce) :
            SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        // Verify provenance before acquiring an exclusive lock on any database.
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        SqlWriteScopeLocks.Acquire(conn, tx,
            new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]), lockTimeoutMs);
        using var command = new SqlCommand("""
            SET NOCOUNT ON;
            IF NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=@schema)
                THROW 51006,'Freeze schema mismatch',1;
            IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_protocol
                WHERE id=1 AND protocol_version=2 AND epoch=@epoch)
                THROW 51006,'Freeze epoch mismatch',1;
            IF NOT (
            """ + SqlWriteProtocolSchema.ActiveTrackingPredicate + " AND " +
            SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate + """
            ) THROW 51006,'Freeze requires complete protocol coverage',1;
            UPDATE dbo.gmc_write_adapters SET enabled=0 WHERE enabled=1;
            DECLARE @disabled int=@@ROWCOUNT;
            IF EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE enabled=1)
                THROW 51006,'New write admission remains enabled',1;
            SELECT @disabled;
            """, conn, tx) { CommandTimeout = 30 };
        command.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
        command.Parameters.Add("@schema", SqlDbType.NVarChar, 2).Value = schema32 ? "32" : "28";
        int disabled;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidDataException("Missing freeze evidence.");
            disabled = reader.GetInt32(0);
            if (disabled < 0 || reader.Read() || reader.NextResult())
                throw new InvalidDataException("Invalid freeze evidence.");
        }
        // An exception from Commit is not proof of rollback. Do not retry or
        // re-enable; inspect actual admission state and reconcile on the fixture.
        tx.Commit();
        return new(epoch, disabled);
    }
}
