namespace GmcSmeta.Core.Domain;

/// <summary>Shared document-search semantics; no mutable state or UI dependencies.</summary>
public static class GridSearchQuery
{
    public static string[] Words(string? query) =>
        (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    // All-word matching is a conjunction: order and repeated words cannot
    // affect results. Short queries avoid a temporary set even when the words
    // change; the bounded quadratic comparison falls back to a set for long queries.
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
        if (left.Count <= 8 && right.Count <= 8)
            return AllTermsIn(left, right) && AllTermsIn(right, left);
        return new HashSet<string>(left, StringComparer.OrdinalIgnoreCase).SetEquals(right);
    }

    private static bool AllTermsIn(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        for (var i = 0; i < left.Count; i++)
        {
            var j = 0;
            while (j < right.Count && !string.Equals(left[i], right[j], StringComparison.OrdinalIgnoreCase)) j++;
            if (j == right.Count) return false;
        }
        return true;
    }

    public static bool EquivalentQueries(string? left, string? right)
    {
        if (string.Equals(left, right, StringComparison.Ordinal)) return true;

        // A casing or spacing edit need not allocate two word lists merely
        // to retain the current visible-row cache and disclosure state.
        var leftTail = left.AsSpan();
        var rightTail = right.AsSpan();
        while (true)
        {
            var a = TakeWord(ref leftTail);
            var b = TakeWord(ref rightTail);
            if (!a.Equals(b, StringComparison.OrdinalIgnoreCase))
                return EquivalentWords(Words(left), Words(right));
            if (a.IsEmpty) return true;
        }
    }

    private static ReadOnlySpan<char> TakeWord(ref ReadOnlySpan<char> tail)
    {
        tail = tail.TrimStart();
        var length = 0;
        while (length < tail.Length && !char.IsWhiteSpace(tail[length])) length++;
        var word = tail[..length];
        tail = tail[length..];
        return word;
    }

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
