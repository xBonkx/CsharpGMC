using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsOwnPnrReadbackTests
{
    private static readonly DateTime Date=new(2026,1,1);
    private static SqlActChargeOriginal Header(SqlActChargeOriginal.Scope scope,long id,SqlActChargeField field,double amount)
    {
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        return (SqlActChargeOriginal)ctor.Invoke([scope,id,field,SqlWriteValue.From(amount),true,Array.Empty<SqlWriteValue>(),null,null]);
    }

    private static SqlWriteReceipt Receipt(SqlActChargeCommand c)=>
        new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));

    [Fact]
    public void FreshPnrHeaderMustMatchWholeOwnerExactFieldAndOwnReceiptIncludingUndo()
    {
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",Date,Date,Date,"sum","main",null,"7",null,false);
        var original=Header(scope,51,SqlActChargeField.Pnr,5);
        var session=Guid.NewGuid(); var nonce=Guid.NewGuid().ToString("N");
        SqlActChargeCommand Prepare()=>SqlActChargeCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,12.25m);
        var cmd=Prepare(); var own=Receipt(cmd);
        var after=Header(scope,51,SqlActChargeField.Pnr,12.25);
        bool Proof(SqlActChargeOriginal? observed,SqlWriteReceipt? evidence=null)=>
            cmd.ProvesPlainPnrReadback(41,51,evidence??own,observed);
        Assert.True(Proof(after));
        Assert.False(Proof(null));
        Assert.False(Proof(original));
        Assert.False(Proof(Header(scope,51,SqlActChargeField.Pnr,Math.BitIncrement(12.25))));
        Assert.False(Proof(Header(scope,51,SqlActChargeField.Transport,12.25)));
        Assert.False(Proof(Header(scope,52,SqlActChargeField.Pnr,12.25)));
        Assert.False(Proof(after,Receipt(Prepare())));
        foreach(var changed in new[]{scope with {Signed=true},scope with {ContractId=42},scope with {AgreementId=32},
            scope with {Epoch=Guid.NewGuid()},scope with {GroupFingerprint="different"}})
            Assert.False(Proof(Header(changed,51,SqlActChargeField.Pnr,12.25)));
        var undo=cmd.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid());
        Assert.True(undo.ProvesPlainPnrReadback(41,51,Receipt(undo),original));
        Assert.False(undo.ProvesPlainPnrReadback(41,51,Receipt(undo),after));
        Assert.False(undo.ProvesPlainPnrReadback(41,51,own,original));
        var grouped=SqlActChargeCommand.CreateGroupOwnedSchema32(nonce,
            [(original,12.25m),(Header(scope,51,SqlActChargeField.Transport,3),4m)],Guid.NewGuid(),session,Guid.NewGuid());
        Assert.False(grouped.ProvesPlainPnrReadback(41,51,Receipt(grouped),after));
    }
}
