using Row = GmcSmeta.App.EstimateView.MaterialsRow;

namespace GmcSmeta.App;

/// <summary>Preordered hierarchy of the authoritative material view.
/// Filtering and disclosure never mutate financial rows or their order.</summary>
internal sealed class MaterialsVisibleRows
{
    private readonly Entry[] _entries;
    // Only rows that are parents of another entry can affect visibility by
    // disclosure. Leaf expansion is not consulted by Filter.
    private readonly int[] _parentIndices;
    // MaterialsRow presentation is updated in place via reflection, including
    // init-only properties. Keep every search predicate in an immutable entry
    // so a cancelled worker cannot observe a partly updated WPF row.
    private readonly record struct Entry(Row Row, string RawName, string RawSystemLabel,
        string Name, string SystemLabel, int Parent, long SystemId,
        bool IsSystemHeader, bool IsGroup, bool NoCost, bool NoPrice);
    private sealed record FilterCache(string Query, bool Missing, bool NoPrice, long? System,
        bool[] Expansion, List<Row> Rows);
    private FilterCache? _lastUiFilter;

    internal MaterialsVisibleRows(IEnumerable<Row> rows)
    {
        var entries = new List<Entry>();
        var indexes = new Dictionary<Row, int>();
        var parents = new HashSet<int>();
        foreach (var row in rows)
        {
            row.HasChildren = false;
            var parent = -1;
            if (row.Parent is { } p)
            {
                if (!indexes.TryGetValue(p, out parent))
                    throw new InvalidOperationException("Родитель строки материалов отсутствует.");
                p.HasChildren = true;
                parents.Add(parent);
            }
            indexes.Add(row, entries.Count);
            entries.Add(new Entry(row, row.Name, row.SystemLabel,
                row.Name.ToLowerInvariant(), row.SystemLabel.ToLowerInvariant(), parent,
                row.SystemId, row.IsSystemHeader, row.IsGroup, row.NoCostFlag, row.NoPriceFlag));
        }
        _entries = entries.ToArray();
        _parentIndices = parents.ToArray();
    }

    private MaterialsVisibleRows(Entry[] entries, int[] parentIndices, FilterCache? cache)
    {
        _entries = entries;
        _parentIndices = parentIndices;
        _lastUiFilter = cache;
    }

    // Only structure changes need a new hierarchy. For stable row identities,
    // copy-on-write the immutable predicates and keep the old worker snapshot.
    internal MaterialsVisibleRows ReuseOrBuild(IReadOnlyList<Row> rows)
    {
        if (rows.Count != _entries.Length) return new(rows);
        Entry[]? updated = null;
        var cache = _lastUiFilter;
        for (var i = 0; i < rows.Count; i++)
        {
            var e = _entries[i];
            var r = rows[i];
            if (!ReferenceEquals(e.Row, r) ||
                !ReferenceEquals(r.Parent, e.Parent < 0 ? null : _entries[e.Parent].Row) ||
                r.SystemId != e.SystemId || r.IsSystemHeader != e.IsSystemHeader ||
                r.IsGroup != e.IsGroup)
                return new(rows);
            if (r.Name == e.RawName && r.SystemLabel == e.RawSystemLabel &&
                r.NoCostFlag == e.NoCost && r.NoPriceFlag == e.NoPrice) continue;
            var next = e with
            {
                RawName = r.Name,
                RawSystemLabel = r.SystemLabel,
                Name = r.Name == e.RawName ? e.Name : r.Name.ToLowerInvariant(),
                SystemLabel = r.SystemLabel == e.RawSystemLabel ? e.SystemLabel : r.SystemLabel.ToLowerInvariant(),
                NoCost = r.NoCostFlag,
                NoPrice = r.NoPriceFlag,
            };
            updated ??= (Entry[])_entries.Clone();
            updated[i] = next;
            // Keep a cached visible list only if the changed predicate cannot
            // affect the active filter. Expansion is still checked separately.
            if (cache is not null &&
                ((cache.Missing && next.NoCost != e.NoCost) ||
                 (cache.NoPrice && next.NoPrice != e.NoPrice) ||
                 (!string.IsNullOrWhiteSpace(cache.Query) &&
                    (next.Name != e.Name || next.SystemLabel != e.SystemLabel))))
                cache = null;
        }
        return updated is null ? this : new(updated, _parentIndices, cache);
    }

    // Dispatcher-only memo. Background searches and exports use Filter and
    // never mutate this cache. Disclosure is part of the key.
    internal List<Row> FilterCurrent(string? query, bool missing, bool noPrice, long? system)
    {
        query ??= "";
        if (_lastUiFilter is { } cached && cached.Query == query &&
            cached.Missing == missing && cached.NoPrice == noPrice && cached.System == system &&
            MatchesExpansion(cached.Expansion))
            return cached.Rows;
        var expansion = CaptureExpansion();
        var rows = Filter(query, missing, noPrice, system, expanded: expansion);
        _lastUiFilter = new(query, missing, noPrice, system, expansion, rows);
        return rows;
    }

    private bool MatchesExpansion(bool[] expansion)
    {
        if (expansion.Length != _entries.Length) return false;
        foreach (var i in _parentIndices)
            if (_entries[i].Row.IsExpanded != expansion[i]) return false;
        return true;
    }

    internal void SetNestedExpanded(bool expand)
    {
        foreach (var e in _entries)
            if (e.Row.HasChildren)
                e.Row.IsExpanded = expand || (e.Parent < 0 && e.Row.IsSystemHeader);
    }

    // Capture disclosure on the Dispatcher. All other filter inputs are
    // frozen in the entries, independent of in-place presentation updates.
    internal bool[] CaptureExpansion() => _entries.Select(e => e.Row.IsExpanded).ToArray();

    internal List<Row> Filter(string? query, bool onlyMissing, bool onlyNoPrice, long? allowedId,
        bool export = false, bool[]? expanded = null, System.Threading.CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (expanded is not null && expanded.Length != _entries.Length)
            throw new ArgumentException("Disclosure snapshot does not match the row index.", nameof(expanded));
        var words = (query ?? "").Split(' ',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => w.ToLowerInvariant()).ToArray();

        bool Matches(string text)
        {
            foreach (var word in words)
                if (!text.Contains(word, StringComparison.Ordinal)) return false;
            return true;
        }

        bool PositionOk(Entry e) =>
            (!onlyMissing || e.NoCost) && (!onlyNoPrice || e.NoPrice) &&
            (allowedId is null || e.SystemId == allowedId) &&
            (Matches(e.Name) || Matches(e.SystemLabel));

        var eligible = new bool[_entries.Length];
        // Propagate qualifying descendants before applying disclosure. A collapsed
        // merged group remains discoverable by its members, not just its first system.
        for (int i = _entries.Length - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            var e = _entries[i];
            if (e.IsSystemHeader)
                eligible[i] &= e.IsGroup || allowedId is null || allowedId == e.SystemId;
            else if (e.IsGroup)
                eligible[i] |= !onlyMissing && !onlyNoPrice && allowedId is null && Matches(e.Name);
            else
                eligible[i] |= PositionOk(e);
            if (eligible[i] && e.Parent >= 0)
                eligible[e.Parent] = true;
        }

        var visible = new bool[_entries.Length];
        var result = new List<Row>(_entries.Length);
        for (int i = 0; i < _entries.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var e = _entries[i];
            if (!eligible[i]) continue;
            if (e.Parent >= 0)
            {
                if (!visible[e.Parent]) continue;
                var parent = _entries[e.Parent];
                // The old material report contains the aggregate once, not its
                // newly inspectable members. The normal view respects disclosure.
                if (export ? parent.IsGroup && !parent.IsSystemHeader : !(expanded is null ? parent.Row.IsExpanded : expanded[e.Parent]))
                    continue;
            }
            visible[i] = true;
            result.Add(e.Row);
        }
        return result;
    }

    internal static bool SameReferences(IList<Row> current, IReadOnlyList<Row> next)
    {
        if (current.Count != next.Count) return false;
        for (int i = 0; i < next.Count; i++)
            if (!ReferenceEquals(current[i], next[i])) return false;
        return true;
    }
}
