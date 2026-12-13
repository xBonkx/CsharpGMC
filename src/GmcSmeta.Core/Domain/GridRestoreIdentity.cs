namespace GmcSmeta.Core.Domain;

/// <summary>Find only unambiguous restore targets. A second occurrence invalidates
/// a key permanently, even if a third occurs later. Never infer a target by index.</summary>
public static class GridRestoreIdentity
{
    public static Dictionary<TKey, T> FindUnique<T, TKey>(IEnumerable<T> rows,
        HashSet<TKey> wanted, Func<T, TKey> identity) where TKey : notnull
    {
        var matches = new Dictionary<TKey, T>(wanted.Comparer);
        if (wanted.Count == 0) return matches;
        // Do not mutate the caller's set. Keep only the keys still eligible.
        var remaining = new HashSet<TKey>(wanted, wanted.Comparer);
        foreach (var row in rows)
        {
            var key = identity(row);
            if (key is null || !remaining.Contains(key)) continue;
            if (!matches.TryAdd(key, row))
            {
                matches.Remove(key);
                remaining.Remove(key);
                if (remaining.Count == 0) break;
            }
        }
        return matches;
    }
}
