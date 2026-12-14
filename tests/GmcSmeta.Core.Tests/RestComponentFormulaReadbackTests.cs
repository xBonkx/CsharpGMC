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
}
