namespace GmcSmeta.App;

/// <summary>Exact sequence identity, not display equality or stable IDs.</summary>
internal static class GridRowSequence
{
    internal static bool SameReferences<T>(IList<T> current, IReadOnlyList<T> next) where T : class
    {
        if (current.Count != next.Count) return false;
        for (var i = 0; i < next.Count; i++)
            if (!ReferenceEquals(current[i], next[i])) return false;
        return true;
    }

    // An ambiguous identity invalidates the entire index; sparse publication
    // must fall back to its normal full projection, not choose a duplicate.
    internal static Dictionary<TKey, int>? UniqueIndices<T, TKey>(IReadOnlyList<T> rows,
        Func<T, TKey> identity) where TKey : notnull
    {
        var index = new Dictionary<TKey, int>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
            if (!index.TryAdd(identity(rows[i]), i)) return null;
        return index;
    }

    // Track only requested references, not a second hash set of every row
    // in the projection. Stop as soon as every requested row was found.
    internal static HashSet<object>? MissingReferences(IEnumerable<object> current,
        IReadOnlyCollection<object> wanted)
    {
        if (wanted.Count == 0) return null;
        return RemovePresentReferences(current, new HashSet<object>(wanted, ReferenceEqualityComparer.Instance));
    }

    // Only a caller that owns a disposable reference-equality set may give
    // it here. It contains precisely the unresolved instances on return.
    internal static HashSet<object>? RemovePresentReferences(IEnumerable<object> current, HashSet<object> missing)
    {
        if (missing.Count == 0) return null;
        foreach (var row in current)
            if (missing.Remove(row) && missing.Count == 0) return null;
        return missing;
    }

    // A cached ID is not a permission by itself. Verify the actual live slot
    // and reference, and fail closed for absent/ambiguous/stale indices.
    internal static bool ContainsIndexedReference<T, TKey>(IReadOnlyList<T> rows,
        IReadOnlyDictionary<TKey, int>? index, T row, Func<T, TKey> identity)
        where T : class where TKey : notnull =>
        index is not null && index.Count == rows.Count &&
        index.TryGetValue(identity(row), out var slot) &&
        (uint)slot < (uint)rows.Count && ReferenceEquals(rows[slot], row);
}
