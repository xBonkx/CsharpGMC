using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateClipboardPolicyTests
{
    [Theory]
    [InlineData("original", null, true)]
    [InlineData("original", "another-copy", true)]
    [InlineData("original", "original", false)]
    [InlineData(null, null, true)]
    [InlineData("", "", true)]
    public void IdenticalExcelTextWithoutMatchingMarkerIsExternal(string? originalToken,
        string? actualToken, bool external)
    {
        const string text = "position\tqty";
        Assert.Equal(external, EstimateClipboardPolicy.IsExternalText(true, text, text,
            originalToken, actualToken));
        Assert.Equal(!external, EstimateClipboardPolicy.IsOwned(true, text, text,
            originalToken, actualToken));
    }

    [Theory]
    [InlineData(true, "position\tqty", "position\tqty", true)]
    [InlineData(true, "position\tqty", "other Excel data", false)]
    [InlineData(false, "position\tqty", "position\tqty", false)]
    [InlineData(true, null, "position\tqty", false)]
    public void OnlyCurrentWindowsClipboardCanUseInternalRows(
        bool copied, string? owned, string actual, bool expected)
    {
        Assert.Equal(expected, EstimateClipboardPolicy.IsOwned(copied, owned, actual, "token", "token"));
    }

    [Theory]
    [InlineData(true, "position\tqty", "position\tqty", false)]
    [InlineData(true, "position\tqty", "invoice\tqty", true)]
    [InlineData(false, null, "invoice\tqty", true)]
    [InlineData(true, "position\tqty", null, false)]
    [InlineData(false, null, "", false)]
    [InlineData(false, null, " \t\r\n", false)]
    public void ReplacementRequiresCurrentExternalText(bool copied, string? owned, string? actual, bool expected)
    {
        Assert.Equal(expected, EstimateClipboardPolicy.IsExternalText(copied, owned, actual, "token", "token"));
    }

    [Theory]
    [InlineData("1\r2\r\n3\n", EstimateClipboardPolicy.NumberColumnKind.Numbers)]
    [InlineData("1\n \n2\n", EstimateClipboardPolicy.NumberColumnKind.Gaps)]
    [InlineData("\n-1\n2", EstimateClipboardPolicy.NumberColumnKind.Gaps)]
    [InlineData("1000000000001\n\n2", EstimateClipboardPolicy.NumberColumnKind.Gaps)]
    [InlineData("1\n\ntext", EstimateClipboardPolicy.NumberColumnKind.Other)]
    [InlineData("-1\n2", EstimateClipboardPolicy.NumberColumnKind.Other)]
    [InlineData("1\t2\n", EstimateClipboardPolicy.NumberColumnKind.Other)]
    [InlineData(" \r\n", EstimateClipboardPolicy.NumberColumnKind.Other)]
    public void ClassifierPreservesLegacyRoutingWithoutPartialWritePlan(string text,
        EstimateClipboardPolicy.NumberColumnKind expected)
    {
        Assert.Equal(expected, EstimateClipboardPolicy.ClassifyNumberColumn(text, out var values));
        Assert.Equal(expected == EstimateClipboardPolicy.NumberColumnKind.Numbers,
            EstimateClipboardPolicy.TryParseNumberColumn(text, out _));
        Assert.Equal(expected == EstimateClipboardPolicy.NumberColumnKind.Gaps,
            EstimateClipboardPolicy.NumericColumnHasGaps(text));
        if (expected == EstimateClipboardPolicy.NumberColumnKind.Numbers)
            Assert.Equal(new[] { 1m, 2m, 3m }, values);
        else Assert.Empty(values);
    }
}
