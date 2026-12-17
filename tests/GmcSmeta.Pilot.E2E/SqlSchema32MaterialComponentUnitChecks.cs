using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32MaterialComponentUnitChecks
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("GMC_S01_MATERIAL_COMPONENT_UNIT_FIXTURE") == "1";

    internal static string Run(string cs, string nonce, long contract)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        var revision = SqlServerDatabase.Revision(conn);
        T Snapshot<T>(Func<SqlConnection, SqlTransaction, CancellationToken,T> read) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, read, default).GetAwaiter().GetResult();
        var id = Snapshot((c, t, ct) =>
        {
            using var q = new SqlCommand("""
                SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                WHERE s.contract_id=@contract AND p.name=N'Position child A' AND p.parent_id IS NOT NULL;
                """,c,t);
            q.Parameters.Add("@contract",SqlDbType.BigInt).Value = contract;
            using var r = SqlReadCancellation.ExecuteReader(q,ct);
            Check(r.Read(), "Missing fixture child.");
            var id = SqlInteger.ReadInt64(r,0);
            Check(!r.Read() && !r.NextResult(), "Ambiguous fixture child.");
            return id;
        });
        SqlScopedNumericCell Capture() => Snapshot((c,t,ct) => SqlScopedNumericCell.From(
            SqlPlainPositionRead.ReadSchema32ComponentValues(c,t,[(contract,id)],ct,new SqlFeedProjectionBudget(),true)
                .Single().Numbers.Single(n => n.Field == SqlPositionNumericField.Quantity)));
        var owner = Guid.NewGuid();
        var peer = Guid.NewGuid();
        var original = Capture();
        SqlMaterialComponentUnitCommand Edit(SqlScopedNumericCell row, Guid session, string value) =>
            SqlMaterialComponentUnitCommand.Create(nonce,row,Guid.NewGuid(),session,value);
        SqlWriteExecutionResult Execute(SqlMaterialComponentUnitCommand step) =>
            SqlWriteExecutor.Execute(cs,step.Intent,step);
        bool Published(SqlMaterialComponentUnitCommand step) => Snapshot((c,t,ct) =>
            step.ReadReceiptValues(c,t,contract,ct)?.Count == 1);
        void Set(string kind, bool enabled)
        {
            using var cmd = new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@enabled WHERE kind=@kind;",conn);
            cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value = kind;
            cmd.Parameters.Add("@enabled",SqlDbType.Bit).Value = enabled;
            Check(cmd.ExecuteNonQuery()==1,"Missing exact synthetic fixture adapter.");
        }
        try
        {
            Set(SqlSchema32NoteCommand.CommandKind,true);
            Set(SqlPurchasePriceKeyCommand.FixtureKind,true);
            var denied = Edit(original,owner,"pilot-unit-a");
            Check(Execute(denied).State == SqlWriteExecutionState.Rejected, "Existing note and price kinds admitted UNIT.");
            Set(SqlMaterialComponentUnitCommand.FixtureKind,true);
            var change = Edit(original,owner,"pilot-unit-a");
            var stale = Edit(original,peer,"pilot-unit-b");
            var ack = Execute(change);
            Check(SqlWriteReceipt.IsConfirmed(owner,change.Intent,ack) && Published(change), "Missing child unit ACK or native readback.");
            var after = Capture();
            Check(after.Identity.CatalogId.Value is long && after.Identity.Unit.Value is "pilot-unit-a", "Wrong catalog link.");
            var recovered = SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,change.Intent);
            Check(recovered.AlreadyRecorded && SqlWriteReceipt.IsConfirmed(owner,change.Intent,recovered) &&
                Execute(stale).State == SqlWriteExecutionState.Rejected, "Reconciliation or stale peer refusal failed.");
            var undo = change.CreateInverse(owner,recovered,Guid.NewGuid());
            var undone = Execute(undo);
            Check(SqlWriteReceipt.IsConfirmed(owner,undo.Intent,undone) && Published(undo), "Unable to undo exact unit.");
            var restored = Capture();
            Check(restored.Identity.CatalogId.Equals(original.Identity.CatalogId) &&
                restored.Identity.Unit.Equals(original.Identity.Unit), "Original native catalog/unit not restored.");
            var redo = undo.CreateInverse(owner,undone,Guid.NewGuid());
            var redone = Execute(redo);
            Check(SqlWriteReceipt.IsConfirmed(owner,redo.Intent,redone) && Published(redo) &&
                Capture().Identity.CatalogId.Equals(after.Identity.CatalogId),"Redo chose a different catalog id.");
            var later = Edit(Capture(),peer,"pilot-unit-b");
            Check(SqlWriteReceipt.IsConfirmed(peer,later.Intent,Execute(later)) && Published(later),"Peer update did not persist.");
            var staleUndo = redo.CreateInverse(owner,redone,Guid.NewGuid());
            Check(Execute(staleUndo).State == SqlWriteExecutionState.Rejected && Published(later) &&
                !Published(redo) && SqlServerDatabase.Revision(conn)==revision,
                "Own Undo overwrote a newer peer, or advanced the legacy revision.");
        }
        finally
        {
            Set(SqlMaterialComponentUnitCommand.FixtureKind,false);
            Set(SqlPurchasePriceKeyCommand.FixtureKind,false);
            Set(SqlSchema32NoteCommand.CommandKind,false);
        }
        return "s1_material_component_unit_explicit_kind_native_catalog_journal_inverse_and_peer";
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
