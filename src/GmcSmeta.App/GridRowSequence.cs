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

    // A cached ID is not a permission by itself. Verify the actual live slot
    // and reference, and fail closed for absent/ambiguous/stale indices.
    internal static bool ContainsIndexedReference<T, TKey>(IReadOnlyList<T> rows,
        IReadOnlyDictionary<TKey, int>? index, T row, Func<T, TKey> identity)
        where T : class where TKey : notnull =>
        index is not null && index.Count == rows.Count &&
        index.TryGetValue(identity(row), out var slot) &&
        (uint)slot < (uint)rows.Count && ReferenceEquals(rows[slot], row);
}
