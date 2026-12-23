using GmcSmeta.Core;

namespace GmcSmeta.Core.Tests;

/// <summary>GRID-15: the text of money and quantities equals common.py money()/qty_text().</summary>
public sealed class MoneyDisplayParityTests
{
    [Theory]
    [InlineData(0, "0,00")]
    [InlineData(1234567.8, "1 234 567,80")]
    [InlineData(123456789, "123 456 789,00")]
    [InlineData(-2.5, "-2,50")]
    [InlineData(178.125, "178,12")]   // Python rounds the exact binary value half-to-even
    [InlineData(8.835, "8,84")]
    [InlineData(178.005, "178,00")]   // the double nearest to 178,005 is below the tie, as in Python
    [InlineData(178.015, "178,01")]
    [InlineData(2.675, "2,67")]
    public void MoneyTextFollowsPythonMoney(decimal value, string expected) => Assert.Equal(expected, Money.Format(value));

    [Fact]
    public void LargeTieKeepsPythonHalfToEven() =>
        Assert.Equal("10 000 000 000 000,12", Money.Format(10000000000000.125m));

    [Theory]
    [InlineData(5, "5")]
    [InlineData(2.5, "2,5")]
    [InlineData(1.2345, "1,234")]     // qty_text(): the double nearest to 1,2345 is below the tie
    [InlineData(1.234, "1,234")]
    [InlineData(0, "0")]
    public void QuantityTextFollowsPythonQtyText(decimal value, string expected) => Assert.Equal(expected, NumberText.QtyText(value));

    [Fact]
    public void FormattingKeepsBinaryTiesSignedZeroAndTheLegacyDecimalCutover()
    {
        Assert.Equal("-0,00", Money.Format(-0.0001m));
        Assert.Equal("-0", NumberText.QtyText(-0.0001m));
        Assert.Equal("1 000 000 000 000 000,00", Money.Format(999_999_999_999_999.99999m));
        var ru = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
        foreach (var value in new[] { 1_000_000_000_000_000.005m, decimal.MinValue, decimal.MaxValue })
            Assert.Equal(value.ToString("N2", ru), Money.Format(value));
        Assert.Equal("-19,062", NumberText.QtyText(-19.0625m));
        Assert.Equal("-19,188", NumberText.QtyText(-19.1875m));
    }
}
