namespace GmcSmeta.Core.Domain;

/// <summary>Group the matched rows themselves. Tabs supply their own projection, financial totals and captions.</summary>
internal static class CostViewGroups
{
    internal static IEnumerable<(string Key, List<T> Members)> BySupplier<T>(
        IEnumerable<T> rows, Func<T, string> supplier, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var groups = InFirstSeenOrder(rows, supplier, token);
        // Membership stays ordinal. Equal lowercase sort keys retain first encounter; unspecified is last.
        return groups.Count < 2 ? groups : groups.OrderBy(g => g.Key.Length == 0)
            .ThenBy(g => g.Key.ToLowerInvariant(), StringComparer.Ordinal);
    }

    internal static List<(TKey Key, List<T> Members)> InFirstSeenOrder<T, TKey>(
        IEnumerable<T> positions, Func<T, TKey> keySelector, CancellationToken token = default)
        where TKey : notnull => FoldInFirstSeenOrder(positions, keySelector,
            static (key, row) => (Key: key, Members: new List<T> { row }),
            static (group, row) => group.Members.Add(row), token);

    // Keep only the state the caller uses: raw members for Materials, a running record for Summary.
    internal static List<TGroup> FoldInFirstSeenOrder<T, TKey, TGroup>(IEnumerable<T> rows, Func<T, TKey> keyOf,
        Func<TKey, T, TGroup> first, Action<TGroup, T> append, CancellationToken token) where TKey : notnull
    {
        var indices = new Dictionary<TKey, int>();
        var groups = new List<TGroup>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var key = keyOf(row);
            ref var index = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(indices, key, out var exists);
            if (exists) append(groups[index], row);
            else
            {
                index = groups.Count;
                groups.Add(first(key, row));
            }
        }
        return groups;
    }
}
