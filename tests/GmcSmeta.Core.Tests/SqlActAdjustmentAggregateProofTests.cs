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
    }
}
