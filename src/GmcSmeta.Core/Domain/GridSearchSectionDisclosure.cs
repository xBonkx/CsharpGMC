namespace GmcSmeta.Core.Domain;

/// <summary>Search reveals section headings, not nested position groups.
/// Explicit folds belong to the current query; normal folds are not rewritten.</summary>
public static class GridSearchDisclosure
{
    public static bool IsSearching(string? query) => !string.IsNullOrWhiteSpace(query);

    public static bool SectionCollapsed(bool searching, bool normalCollapsed, bool searchCollapsed) =>
        searching ? searchCollapsed : normalCollapsed;
}

/// <summary>Dispatcher-owned state. Capture sets/flags before sending work off the UI thread.</summary>
public sealed class GridSearchSectionDisclosure<TKey> where TKey : notnull
{
    private readonly HashSet<TKey> _collapsed = new();
    private string _query = "";

    public bool IsSearching => GridSearchDisclosure.IsSearching(_query);
    public IReadOnlySet<TKey> SearchCollapsed => _collapsed;

    public void UpdateQuery(string? query)
    {
        var next = GridSearchDisclosure.IsSearching(query) ? query! : "";
        if (string.Equals(_query, next, StringComparison.Ordinal)) return;
        // A spelling-only edit leaves the same matches and the same manual folds.
        if (_collapsed.Count != 0 && !GridSearchQuery.EquivalentQueries(_query, next))
            _collapsed.Clear();
        _query = next;
    }

    public bool IsCollapsed(TKey key, bool normalCollapsed) =>
        GridSearchDisclosure.SectionCollapsed(IsSearching, normalCollapsed, _collapsed.Contains(key));

    public HashSet<TKey> CaptureCollapsed(HashSet<TKey> normal) =>
        new(IsSearching ? _collapsed : normal, normal.Comparer);

    public bool TryToggleSearch(TKey key)
    {
        if (!IsSearching) return false;
        if (!_collapsed.Add(key)) _collapsed.Remove(key);
        return true;
    }

    public void Toggle(TKey key, HashSet<TKey> normal)
    {
        if (TryToggleSearch(key)) return;
        if (!normal.Add(key)) normal.Remove(key);
    }

    public void ExpandSearchSections() => _collapsed.Clear();
}
