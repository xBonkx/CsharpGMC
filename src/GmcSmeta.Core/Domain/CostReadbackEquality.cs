namespace GmcSmeta.Core.Domain;

/// <summary>Exact immutable collection comparison after an authoritative
/// readback. Order is part of row identity, but not dictionary enumeration.</summary>
internal static class CostReadbackEquality
{
    internal static bool Ordered<T>(IReadOnlyList<T> before, IReadOnlyList<T> after, CancellationToken token,
        Func<T,T,bool>? sameNative = null)
    {
        token.ThrowIfCancellationRequested();
        if (before.Count != after.Count) return false;
        if (ReferenceEquals(before, after)) return true;
        var comparer = EqualityComparer<T>.Default;
        for (var i = 0; i < before.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!comparer.Equals(before[i], after[i]) ||
                sameNative is not null && !sameNative(before[i], after[i])) return false;
        }
        return true;
    }

    internal static bool Mapping<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> before,
        IReadOnlyDictionary<TKey, TValue> after, CancellationToken token) where TKey : notnull
    {
        token.ThrowIfCancellationRequested();
        if (before.Count != after.Count) return false;
        if (ReferenceEquals(before, after)) return true;
        var comparer = EqualityComparer<TValue>.Default;
        foreach (var (key, value) in before)
        {
            token.ThrowIfCancellationRequested();
            if (!after.TryGetValue(key, out var current) || !comparer.Equals(value, current)) return false;
        }
        return true;
    }
}
