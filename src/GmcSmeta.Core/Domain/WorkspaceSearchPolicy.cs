namespace GmcSmeta.Core.Domain;

/// <summary>Pure search term normalization and display captions. No connection,
/// query execution, document identity inference or navigation side effects.</summary>
public static class WorkspaceSearchPolicy
{
    public static string LikePattern(string word) => "%" +
        (word ?? "").Replace("~", "~~", StringComparison.Ordinal)
            .Replace("%", "~%", StringComparison.Ordinal)
            .Replace("_", "~_", StringComparison.Ordinal)
            .Replace("[", "~[", StringComparison.Ordinal) + "%";

    public static string[] Words(string? query) =>
        GridSearchQuery.Words(query?.Replace(',', '.')).Take(6)
            .Select(w => w.Length <= 80 ? w : w[..80]).ToArray();

    public static string AgreementSearchTitle(long id, string number, string date, string subject) =>
        (string.IsNullOrWhiteSpace(number) ? "Договор без номера" : "Договор № " + number) +
        (string.IsNullOrWhiteSpace(date) ? "" : " от " + date) +
        (string.IsNullOrWhiteSpace(subject) ? "" : " — " + subject);

    public static string AgreementFilterTitle(long id, string number, string date) =>
        AgreementSearchTitle(id, number, AgreementPresentation.TryDate(date, out var day)
            ? day.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture) : date, "");

    // A selector must distinguish independent legal cards that happen to
    // have the same number/date. Keep ordinary captions and printed titles unchanged.
    public static string AgreementSelectionTitle(long id, string number, string date) =>
        AgreementSearchTitle(id, number, date, "") + (id > 0 ? $" · ID {id}" : "");

    public static string DocumentTitle(string kind, bool legalEnabled, string annex,
        string number, string date, string name)
    {
        var caption = kind switch { "main" => legalEnabled ? "Приложение" : "Договор", "dop" => "ДС", _ => "КП" };
        return caption + (kind == "main" && legalEnabled
            ? (annex.Length > 0 ? " № " + annex : "") + (number.Length > 0 ? " · прежний № " + number : "")
            : (number.Length > 0 ? " № " + number : "")) +
            (date.Length > 0 ? " от " + date : "") +
            (name.Length > 0 ? " — " + name : "");
    }
}
