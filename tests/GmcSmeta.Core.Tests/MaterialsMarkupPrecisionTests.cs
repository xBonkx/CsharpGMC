using System.Globalization;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsMarkupPrecisionTests
{
    [Theory]
    [InlineData("0,01", "1.0001")]
    [InlineData("0,012345", "1.00012345")]
    [InlineData("=1/100", "1.0001")]
    [InlineData("-99", "0.01")]
    [InlineData("-99,001", "0.00999")]
    [InlineData("9900", "100")]
    [InlineData("9900,01", "100.0001")]
    public void ExactEditorTextRetainsFractionalPercentAndRealBoundaries(string percent, string expected)
    {
        var factor = 1m + NumberText.Parse(percent)!.Value / 100m;
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), NumberText.Parse(Money.EditorText(factor)));
    }

    [Theory]
    [InlineData("1,0001", "0,01")]
    [InlineData("1,234567", "23,4567")]
    public void FactorPercentProjectionRoundTripsWithoutDisplayRounding(string factor, string percent)
    {
        var original = NumberText.Parse(factor)!.Value;
        var mirror = Money.EditorText((original - 1m) * 100m);
        Assert.Equal(NumberText.Parse(percent), NumberText.Parse(mirror));
        Assert.Equal(original, NumberText.Parse(Money.EditorText(1m + NumberText.Parse(mirror)!.Value / 100m)));
    }

    [Fact]
    public void DialogUsesCommonExactEditorTextAndOriginalApplyRule()
    {
        var source = AppResourceSource.ReadSource("MaterialsMarkupDialog.cs");
        var factor = source[source.IndexOf("private void FactorChanged(", StringComparison.Ordinal)..
            source.IndexOf("private void PercentChanged(", StringComparison.Ordinal)];
        var percent = source[source.IndexOf("private void PercentChanged(", StringComparison.Ordinal)..
            source.IndexOf("private void Apply()", StringComparison.Ordinal)];
        Assert.Contains("Money.EditorText((value - 1m) * 100m) : \"\"", factor);
        Assert.Contains("Money.EditorText(1m + value / 100m) : \"\"", percent);
        Assert.Contains("if (_syncing) return;", factor);
        Assert.Contains("if (_syncing) return;", percent);
        Assert.DoesNotContain("0.###", factor + percent);
        Assert.Contains("NumberText.Parse(text);", source);
        var apply = source[source.IndexOf("private void Apply()", StringComparison.Ordinal)..];
        Assert.Contains("var factor = Parse(_factor.Text);", apply);
        Assert.Contains("value < 0.01m || value > 100m", apply);
        Assert.Contains("Factor = value;", apply);
        Assert.Contains("WholeRubles = _round.IsChecked == true;", apply);
        Assert.Contains("DialogResult = true;", apply);
    }
}