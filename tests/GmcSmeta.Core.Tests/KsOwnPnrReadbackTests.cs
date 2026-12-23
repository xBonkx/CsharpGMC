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

    [Theory]
    [InlineData("Pnr")]
    [InlineData("Transport")]
    [InlineData("Smr")]
    public void FreshChargeHeaderMustMatchWholeOwnerExactFieldAndOwnReceiptIncludingUndo(string selected)
    {
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",Date,Date,Date,"sum","main",null,"7",null,false);
        var field=Enum.Parse<SqlActChargeField>(selected);
        var other=field==SqlActChargeField.Pnr ? SqlActChargeField.Transport : SqlActChargeField.Pnr;
        var original=Header(scope,51,field,5);
        var session=Guid.NewGuid(); var nonce=Guid.NewGuid().ToString("N");
        SqlActChargeCommand Prepare()=>SqlActChargeCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,12.25m);
        var cmd=Prepare(); var own=Receipt(cmd);
        var after=Header(scope,51,field,12.25);
        bool? Proof(SqlActChargeOriginal? observed,SqlWriteReceipt? evidence=null)=>
            cmd.MatchPlainChargeReadback(41,51,evidence??own,observed is null ? [] : [observed]);
        Assert.True(Proof(after));
        Assert.Null(Proof(null));
        Assert.False(Proof(original));
        Assert.False(Proof(Header(scope,51,field,Math.BitIncrement(12.25))));
        Assert.Null(Proof(Header(scope,51,other,12.25)));
        Assert.Null(Proof(Header(scope,52,field,12.25)));
        Assert.Null(Proof(after,Receipt(Prepare())));
        foreach(var changed in new[]{scope with {Signed=true},scope with {ContractId=42},scope with {AgreementId=32},
            scope with {Epoch=Guid.NewGuid()},scope with {GroupFingerprint="different"}})
            Assert.Null(Proof(Header(changed,51,field,12.25)));
        Assert.Equal<bool?>(field==SqlActChargeField.Pnr ? true : null,cmd.MatchPlainChargeReadback(41,51,own,null,after));
        Assert.False(cmd.MatchPlainChargeReadback(41,51,own,[original],after));
        var undo=cmd.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid());
        Assert.True(undo.MatchPlainChargeReadback(41,51,Receipt(undo),[original]));
        Assert.False(undo.MatchPlainChargeReadback(41,51,Receipt(undo),[after]));
        Assert.Null(undo.MatchPlainChargeReadback(41,51,own,[original]));
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid());
        Assert.True(redo.MatchPlainChargeReadback(41,51,Receipt(redo),[Header(scope,51,other,12.25),after]));
        Assert.Null(redo.MatchPlainChargeReadback(41,51,own,[after]));
        if(field!=SqlActChargeField.Pnr)
            foreach(var ineligible in new[]{scope with {SmrBySystem=true},scope with {ManualTotalCents=12345},
                scope with {SectionJson="{}"},scope with {ExplicitGroup="КС-3"},scope with {BaseContractId=40,DocumentKind="dop"}})
            {
                var guarded=SqlActChargeCommand.CreateOwnedSchema32(nonce,Header(ineligible,51,field,5),Guid.NewGuid(),session,12.25m);
                Assert.Null(guarded.MatchPlainChargeReadback(41,51,Receipt(guarded),[Header(ineligible,51,field,12.25)]));
            }
        var grouped=SqlActChargeCommand.CreateGroupOwnedSchema32(nonce,
            [(original,12.25m),(Header(scope,51,other,3),4m)],Guid.NewGuid(),session,Guid.NewGuid());
        Assert.Null(grouped.MatchPlainChargeReadback(41,51,Receipt(grouped),[after]));
    }

    [Fact]
    public void OwnChargeBurstDistinguishesSupersededEarlierAmountFromMissingNativeEvidence()
    {
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),7,41,31,"0000000000000001","X","","1",Date,Date,Date,"sum","main",null,"7",null,false);
        var session=Guid.NewGuid(); var nonce=Guid.NewGuid().ToString("N");
        SqlActChargeCommand Own(SqlActChargeField field,decimal amount)=>
            SqlActChargeCommand.CreateOwnedSchema32(nonce,Header(scope,51,field,5),Guid.NewGuid(),session,amount);
        var earlier=Own(SqlActChargeField.Transport,12.25m); var last=Own(SqlActChargeField.Pnr,7.5m);
        var peerAmount=Math.BitIncrement(12.25d); // indistinguishable as displayed money, distinct native FLOAT
        SqlActChargeOriginal[] publication=[Header(scope,51,SqlActChargeField.Transport,peerAmount),Header(scope,51,SqlActChargeField.Pnr,7.5d)];
        Assert.True(last.MatchPlainChargeReadback(41,51,Receipt(last),publication));
        Assert.False(earlier.MatchPlainChargeReadback(41,51,Receipt(earlier),publication));
        // A missing native field or a different receipt is not a proved conflict.
        Assert.Null(earlier.MatchPlainChargeReadback(41,51,Receipt(earlier),[publication[1]]));
        Assert.Null(earlier.MatchPlainChargeReadback(41,51,Receipt(last),publication));
    }
}
