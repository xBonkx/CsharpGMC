namespace GmcSmeta.Core.Domain;

public sealed record KsCreationPeriod(DateTime Date, DateTime From, DateTime To)
{
    public void Validate()
    {
        if (From.Date > To.Date)
            throw new ArgumentException("Начало периода не может быть позже окончания.");
        if (To.Date > Date.Date)
            throw new ArgumentException("Окончание периода не может быть позже даты акта.");
    }
}
