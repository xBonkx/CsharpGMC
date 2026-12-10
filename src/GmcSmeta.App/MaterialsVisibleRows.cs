using Row = GmcSmeta.App.EstimateView.MaterialsRow;

namespace GmcSmeta.App;

/// <summary>Preordered hierarchy of the authoritative material view.
/// Filtering and disclosure never mutate financial rows or their order.</summary>
internal sealed class MaterialsVisibleRows
{
    private readonly Entry[] _entries;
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
        foreach (var row in rows)
        {
            row.HasChildren = false;
            var parent = -1;
            if (row.Parent is { } p)
            {
                if (!indexes.TryGetValue(p, out parent))
                    throw new InvalidOperationException("Родитель строки материалов отсутствует.");
                p.HasChildren = true;
            }
            indexes.Add(row, entries.Count);
            entries.Add(new Entry(row, row.Name, row.SystemLabel,
                row.Name.ToLowerInvariant(), row.SystemLabel.ToLowerInvariant(), parent,
                row.SystemId, row.IsSystemHeader, row.IsGroup, row.NoCostFlag, row.NoPriceFlag));
        }
        _entries = entries.ToArray();
    }

    // Reuse only when all filter inputs and the exact row/parent identities
    // survived the presentation patch. Money-only changes need no re-index.
    internal MaterialsVisibleRows ReuseOrBuild(IReadOnlyList<Row> rows)
    {
        if (rows.Count != _entries.Length) return new(rows);
        for (var i = 0; i < rows.Count; i++)
        {
            var e = _entries[i];
            var r = rows[i];
            if (!ReferenceEquals(e.Row, r) ||
                !ReferenceEquals(r.Parent, e.Parent < 0 ? null : _entries[e.Parent].Row) ||
                r.Name != e.RawName || r.SystemLabel != e.RawSystemLabel ||
                r.SystemId != e.SystemId || r.IsSystemHeader != e.IsSystemHeader ||
                r.IsGroup != e.IsGroup || r.NoCostFlag != e.NoCost || r.NoPriceFlag != e.NoPrice)
                return new(rows);
        }
        return this;
    }

    // Dispatcher-only memo. Background searches and exports use Filter and
    // never mutate this cache. Disclosure is part of the key.
    internal List<Row> FilterCurrent(string? query, bool missing, bool noPrice, long? system)
    {
        query ??= "";
        var expansion = CaptureExpansion();
        if (_lastUiFilter is { } cached && cached.Query == query &&
            cached.Missing == missing && cached.NoPrice == noPrice && cached.System == system &&
            cached.Expansion.AsSpan().SequenceEqual(expansion))
            return cached.Rows;
        var rows = Filter(query, missing, noPrice, system, expanded: expansion);
        _lastUiFilter = new(query, missing, noPrice, system, expansion, rows);
        return rows;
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
