namespace GmcSmeta.Core.Domain;

/// <summary>Display-only projection. Does not determine legal identity, KS scope or persistence.</summary>
public static class AgreementPresentation
{
    /// <summary>Как Contract.title в Python: «КП № 12 от 01.02.2026 — название».</summary>
    internal static string FormatDocumentTitle(string kindTitle, string number, string date, string name)
    {
        var t = kindTitle;
        if (number.Length > 0) t += $" № {number}";
        if (date.Length > 0) t += $" от {date}";
        if (name.Length > 0) t += $" — {name}";
        return t;
    }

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
        if (documents.Any(d => d.LegalIdentity is not null))
            return ResolveExplicit(documents, mains);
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

    private static Requisites? ResolveExplicit(DocRow[] documents, DocRow[] mains)
    {
        var first = mains[0];
        if (first.LegalIdentity is not { ActiveCard: true, AgreementId: > 0, CompanyId: > 0 } legal ||
            string.IsNullOrWhiteSpace(legal.Number) || !TryDate(legal.Date, out var date))
            return null;
        if (documents.Any(d => d.ObjectId != first.ObjectId ||
            d.LegalIdentity is not { ActiveCard: true } link || link.AgreementId != legal.AgreementId ||
            link.CompanyId != legal.CompanyId || link.Number != legal.Number ||
            !TryDate(link.Date, out var other) || other != date))
            return null;
        var byId = mains.ToDictionary(d => d.Id);
        if (documents.Any(d => d.Kind == "dop" &&
            (d.BaseContractId is not int id || !byId.TryGetValue(id, out var parent) || !IsSupplementOf(d, parent))))
            return null;
        return new Requisites(legal.Number.Trim(),
            date.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture), legal.CompanyId!.Value);
    }

    // Reject cross-object and mixed/damaged legal links rather than displaying a fictitious hierarchy.
    private static bool SameLegalContext(DocRow child, DocRow parent)
    {
        if (child.ObjectId != parent.ObjectId || child.Id == parent.Id) return false;
        if (child.LegalIdentity is null && parent.LegalIdentity is null) return true;
        if (child.LegalIdentity is not { } a || parent.LegalIdentity is not { } b) return false;
        return a.AgreementId == b.AgreementId &&
            (a.AgreementId is null || (a.ActiveCard && b.ActiveCard));
    }

    public static bool IsSupplementOf(DocRow child, DocRow parent) =>
        child.Kind == "dop" && parent.Kind == "main" && child.BaseContractId == parent.Id &&
        parent.StageOf is null && SameLegalContext(child, parent) &&
        (child.LegalIdentity is null || child.LegalIdentity is { ActiveCard: true, AgreementId: > 0 });

    public static bool IsStageOf(DocRow child, DocRow parent) =>
        child.StageOf == parent.Id && parent.StageOf is null && SameLegalContext(child, parent);

    // Навигационная вложенность: этап может быть подэтапом (родитель не обязан быть корневым КП).
    // Эталон python: items[c.stage_of] if c.stage_of in items else oi — вкладываем в любого
    // уже пройденного родителя; guard юркарты из AGR-03.01 сохранён.
    public static bool NestsUnder(DocRow child, DocRow parent) =>
        child.StageOf == parent.Id && SameLegalContext(child, parent);

    public static string LegalContextSuffix(DocRow doc)
    {
        if (doc.LegalIdentity is not { } legal) return "";
        if (legal.AgreementId is null)
            return doc.Kind is "main" or "dop" ? " · договор не привязан" : "";
        if (!legal.ActiveCard) return " · недействующая связь договора";
        return " · договор" + (string.IsNullOrWhiteSpace(legal.Number) ? "" : " № " + legal.Number.Trim());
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
        if (documents.All(x => x.Document.LegalIdentity is null) &&
            documents.Any(x => string.IsNullOrWhiteSpace(x.Company))) return null;
        return Resolve(documents.Select(x => x.Document))?.Heading;
    }

    public static string AnnexTitle(int id, string name) =>
        string.IsNullOrWhiteSpace(name) ? "Приложение без названия" : name.Trim();

    public static string AnnexTitle(DocRow doc) =>
        doc.LegalIdentity is { AnnexNumber.Length: > 0 } legal
            ? "Приложение № " + legal.AnnexNumber.Trim() +
                (string.IsNullOrWhiteSpace(doc.Name) ? "" : " — " + doc.Name.Trim())
            : AnnexTitle(doc.Id, doc.Name);

    public static string FullAnnexTitle(DocRow doc)
    {
        var title = AnnexTitle(doc);
        if (doc.LegalIdentity is not null) return title + LegalContextSuffix(doc);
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
    public static string NavigationName(DocRow doc, bool shortTitle = false)
    {
        if (doc.Kind == "main")
            return AnnexTitle(doc) + (shortTitle ? "" : doc.LegalIdentity is not null
                ? LegalContextSuffix(doc) : string.IsNullOrWhiteSpace(doc.Number) ? "" : " · договор № " + doc.Number.Trim());
        return doc.NavigationName + LegalContextSuffix(doc);
    }
}
