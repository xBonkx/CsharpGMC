using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32SystemCreateChecks
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("GMC_S01_SYSTEM_CREATE_FIXTURE") == "1";

    internal static string Run(string cs, string nonce)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using var choose = new SqlCommand("""
            SELECT id FROM dbo.contracts WHERE name=N'S1 material clear KP';
            """, conn);
        long contract;
        using (var rows = choose.ExecuteReader())
        {
            Check(rows.Read(), "Missing exclusive system creation draft.");
            contract = SqlInteger.ReadInt64(rows, 0);
            Check(!rows.Read() && !rows.NextResult(), "Ambiguous system creation draft.");
        }

        T Snapshot<T>(Func<SqlConnection, SqlTransaction, CancellationToken, T> action) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, action, default).GetAwaiter().GetResult();
        SqlSectionCreateCommand.Original Capture() => Snapshot((c, tx, token) =>
            SqlSectionCreateCommand.Read(c, tx, contract, token,
                SqlSectionOrderOriginal.ReadOwnedIdentity(c, tx, contract, token)));
        var baseline = Capture();
        var anchor = baseline.Sections.Single().Id;
        var owner = Guid.NewGuid();
        var peer = Guid.NewGuid();
        var revision = SqlServerDatabase.Revision(conn);
        SqlSectionCreateCommand Create(Guid session, string name) =>
            new(nonce, baseline, Guid.NewGuid(), session, name, anchor);
        SqlWriteExecutionResult Execute(SqlSectionCreateCommand cmd) =>
            SqlWriteExecutor.Execute(cs, cmd.Intent, cmd);
        long Read(SqlSectionCreateCommand cmd, SqlWriteReceipt receipt) => Snapshot((c, tx, token) =>
            cmd.ReadConfirmedSystem(c, tx, SqlSectionOrderOriginal.ReadOwnedIdentity(c, tx, contract, token),
                receipt, token));
        void SetEnabled(bool enabled)
        {
            using var update = new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@on WHERE kind=@kind", conn);
            update.Parameters.Add("@on", SqlDbType.Bit).Value = enabled;
            update.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = SqlSectionCreateCommand.FixtureKind;
            Check(update.ExecuteNonQuery() == 1, "Missing exact opt-in system creation adapter.");
        }

        Check(Execute(Create(owner, "Disabled")).State == SqlWriteExecutionState.Rejected,
            "System creation was enabled by installation.");
        SetEnabled(true);
        try
        {
            // Introduce a fault only after reviewed admission, then roll back
            // the entire disposable SQL transaction including this trigger.
            foreach (var journalFault in new[] { false, true })
            {
                var badTitle = Create(owner, journalFault ? "Journal title fault" : "Audit title fault");
                var prepared = SqlWriteExecutor.Prepare(badTitle.Intent, badTitle);
                using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
                    var prior = SqlWritePreparation.Read(conn, tx, prepared.ExecutionScope, prepared.Intent,
                        admitMissing: true, schema32FixtureNonce: nonce);
                    Check(prior.State == SqlWriteJournalState.NotRecorded, "Fresh fault intent had terminal evidence.");
                    using var fault = new SqlCommand(journalFault ? $"""
                        CREATE TRIGGER dbo.s1_fixture_system_journal_title_fault ON dbo.gmc_write_operations AFTER INSERT AS
                        BEGIN
                            SET NOCOUNT ON;
                            UPDATE dbo.contracts SET name=name+N' ' WHERE id={contract.ToString(System.Globalization.CultureInfo.InvariantCulture)};
                        END;
                        """ : """
                        CREATE TRIGGER dbo.s1_fixture_system_title_fault ON dbo.change_log AFTER INSERT AS
                        BEGIN
                            SET NOCOUNT ON;
                            UPDATE c SET name=c.name+N' ' FROM dbo.contracts c
                            JOIN inserted i ON i.contract_id=c.id AND i.entity=N'system' AND i.action=N'create';
                        END;
                        """, conn, tx);
                    fault.ExecuteNonQuery();
                    try
                    {
                        _ = badTitle.ApplyAndRecord(conn, tx, badTitle.Intent);
                        throw new InvalidOperationException("Raw title drift escaped terminal proof.");
                    }
                    catch (DBConcurrencyException)
                    {
                        Check(SqlWriteReceiptStore.Lookup(conn, tx, badTitle.Intent).State == SqlWriteJournalState.Recorded,
                            "Fault was detected before terminal proof of the recorded receipt.");
                    }
                    finally { tx.Rollback(); }
                }
                using var noJournal = new SqlCommand(
                    "SELECT COUNT(*) FROM dbo.gmc_write_operations WHERE operation_id=@operation;", conn);
                noJournal.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = badTitle.Intent.OperationId;
                Check((int)noJournal.ExecuteScalar()! == 0, "Title fault committed a receipt.");
                var restored = Capture();
                Check(restored.Identity == baseline.Identity && restored.Title == baseline.Title &&
                      restored.Sections.SequenceEqual(baseline.Sections), "Title fault left partial changes.");
            }

            var first = Create(owner, "П1 scoped native");
            var stale = Create(peer, "Peer stale");
            var result = Execute(first);
            var receipt = SqlWriteReceipt.RequireConfirmed(owner, first.Intent, result);
            Check(!SqlWriteReceipt.IsConfirmed(peer, first.Intent, result), "A peer adopted the owner's receipt.");
            var physical = Read(first, receipt);
            var artifact = receipt.GeneratedIdentity ?? throw new InvalidOperationException("Missing direct protected ID.");
            Check(physical != anchor && SqlWriteGeneratedIds.Decode(artifact, first.Intent, nonce, 1).Single() == physical,
                "Immediate ACK is not bound to the exact new physical system.");
            var reconciled = SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, first.Intent);
            var recovered = SqlWriteReceipt.RequireConfirmed(owner, first.Intent, reconciled);
            Check(Read(first, recovered) == physical, "Journal-only recovery did not prove the same physical ID.");
            var forged = new SqlWriteReceipt(first.Intent, receipt.Changes)
                { GeneratedIdentity = SqlWriteGeneratedIds.Encode(first.Intent, nonce, [anchor]) };
            try
            {
                _ = Read(first, forged);
                throw new InvalidOperationException("Mismatched immediate generated ID was accepted.");
            }
            catch (SqlWriteDependencyException) { }
            Check(Execute(stale).State == SqlWriteExecutionState.Rejected, "Peer stale order inserted a new row.");
            var latest = Capture();
            Check(latest.Sections.Count == baseline.Sections.Count + 1 &&
                  latest.Sections.Any(s => s.Id == physical && s.ParentId is null && s.Order == 1) &&
                  revision == SqlServerDatabase.Revision(conn),
                "Create/reconcile did not preserve the exact created ID, order and legacy revision.");

            var child = new SqlSectionCreateCommand(nonce, latest, Guid.NewGuid(), owner,
                "Этаж 1 scoped native", anchor, subsection: true);
            var childStale = new SqlSectionCreateCommand(nonce, latest, Guid.NewGuid(), peer,
                "Peer stale subsection", anchor, subsection: true);
            // Change the parent only after the protected journal INSERT. This is a
            // rollback-only fault on the disposable fixture, never a schema change.
            var badChild = new SqlSectionCreateCommand(nonce, latest, Guid.NewGuid(), owner,
                "Subsection parent fault", anchor, subsection: true);
            var badPrepared = SqlWriteExecutor.Prepare(badChild.Intent, badChild);
            using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
                var prior = SqlWritePreparation.Read(conn, tx, badPrepared.ExecutionScope, badChild.Intent,
                    admitMissing: true, schema32FixtureNonce: nonce);
                Check(prior.State == SqlWriteJournalState.NotRecorded, "Fresh child fault intent had terminal evidence.");
                using var fault = new SqlCommand($"""
                    CREATE TRIGGER dbo.s1_fixture_subsection_parent_fault ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        UPDATE dbo.systems SET parent_id={physical.ToString(System.Globalization.CultureInfo.InvariantCulture)}
                        WHERE contract_id={contract.ToString(System.Globalization.CultureInfo.InvariantCulture)}
                          AND name=N'Subsection parent fault';
                    END;
                    """, conn, tx);
                fault.ExecuteNonQuery();
                try
                {
                    _ = badChild.ApplyAndRecord(conn, tx, badChild.Intent);
                    throw new InvalidOperationException("Parent drift escaped terminal proof.");
                }
                catch (Exception ex) when (ex is DBConcurrencyException or SqlWriteDependencyException)
                {
                    Check(SqlWriteReceiptStore.Lookup(conn, tx, badChild.Intent).State == SqlWriteJournalState.Recorded,
                        "Parent fault was detected before terminal proof of the recorded receipt.");
                }
                finally { tx.Rollback(); }
            }
            Check(Capture().Sections.SequenceEqual(latest.Sections), "Parent fault left partial changes.");
            var childReceipt = SqlWriteReceipt.RequireConfirmed(owner, child.Intent, Execute(child));
            var childId = Read(child, childReceipt);
            var childRecovery = SqlWriteReceipt.RequireConfirmed(owner, child.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, child.Intent));
            Check(Read(child, childRecovery) == childId, "Subsection recovery lost the exact physical ID.");
            Check(Execute(childStale).State == SqlWriteExecutionState.Rejected,
                "Stale subsection creation modified the tree.");
            var withChild = Capture();
            Check(withChild.Sections.Count == latest.Sections.Count + 1 &&
                  withChild.Sections.Any(s => s.Id == childId && s.ParentId == anchor && s.Order == 1) &&
                  withChild.Sections.Any(s => s.Id == physical && s.ParentId is null && s.Order == 2) &&
                  revision == SqlServerDatabase.Revision(conn),
                "Subsection creation changed parent identity or legacy revision.");
        }
        finally { SetEnabled(false); }
        return "s1_schema32_r40_system_create_exact_protected_id_readback_and_terminal_rollback";
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
