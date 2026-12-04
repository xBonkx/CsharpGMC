using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

public sealed record KsCreationPeriod(DateTime Date, DateTime From, DateTime To)
{
    // Same document only: parallel annexes may have independent reporting periods.
    // Keep the existing convention of using the previous closing day (not +1).
    public static DateTime SuggestStart(IEnumerable<SqlServerActs.ActInfo> acts,
        DateTime? contractStart, DateTime actDate)
    {
        var date = actDate.Date;
        var previous = acts.Where(a => a.Date.Date <= date)
            .OrderByDescending(a => a.Date).ThenByDescending(a => a.Id).FirstOrDefault();
        var start = previous?.PeriodTo ?? previous?.Date ?? contractStart ?? date;
        return start.Date <= date ? start.Date : date;
    }

    public void Validate()
    {
        if (From.Date > To.Date)
            throw new ArgumentException("Начало периода не может быть позже окончания.");
        if (To.Date > Date.Date)
            throw new ArgumentException("Окончание периода не может быть позже даты акта.");
    }
}
