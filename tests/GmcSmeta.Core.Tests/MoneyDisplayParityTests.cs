using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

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

    [Theory]
    [InlineData("1.005", "1,00", "1,005")]
    [InlineData("2.675", "2,67", "2,675")]
    [InlineData("178.125", "178,12", "178,125")]
    [InlineData("-2.675", "-2,67", "-2,675")]
    [InlineData("-178.125", "-178,12", "-178,125")]
    [InlineData("1.234567", "1,23", "1,234567")]
    [InlineData("0.000001", "0,00", "0,000001")]
    [InlineData("999999999999.125000", "999 999 999 999,12", "999999999999,125")]
    [InlineData("1234.560000", "1 234,56", "1234,56")]
    [InlineData("0", "0,00", "0")]
    public void UnitPriceSharesPythonDisplayButEditorKeepsUnroundedValue(string literal, string display, string raw)
    {
        var value = decimal.Parse(literal, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(display, EstimateVisualPolicy.Money(value)); // КП
        Assert.Equal(display, Money.Format(value));              // Материалы
        var unit = SummaryMoneyDisplay.Unit(value, differs: false, isPrice: false);
        Assert.Equal(display, unit.Text);                        // Сводная
        Assert.Equal(raw, unit.Raw);
        Assert.Equal(raw, Money.EditorText(value));
        Assert.Equal(value, NumberText.Parse(raw));
    }

    [Fact]
    public void RoundedUnitTextIsNotTheCalculationOrTheDocumentAmount()
    {
        Assert.Equal("", EstimateVisualPolicy.Money(null));
        Assert.Equal("2,67", EstimateVisualPolicy.Money(2.675m));
        Assert.Equal("2,68", EstimateVisualPolicy.AmountText(2.675m));
        Assert.Equal(2.68m, Money.Round2(2.675m));
        Assert.Equal("", SummaryMoneyDisplay.Unit(0m, false, isPrice: true).Raw);
        Assert.Equal("", SummaryMoneyDisplay.Unit(2.675m, differs: true, isPrice: false).Raw);
    }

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
