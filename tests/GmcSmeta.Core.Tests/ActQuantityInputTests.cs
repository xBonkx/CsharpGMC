using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ActQuantityInputTests
{
    [Theory]
    [InlineData("1,5", "1.5")]
    [InlineData("2.25", "2.25")]
    [InlineData("", "0")]
    [InlineData("0", "0")]
    public void Quantity_ParsesUsingCommaOrDot(string raw, string expected)
    {
        var parsed = ActQuantityInput.Parse(raw, new Dictionary<long, int>());
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            parsed.Quantity);
        Assert.Equal("", parsed.Formula);
    }

    [Fact]
    public void Formula_ReferencesVisibleKAndStableIdBeforeNumberParser()
    {
        var parsed = ActQuantityInput.Parse("=К2*1,5",
            new Dictionary<long, int> { [42] = 2 });
        Assert.Equal(0m, parsed.Quantity);
        Assert.Equal("@42*1,5", parsed.Formula);
        var alreadyStable = ActQuantityInput.Parse("@42*2", new Dictionary<long, int>());
        Assert.Equal("@42*2", alreadyStable.Formula);
    }

    [Theory]
    [InlineData("=2*3", "6", "=2*3")]
    [InlineData("2*3", "6", "=2*3")]
    [InlineData("=(100+200)*0,5", "150", "=(100+200)*0.5")]
    [InlineData("=469.81/624.48", "ratio", "=469.81/624.48")]
    [InlineData("=469,81/624,48", "ratio", "=469.81/624.48")]
    [InlineData("=12", "12", "=12")]
    public void Arithmetic_WithOrWithoutEquals_PreservesExpression(string raw, string expected, string formula)
    {
        var parsed = ActQuantityInput.Parse(raw, new Dictionary<long, int>());
        var expectedQty = expected == "ratio"
            ? 469.81m / 624.48m
            : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expectedQty, parsed.Quantity);
        Assert.Equal(formula, parsed.Formula);
    }

    [Theory]
    [InlineData("К99*2")]
    [InlineData("=")]
    [InlineData("=1/0")]
    [InlineData("=1+")]
    [InlineData("-1")]
    [InlineData("абв")]
    public void InvalidQuantity_DoesNotReachSqlServer(string text)
    {
        Assert.ThrowsAny<Exception>(() => ActQuantityInput.Parse(text,
            new Dictionary<long, int>()));
    }
}
