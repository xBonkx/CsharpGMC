using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlOwnedEmptyAgreementCreateTests
{
    [Fact]
    public void GeneratedIdentityUsesOperationMarkerAndExactNativeDesiredFingerprint()
    {
        var epoch=Guid.NewGuid();
        var operation=Guid.NewGuid();
        var owner=Guid.NewGuid();
        var nonce=Guid.NewGuid().ToString("N");
        var basis=new SqlOwnedEmptyAgreementCreate.Original(epoch,17,"Object","");
        var print=new SqlServerKsRequisites.Values(17,"Object","","","","","","","","","","","","");
        var input=new SqlServerAgreements.Values(0,17," A ","",null,"desc","","","","","",print);
        var first=new SqlOwnedEmptyAgreementCreate(nonce,basis,input,operation,owner);
        var second=new SqlOwnedEmptyAgreementCreate(nonce,basis,input with {Subject="desc "},operation,owner);
        var change=Assert.Single(first.Intent.Changes);
        Assert.Equal(SqlWriteEntity.Object,change.Target.Entity);
        Assert.Equal(17L,change.Target.Id);
        Assert.Null(change.Expected.Value);
        Assert.Equal(operation.ToString("N"),change.Desired.Value);
        Assert.NotEqual(first.Intent.RequestFingerprint,second.Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlOwnedEmptyAgreementCreate(
            nonce,basis,input with {ObjectId=18},operation,owner));
    }
}
