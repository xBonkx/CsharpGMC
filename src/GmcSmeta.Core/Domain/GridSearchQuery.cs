namespace GmcSmeta.Core.Domain;

/// <summary>Shared document-search semantics; no mutable state or UI dependencies.</summary>
public static class GridSearchQuery
{
    public static string[] Words(string? query) =>
        (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    // All-word matching is a conjunction: order and repeated words cannot
    // affect results. Fast path keeps normal typing/cache checks allocation-free
    // once the query has been tokenized; only reordered terms need a set.
    public static bool EquivalentWords(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.Count == right.Count)
        {
            var i = 0;
            while (i < left.Count && string.Equals(left[i], right[i], StringComparison.OrdinalIgnoreCase)) i++;
            if (i == left.Count) return true;
        }
        if (left.Count == 0 || right.Count == 0) return false;
        return new HashSet<string>(left, StringComparer.OrdinalIgnoreCase).SetEquals(right);
    }

    public static bool EquivalentQueries(string? left, string? right) =>
        string.Equals(left, right, StringComparison.Ordinal) || EquivalentWords(Words(left), Words(right));

    public static bool MatchesAll(IReadOnlyList<string> words, string name, string? system = null,
        string? supplier = null, string? orderRef = null, string? invoiceRef = null,
        string? replacement = null)
    {
        // Prepared queries are normally arrays. Indexing the read-only list
        // avoids allocating/boxing an interface enumerator for every row.
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (!name.Contains(word, StringComparison.OrdinalIgnoreCase) &&
                !(system?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false) &&
                !(supplier?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false) &&
                !(orderRef?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false) &&
                !(invoiceRef?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false) &&
                !(replacement?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false))
                return false;
        }
        return true;
    }
}
