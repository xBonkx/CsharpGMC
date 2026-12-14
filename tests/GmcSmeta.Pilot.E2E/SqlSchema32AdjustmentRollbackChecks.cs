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
        void FixtureDdl(string sql)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var ddl=new SqlCommand(sql,conn,tx);
            ddl.ExecuteNonQuery();
            tx.Commit();
        }
        FixtureDdl($"""
            CREATE TRIGGER dbo.[{name}] ON dbo.acts AFTER UPDATE AS
            BEGIN
                SET NOCOUNT ON;
                -- Guard on exact injected values; a nested UPDATE has no matching case.
                IF NOT UPDATE(discount_percent) RETURN;
                IF EXISTS(SELECT 1 FROM inserted WHERE id={target} AND discount_override=1 AND discount_percent=10.25)
                UPDATE a SET discount_percent=10.5
                FROM dbo.acts a JOIN inserted i ON i.id=a.id
                WHERE i.id={target} AND i.discount_override=1 AND i.discount_percent=10.25;
                IF EXISTS(SELECT 1 FROM inserted WHERE id={target} AND discount_override=0 AND discount_percent=11.25)
                    UPDATE dbo.acts SET smr_amount=ISNULL(smr_amount,0)+1 WHERE id={target};
            END
            """);
        try
        {
            var before=Basis();
            var group=Group();
            if(group.Rate==11.25 || !group.Acts.Single(a=>a.Id==act).Inherits)
                throw new InvalidOperationException("Expected an inheriting owned draft and different initial rate.");
            var audits=Audits();
            var direct=SqlActAdjustmentCommand.Discount(nonce,before,"percent",10.25m,Guid.NewGuid(),session);
            VerifyRejected(direct.Intent,direct);
            var inherited=SqlContractDiscountCommand.CreateOwnedSchema32(nonce,group,11.25m,Guid.NewGuid(),session);
            VerifyRejected(inherited.Intent,inherited);

            void VerifyRejected(SqlWriteIntent intent,ISqlWriteAdapter adapter)
            {
                var outcome=SqlWriteExecutor.Execute(cs,intent,adapter);
                var actual=Group();
                if(outcome.State!=SqlWriteExecutionState.Rejected ||
                    outcome.ErrorType!=nameof(InvalidDataException) || outcome.Receipt is not null ||
                    Basis()!=before || (actual with { Acts=group.Acts })!=group ||
                    !actual.Acts.SequenceEqual(group.Acts) || Audits()!=audits ||
                    SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,intent).State!=SqlWriteExecutionState.ConfirmedFenced)
                    throw new InvalidOperationException("Corrupted adjustment aggregate was not atomically rejected.");
            }
        }
        finally
        {
            FixtureDdl($"DROP TRIGGER dbo.[{name}]; IF OBJECT_ID(N'dbo.{name}',N'TR') IS NOT NULL THROW 51000,N'Fault trigger not removed',1;");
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

        void Confirm(SqlWriteIntent intent,ISqlWriteAdapter adapter)
        {
            var result=SqlWriteExecutor.Execute(cs,intent,adapter);
            if(!SqlWriteReceipt.IsConfirmed(session,intent,result))
                throw new InvalidOperationException("Valid discount control did not receive an exact receipt: "+result.ErrorType);
        }
    }
}
