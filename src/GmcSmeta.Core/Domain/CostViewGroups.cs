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
        where TKey : notnull
    {
        var byKey = new Dictionary<TKey, List<T>>();
        var groups = new List<(TKey, List<T>)>();
        foreach (var position in positions)
        {
            token.ThrowIfCancellationRequested();
            var key = keySelector(position);
            if (!byKey.TryGetValue(key, out var members))
            {
                members = new List<T>();
                byKey.Add(key, members);
                groups.Add((key, members));
            }
            members.Add(position);
        }
        return groups;
    }
}
