using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsCreationPeriodTests
{
    [Fact]
    public void AcceptsSingleDayAndEarlierCompletedPeriod()
    {
        var date = new DateTime(2026, 11, 30);
        new KsCreationPeriod(date, date, date).Validate();
        new KsCreationPeriod(date, date.AddDays(-10), date.AddDays(-1)).Validate();
    }

    [Fact]
    public void RejectsReversedAndFuturePeriodBeforeOpeningSql()
    {
        var date = new DateTime(2026, 11, 30);
        Assert.Throws<ArgumentException>(() => new KsCreationPeriod(date, date, date.AddDays(-1)).Validate());
        Assert.Throws<ArgumentException>(() => new KsCreationPeriod(date, date, date.AddDays(1)).Validate());
        Assert.Throws<ArgumentException>(() => GmcSmeta.Core.Db.SqlServerActs.Create(
            "invalid connection", 1, "revision", new KsCreationPeriod(date, date, date.AddDays(1))));
    }
}
