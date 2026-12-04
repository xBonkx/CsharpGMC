using GmcSmeta.Core.Db;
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

    [Fact]
    public void DefaultStartUsesPreviousClosingDateAndSkipsFutureActs()
    {
        var d = new DateTime(2026, 12, 4);
        SqlServerActs.ActInfo Act(long id, DateTime date, DateTime? end) =>
            new(id, id.ToString(), date, null, end, false, 0, 0);
        var acts = new[] { Act(5, d.AddDays(2), d.AddDays(2)),
            Act(2, d.AddDays(-2), d.AddDays(-3)), Act(1, d.AddDays(-8), d.AddDays(-8)) };
        Assert.Equal(d.AddDays(-3), KsCreationPeriod.SuggestStart(acts, d.AddMonths(-2), d));
        Assert.Equal(d.AddDays(-8), KsCreationPeriod.SuggestStart(acts, d.AddMonths(-2), d.AddDays(-5)));
    }

    [Fact]
    public void FirstActUsesContractStartWithSafeFallbacks()
    {
        var d = new DateTime(2026, 12, 4);
        var empty = Array.Empty<SqlServerActs.ActInfo>();
        Assert.Equal(d.AddMonths(-1), KsCreationPeriod.SuggestStart(empty, d.AddMonths(-1), d));
        Assert.Equal(d, KsCreationPeriod.SuggestStart(empty, null, d));
        Assert.Equal(d, KsCreationPeriod.SuggestStart(empty, d.AddDays(1), d));
    }
}
