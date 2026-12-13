namespace GmcSmeta.Core.Domain;

/// <summary>Shared document-search semantics; no mutable state or UI dependencies.</summary>
public static class GridSearchQuery
{
    public static string[] Words(string? query) =>
        (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    public static bool MatchesAll(string[] words, string name, string? system = null, string? supplier = null)
    {
        foreach (var word in words)
            if (!name.Contains(word, StringComparison.OrdinalIgnoreCase) &&
                !(system?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false) &&
                !(supplier?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false))
                return false;
        return true;
    }
}
