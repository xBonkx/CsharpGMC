using GmcSmeta.Core.Db;
namespace GmcSmeta.Core.Tests;

public sealed class RestComponentFormulaReadbackTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("  ", true)]
    [InlineData("{\"price\":\"=2*3\"}", true)]
    [InlineData("{\"qty\":\"\"}", false)]
    [InlineData("{\"qty\":null}", false)]
    [InlineData("{\"qty\":5}", false)]
    [InlineData("[]", false)]
    public void DerivedComponentMustNotRetainQuantityProperty(string? raw, bool accepted) =>
        Assert.Equal(accepted, SqlServerStages.RestComponentFormulaIsDerived(raw));

    [Fact]
    public void BrokenPayloadRejectsRatherThanPassingAsAbsentFormula() =>
        Assert.Throws<InvalidDataException>(() => SqlServerStages.RestComponentFormulaIsDerived("{"));
    [Fact]
    public void FinalRestVerificationRejectsDriftWithoutWritingAnotherRepair()
    {
        SqlServerStages.RequireFinalRestVerification(0, rootsUnchanged: true);
        Assert.Throws<InvalidDataException>(() =>
            SqlServerStages.RequireFinalRestVerification(1, rootsUnchanged: true));
        Assert.Throws<InvalidDataException>(() =>
            SqlServerStages.RequireFinalRestVerification(0, rootsUnchanged: false));
    }
    [Fact]
    public void RootInputProofUsesNativeQuantityAndRatesRatherThanDisplayedAmounts()
    {
        var original = new SqlServerStages.RestMoneyInputs(7d, 12d, null);
        Assert.NotEqual(original, original with { Quantity = Math.BitIncrement(7d) });
        Assert.NotEqual(original, original with { Price = Math.BitIncrement(12d) });
        Assert.NotEqual(original, original with { WorkPrice = 0d });
    }
}
