using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32ProcurementSupplierCreateChecks
{
    // Called only inside the existing, explicitly enabled owned synthetic
    // supplier fixture. This is not a new database discovery/startup path.
    internal static void Run(string cs, string nonce, long contract, long position)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        var session = Guid.NewGuid();
        T Snapshot<T>(Func<SqlConnection, SqlTransaction, CancellationToken, T> action) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, action, default).GetAwaiter().GetResult();
        SqlProcurementFieldOriginal Read(SqlProcurementField field) => Snapshot((conn, tx, token) =>
            SqlProcurementFieldOriginal.ReadCurrent(conn, tx, [(contract, position)], field, schema32Fixture: true).Single());
        SqlWriteExecutionResult Execute(SqlMaterialSupplierCreateCommand command) =>
            SqlWriteExecutor.Execute(cs, command.Intent, command);
        long? DirectoryId(string name) => Snapshot((conn, tx, token) =>
        {
            using var query = new SqlCommand("SELECT id FROM dbo.suppliers WHERE name=@name", conn, tx);
            query.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name;
            var value = query.ExecuteScalar();
            return value is null or DBNull ? (long?)null : SqlInteger.RequireInt64(value);
        });
        foreach (var prefix in new[] { "Новый закупки ", "Цех закупки " })
        {
            var original = Read(SqlProcurementField.Supplier);
            var originalNote = Read(SqlProcurementField.Note);
            var name = prefix + Guid.NewGuid().ToString("N");
            var staleName = "Отказ " + Guid.NewGuid().ToString("N");
            SqlMaterialSupplierCreateCommand Prepare(string requested) =>
                SqlMaterialSupplierCreateCommand.AssignProcurementByName(nonce, [original], requested, Guid.NewGuid(), session);
            var command = Prepare("  " + name + "  ");
            var stale = Prepare(staleName);
            var result = Execute(command);
            Require(SqlWriteReceipt.IsConfirmed(session, command.Intent, result), "Assignment was not confirmed.");
            var after = command.AdvanceProcurementConfirmed(session, result).Single();
            Require(after.SameEvidence(Read(SqlProcurementField.Supplier)) && after.Value.Value is long id &&
                DirectoryId(name) == id, "Native ID/name/source were not published exactly.");
            var reconciled = SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, command.Intent);
            Require(SqlWriteReceipt.IsConfirmed(session, command.Intent, reconciled) &&
                after.SameEvidence(command.AdvanceProcurementConfirmed(session, reconciled).Single()),
                "Journal reconciliation lost the generated supplier identity.");
            Require(SqlWriteReceipt.IsConfirmed(session, command.Intent, Execute(command)) &&
                after.SameEvidence(Read(SqlProcurementField.Supplier)), "Reconciliation repeated a known assignment.");
            Require(!SqlWriteReceipt.IsConfirmed(session, stale.Intent, Execute(stale)) && DirectoryId(staleName) is null &&
                after.SameEvidence(Read(SqlProcurementField.Supplier)), "Conflict created an orphan supplier or replaced the field.");
            var peerSession = Guid.NewGuid();
            var peer = SqlProcurementFieldCommand.CreateOwnedSchema32(nonce, originalNote, Guid.NewGuid(), peerSession,
                "Peer note " + Guid.NewGuid().ToString("N"), DateTime.Today);
            var peerResult = SqlWriteExecutor.Execute(cs, peer.Intent, peer);
            Require(SqlWriteReceipt.IsConfirmed(peerSession, peer.Intent, peerResult), "Independent peer note was refused.");
            var noteAfter = Read(SqlProcurementField.Note);
            var undo = command.CreateInverse(session, result, Guid.NewGuid());
            var undone = Execute(undo);
            Require(SqlWriteReceipt.IsConfirmed(session, undo.Intent, undone) &&
                original.SameEvidence(Read(SqlProcurementField.Supplier)) && noteAfter.SameEvidence(Read(SqlProcurementField.Note)) &&
                DirectoryId(name) is not null, "Own Undo changed a peer note or removed the shared supplier.");
            var redo = undo.CreateInverse(session, undone, Guid.NewGuid());
            var redone = Execute(redo);
            Require(SqlWriteReceipt.IsConfirmed(session, redo.Intent, redone) && after.SameEvidence(Read(SqlProcurementField.Supplier)),
                "Redo did not retain the exact generated identity.");
            var restore = redo.CreateInverse(session, redone, Guid.NewGuid());
            Require(SqlWriteReceipt.IsConfirmed(session, restore.Intent, Execute(restore)) &&
                original.SameEvidence(Read(SqlProcurementField.Supplier)), "Fixture assignment was not restored.");
            var restoreNote = peer.CreateInverse(peerSession, peerResult, Guid.NewGuid());
            Require(SqlWriteReceipt.IsConfirmed(peerSession, restoreNote.Intent, SqlWriteExecutor.Execute(cs, restoreNote.Intent, restoreNote)) &&
                originalNote.SameEvidence(Read(SqlProcurementField.Note)), "Fixture note was not restored.");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
