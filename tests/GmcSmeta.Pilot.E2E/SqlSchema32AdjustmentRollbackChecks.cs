using System.Data;
using System.Globalization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32AdjustmentRollbackChecks
{
    // Called after the existing inherited-rate positive case, with both
    // adjustment adapters admitted on the owned disposable fixture.
    internal static void Verify(string cs,string nonce,long contract,long act,Guid session)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        if(contract<=0 || act<=0) throw new ArgumentOutOfRangeException(nameof(act));
        var target=act.ToString(CultureInfo.InvariantCulture);
        var name="gmc_fixture_discount_rollback_"+Guid.NewGuid().ToString("N");
        long Audits()=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id=@id",conn,tx);
            count.Parameters.Add("@id",SqlDbType.BigInt).Value=contract;
            return Convert.ToInt64(SqlReadCancellation.Scalar(count,ct),CultureInfo.InvariantCulture);
        },default).GetAwaiter().GetResult();
        SqlActAdjustmentCommand.Original Basis()=>SqlActAdjustmentCommand
            .CaptureOwnedSchema32Async(cs,nonce,contract,act).GetAwaiter().GetResult();
        SqlContractDiscountCommand.Original Group()=>SqlContractDiscountCommand
            .CaptureOwnedSchema32Async(cs,nonce,contract).GetAwaiter().GetResult();
        var before=Basis();
        var group=Group();
        if(group.Rate==11.25 || !group.Acts.Single(a=>a.Id==act).Inherits)
            throw new InvalidOperationException("Expected an inheriting owned draft and different initial rate.");
        var audits=Audits();
        var direct=SqlActAdjustmentCommand.Discount(nonce,before,"percent",10.25m,Guid.NewGuid(),session);
        VerifyRejected(direct.Intent,direct,"Сохранённые суммы или разбивка КС не совпали с подтверждённым расчётом.");
        if(before.LineCount<=0) throw new InvalidOperationException("Historical line fault requires a populated draft.");
        var lineFault=SqlActAdjustmentCommand.Discount(nonce,before,"percent",10.25m,Guid.NewGuid(),session);
        VerifyRejected(lineFault.Intent,lineFault,"При сохранении корректировки изменились строки или исторические цены КС-2.",historicalLineFault:true);
        var headerFault=SqlActAdjustmentCommand.Discount(nonce,before,"percent",10.25m,Guid.NewGuid(),session);
        VerifyRejected(headerFault.Intent,headerFault,"При сохранении корректировки изменились защищённые реквизиты КС-2.",protectedHeaderFault:true);
        var inherited=SqlContractDiscountCommand.CreateOwnedSchema32(nonce,group,11.25m,Guid.NewGuid(),session);
        VerifyRejected(inherited.Intent,inherited,"Ставки или зависимые суммы КС не подтверждены.");

        void VerifyRejected(SqlWriteIntent intent,ISqlWriteAdapter adapter,string expectedMessage,
            bool historicalLineFault=false,bool protectedHeaderFault=false)
        {
            // Normal owned admission inspects the protected schema; injecting the
            // trigger first would test refusal at admission, not native readback.
            var prepared=SqlWriteExecutor.Prepare(intent,adapter);
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            {
                using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
                SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
                var journal=SqlWritePreparation.Read(conn,fault,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                if(journal.State!=SqlWriteJournalState.NotRecorded)
                    throw new InvalidOperationException("Adjustment fault required a new exact admitted operation.");
                var mutation=protectedHeaderFault ? $"""
                        UPDATE a SET ds_extra=CONCAT(COALESCE(a.ds_extra,N''),N' ')
                        FROM dbo.acts a JOIN inserted i ON i.id=a.id
                        WHERE i.id={target} AND i.discount_override=1 AND i.discount_percent=10.25;
                    """ : historicalLineFault ? $"""
                        UPDATE l SET price=COALESCE(l.price,0)+0.01
                        FROM dbo.act_lines l JOIN inserted i ON i.id=l.act_id
                        WHERE i.id={target} AND i.discount_override=1 AND i.discount_percent=10.25;
                    """ : $"""
                        UPDATE a SET discount_percent=10.5
                        FROM dbo.acts a JOIN inserted i ON i.id=a.id
                        WHERE i.id={target} AND i.discount_override=1 AND i.discount_percent=10.25;
                        UPDATE a SET smr_amount=a.smr_amount+1
                        FROM dbo.acts a JOIN inserted i ON i.id=a.id
                        WHERE i.id={target} AND i.discount_override=0 AND i.discount_percent=11.25;
                    """;
                using var trigger=new SqlCommand($"""
                    CREATE TRIGGER dbo.[{name}] ON dbo.acts AFTER UPDATE AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF TRIGGER_NESTLEVEL()>1 RETURN;
                        IF NOT UPDATE(discount_percent) RETURN;
                        {mutation}
                    END
                    """,conn,fault);
                trigger.ExecuteNonQuery();
                var refused=false;
                try
                {
                    adapter.Validate(conn,fault,prepared.Intent);
                    _=adapter.Apply(conn,fault,prepared.Intent);
                }
                catch(InvalidDataException ex) when(ex.Message==expectedMessage) { refused=true; }
                finally { fault.Rollback(); }
                if(!refused) throw new InvalidOperationException("Corrupted adjustment reached receipt construction.");
            }
            var actual=Group();
            if(Basis()!=before || (actual with { Acts=group.Acts })!=group ||
                !actual.Acts.SequenceEqual(group.Acts) || Audits()!=audits ||
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,intent).State!=SqlWriteExecutionState.ConfirmedFenced)
                throw new InvalidOperationException("Corrupted adjustment fault transaction did not roll back.");
        }
        var stable=Basis();
        var stableGroup=Group();
        var directOk=SqlActAdjustmentCommand.Discount(nonce,stable,"percent",10.25m,Guid.NewGuid(),session);
        Confirm(directOk.Intent,directOk);
        if(Basis().Values is not { Override:true,Percent:10.25d,Cents:-1 })
            throw new InvalidOperationException("Valid direct control did not persist.");
        var reset=SqlActAdjustmentCommand.Discount(nonce,Basis(),"contract",null,Guid.NewGuid(),session);
        Confirm(reset.Intent,reset);
        var parent=SqlContractDiscountCommand.CreateOwnedSchema32(nonce,Group(),11.25m,Guid.NewGuid(),session);
        Confirm(parent.Intent,parent);
        if(Group().Rate!=11.25d || Basis().Values.Percent!=11.25d || Basis().Values.Override)
            throw new InvalidOperationException("Valid inherited control did not persist.");
        var initialRate=decimal.Parse(stableGroup.Rate.ToString("R",CultureInfo.InvariantCulture),
            NumberStyles.Float,CultureInfo.InvariantCulture);
        var restore=SqlContractDiscountCommand.CreateOwnedSchema32(nonce,Group(),initialRate,Guid.NewGuid(),session);
        Confirm(restore.Intent,restore);
        var restored=Group();
        if(Basis().Values!=stable.Values || restored.Rate!=stableGroup.Rate ||
            restored.Money!=stableGroup.Money || !restored.Acts.SequenceEqual(stableGroup.Acts))
            throw new InvalidOperationException("Valid controls did not restore expected financial state.");

        // Rehearse a supported nonempty tag on the same owned, disposable
        // fixture. No schema mutation and no change is committed.
        var beforeForm=Basis();
        var beforeFormAudits=Audits();
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var key="qa_adj_"+Guid.NewGuid().ToString("N")[..16];
            using(var tag=new SqlCommand("""
                INSERT dbo.tags([key],name,rules,note) VALUES(@key,@key,N'{"round_rows":true}',N'');
                UPDATE dbo.contracts SET form=@key WHERE id=@contract;
                """,conn,tx))
            {
                tag.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=key;
                tag.Parameters.Add("@contract",SqlDbType.BigInt).Value=contract;
                tag.ExecuteNonQuery();
            }
            SqlActAdjustmentCommand.Original InTransaction()
            {
                var details=SqlServerActs.ReadDetails(conn,act,transaction:tx,rehearsalSchema:32);
                var info=SqlServerActs.ActsOfVersion(conn,contract,tx,32).Single(a=>a.Id==act);
                var sheet=SqlServerActs.ActSheet(conn,act,contract,transaction:tx);
                return SqlActAdjustmentCommand.FromProjection(conn,tx,contract,act,info,details,sheet);
            }
            try
            {
                var special=InTransaction();
                if(special.Identity.Form!=key || special.Identity.SpecialForm is not { Rules:"{\"round_rows\":true}" })
                    throw new InvalidOperationException("Exact supported special adjustment form missing.");
                var valid=SqlActAdjustmentCommand.Discount(nonce,special,"percent",10.25m,Guid.NewGuid(),session);
                valid.Validate(conn,tx,valid.Intent);
                var receipt=valid.Apply(conn,tx,valid.Intent);
                var after=InTransaction();
                if(receipt.Changes.Count!=3 || after.Values.Percent!=10.25d ||
                    after.NativeLinesDigest!=special.NativeLinesDigest ||
                    after.ProtectedHeaderDigest!=special.ProtectedHeaderDigest)
                    throw new InvalidOperationException("Supported special adjustment changed protected content.");
                // A permitted rule change still invalidates the displayed intent.
                var stale=SqlActAdjustmentCommand.Discount(nonce,after,"percent",10.5m,Guid.NewGuid(),session);
                using(var rules=new SqlCommand("UPDATE dbo.tags SET rules=N'{}' WHERE [key]=@key",conn,tx))
                {
                    rules.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=key;
                    rules.ExecuteNonQuery();
                }
                var refused=false;
                try { _=stale.Apply(conn,tx,stale.Intent); }
                catch(SqlWriteDependencyException) { refused=true; }
                if(!refused) throw new InvalidOperationException("Stale special adjustment tag admitted.");
                using(var rules=new SqlCommand("UPDATE dbo.tags SET rules=N'{\"vat_top\":true}' WHERE [key]=@key",conn,tx))
                {
                    rules.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=key;
                    rules.ExecuteNonQuery();
                }
                refused=false;
                try { _=InTransaction(); }
                catch(SqlWriteDependencyException) { refused=true; }
                if(!refused) throw new InvalidOperationException("VAT-on-top adjustment admitted.");
            }
            finally { tx.Rollback(); }
        }
        if(Basis()!=beforeForm || Audits()!=beforeFormAudits)
            throw new InvalidOperationException("Special adjustment rehearsal did not roll back.");

        void Confirm(SqlWriteIntent intent,ISqlWriteAdapter adapter)
        {
            var result=SqlWriteExecutor.Execute(cs,intent,adapter);
            if(!SqlWriteReceipt.IsConfirmed(session,intent,result))
                throw new InvalidOperationException("Valid discount control did not receive an exact receipt: "+result.ErrorType);
        }
    }
}
