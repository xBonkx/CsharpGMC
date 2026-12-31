namespace GmcSmeta.Core.Domain;

/// <summary>Find only unambiguous restore targets. A second occurrence invalidates
/// a key permanently, even if a third occurs later. Never infer a target by index.</summary>
public static class GridRestoreIdentity
{
    // Same aligned canonical keys plus uniqueness prove the ordinary stable
    // projection without two identity maps. A caller's raw-input witness may
    // only skip computing a key when those inputs uniquely determine it.
    public static bool HasStableUniqueOrder<T, TKey>(IReadOnlyList<T> current,
        IReadOnlyList<T> next, Func<T, TKey> identity, IEqualityComparer<TKey>? comparer = null,
        Func<T, T, bool>? sameIdentityInputs = null)
        where T : class where TKey : notnull
    {
        if (current.Count != next.Count) return false;
        var equality = comparer ?? EqualityComparer<TKey>.Default;
        var seen = new HashSet<TKey>(equality);
        for (var i = 0; i < next.Count; i++)
        {
            var a = current[i];
            var b = next[i];
            var key = identity(a);
            if (key is null || !seen.Add(key)) return false;
            if (ReferenceEquals(a, b) || sameIdentityInputs?.Invoke(a, b) == true) continue;
            var other = identity(b);
            if (other is null || !equality.Equals(key, other)) return false;
        }
        return true;
    }

    // A row may be reused only when its key occurs exactly once in BOTH
    // projections. The result is aligned with next; null requires a fresh row.
    public static T?[] MatchUniqueRows<T, TKey>(IReadOnlyList<T> current,
        IReadOnlyList<T> next, Func<T, TKey> identity, IEqualityComparer<TKey>? comparer = null)
        where T : class where TKey : notnull
    {
        // A structural refresh can reuse only keys from the old presentation. Record
        // their first new position in the same map instead of indexing every new key.
        // On a very large shrink the wider old slots cost more than the small new-key
        // map; custom reference comparers may also equate null to a non-null key.
        if ((long)current.Count <= (long)next.Count * 2 &&
            (comparer is null || ReferenceEquals(comparer, EqualityComparer<TKey>.Default) ||
             ReferenceEquals(comparer, StringComparer.Ordinal) || ReferenceEquals(comparer, StringComparer.OrdinalIgnoreCase)))
        {
            var slots = new Dictionary<TKey, (T? Row, int First)>(current.Count, comparer);
            foreach (var row in current)
            {
                var key = identity(row);
                if (!slots.TryAdd(key, (row, -1))) slots[key] = (null, -1);
            }
            var matches = new T?[next.Count];
            int nullCount = 0, firstNull = -1;
            for (var i = 0; i < next.Count; i++)
            {
                var key = identity(next[i]);
                if (key is null)
                {
                    if (nullCount++ == 0) firstNull = i;
                    continue;
                }
                if (!slots.TryGetValue(key, out var slot)) continue;
                if (slot.Row is not null)
                {
                    matches[i] = slot.Row;
                    slots[key] = (null, i);
                }
                else if (slot.First >= 0)
                {
                    matches[slot.First] = null;
                    slots.Remove(key); // third and later occurrences must stay unmatched
                }
            }
            // Preserve legacy invalid-input behavior: a repeated new null is
            // ambiguous, a singleton null is rejected only after all keys were read.
            if (nullCount == 1 && firstNull < next.Count) throw new ArgumentNullException("key");
            return matches;
        }

        var old = new Dictionary<TKey, T?>(current.Count, comparer);
        foreach (var row in current)
        {
            var key = identity(row);
            if (!old.TryAdd(key, row)) old[key] = null;
        }
        var keys = new TKey[next.Count];
        var seen = new HashSet<TKey>(comparer);
        var duplicates = new HashSet<TKey>(comparer);
        for (var i = 0; i < next.Count; i++)
        {
            var key = keys[i] = identity(next[i]);
            if (!seen.Add(key)) duplicates.Add(key);
        }
        var result = new T?[next.Count];
        for (var i = 0; i < result.Length; i++)
            if (!duplicates.Contains(keys[i]) && old.TryGetValue(keys[i], out var prior))
                result[i] = prior;
        return result;
    }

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
