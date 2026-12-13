using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GridSearchQueryTests
{
    [Theory]
    [InlineData("КЛАПАН\tду", true)]
    [InlineData("ду  клапан", true)]
    [InlineData("п1\nсевер КЛАПАН", true)]
    [InlineData("клапан юг", false)]
    [InlineData(" \t\n", true)]
    public void AllWordsMatchAcrossAvailableFields(string query, bool expected) =>
        Assert.Equal(expected, GridSearchQuery.MatchesAll(GridSearchQuery.Words(query),
            "Клапан ДУ", "П1", "Север"));

    [Fact]
    public void EstimateDoesNotRequireExtraFields()
    {
        Assert.True(GridSearchQuery.MatchesAll(GridSearchQuery.Words("ду клапан"), "Клапан ДУ"));
        Assert.False(GridSearchQuery.MatchesAll(GridSearchQuery.Words("клапан север"), "Клапан ДУ"));
    }
}
