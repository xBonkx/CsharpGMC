using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class AgreementCardOrganizationTests
{
    [Fact]
    public void OneNativeCustomerSignerFieldRequiresBothExactOriginsAndNeverAuthorizesCompanyReplacement()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var operation=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var card=new SqlOwnedAgreementSubjectCommand.Original(epoch,13,17,19,"M","Адрес ")
            {Address=true,RowVersion="00000000000000AB"};
        var signer=new SqlKsCustomerSignerCommand.Basis(epoch,19,13,17,"M","",card.RowVersion!,"Имя",
            new("Директор",255),new("До ",255));
        SqlKsCustomerSignerCommand Make(SqlKsCustomerSignerCommand.Basis value,SqlOwnedAgreementSubjectCommand.Original owner,
            string next="После ")=>SqlKsCustomerSignerCommand.CreateCardOrganization(nonce,value,owner,next,operation,session);
        Assert.True(SqlKsCustomerSignerCommand.MatchesCard(signer,card));
        var edit=Make(signer,card);
        var change=Assert.Single(edit.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Agreement,17,"cust_org"),change.Target);
        Assert.Equal("До ",change.Expected.Value);Assert.Equal("После ",change.Desired.Value);
        Assert.Contains(edit.Intent.Expectations,e=>e.Target.Field=="customer_address" && (string?)e.Expected.Value=="Адрес ");
        var oldRoute=SqlKsCustomerSignerCommand.Create(nonce,signer,"После ",operation,session,SqlKsCustomerSignerCommand.Field.Organization)!;
        Assert.DoesNotContain(oldRoute.Intent.Expectations,e=>e.Target.Field=="customer_address");
        var ownerLock=new SqlWriteScopeKey(SqlWriteEntity.Object,13,SqlWriteScopeRole.Membership);
        Assert.Contains(edit.PrepareScope(edit.Intent).Requests,e=>e.Key==ownerLock && e.Mode==SqlWriteLockMode.Shared);
        Assert.DoesNotContain(oldRoute.PrepareScope(oldRoute.Intent).Requests,e=>e.Key==ownerLock);
        foreach(var wrong in new[]{card with {Epoch=Guid.NewGuid()},card with {Address=false},card with {MainId=20},
            card with {ObjectId=99},card with {AgreementId=21},card with {MainNumber="M "},
            card with {RowVersion=null},card with {RowVersion="00000000000000AC"}})
            Assert.Throws<SqlWriteDependencyException>(()=>Make(signer,wrong));
        Assert.False(SqlKsCustomerSignerCommand.MatchesCard(null,card));Assert.False(SqlKsCustomerSignerCommand.MatchesCard(signer,null));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(signer with {Organization=null},card));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(signer,card,new string('X',256)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(edit.Intent,[new(change.Target,change.Expected,change.Desired)]));
        // A receipt on its own cannot restore the baseline; the writer must witness the new version.
        Assert.False(edit.MatchesCardReadback(session,ack,signer,card));
        Assert.Throws<InvalidOperationException>(()=>edit.CreateInverse(session,ack,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>edit.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }
}
