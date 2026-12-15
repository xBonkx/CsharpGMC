using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActAdjustmentAggregateProofTests
{
    [Fact]
    public void DirectDiscountAndSectionValuesAreExact()
    {
        var native=new SqlActAdjustmentCommand.Native(true,2345L,7.25d,3d,123d,19d,true,"{\"7\":10}");
        SqlActAdjustmentCommand.RequirePersistedAdjustment(native,native with {});
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { Smr=122d }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { Json="{\"7\":11}" }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { Cents=2346L }));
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
