namespace GmcSmeta.Core.Domain;

/// <summary>Display-only projection. Does not determine legal identity, KS scope or persistence.</summary>
public static class AgreementPresentation
{
    public sealed record Requisites(string Number, string Date, long CompanyId)
    {
        public string Heading => $"Договор № {Number} от {Date}";
    }

    // Only propose defaults from a consistent metadata group; never infer a legal ID.
    public static Requisites? Resolve(IEnumerable<DocRow> source)
    {
        var documents = source.Where(d => d.Kind is "main" or "dop").ToArray();
        var mains = documents.Where(d => d.Kind == "main").ToArray();
        if (mains.Length == 0) return null;
        var first = mains[0];
        var number = first.Number.Trim();
        if (number.Length == 0 || first.CompanyId is not long company || company <= 0 ||
            !TryDate(first.Date, out var date)) return null;
        if (mains.Any(d => d.ObjectId != first.ObjectId || d.Number.Trim() != number ||
            d.CompanyId != company || !TryDate(d.Date, out var other) || other != date)) return null;
        var ids = mains.Select(d => d.Id).ToHashSet();
        if (documents.Any(d => d.ObjectId != first.ObjectId || d.CompanyId != company ||
            (d.Kind == "dop" && (d.BaseContractId is not int id || !ids.Contains(id)))))
            return null;
        return new Requisites(number, date.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture), company);
    }

    internal static bool TryDate(string value, out DateTime date)
    {
        var valid = DateTime.TryParseExact(value.Trim(), new[] { "d.M.yyyy", "dd.MM.yyyy", "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss" },
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date);
        date = date.Date;
        return valid;
    }

    public static string? Heading(IEnumerable<(DocRow Document, string Company)> source)
    {
        var documents = source.Where(x => x.Document.Kind is "main" or "dop").ToArray();
        if (documents.Any(x => string.IsNullOrWhiteSpace(x.Company))) return null;
        return Resolve(documents.Select(x => x.Document))?.Heading;
    }

    public static string AnnexTitle(int id, string name) =>
        string.IsNullOrWhiteSpace(name) ? $"Приложение (ID {id})" : name.Trim();

    public static string AnnexTitle(DocRow doc) => AnnexTitle(doc.Id, doc.Name);

    public static string FullAnnexTitle(DocRow doc)
    {
        var title = AnnexTitle(doc);
        var number = doc.Number.Trim();
        var date = doc.Date.Trim();
        if (number.Length > 0) title += " · договор № " + number;
        if (date.Length > 0) title += number.Length > 0 ? " от " + date : " · дата договора " + date;
        return title;
    }

    // Display the actual linked document, without parsing a legal contract title
    // into a fictitious annex name. Preserve the legacy caption for other kinds.
    public static string LinkedDocumentTitle(DocRow? document) => document is null ? "" :
        document.Kind == "main" ? AnnexTitle(document) : document.Title.Split(" — ", 2)[^1];

    // Existing NavigationName and NavigationTip are deliberately not changed.
    public static string NavigationName(DocRow doc, bool shortTitle = false) => doc.Kind == "main"
        ? AnnexTitle(doc) + (shortTitle || string.IsNullOrWhiteSpace(doc.Number) ? "" : " · договор № " + doc.Number.Trim())
        : doc.NavigationName;
}
