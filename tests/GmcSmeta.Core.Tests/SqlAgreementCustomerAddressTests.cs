using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlAgreementCustomerAddressTests
{
    [Fact]
    public void OwnOptionalKindBindsAddressOriginalVersionAndOwnerButNeverBorrowsSubject()
    {
        var baseline=new SqlOwnedAgreementSubjectCommand.Original(Guid.NewGuid(),13,17,19,"M","Адрес ")
            {Address=true,RowVersion="00000000000000AB"};
        var nonce=Guid.NewGuid().ToString("N"); var session=Guid.NewGuid();var operation=Guid.NewGuid();
        SqlOwnedAgreementSubjectCommand Make(SqlOwnedAgreementSubjectCommand.Original basis,string after="Другой адрес") =>
            new(nonce,basis,after,operation,session);
        var edit=Make(baseline);
        Assert.Equal(SqlOwnedAgreementSubjectCommand.AddressKind,edit.Kind);
        var change=Assert.Single(edit.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Agreement,17,"customer_address"),change.Target);
        Assert.Equal("Адрес ",change.Expected.Value);
        Assert.NotEqual(edit.Intent.RequestFingerprint,Make(baseline with {RowVersion="00000000000000AC"}).Intent.RequestFingerprint);
        Assert.NotEqual(edit.Intent.RequestFingerprint,Make(baseline with {MainId=20}).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(()=>Make(baseline with {RowVersion=null}));
        Assert.Throws<ArgumentException>(()=>Make(baseline,new string('x',2001)));
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(SqlOwnedAgreementSubjectCommand.FixtureKind,edit));
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(edit.Kind,Make(baseline with {Address=false,RowVersion=null})));
        Assert.Equal(nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(edit.Kind,edit));
        Assert.DoesNotContain(edit.Kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(edit.Kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        using var fence=new SqlCommand();
        SqlWriteProtocolAdmission.AppendAddressRecoveryFence(fence);
        Assert.Equal(edit.Kind,fence.Parameters["@catalogFenceKind"].Value);
        Assert.Contains("enabled=1",fence.CommandText);
        var receipt=new SqlWriteReceipt(edit.Intent,[new(change.Target,change.Expected,change.Desired)]);
        Assert.False(edit.CanUndoAddress(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),baseline));
        Assert.Throws<InvalidOperationException>(()=>edit.UndoAddress(session,new(SqlWriteExecutionState.Unconfirmed),baseline));
    }
}
