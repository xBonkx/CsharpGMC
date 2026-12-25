namespace GmcSmeta.Core.Domain;

/// <summary>Shared document-search semantics; no mutable state or UI dependencies.</summary>
public static class GridSearchQuery
{
    private const int ShortQueryWords = 8;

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
        if (left.Count <= ShortQueryWords && right.Count <= ShortQueryWords)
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
                return EquivalentUnorderedQueries(left, right);
            if (a.IsEmpty) return true;
        }
    }

    private static bool EquivalentUnorderedQueries(string? left, string? right)
    {
        // Typing often changes a term, and repeated or reordered words still
        // compare as a set. Index short queries on the stack; keep the existing
        // HashSet fallback for long input to bound the number of comparisons.
        Span<Range> leftWords = stackalloc Range[ShortQueryWords];
        Span<Range> rightWords = stackalloc Range[ShortQueryWords];
        if (!TryIndexShortWords(left.AsSpan(), leftWords, out var leftCount) ||
            !TryIndexShortWords(right.AsSpan(), rightWords, out var rightCount))
            return EquivalentWords(Words(left), Words(right));

        return AllTermsIn(left.AsSpan(), leftWords[..leftCount], right.AsSpan(), rightWords[..rightCount]) &&
            AllTermsIn(right.AsSpan(), rightWords[..rightCount], left.AsSpan(), leftWords[..leftCount]);
    }

    private static bool TryIndexShortWords(ReadOnlySpan<char> query, Span<Range> words, out int count)
    {
        count = 0;
        var tail = query;
        while (true)
        {
            var word = TakeWord(ref tail);
            if (word.IsEmpty) return true;
            if (count == words.Length) return false;
            var end = query.Length - tail.Length;
            words[count++] = (end - word.Length)..end;
        }
    }

    private static bool AllTermsIn(ReadOnlySpan<char> left, ReadOnlySpan<Range> leftWords,
        ReadOnlySpan<char> right, ReadOnlySpan<Range> rightWords)
    {
        foreach (var range in leftWords)
        {
            var word = left[range];
            var j = 0;
            while (j < rightWords.Length && !word.Equals(right[rightWords[j]], StringComparison.OrdinalIgnoreCase)) j++;
            if (j == rightWords.Length) return false;
        }
        return true;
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

    // Match all words in a single node; a matched node reveals its subtree.
    // Apply optional leaf/header eligibility before retaining ancestor context.
    // Preorder (KP) and explicit parent IDs (KS, even out of order) use the
    // same linear walk. A visible ancestor is context, not a subtree match.
    internal static bool[] MatchHierarchy<T>(IReadOnlyList<T> rows, IReadOnlyList<string> words,
        ReadOnlySpan<int> parents, Func<T,string> text, Func<T,bool>? eligible=null,
        CancellationToken token=default)
    {
        if(parents.Length!=rows.Count) throw new ArgumentException("Incomplete search hierarchy.",nameof(parents));
        token.ThrowIfCancellationRequested();
        var visible=new bool[rows.Count];
        var branch=words.Count==0 ? null : new byte[rows.Count]; // 0 unknown, 1 miss, 2 match, 3 visiting
        var path=new List<int>();
        for(var i=0;i<rows.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            if(branch is not null && branch[i]==0)
            {
                var node=i;
                while(node>=0 && branch[node]==0)
                {
                    token.ThrowIfCancellationRequested();
                    branch[node]=3; path.Add(node); node=parents[node];
                }
                var inherited=node>=0 && branch[node]==2;
                // Bound malformed cyclic parent links as in the section view.
                // All members of a cycle share any direct match in that cycle.
                if(node>=0 && branch[node]==3)
                    for(var j=path.Count-1;j>=0;j--)
                    {
                        token.ThrowIfCancellationRequested();
                        inherited=inherited || MatchesAll(words,text(rows[path[j]]));
                        if(path[j]==node) break;
                    }
                for(var j=path.Count-1;j>=0;j--)
                {
                    token.ThrowIfCancellationRequested();
                    var index=path[j];
                    inherited=inherited || MatchesAll(words,text(rows[index]));
                    branch[index]=inherited?(byte)2:(byte)1;
                }
                path.Clear();
            }
            if(branch is not null && branch[i]!=2 || eligible is not null && !eligible(rows[i])) continue;
            for(var parent=i;parent>=0 && !visible[parent];parent=parents[parent])
                visible[parent]=true;
        }
        return visible;
    }
}
