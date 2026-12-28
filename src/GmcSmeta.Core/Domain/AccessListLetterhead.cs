namespace GmcSmeta.Core.Domain;

/// <summary>Original access-list letterhead, shared by preparation and XLSX publication.</summary>
internal sealed record AccessListLetterhead(string Requisites, string Signer)
{
    public const string GmcRequisites =
        "ИНН 2537101261 КПП 253601001 Юр.адрес: 690911, Приморский край, г. Владивосток, " +
        "ул. Адмирала Горшкова, д. 85, кв. 28 Р/С: 40702810450000009433 Банк: АО «Дальневосточный банк»\n" +
        "К/С: 30101810900000000705 БИК  040507705";

    internal static AccessListLetterhead ForCompany(AccessCompany? company)
    {
        if (company is null) return new("", "");
        var requisites = company.Name.Contains("ГМЦ", StringComparison.OrdinalIgnoreCase)
            ? GmcRequisites
            : string.Join(" ", new[] { company.InnKpp,
                string.IsNullOrWhiteSpace(company.Address) ? "" : "Юр.адрес: " + company.Address }
                .Where(x => !string.IsNullOrWhiteSpace(x)));
        var signer = (string.IsNullOrWhiteSpace(company.SignerPost) ? "Генеральный директор" : company.SignerPost) +
            " " + company.Name + " " + company.SignerName;
        return new(requisites, signer);
    }
}
