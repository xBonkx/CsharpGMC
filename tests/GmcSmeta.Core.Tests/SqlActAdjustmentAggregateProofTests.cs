using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActAdjustmentAggregateProofTests
{
    [Fact]
    public void DirectDiscountAndSectionValuesAreExact()
    {
        var native=new SqlActAdjustmentCommand.Native(true,2345L,7.25d,3d,123d,19d,true,"{\"7\":10}",41.25d);
        SqlActAdjustmentCommand.RequirePersistedAdjustment(native,native with {});
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { Smr=122d }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { Json="{\"7\":11}" }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { Cents=2346L }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { Pnr=42.25d }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native with { Pnr=0d },native with { Pnr=BitConverter.Int64BitsToDouble(long.MinValue) }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { ContractRate=4d }));

    }

    [Fact]
    public void AdjustmentPostimageRetainsExactLegalIdentityAndOnlyIntendedChanges()
    {
        var date=new DateTime(2026,12,15);
        var original=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"version","DS-1","",
            "A-1",date,date,date,"sum","dop",4,"1","MAIN",false,
            "G-1","group-digest",3d,2d,false,-1,"",false);
        var desired=new SqlActAdjustmentCommand.Native(true,2345L,7.25d,3d,123d,19d,true,"{\"7\":10}",41.25d);
        var expected=original with { DiscountOverride=true,ManualTotalCents=2345L,
            Discount=7.25d,SmrBySystem=true,SectionJson=desired.Json };
        SqlActAdjustmentCommand.RequirePersistedIdentity(original,desired,expected);
        var zeroRate=desired with { ContractRate=0d,Percent=0d };
        var zeroScope=original with { ContractDiscount=0d };
        var expectedZero=expected with { ContractDiscount=0d,Discount=0d };
        SqlActAdjustmentCommand.RequirePersistedIdentity(zeroScope,zeroRate,expectedZero);
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedIdentity(
            zeroScope,zeroRate,expectedZero with { ContractDiscount=BitConverter.Int64BitsToDouble(long.MinValue) }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedIdentity(
            zeroScope,zeroRate,expectedZero with { Discount=BitConverter.Int64BitsToDouble(long.MinValue) }));
        SqlActAdjustmentCommand.RequirePersistedLines("native-lines","native-lines");
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedLines(
            "native-lines","different-lines"));
        foreach(var changed in new[] {
            expected with { Epoch=Guid.NewGuid() }, expected with { ObjectId=9 },
            expected with { ContractId=9 }, expected with { AgreementId=9 },
            expected with { BaseContractId=9 }, expected with { Signed=true },
            expected with { Form="dns" }, expected with { GroupFingerprint="different" },
            expected with { ContractDiscount=4d }, expected with { To=date.AddDays(1) },
            expected with { Discount=2d }, expected with { SectionJson="" } })
            Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedIdentity(
                original,desired,changed));
    }

    [Fact]
    public void InheritedDiscountCannotChangeProtectedMoneyOrRates()
    {
        var money=new SqlContractDiscountCommand.DependentMoney(123d,19d,null);
        var initial=new SqlContractDiscountCommand.ActRate(1,false,false,-1,2d) { Money=money };
        var signed=new SqlContractDiscountCommand.ActRate(2,true,false,-1,2d) { Money=money };
        var basis=new SqlContractDiscountCommand.Original(Guid.Empty,1,1,1,"",null,2d,
            [initial,signed],"") { Money=money };
        var expected=initial with { Rate=3d };
        SqlContractDiscountCommand.RequirePersistedRates(basis,3d,3d,[expected,signed],money);
        Assert.Throws<InvalidDataException>(()=>SqlContractDiscountCommand.RequirePersistedRates(
            basis,3d,3d,[expected with { Money=money with { Smr=124d } },signed],money));
        Assert.Throws<InvalidDataException>(()=>SqlContractDiscountCommand.RequirePersistedRates(
            basis,3d,3d,[expected,signed with { Rate=3d }],money));
        Assert.Throws<InvalidDataException>(()=>SqlContractDiscountCommand.RequirePersistedRates(
            basis,3d,3d,[expected,signed],money with { Pnr=0d }));

        // A readback is a later coherent snapshot, not the transaction's
        // original financial witness. Keep the own rate targets and owner
        // exact, but do not reject unrelated changes in the newer snapshot.
        var last=initial with { Id=4, Rate=1d };
        var original=basis with { Epoch=Guid.NewGuid(), Acts=[initial,signed,last] };
        var command=SqlContractDiscountCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),
            original,3m,Guid.NewGuid(),Guid.NewGuid());
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(change=>
            new SqlWriteAppliedChange(change.Target,change.Expected,change.Desired)));
        var observed=original with
        {
            Rate=3d, AgreementVersion="peer", FinancialDigest="peer financial update",
            Money=money with { Pnr=0d },
            Acts=[expected,signed with { Money=money with { Smr=124d } },
                signed with { Id=3 },last with { Rate=3d }]
        };
        Assert.True(command.MatchesReadback(observed,receipt));
        Assert.False(command.MatchesReadback(observed with { ObjectId=2 },receipt));
        Assert.False(command.MatchesReadback(observed with { AgreementId=2 },receipt));
        Assert.False(command.MatchesReadback(observed with { BaseId=2 },receipt));
        Assert.False(command.MatchesReadback(observed with { Epoch=Guid.NewGuid() },receipt));
        Assert.False(command.MatchesReadback(observed with { Rate=2d },receipt));
        Assert.False(command.MatchesReadback(observed with { Acts=[expected,signed] },receipt));
        Assert.False(command.MatchesReadback(observed with { Acts=[expected,signed,last] },receipt));
        var unrelated=SqlContractDiscountCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),
            original,3m,Guid.NewGuid(),command.Intent.ClientSessionId);
        var otherReceipt=new SqlWriteReceipt(unrelated.Intent,unrelated.Intent.Changes.Select(change=>
            new SqlWriteAppliedChange(change.Target,change.Expected,change.Desired)));
        Assert.False(command.MatchesReadback(observed,otherReceipt));
    }
}
