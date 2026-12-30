using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedLiteralHistoryMapTests
{
    private static SqlWriteValue V(string? json)=>SqlWriteValue.From(json);

    [Theory]
    [InlineData("price")]
    [InlineData("purchase_price")]
    public void LiteralAllowsExactSemanticMapDespiteRawCanonicalFormatting(string field)
    {
        Assert.True(SqlFormulaKeyEvidence.SameLiteralMap(V("{ }"),V("{}"),field));
        Assert.True(SqlFormulaKeyEvidence.SameLiteralMap(V("{}"),V("{ }"),field));
        Assert.True(SqlFormulaKeyEvidence.SameLiteralMap(V(null),V("{}"),field));
        Assert.True(SqlFormulaKeyEvidence.SameLiteralMap(V("{ \"qty\":\"=2+3\", \"custom\":{\"q\":1}}"),V("{\"custom\":{\"q\":1},\"qty\":\"=2+3\"}"),field));
    }

    [Fact]
    public void LiteralRefusesSelectedKeyPresenceAndEveryUnrelatedSemanticChange()
    {
        Assert.False(SqlFormulaKeyEvidence.SameLiteralMap(V("{\"price\":null}"),V("{}"),"price"));
        Assert.False(SqlFormulaKeyEvidence.SameLiteralMap(V("{}"),V("{\"price\":\"=1\"}"),"price"));
        Assert.False(SqlFormulaKeyEvidence.SameLiteralMap(V("{\"qty\":\"=2+3\"}"),V("{\"qty\":\"=2+4\"}"),"price"));
        Assert.False(SqlFormulaKeyEvidence.SameLiteralMap(V("{\"custom\":{\"q\":1}}"),V("{\"custom\":{\"q\":2}}"),"price"));
        Assert.False(SqlFormulaKeyEvidence.SameLiteralMap(V("{\"custom\":null}"),V("{}"),"purchase_price"));
        Assert.Throws<InvalidDataException>(()=>SqlFormulaKeyEvidence.SameLiteralMap(V("{\"qty\":\"=1\",\"QTY\":\"=2\"}"),V("{}"),"price"));
    }
}
