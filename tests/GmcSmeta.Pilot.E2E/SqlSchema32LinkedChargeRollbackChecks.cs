using System.Data;
using System.Globalization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32LinkedChargeRollbackChecks
{
    internal static void Verify(string cs,string nonce,long annex,long act,Guid session)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        if(annex<=0 || act<=0) throw new ArgumentOutOfRangeException(nameof(act));
        var target=act.ToString(CultureInfo.InvariantCulture);
        var name="gmc_fixture_linked_charge_rollback_"+Guid.NewGuid().ToString("N");
        SqlActChargeOriginal Basis()=>SqlActChargeOriginal
            .CaptureOwnedSchema32Async(cs,nonce,annex,act,SqlActChargeField.Pnr).GetAwaiter().GetResult();
        long Audits()=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id=@id AND entity=N'act' AND entity_id=@act",conn,tx);
            count.Parameters.Add("@id",SqlDbType.BigInt).Value=annex;
            count.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
            return Convert.ToInt64(SqlReadCancellation.Scalar(count,ct),CultureInfo.InvariantCulture);
        },default).GetAwaiter().GetResult();
        var original=Basis();
        if(original.Identity.BaseContractId is null || original.Value.Equals(SqlWriteValue.From(271.25d)))
            throw new InvalidOperationException("Expected a writable originally linked annex, not a main document.");
        var audit=Audits();
        SqlWriteValue Collateral()=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var read=new SqlCommand("SELECT transport_amount FROM dbo.acts WHERE id=@act AND contract_id=@doc",conn,tx);
            read.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
            read.Parameters.Add("@doc",SqlDbType.BigInt).Value=annex;
            using var rows=SqlReadCancellation.ExecuteReader(read,ct);
            if(!rows.Read()) throw new InvalidOperationException("Linked transport row missing.");
            var value=SqlWriteValue.From(rows.IsDBNull(0) ? null : rows.GetDouble(0));
            if(rows.Read()) throw new InvalidOperationException("Linked transport row ambiguous.");
            return value;
        },default).GetAwaiter().GetResult();
        var originalTransport=Collateral();
        foreach(var update in new [] { "pnr_amount=271.5", "transport_amount=COALESCE(transport_amount,0)+1" })
        {
            var write=SqlActChargeCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,271.25m);
            var prepared=SqlWriteExecutor.Prepare(write.Intent,write);
            var refused=false;
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            {
                using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
                SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
                var journal=SqlWritePreparation.Read(conn,fault,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                if(journal.State!=SqlWriteJournalState.NotRecorded)
                    throw new InvalidOperationException("Linked rollback probe needs a new exact operation.");
                // Install only after complete guard/admission was proven on the
                // clean schema; the fixture DDL and all DML are rolled back.
                using var poison=new SqlCommand($"""
                    CREATE TRIGGER dbo.[{name}] ON dbo.acts AFTER UPDATE AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF TRIGGER_NESTLEVEL()>1 OR NOT UPDATE(pnr_amount) RETURN;
                        IF EXISTS(SELECT 1 FROM inserted WHERE id={target} AND pnr_amount=271.25)
                            UPDATE dbo.acts SET {update} WHERE id={target};
                    END
                    """,conn,fault);
                poison.ExecuteNonQuery();
                try { _=write.Apply(conn,fault,write.Intent); }
                catch(InvalidDataException ex) when(ex.Message==
                    (update.StartsWith("pnr_amount=",StringComparison.Ordinal)
                        ? "Изменились привязка или фактические суммы КС приложения."
                        : "При сохранении КС приложения изменилась соседняя сумма."))
                { refused=true; }
                finally { fault.Rollback(); }
            }
            var after=Basis();
            if(!refused || after.Identity!=original.Identity || !after.Value.Equals(original.Value) ||
                !Collateral().Equals(originalTransport) || Audits()!=audit ||
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,write.Intent).State!=SqlWriteExecutionState.ConfirmedFenced)
                throw new InvalidOperationException("Corrupted native linked charge was not atomically rejected: "+update);
        }
        var good=SqlActChargeCommand.CreateOwnedSchema32(nonce,Basis(),Guid.NewGuid(),session,271.25m);
        var acknowledged=SqlWriteExecutor.Execute(cs,good.Intent,good);
        if(!SqlWriteReceipt.IsConfirmed(session,good.Intent,acknowledged) ||
            !Basis().Value.Equals(SqlWriteValue.From(271.25d)))
            throw new InvalidOperationException("Valid linked charge control did not persist.");
        var undo=good.CreateInverse(session,acknowledged,Guid.NewGuid());
        var inverse=SqlWriteExecutor.Execute(cs,undo.Intent,undo);
        var restored=Basis();
        if(!SqlWriteReceipt.IsConfirmed(session,undo.Intent,inverse) ||
            restored.Identity!=original.Identity || !restored.Value.Equals(original.Value))
            throw new InvalidOperationException("Valid linked charge inverse did not restore the original.");
    }
}
