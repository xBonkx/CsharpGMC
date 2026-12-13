using System.Text.Json.Nodes;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlFormulaKeyEvidenceTests
{
    private static SqlWriteValue V(string? value) => SqlWriteValue.From(value);
    private static SqlWriteValue Read(string? map, string field = "purchase_price") =>
        SqlFormulaKeyEvidence.Read(V(map), field);

    [Fact]
    public void MissingNullAndTextAreDistinctExactLogicalValues()
    {
        Assert.Null(Read(null).Value);
        Assert.Null(Read("{}").Value);
        Assert.Equal("null", Read("""{"purchase_price":null}""").Value);
        Assert.Equal("\"\"", Read("""{"purchase_price":""}""").Value);
        Assert.Equal(Read("""{"purchase_price":"=1+2"}"""), Read("""{"purchase_price":"\u003d1+2"}"""));
        Assert.NotEqual(Read("""{"purchase_price":" =1+2 "}"""), Read("""{"purchase_price":"=1+2"}"""));
    }

    [Fact]
    public void PatchAndInversePreserveLatestForeignKeysRatherThanDisplayedMap()
    {
        var before = V("""{"qty":"=2*3","purchase_price":"=1+2"}""");
        var expected = SqlFormulaKeyEvidence.Read(before, "purchase_price");
        var foreign = V("""{"qty":"=3*4","purchase_price":"=1+2","unknown":{"nested":[1,true,null]}}""");
        var desired = SqlFormulaKeyEvidence.FromInput("purchase_price", "=5*6");
        var patched = SqlFormulaKeyEvidence.Patch(foreign, "purchase_price", expected, desired);
        var obj = JsonNode.Parse((string)patched.Value!)!.AsObject();
        Assert.Equal("=3*4", obj["qty"]!.GetValue<string>());
        Assert.Equal("=5*6", obj["purchase_price"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(obj["unknown"], JsonNode.Parse("""{"nested":[1,true,null]}""")));

        var foreignAgain = SqlFormulaKeyEvidence.Patch(patched, "qty",
            SqlFormulaKeyEvidence.Read(patched, "qty"), SqlFormulaKeyEvidence.FromInput("qty", "=8*9"));
        var inverse = SqlFormulaKeyEvidence.Patch(foreignAgain, "purchase_price", desired, expected);
        var restored = JsonNode.Parse((string)inverse.Value!)!.AsObject();
        Assert.Equal("=8*9", restored["qty"]!.GetValue<string>());
        Assert.Equal("=1+2", restored["purchase_price"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(obj["unknown"], restored["unknown"]));
    }

    [Fact]
    public void ClearAndInverseRestoreMissingVersusExplicitNull()
    {
        var original = V("""{"qty":"=2+2","purchase_price":null}""");
        var explicitNull = SqlFormulaKeyEvidence.Read(original, "purchase_price");
        var absent = V(null);
        var cleared = SqlFormulaKeyEvidence.Patch(original, "purchase_price", explicitNull, absent);
        Assert.False(JsonNode.Parse((string)cleared.Value!)!.AsObject().ContainsKey("purchase_price"));
        var restored = SqlFormulaKeyEvidence.Patch(cleared, "purchase_price", absent, explicitNull);
        var obj = JsonNode.Parse((string)restored.Value!)!.AsObject();
        Assert.True(obj.ContainsKey("purchase_price"));
        Assert.Null(obj["purchase_price"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  {}  ")]
    [InlineData("{ \"qty\": \"=1+2\" }")]
    public void NoopKeepsExactPhysicalRepresentation(string? raw)
    {
        var map = V(raw);
        var key = SqlFormulaKeyEvidence.Read(map, "purchase_price");
        Assert.Same(map, SqlFormulaKeyEvidence.Patch(map, "purchase_price", key, key));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{broken")]
    [InlineData("{\"purchase_price\":\"x\",\"purchase_price\":\"y\"}")]
    [InlineData("{\"Purchase_Price\":\"x\"}")]
    [InlineData("{\"qty\":\"x\",\"QTY\":\"y\"}")]
    [InlineData("{\"purchase_price\":123}")]
    public void AmbiguousOrUnsupportedMapsFailClosed(string raw) =>
        Assert.Throws<InvalidDataException>(() => Read(raw));

    [Fact]
    public void SameKeyChangeCannotBePatchedOverAndMalformedDesiredTokenRejected()
    {
        var map = V("""{"purchase_price":"=2+2"}""");
        Assert.Throws<InvalidOperationException>(() => SqlFormulaKeyEvidence.Patch(map, "purchase_price",
            Read("""{"purchase_price":"=1+1"}"""), V("\"=3+3\"")));
        Assert.Throws<InvalidDataException>(() => SqlFormulaKeyEvidence.Patch(map, "purchase_price",
            Read((string)map.Value!), V("123")));
    }
}
