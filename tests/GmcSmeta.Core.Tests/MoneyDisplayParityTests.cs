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
}
