using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32MaterialSupplierCreateChecks
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("GMC_S01_MATERIAL_SUPPLIER_CREATE_FIXTURE") == "1";

    internal static string Run(string cs, string nonce)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using var choose = new SqlCommand("""
            SELECT c.id,p.id,s.id FROM dbo.contracts c
            JOIN dbo.systems sy ON sy.contract_id=c.id JOIN dbo.positions p ON p.system_id=sy.id
            CROSS JOIN dbo.suppliers s
            WHERE c.name=N'S1 absent material supplier KP' AND p.name=N'S1 absent material clear'
                AND s.name=N'S1 fixture supplier';
            """, conn);
        long contract, position, supplier;
        using (var rows = choose.ExecuteReader())
        {
            Check(rows.Read(), "Missing supplier creation fixture.");
            contract = SqlInteger.ReadInt64(rows, 0);
            position = SqlInteger.ReadInt64(rows, 1);
            supplier = SqlInteger.ReadInt64(rows, 2);
            Check(!rows.Read() && !rows.NextResult(), "Ambiguous supplier creation fixture.");
        }

        T Snapshot<T>(Func<SqlConnection, SqlTransaction, CancellationToken, T> action) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, action, default).GetAwaiter().GetResult();
        var basis = Snapshot((c, tx, ct) => (SqlProcurementFieldOriginal.ReadMaterialSupplierAbsence(c, tx, contract, [position], ct, projectFirstAssignment: true).Single(),
            SqlSupplierChoice.Capture(c, tx, supplier, ct)));
        var owner = Guid.NewGuid();
        SqlMaterialSupplierCreateCommand Create() => SqlMaterialSupplierCreateCommand.Create(nonce, basis.Item1, basis.Item2, Guid.NewGuid(), owner);
        SqlWriteExecutionResult Execute(SqlMaterialSupplierCreateCommand cmd) => SqlWriteExecutor.Execute(cs, cmd.Intent, cmd);
        bool Confirmed(SqlMaterialSupplierCreateCommand cmd) => Snapshot((c, tx, ct) =>
            cmd.ReadReceiptValues(c, tx, contract, ct)?.Count == 1);
        long? CurrentId()
        {
            using var read = new SqlCommand("SELECT id FROM dbo.procurement WHERE position_id=@position", conn);
            read.Parameters.Add("@position", SqlDbType.BigInt).Value = position;
            return read.ExecuteScalar() is { } value ? SqlInteger.RequireInt64(value) : null;
        }
        Check(Execute(Create()).State == SqlWriteExecutionState.Rejected && CurrentId() is null,
            "The optional adapter was enabled by default.");
        using (var enable = new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind IN (@kind,@fields)", conn))
        {
            enable.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = SqlMaterialSupplierCreateCommand.FixtureKind;
            enable.Parameters.Add("@fields", SqlDbType.NVarChar, 64).Value = SqlProcurementFieldCommand.FixtureKind;
            Check(enable.ExecuteNonQuery() == 2, "Missing supplier creation or procurement field adapter.");
        }
        var create = Create();
        var stale = Create();
        var result = Execute(create);
        Check(SqlWriteReceipt.IsConfirmed(owner, create.Intent, result) && Confirmed(create), "Supplier row was not confirmed.");
        var firstId = CurrentId();
        Check(firstId > 0 && !SqlWriteReceipt.IsConfirmed(owner, stale.Intent, Execute(stale)) && CurrentId() == firstId,
            "A stale absent row replaced the real procurement.");
        var undo = create.CreateInverse(owner, result, Guid.NewGuid());
        var undone = Execute(undo);
        Check(SqlWriteReceipt.IsConfirmed(owner, undo.Intent, undone) && Confirmed(undo) && CurrentId() is null,
            "Undo did not restore exact absence.");
        var redo = undo.CreateInverse(owner, undone, Guid.NewGuid());
        var redone = Execute(redo);
        Check(SqlWriteReceipt.IsConfirmed(owner, redo.Intent, redone) && Confirmed(redo) &&
            CurrentId() is long fresh && fresh != firstId, "Redo did not create a fresh exact row.");

        // The note is the same again, but a different client has used this exact row.
        var peer = Guid.NewGuid();
        void EditPeerNote(string note)
        {
            var prior = Snapshot((c, tx, ct) => SqlProcurementFeedProjection.CaptureEligibleOwned(c, tx,
                contract, [position], ct, new SqlFeedProjectionBudget(), SqlPositionFeedFields.ProcurementNote).Single());
            var edit = SqlProcurementFieldCommand.CreateOwnedSchema32(nonce, prior, Guid.NewGuid(), peer, note, DateTime.Today);
            Check(SqlWriteReceipt.IsConfirmed(peer, edit.Intent, SqlWriteExecutor.Execute(cs, edit.Intent, edit)),
                "Peer procurement edit was not confirmed.");
        }
        var secondId = CurrentId();
        EditPeerNote("peer touch witness");
        EditPeerNote("");
        var staleUndo = redo.CreateInverse(owner, redone, Guid.NewGuid());
        Check(!SqlWriteReceipt.IsConfirmed(owner, staleUndo.Intent, Execute(staleUndo)) && CurrentId() == secondId,
            "Undo removed a procurement row used by a peer.");
        return "s1_material_supplier_create_exact_absence_owner_undo_redo";
    }

    private static void Check(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }
}
