namespace GmcSmeta.Core.Domain;

/// <summary>Local group disclosure keyed by the adapter's stable identity.
/// Container recycling and programmatic restoration never become user folds.</summary>
public sealed class GridGroupExpansion<TKey> where TKey : notnull
{
    private readonly HashSet<TKey> _collapsed;
    private int _restoreDepth;

    public GridGroupExpansion(IEqualityComparer<TKey>? comparer = null) =>
        _collapsed = new HashSet<TKey>(comparer);

    public bool IsExpanded(TKey key) => !_collapsed.Contains(key);

    public void Record(TKey key, bool expanded)
    {
        if (_restoreDepth != 0) return;
        if (expanded) _collapsed.Remove(key);
        else _collapsed.Add(key);
    }

    public void Restore(TKey key, Action<bool> apply)
    {
        ++_restoreDepth;
        try { apply(IsExpanded(key)); }
        finally { --_restoreDepth; }
    }
}
