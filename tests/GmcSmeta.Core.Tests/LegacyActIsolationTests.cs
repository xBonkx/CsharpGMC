namespace GmcSmeta.Core.Tests;

public sealed class LegacyActIsolationTests
{
    [Fact]
    public void RuntimeActListingDoesNotExposeHistoricalPositionsReader()
    {
        Assert.Null(typeof(GmcSmeta.Core.Domain.Acts).GetMethod("Positions"));
        Assert.NotEqual(typeof(GmcSmeta.Core.Domain.Acts).Assembly, typeof(LegacyActRead).Assembly);
    }
}
