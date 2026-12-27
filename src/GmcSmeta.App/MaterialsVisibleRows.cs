using Row = GmcSmeta.App.EstimateView.MaterialsRow;

using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Preordered hierarchy of the authoritative material view.
/// Filtering and disclosure never mutate financial rows or their order.</summary>
internal sealed class MaterialsVisibleRows
{
    private readonly Entry[] _entries;
    private readonly IReadOnlyList<Row>? _sourceRows;
    private readonly Dictionary<Row, int> _indexes;
    // Only rows that are parents of another entry can affect visibility by
    // disclosure. Leaf expansion is not consulted by Filter.
    private readonly int[] _parentIndices;
    // Unfiltered eligibility depends only on the hierarchy: positions and
    // merged groups qualify, empty system/supplier headers do not.
    private readonly bool[] _unfilteredEligible;
    // MaterialsRow presentation is updated in place via reflection, including
    // init-only properties. Keep every search predicate in an immutable entry
    // so a cancelled worker cannot observe a partly updated WPF row.
    private readonly record struct Entry(Row Row, string Name, string SystemLabel, string Supplier, int Parent, long SystemId,
        bool IsSystemHeader, bool IsGroup, bool NoCost, bool NoPrice,
        CostMaterialsPosition? Source,string? SupplierBranch,long[]? SupplierMembers);
    private static CostMaterialsPosition? SupplierLeafSource(Row row) =>
        row.Source is {} source && (row.Parent?.SupplierBranch is not null || row.Parent?.Parent?.SupplierBranch is not null) ? source:null;

    private static Entry CaptureEntry(Row row, int parent) => new(row, row.Name, row.SystemLabel, row.Supplier,
        parent, row.SystemId, row.IsSystemHeader, row.IsGroup, row.NoCostFlag, row.NoPriceFlag,
        SupplierLeafSource(row),row.SupplierBranch,row.SupplierBranch is null?null:row.MemberIds);

    internal static bool SystemMatches(long id, long? system) => system is null || system == id;

    private static bool PositionMatches(string[] words, bool missing, bool noPrice, long? system,
        long id, string name, string label, string supplier, bool costMissing, bool priceMissing) =>
        (!missing || costMissing) && (!noPrice || priceMissing) && SystemMatches(id, system) &&
        GridSearchQuery.MatchesAll(words, name, label, supplier);

    private static bool PositionMatches(Entry entry, string[] words, bool missing, bool noPrice, long? system) =>
        PositionMatches(words, missing, noPrice, system, entry.SystemId, entry.Name, entry.SystemLabel, entry.Supplier,
            entry.NoCost, entry.NoPrice);

    // Supplier members are the exact ordered native roots which the formatter
    // will use; the filter need not calculate money or allocate their row VMs.
    internal static Predicate<CostMaterialsPosition> OpeningNativeFilter(IReadOnlyDictionary<long, string> labels,
        string? query, bool missing, bool noPrice, long? system)
    {
        var words = GridSearchQuery.Words(query);
        return row =>
        {
            var flags = MaterialsProjection.MissingFlags(row, row.UnitCost);
            return PositionMatches(words, missing, noPrice, system, row.SystemId, row.Name,
                labels.GetValueOrDefault(row.SystemId, ""), row.Supplier, flags.NoCost, flags.NoPrice);
        };
    }

    // Flat ordered views have no descendants. Use exactly the indexed leaf
    // predicate, without formatting the remaining ordered rows before first paint.
    internal static Predicate<Row> OpeningLeafFilter(string? query, bool missing, bool noPrice, long? system)
    {
        var words = GridSearchQuery.Words(query);
        return row => PositionMatches(CaptureEntry(row, -1), words, missing, noPrice, system);
    }

    // Only the prelinked, complete ordered groups call this without a leaf
    // predicate. Their headers all have actual children and default disclosure.
    internal static bool OpeningUnfilteredVisible(Row row)
    {
        if (row.IsSystemHeader && !row.HasChildren) return false;
        for (var parent = row.Parent; parent is not null; parent = parent.Parent)
            if (!EffectiveExpanded(parent, false, null)) return false;
        return true;
    }

    // A prepared result belongs to one immutable predicate hierarchy. Retain
    // eligibility as well as visible rows: changing disclosure must not match
    // every name, supplier and missing-price flag for the same query again.
    internal sealed record PreparedFilter(object Owner, string Query, bool Missing, bool NoPrice, long? System,
        bool[] Expansion, List<Row> Rows, bool[] Eligible);
    private readonly object _filterOwner = new();
    private PreparedFilter? _lastUiFilter;

    internal MaterialsVisibleRows(IReadOnlyList<Row> rows, System.Threading.CancellationToken token = default, bool linked = false)
    {
        token.ThrowIfCancellationRequested();
        // All callers already own the ordered row list. Fill the immutable
        // predicate array directly instead of building and copying a list.
        _entries = new Entry[rows.Count];
        var indexes = new Dictionary<Row, int>(_entries.Length);
        var parents = new HashSet<int>();
        for (var i = 0; i < _entries.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            if (!linked) row.HasChildren = false;
            var parent = -1;
            if (row.Parent is { } p)
            {
                if (!indexes.TryGetValue(p, out parent))
                    throw new InvalidOperationException("Родитель строки материалов отсутствует.");
                if (!linked) p.HasChildren = true;
                parents.Add(parent);
            }
            indexes.Add(row, i);
            _entries[i] = CaptureEntry(row, parent);
        }
        _parentIndices = parents.ToArray();
        _sourceRows = rows;
        _indexes = indexes;
        _unfilteredEligible = new bool[_entries.Length];
        for (var i = _entries.Length - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            var entry = _entries[i];
            if (!entry.IsSystemHeader) _unfilteredEligible[i] = true;
            if (_unfilteredEligible[i] && entry.Parent >= 0)
                _unfilteredEligible[entry.Parent] = true;
        }
    }

    // A checked opening can already display a bounded prelinked prefix. In that case
    // the worker only reads its hierarchy; disclosure stays fenced until full publication.
    internal static MaterialsVisibleRows PrepareDetached(IReadOnlyList<Row> rows, string query,
        bool missing, bool noPrice, long? system, System.Threading.CancellationToken token, bool linked = false)
    {
        var index = new MaterialsVisibleRows(rows, token, linked);
        index.PrepareOpeningFilter(query, missing, noPrice, system, token);
        return index;
    }

    // Only the unpublished cold index is owned by this worker. Changing the
    // filter never creates new rows, re-runs money or rebuilds the hierarchy.
    internal void PrepareOpeningFilter(string query, bool missing, bool noPrice, long? system,
        System.Threading.CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _lastUiFilter = CaptureFilterWork(query, missing, noPrice, system)(token);
    }

    internal bool PreparedFilterMatches(string query, bool missing, bool noPrice, long? system,
        IReadOnlySet<Row>? searchCollapsed = null) =>
        MatchingFilter(query, missing, noPrice, system) is { } cached &&
        MatchesExpansion(cached.Expansion, query, searchCollapsed);

    private PreparedFilter? MatchingFilter(string? query, bool missing, bool noPrice, long? system) =>
        _lastUiFilter is { } cached && cached.Missing == missing && cached.NoPrice == noPrice &&
        cached.System == system && GridSearchQuery.EquivalentQueries(cached.Query, query) ? cached : null;

    internal IReadOnlyList<Row> PreparedVisibleRows => _lastUiFilter!.Rows;
    internal bool ContainsReference(Row row) => _indexes.ContainsKey(row);
    internal bool ContainsReference(IReadOnlyList<Row> sourceRows,Row row) => ReferenceEquals(_sourceRows,sourceRows) &&
        _indexes.TryGetValue(row,out var index) && (uint)index<(uint)sourceRows.Count && ReferenceEquals(sourceRows[index],row);

    private MaterialsVisibleRows(Entry[] entries, int[] parentIndices,
        IReadOnlyList<Row> sourceRows, Dictionary<Row, int> indexes,
        bool[] unfilteredEligible, PreparedFilter? cache)
    {
        _entries = entries;
        _parentIndices = parentIndices;
        _sourceRows = sourceRows;
        _indexes = indexes;
        _unfilteredEligible = unfilteredEligible;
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
            if (!TryRefreshEntry(i, rows[i], ref updated, ref cache))
                return new(rows);
        }
        return FinishRefresh(rows, updated, cache);
    }

    // Only the validated sparse patch caller can use this route: the exact
    // hierarchy list is unchanged and every presentation mutation is listed.
    // The full structural path still validates all rows, even on the same list.
    internal MaterialsVisibleRows RefreshPatchedRows(IReadOnlyList<Row> rows,
        IEnumerable<Row> changed)
    {
        if (!ReferenceEquals(_sourceRows, rows) || rows.Count != _entries.Length)
            return ReuseOrBuild(rows);
        Entry[]? updated = null;
        var cache = _lastUiFilter;
        foreach (var row in changed)
        {
            if (!_indexes.TryGetValue(row, out var i) ||
                !ReferenceEquals(rows[i], row) ||
                !TryRefreshEntry(i, row, ref updated, ref cache))
                return ReuseOrBuild(rows);
        }
        return FinishRefresh(rows, updated, cache);
    }

    private MaterialsVisibleRows FinishRefresh(IReadOnlyList<Row> rows, Entry[]? updated, PreparedFilter? cache) =>
        updated is null && ReferenceEquals(rows, _sourceRows) ? this :
            new(updated ?? _entries, _parentIndices, rows, _indexes, _unfilteredEligible, cache);

    private bool TryRefreshEntry(int i, Row r, ref Entry[]? updated, ref PreparedFilter? cache)
    {
        var e = _entries[i];
        if (!ReferenceEquals(e.Row, r) ||
            !ReferenceEquals(r.Parent, e.Parent < 0 ? null : _entries[e.Parent].Row) ||
            r.SystemId != e.SystemId || r.IsSystemHeader != e.IsSystemHeader ||
            r.IsGroup != e.IsGroup)
            return false;
        if (r.SupplierBranch!=e.SupplierBranch) return false;
        var source=SupplierLeafSource(r);var members=r.SupplierBranch is null?null:r.MemberIds;
        if (r.Name == e.Name && r.SystemLabel == e.SystemLabel && r.Supplier == e.Supplier &&
            r.NoCostFlag == e.NoCost && r.NoPriceFlag == e.NoPrice &&
            ReferenceEquals(source,e.Source) && ReferenceEquals(members,e.SupplierMembers)) return true;
        var next = e with
        {
            Name = r.Name,
            SystemLabel = r.SystemLabel,
            Supplier = r.Supplier,
            NoCost = r.NoCostFlag,
            NoPrice = r.NoPriceFlag,
            Source = source,
            SupplierMembers = members,
        };
        updated ??= (Entry[])_entries.Clone();
        updated[i] = next;
        // Keep a cached visible list only if the changed predicate cannot
        // affect the active filter. Expansion is still checked separately.
        if (cache is not null &&
            ((cache.Missing && next.NoCost != e.NoCost) ||
             (cache.NoPrice && next.NoPrice != e.NoPrice) ||
             (!string.IsNullOrWhiteSpace(cache.Query) &&
                (next.Name != e.Name || next.SystemLabel != e.SystemLabel || next.Supplier != e.Supplier))))
            cache = null;
        return true;
    }

    // The full published hierarchy (not the filtered ItemsSource) under the exact
    // captured view owner. Its rows are opaque references on this worker. Validate
    // both the canonical header order of member IDs and the physical leaf instances
    // before lending an unchanged branch; merged leaves need not be contiguous by ID.
    internal bool TryComposeSupplierBranches(IReadOnlyList<CostMaterialsPosition> ordered,
        IReadOnlyDictionary<long,CostMaterialsPosition> before,IReadOnlyDictionary<long,CostMaterialsPosition> after,
        IReadOnlySet<string> changed,List<Row> result,Func<List<CostMaterialsPosition>,List<Row>> format,CancellationToken token)
    {
        var blocks=new Dictionary<string,(int Start,int End,long[] Members)>(StringComparer.Ordinal);
        var seen=new HashSet<long>();string? branch=null;int start=0;
        for(var i=0;i<=_entries.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            if(i==_entries.Length || _entries[i].IsSystemHeader)
            {
                if(branch is not null && (_entries[start].SupplierMembers is not {Length:>0} ids ||
                    !blocks.TryAdd(branch,(start,i,ids))))return false;
                if(i==_entries.Length)break;
                if(_entries[i].Parent!=-1 || _entries[i].SupplierBranch is not {} key)return false;
                branch=key;start=i;
            }
            else if(branch is null)return false;
            else if(!_entries[i].IsGroup)
            {
                var old=_entries[i].Source;
                if(old is not {ParentId:null} || old.Supplier!=branch || !seen.Add(old.Id) ||
                    !after.TryGetValue(old.Id,out var next) || !ReferenceEquals(before.GetValueOrDefault(old.Id,next),old))return false;
            }
        }
        if(seen.Count!=ordered.Count)return false;
        var offsets=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(var next in ordered)
        {
            token.ThrowIfCancellationRequested();var old=before.GetValueOrDefault(next.Id,next);
            var ordinal=offsets.GetValueOrDefault(old.Supplier);
            if(!blocks.TryGetValue(old.Supplier,out var block) || ordinal>=block.Members.Length ||
                block.Members[ordinal]!=next.Id || !seen.Contains(next.Id))return false;
            offsets[old.Supplier]=ordinal+1;
        }
        if(blocks.Any(b=>offsets.GetValueOrDefault(b.Key)!=b.Value.Members.Length))return false;
        foreach(var (key,members) in MaterialsProjection.SupplierBands(ordered,token))
        {
            token.ThrowIfCancellationRequested();
            if(changed.Contains(key))result.AddRange(format(members));
            else
            {
                if(!blocks.TryGetValue(key,out var block))return false;
                for(var i=block.Start;i<block.End;i++)result.Add(_entries[i].Row);
            }
        }
        return true;
    }

    // Capture only immutable entries, matching eligibility and current disclosure
    // on Dispatcher (or while the cold hierarchy is still unpublished). Worker
    // execution never reads another live row or writes the UI memo.
    internal Func<CancellationToken, PreparedFilter> CaptureFilterWork(string? query, bool missing, bool noPrice, long? system,
        IReadOnlySet<Row>? searchCollapsed = null)
    {
        query ??= "";
        var previous = MatchingFilter(query, missing, noPrice, system);
        if (ReuseVisible(previous, query, searchCollapsed) is { } cached)
            return token => { token.ThrowIfCancellationRequested(); return cached; };
        var expansion = CaptureExpansion(query, searchCollapsed);
        return token => PrepareFilter(query, missing, noPrice, system, expansion, previous?.Eligible, token);
    }

    private PreparedFilter? ReuseVisible(PreparedFilter? previous, string query, IReadOnlySet<Row>? searchCollapsed)
    {
        // Equivalent query + same disclosure: no membership/render pass.
        if (previous is null || !MatchesExpansion(previous.Expansion, query, searchCollapsed)) return null;
        return ReferenceEquals(previous.Owner, _filterOwner) && previous.Query == query
            ? previous : previous with { Owner = _filterOwner, Query = query };
    }

    private PreparedFilter PrepareFilter(string query, bool missing, bool noPrice, long? system,
        bool[] expansion, bool[]? knownEligibility, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var words = GridSearchQuery.Words(query);
        var eligible = knownEligibility ?? BuildEligibility(words, missing, noPrice, system, token);
        var visible = RenderVisible(eligible, expansion, words.Length != 0, false, token);
        token.ThrowIfCancellationRequested();
        return new(_filterOwner, query, missing, noPrice, system, expansion, visible, eligible);
    }

    // Dispatcher-only memo. Every ordinary filter and background search uses
    // the same preparation; detached opening also calls it on its own index.
    internal List<Row> FilterCurrent(string? query, bool missing, bool noPrice, long? system,
        IReadOnlySet<Row>? searchCollapsed = null)
    {
        query ??= "";
        var previous = MatchingFilter(query, missing, noPrice, system);
        _lastUiFilter = ReuseVisible(previous, query, searchCollapsed) ??
            PrepareFilter(query, missing, noPrice, system, CaptureExpansion(query, searchCollapsed), previous?.Eligible, default);
        return _lastUiFilter.Rows;
    }

    // Call only on Dispatcher after request/owner/revision/options checks.
    // A result from another immutable predicate image or disclosure cannot
    // seed this memo, even if its displayed row references happen to match.
    internal bool TryRememberFilter(PreparedFilter result, IReadOnlySet<Row>? searchCollapsed = null)
    {
        if (!ReferenceEquals(result.Owner, _filterOwner) || !MatchesExpansion(result.Expansion, result.Query, searchCollapsed))
            return false;
        _lastUiFilter = result;
        return true;
    }

    private bool MatchesExpansion(bool[] expansion, string? query, IReadOnlySet<Row>? searchCollapsed)
    {
        if (expansion.Length != _entries.Length) return false;
        var searching = GridSearchDisclosure.IsSearching(query);
        foreach (var i in _parentIndices)
            if (EffectiveExpanded(_entries[i].Row, searching, searchCollapsed) != expansion[i]) return false;
        return true;
    }

    private static bool EffectiveExpanded(Row row, bool searching, IReadOnlySet<Row>? searchCollapsed) =>
        row.IsSystemHeader
            ? !GridSearchDisclosure.SectionCollapsed(searching, !row.IsExpanded,
                searchCollapsed?.Contains(row) == true)
            : row.IsExpanded;

    // Publish only the section chevrons. Nested groups retain their saved state.
    internal void UpdateDisplayedExpansion(string? query, IReadOnlySet<Row>? searchCollapsed)
    {
        var searching = GridSearchDisclosure.IsSearching(query);
        foreach (var i in _parentIndices)
        {
            var entry = _entries[i];
            if (entry.IsSystemHeader)
                entry.Row.SetSearchExpansion(searching ? EffectiveExpanded(entry.Row, true, searchCollapsed) : null);
        }
    }

    internal void SetNestedExpanded(bool expand)
    {
        foreach (var i in _parentIndices)
        {
            var e = _entries[i];
            e.Row.IsExpanded = expand || (e.Parent < 0 && e.Row.IsSystemHeader);
        }
    }

    // Capture disclosure on the Dispatcher. All other filter inputs are
    // frozen in the entries, independent of in-place presentation updates.
    internal bool[] CaptureExpansion(string? query = null, IReadOnlySet<Row>? searchCollapsed = null)
    {
        var expansion = new bool[_entries.Length];
        var searching = GridSearchDisclosure.IsSearching(query);
        // Leaf flags cannot affect visibility; avoid reading every live row.
        foreach (var i in _parentIndices) expansion[i] = EffectiveExpanded(_entries[i].Row, searching, searchCollapsed);
        return expansion;
    }

    internal List<Row> Filter(string? query, bool onlyMissing, bool onlyNoPrice, long? allowedId,
        bool export = false, bool[]? expanded = null, System.Threading.CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (expanded is not null && expanded.Length != _entries.Length)
            throw new ArgumentException("Disclosure snapshot does not match the row index.", nameof(expanded));
        var words = GridSearchQuery.Words(query);
        var eligible = BuildEligibility(words, onlyMissing, onlyNoPrice, allowedId, token);
        return RenderVisible(eligible, expanded, words.Length != 0, export, token);
    }

    private bool[] BuildEligibility(string[] words, bool onlyMissing, bool onlyNoPrice, long? allowedId,
        System.Threading.CancellationToken token)
    {
        if (words.Length == 0 && !onlyMissing && !onlyNoPrice && allowedId is null)
            return _unfilteredEligible;

        bool Matches(string text) => GridSearchQuery.MatchesAll(words, text);

        var eligible = new bool[_entries.Length];
        // Propagate qualifying descendants before applying disclosure. A collapsed
        // merged group remains discoverable by its members, not just its first system.
        for (int i = _entries.Length - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            var e = _entries[i];
            if (e.IsSystemHeader)
                eligible[i] &= e.IsGroup || SystemMatches(e.SystemId, allowedId);
            else if (e.IsGroup)
                eligible[i] |= !onlyMissing && !onlyNoPrice && allowedId is null && Matches(e.Name);
            else
                eligible[i] |= PositionMatches(e, words, onlyMissing, onlyNoPrice, allowedId);
            if (eligible[i] && e.Parent >= 0)
                eligible[e.Parent] = true;
        }
        return eligible;
    }

    private List<Row> RenderVisible(bool[] eligible, bool[]? expanded, bool searching, bool export,
        System.Threading.CancellationToken token)
    {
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
                if (export ? parent.IsGroup && !parent.IsSystemHeader :
                    !(expanded is null ? EffectiveExpanded(parent.Row, searching, null) : expanded[e.Parent]))
                    continue;
            }
            visible[i] = true;
            result.Add(e.Row);
        }
        return result;
    }

    internal static bool SameReferences(IList<Row> current, IReadOnlyList<Row> next) =>
        GridRowSequence.SameReferences(current, next);
}
