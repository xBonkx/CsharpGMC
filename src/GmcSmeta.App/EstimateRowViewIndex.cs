using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Structural lookups for the current authoritative editor snapshot. Advance
/// cached maps only when their keys stay valid. Never cache editable text or money.
/// Once published, all access is on the estimate's UI thread.
/// </summary>
internal sealed class EstimateRowViewIndex(IReadOnlyList<EditableEstimateRow> rows)
{
    public IReadOnlyList<EditableEstimateRow> Rows { get; private set; } = rows;

    private Dictionary<int, EditableEstimateRow>? _bySortKey;
    private Dictionary<int, EditableEstimateRow>? _byPositionId;
    private Dictionary<int, EditableEstimateRow>? _sections;
    private HashSet<int>? _areaSummaryIds;
    private Dictionary<int, DragRoot>? _dragRoots;

    public IReadOnlyDictionary<int, EditableEstimateRow> BySortKey =>
        _bySortKey ??= Rows.ToDictionary(row => row.SortKey);

    public IReadOnlyDictionary<int, EditableEstimateRow> ByPositionId
    {
        get { EnsurePositionIndex(); return _byPositionId!; }
    }

    internal EditableEstimateRow? MountedPosition(int id) => _byPositionId?.GetValueOrDefault(id);

    internal IEnumerable<EditableEstimateRow>? MountedSections => _sections?.Values;

    // The ordinary edit projection preserves source ordinals. Check every
    // section before applying any preview, rather than scan all positions again.
    internal List<(EditableEstimateRow Row, decimal Amount)>? CaptureMountedSectionAmounts(
        IReadOnlyList<EstimateRow> basis, IReadOnlyList<EstimateRow> result)
    {
        if (_sections is null || basis.Count != Rows.Count || result.Count != basis.Count) return null;
        var amounts = new List<(EditableEstimateRow, decimal)>(_sections.Count);
        foreach (var row in _sections.Values)
        {
            var source = row.Source;
            var key = source.SortKey;
            if ((uint)key >= basis.Count || basis[key] != source) return null;
            var after = result[key];
            if (after != (source with { Amount = after.Amount })) return null;
            amounts.Add((row, after.Amount));
        }
        return amounts;
    }

    internal readonly record struct DragRoot(int RowIndex, int SystemId, int? Previous);

    private EstimateReader.OpeningRows? EnsurePositionIndex(CancellationToken token = default, bool prepareAreas = false,
        EstimateReader.OpeningRows? bounds = null)
    {
        if (_byPositionId is not null) return null;
        if (bounds?.Count != Rows.Count) bounds = null;
        // The cold projection needs every area parent before resolving folds, including
        // parents later in the source. Collect them on the existing structural pass.
        var areas = prepareAreas && _areaSummaryIds is null ? new HashSet<int>() : null;
        var positions = new Dictionary<int, EditableEstimateRow>();
        var sections = new Dictionary<int, EditableEstimateRow>();
        var roots = new Dictionary<int, DragRoot>();
        var lastBySection = new Dictionary<int, int>();
        for (var i = 0; i < Rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = Rows[i];
            // Only the reader's original order can use its branch ends. Verify it in the
            // existing structural pass, including models that will be hidden on screen.
            if (bounds is not null && !ReferenceEquals(row.Source, bounds[i])) bounds = null;
            if (areas is not null && row.IsAreaSummary) areas.Add(row.Id);
            var section = row.Source.SystemId;
            if (row.IsSystem) { sections.Add(section, row); continue; }
            positions.Add(row.Id, row);
            if (row.IsSub) continue;
            var previous = lastBySection.TryGetValue(section, out var last) ? last : (int?)null;
            roots.Add(row.Id, new(i, section, previous));
            lastBySection[section] = row.Id;
        }
        _areaSummaryIds ??= areas;
        _sections = sections;
        _dragRoots = roots;
        _byPositionId = positions;
        return bounds;
    }

    // Keep only selected roots and their first unselected predecessor. The
    // row order and per-section predecessor links belong to the shared index.
    internal DragPositionSelection? FreezeDragPositions(IEnumerable<int> rootIds)
    {
        EnsurePositionIndex();
        var roots = _dragRoots!;
        var selected = new List<(int Id, DragRoot Root)>();
        foreach (var id in rootIds.Distinct())
        {
            if (selected.Count >= EstimateDragPlan.MaxPositions || !roots.TryGetValue(id, out var root)) return null;
            selected.Add((id, root));
        }
        if (selected.Count == 0) return null;
        selected.Sort(static (a, b) => a.Root.RowIndex.CompareTo(b.Root.RowIndex));
        int? source = selected[0].Root.SystemId;
        var previousStationary = new Dictionary<int, int?>(selected.Count);
        foreach (var row in selected)
        {
            if (source != row.Root.SystemId) source = null;
            var before = row.Root.Previous;
            previousStationary.Add(row.Id, before is int id && previousStationary.TryGetValue(id, out var stationary)
                ? stationary : before);
        }
        return new DragPositionSelection(selected.Select(row => (long)row.Id).ToArray(), source, roots, previousStationary);
    }

    internal sealed class DragPositionSelection(long[] ids, int? source,
        IReadOnlyDictionary<int, DragRoot> roots, IReadOnlyDictionary<int, int?> previousStationary)
    {
        internal long[] Ids { get; } = ids;
        internal int? SingleSourceSystem { get; } = source;

        internal bool TryGetAnchor(int rootId, long targetSystem, bool before, out long? anchor)
        {
            anchor = null;
            if (previousStationary.ContainsKey(rootId) || !roots.TryGetValue(rootId, out var hit) ||
                hit.SystemId != targetSystem) return false;
            anchor = !before ? rootId : hit.Previous is int id && previousStationary.TryGetValue(id, out var stationary)
                ? stationary : hit.Previous;
            return true;
        }
    }

    public IReadOnlySet<int> AreaSummaryIds =>
        _areaSummaryIds ??= Rows.Where(row => row.IsAreaSummary).Select(row => row.Id).ToHashSet();

    // Create detached rows on the worker. Only the exact checked opening prefix may
    // already be UI-owned: place those same instances without writing any property.
    internal static List<EditableEstimateRow> PrepareUnpublished(
        IReadOnlyList<EstimateRow> sources, bool prepareArea, CancellationToken token, OpeningPrefix? prefix = null,
        Func<EstimateRow,OrdinarySaleEvidence?>? ordinarySale=null)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<EditableEstimateRow>(sources.Count);
        int placed = 0;
        if (prefix is not null && !ReferenceEquals(prefix.Sources, sources)) prefix = null;
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            if (prefix is not null && placed < prefix.Rows.Length && prefix.Entries[placed].Ordinal == rows.Count &&
                ReferenceEquals(prefix.Rows[placed].Source, source))
            {
                rows.Add(prefix.Rows[placed++]); // already formatted; never mutate it on this worker
                continue;
            }
            var row = new EditableEstimateRow(source,ordinarySale?.Invoke(source));
            if (prepareArea) row.FillArea();
            rows.Add(row);
        }
        token.ThrowIfCancellationRequested();
        return rows;
    }

    // One common projection algorithm for the UI and the unpublished
    // initial rows. On the worker all inputs are private snapshots.
    internal List<EditableEstimateRow> BuildVisibleDocumentRows(
        IReadOnlyList<EstimateRow> projected, IReadOnlyList<EstimateRow> documentRows,
        Func<int, bool> sectionCollapsed, IReadOnlySet<int> expandedAreas,
        bool ordinaryComponentsCollapsed, bool honorFolds, bool flat,
        bool showPositionNumbers, CancellationToken token = default, OpeningPrefix? prefix = null)
    {
        return BuildVisibleRows(Project(projected, documentRows), projected.Count, sectionCollapsed, expandedAreas,
            ordinaryComponentsCollapsed, honorFolds, flat, showPositionNumbers, token, prefix);
    }

    private List<EditableEstimateRow> BuildVisibleRows(IEnumerable<EditableEstimateRow> candidates, int capacity,
        Func<int, bool> sectionCollapsed, IReadOnlySet<int> expandedAreas, bool ordinaryComponentsCollapsed,
        bool honorFolds, bool flat, bool showPositionNumbers, CancellationToken token, OpeningPrefix? prefix)
    {
        var folds = new DocumentFolds();
        var visible = new List<EditableEstimateRow>(capacity);
        var areaSummaryIds = AreaSummaryIds;
        var placed = 0;
        foreach (var row in candidates)
        {
            token.ThrowIfCancellationRequested();
            var collapsed = row.IsSystem && honorFolds && sectionCollapsed(row.Source.SystemId);
            // Already offered rows are UI-owned. Structural fields read here are immutable;
            // skip ALL display setters (including idempotent ones) for this exact instance.
            var mounted = prefix is not null && placed < prefix.Rows.Length && ReferenceEquals(row, prefix.Rows[placed]);
            if (mounted) placed++;
            else if (row.IsSystem) row.IsCollapsed = collapsed;
            if (!folds.Includes(row.Source, collapsed, areaSummaryIds, expandedAreas, ordinaryComponentsCollapsed))
                continue;
            if (!mounted) PrepareDocumentRow(row, flat, showPositionNumbers);
            visible.Add(row);
        }
        token.ThrowIfCancellationRequested();
        return visible;
    }

    private struct DocumentFolds
    {
        private bool _root, _sub;

        public bool Includes(EstimateRow row, bool collapsed, IReadOnlySet<int> areaSummaryIds,
            IReadOnlySet<int> expandedAreas, bool ordinaryComponentsCollapsed)
        {
            if (row.IsSystem)
            {
                if (row.Level == 0)
                    (_root, _sub) = (collapsed, false);
                else if (row.Level == 1)
                    _sub = collapsed;
            }
            return !(_root && row.Level > 0 || _sub && row.Level > 1) &&
                (!row.IsSub || row.ParentPositionId is not int parent ||
                    EstimateNestedVisibility.ShowComponents(areaSummaryIds.Contains(parent),
                        expandedAreas.Contains(parent), ordinaryComponentsCollapsed));
        }
    }

    internal readonly record struct InitialViewportRow(EstimateRow Source, bool Collapsed, int Ordinal)
    {
        internal EditableEstimateRow CreateDisplay(bool prepareArea,Func<EstimateRow,OrdinarySaleEvidence?>? ordinarySale=null)
        {
            var row = new EditableEstimateRow(Source,ordinarySale?.Invoke(Source)) { IsCollapsed = Collapsed };
            if (prepareArea) row.FillArea();
            return row;
        }
    }
    internal static int OpeningViewportRowBudget(double height, double chrome, double rowHeight = 27)
    {
        // Include the partly visible bottom row and four spare rows;
        // viewport geometry determines height, not document size.
        if (!double.IsFinite(height) || !double.IsFinite(rowHeight) || rowHeight <= 0 ||
            height <= chrome) return 0;
        return (int)Math.Ceiling((height - chrome) / rowHeight) + 4;
    }

    internal static IReadOnlyList<InitialViewportRow> PrepareInitialViewport(
        IReadOnlyList<EstimateRow> sources, IReadOnlySet<int> collapsedSections,
        IReadOnlySet<int> expandedAreas, bool ordinaryComponentsCollapsed, int rowBudget, CancellationToken token)
    {
        var visible = new List<InitialViewportRow>(rowBudget);
        var folds = new DocumentFolds();
        var areaIds = new HashSet<int>();
        var seenPositions = new HashSet<int>();
        var bounds = sources as EstimateReader.OpeningRows;
        // Generic/sparse sources still verify every parent. An owned list can jump
        // a whole known-hidden branch; the next section resets the same fold flags.
        for (var i = 0; i < sources.Count && visible.Count < rowBudget; i++)
        {
            token.ThrowIfCancellationRequested();
            var ordinal = i;
            var row = sources[i];
            if (row.IsSub && row.ParentPositionId is int parent && !seenPositions.Contains(parent))
                return Array.Empty<InitialViewportRow>();
            if (!row.IsSystem) seenPositions.Add(row.Id);
            if (row.IsAreaSummary) areaIds.Add(row.Id);
            var collapsed = row.IsSystem && collapsedSections.Contains(row.SystemId);
            var included = folds.Includes(row, collapsed, areaIds, expandedAreas, ordinaryComponentsCollapsed);
            if (bounds is not null) i = LastHiddenOrdinal(bounds, i, row, collapsed, expandedAreas, ordinaryComponentsCollapsed);
            if (!included) continue;
            visible.Add(new(row, collapsed || row.IsAreaSummary && !expandedAreas.Contains(row.Id), ordinal));
        }
        token.ThrowIfCancellationRequested();
        return visible;
    }

    private static int LastHiddenOrdinal(EstimateReader.OpeningRows bounds, int ordinal, EstimateRow row,
        bool collapsed, IReadOnlySet<int> expandedAreas, bool ordinaryComponentsCollapsed) =>
        bounds.TryLastInBranch(ordinal, out var end) && (collapsed || !row.IsSystem &&
            !EstimateNestedVisibility.ShowComponents(row.IsAreaSummary, expandedAreas.Contains(row.Id), ordinaryComponentsCollapsed))
            ? end : ordinal;

    private IEnumerable<EditableEstimateRow> OpeningCandidates(EstimateReader.OpeningRows bounds,
        IReadOnlySet<int> expandedAreas, bool ordinaryComponentsCollapsed)
    {
        for (var i = 0; i < Rows.Count; i++)
        {
            var row = Rows[i];
            yield return row;
            // Hidden section headers still need their own collapsed flags. Skip only a
            // position's native children, which never change the section-fold state.
            if (!row.IsSystem && !row.IsSub)
                i = LastHiddenOrdinal(bounds, i, row.Source, false, expandedAreas, ordinaryComponentsCollapsed);
        }
    }

    internal sealed class OpeningPrefix(IReadOnlyList<EstimateRow> sources, IReadOnlyList<InitialViewportRow> entries, bool area,
        Func<EstimateRow,OrdinarySaleEvidence?>? ordinarySale=null)
    {
        internal readonly IReadOnlyList<EstimateRow> Sources = sources;
        internal readonly IReadOnlyList<InitialViewportRow> Entries = entries;
        internal readonly EditableEstimateRow[] Rows = entries.Select(entry => entry.CreateDisplay(area,ordinarySale)).ToArray();
    }

    // Default and initial search use the same canonical projection. The
    // Dispatcher verifies the exact source, query and effective folding
    // options; the structural index itself is independent of the view.
    internal sealed record InitialProjection(
        EstimateRowViewIndex Index, IReadOnlyList<EstimateRow> Sources,
        HashSet<int> CollapsedSections, HashSet<int> ExpandedAreas,
        bool OrdinaryComponentsCollapsed, List<EditableEstimateRow> Visible, string Query = "", EstimateSearchIndex? SearchIndex = null)
    {
        internal bool Matches(EstimateRowViewIndex index, IReadOnlyList<EstimateRow> sources,
            IReadOnlySet<int> collapsedSections, IReadOnlySet<int> expandedAreas,
            bool ordinaryComponentsCollapsed, string query = "", bool allowChangedSearch = false) =>
            ReferenceEquals(Index, index) && ReferenceEquals(Sources, sources) &&
            OrdinaryComponentsCollapsed == ordinaryComponentsCollapsed && ExpandedAreas.SetEquals(expandedAreas) &&
            (allowChangedSearch || CollapsedSections.SetEquals(collapsedSections) && GridSearchQuery.EquivalentQueries(Query, query));
    }

    // An active initial search keeps native document order, but its visible
    // rows are not contiguous. Bind the prefix to exact original ordinals;
    // a foreign/irregular source falls back to the full prepared list.
    internal static IReadOnlyList<InitialViewportRow> PrepareSearchOpeningViewport(
        IReadOnlyList<EstimateRow> sources, IReadOnlyList<EstimateRow> projected,
        IReadOnlySet<int> collapsedSections, IReadOnlySet<int> expandedAreas,
        bool ordinaryComponentsCollapsed, int budget, CancellationToken token)
    {
        var prefix = PrepareInitialViewport(projected, collapsedSections, expandedAreas, ordinaryComponentsCollapsed, budget, token);
        var mapped = new List<InitialViewportRow>(prefix.Count);
        foreach (var row in prefix)
        {
            token.ThrowIfCancellationRequested();
            var ordinal = row.Source.SortKey;
            if ((uint)ordinal >= sources.Count || !ReferenceEquals(sources[ordinal], row.Source) ||
                mapped.Count != 0 && ordinal <= mapped[^1].Ordinal) return Array.Empty<InitialViewportRow>();
            mapped.Add(row with { Ordinal = ordinal });
        }
        return mapped;
    }

    internal static InitialProjection PrepareInitialProjection(IReadOnlyList<EditableEstimateRow> rows,
        IReadOnlyList<EstimateRow> sources, HashSet<int> collapsedSections,
        HashSet<int> expandedAreas, bool ordinaryComponentsCollapsed, CancellationToken token, OpeningPrefix? prefix = null,
        IReadOnlyList<EstimateRow>? searchRows = null, string query = "", EstimateSearchIndex? searchIndex = null)
    {
        var index = new EstimateRowViewIndex(rows);
        // Prewarm the structural maps alongside the unpublished full view.
        var bounds = index.EnsurePositionIndex(token, prepareAreas: true, bounds: sources as EstimateReader.OpeningRows);
        var mounted = ReferenceEquals(prefix?.Sources, sources) ? prefix : null;
        var visible = searchRows is null
            ? index.BuildVisibleRows(bounds is null ? rows : index.OpeningCandidates(bounds, expandedAreas, ordinaryComponentsCollapsed),
                sources.Count, collapsedSections.Contains, expandedAreas, ordinaryComponentsCollapsed, honorFolds: true, flat: false,
                showPositionNumbers: false, token: token, prefix: mounted)
            : index.BuildVisibleDocumentRows(searchRows, sources, collapsedSections.Contains,
                expandedAreas, ordinaryComponentsCollapsed, honorFolds: true, flat: false,
                showPositionNumbers: false, token: token, prefix: mounted);
        return new InitialProjection(index, sources, collapsedSections, expandedAreas, ordinaryComponentsCollapsed, visible, query, searchIndex);
    }

    // Keep the original list when all SQL records are equal. A changed record
    // always gets a new model; previously published lists are never mutated.
    // Only an exact separately proven deferred-price owner may retain one
    // pending presentation across its predecessor's authoritative snapshot.
    internal sealed record RetainedPriceOverlay(EditableEstimateRow Row,EstimateRow Next,PendingCellDisplay.Edit Edit,string Field="price");

    internal static List<EditableEstimateRow> Reconcile(
        List<EditableEstimateRow> previous, IReadOnlyList<EstimateRow> sources, bool allowReuse,
        Func<EstimateRow,OrdinarySaleEvidence?>? ordinarySale=null,IReadOnlyDictionary<int,RetainedPriceOverlay>? retainedPrice=null,
        int? insertedSlot=null,int? removedSlot=null)
    {
        // Align only the verified one-row insert. Every other source still has to
        // match all native values, apart from document numbering and order.
        bool removing=removedSlot.HasValue;
        if (allowReuse && (removedSlot??insertedSlot) is int slot && slot>=0 &&
            (removing ? slot<previous.Count && previous.Count==sources.Count+1 :
                slot<sources.Count && previous.Count+1==sources.Count) && retainedPrice is null)
        {
            var aligned=new List<EditableEstimateRow>(sources.Count);
            for (int i=0;i<sources.Count;i++)
            {
                var source=sources[i];
                var sale=ordinarySale?.Invoke(source);
                var old=i<slot ? previous[i] : removing ? previous[i+1] : i==slot ? null : previous[i-1];
                aligned.Add(old is not null && old.TryReuseAuthoritative(source,sale,renumbered:i>=slot)
                    ? old : new EditableEstimateRow(source,sale));
            }
            return aligned;
        }
        if (!allowReuse || previous.Count != sources.Count)
            return sources.Select(source => new EditableEstimateRow(source,ordinarySale?.Invoke(source))).ToList();

        List<EditableEstimateRow>? next = null;
        for (var i = 0; i < sources.Count; i++)
        {
            var exact=retainedPrice?.GetValueOrDefault(i);
            if(exact is not null&&(!ReferenceEquals(exact.Row,previous[i])||!ReferenceEquals(exact.Next,sources[i])))exact=null;
            if (previous[i].TryReuseAuthoritative(sources[i],ordinarySale?.Invoke(sources[i]),exact?.Edit,exact?.Field??"price")) continue;
            next ??= new List<EditableEstimateRow>(previous);
            next[i] = new EditableEstimateRow(sources[i],ordinarySale?.Invoke(sources[i]));
        }
        return next ?? previous;
    }

    // Validate before touching any map; an incompatible snapshot must build
    // a fresh index. Limit the incremental path to small readback changes.
    internal bool TryAdvance(IReadOnlyList<EditableEstimateRow> next)
    {
        if (ReferenceEquals(Rows, next)) return true;
        if (Rows.Count != next.Count) return false;
        List<int>? changed = null;
        for (var i = 0; i < next.Count; i++)
        {
            var a = Rows[i];
            var b = next[i];
            if (ReferenceEquals(a, b)) continue;
            if (a.IsVirtual || b.IsVirtual || a.SortKey != b.SortKey || a.Id != b.Id ||
                a.Kind != b.Kind || a.Source.SystemId != b.Source.SystemId ||
                a.IsAreaSummary != b.IsAreaSummary || a.Level != b.Level ||
                a.IsSub != b.IsSub || a.ParentSystemId != b.ParentSystemId ||
                a.Source.ParentPositionId != b.Source.ParentPositionId)
                return false;
            changed ??= new List<int>();
            changed.Add(i);
            if (changed.Count > 32) return false;
        }
        if (changed is not null)
            foreach (var i in changed)
            {
                var row = next[i];
                if (_bySortKey is not null) _bySortKey[row.SortKey] = row;
                if (row.IsSystem)
                {
                    if (_sections is not null) _sections[row.Source.SystemId] = row;
                }
                else if (_byPositionId is not null) _byPositionId[row.Id] = row;
            }
        Rows = next;
        return true;
    }

    // The usual unfiltered document-order projection returns the SQL source
    // list itself. Its order matches Rows by construction; skip the hash map.
    internal IEnumerable<EditableEstimateRow> Project(
        IReadOnlyList<EstimateRow> projected, IReadOnlyList<EstimateRow> documentRows)
    {
        if (ReferenceEquals(projected, documentRows)) return Rows;
        var byKey = BySortKey;
        return projected.Select(row => byKey[row.SortKey]);
    }

    // Call before publishing each visible row, even if it is reused from a
    // different grouping. Hidden rows need no presentation update until they
    // return. Structural Level/Num remain authoritative for all rows.
    public void PrepareDocumentRow(EditableEstimateRow row, bool flat, bool showPositionNumbers = false)
    {
        var number = flat && !showPositionNumbers && !row.IsSystem
            ? SectionName(row.Source.SystemId, row.Num)
            : row.Num;
        var depth = flat ? (row.IsSub ? 1 : 0) : row.Level;
        if (row.DisplayNum != number) row.DisplayNum = number;
        if (row.DisplayIndentLevel != depth) row.DisplayIndentLevel = depth;
    }

    public EditableEstimateRow? FindSection(int systemId)
    {
        EnsurePositionIndex();
        return _sections!.GetValueOrDefault(systemId);
    }

    public string SectionName(int systemId, string fallback) =>
        FindSection(systemId)?.Name ?? fallback;
}

// A transient header/line/section display frame, not another editor snapshot.
// The reader assigns each row its document ordinal (SortKey). Verify the actual
// rows at both ordinals rather than scanning the estimate again to extract them.
internal sealed record SharedSaleFrame(EstimateDocument Basis, EstimateDocument Header, EstimateRow Before,
    EstimateRow After, EstimateRow SectionBefore, EstimateRow SectionAfter, OrdinarySaleForecast? OrdinarySale = null)
{
    internal static SharedSaleFrame? Capture(EstimateDocument basis, EstimateDocument image, EstimateRow row, EstimateRow section, OrdinarySaleForecast? ordinarySale = null)
    {
        if (basis.ContractId != image.ContractId || basis.Rows.Count != image.Rows.Count || row.IsSystem || row.IsSub ||
            row.ParentPositionId is not null || row.OutOfKp || row.IsAreaSummary || !section.IsSystem || section.ParentSystemId is not null ||
            section.SystemId != row.SystemId || (uint)row.SortKey >= basis.Rows.Count || (uint)section.SortKey >= basis.Rows.Count ||
            basis.Rows[row.SortKey] != row || basis.Rows[section.SortKey] != section) return null;
        var after = image.Rows[row.SortKey]; var nextSection = image.Rows[section.SortKey];
        // A display-equal FLOAT is a different price only when the exact
        // admitted raw pair proves it. Canonical decimal amounts are unchanged.
        var native=ordinarySale is {} sale && ReferenceEquals(basis.Rows[row.SortKey],row) &&
            ReferenceEquals(basis.Rows[section.SortKey],section) && row.NativeSaleValues?.SalePair is {} raw &&
            sale.Source.MatchesRaw(basis.ContractId,row.SystemId,row.Id,raw.Qty,raw.Price) &&
            BitConverter.DoubleToInt64Bits(sale.NativeQty)==BitConverter.DoubleToInt64Bits(raw.Qty) &&
            BitConverter.DoubleToInt64Bits(sale.NativePrice)!=BitConverter.DoubleToInt64Bits(raw.Price) &&
            Money.FromDouble(sale.NativePrice)==after.Price ? sale : null;
        if (after.Price == row.Price && native is null || after != (row with { Price = after.Price, Amount = after.Amount }) ||
            nextSection != (section with { Amount = nextSection.Amount })) return null;
        return new(basis, basis with { Totals = image.Totals, Statistics = image.Statistics }, row, after, section, nextSection,native);
    }
}

// Capture mounted sources on the dispatcher. The worker borrows only the immutable rows.
internal sealed class SaleCalculation(EstimateDocument basis, EstimateRow row, EstimateRow section, OrdinarySaleForecast? ordinarySale = null)
{
    private readonly TaskCompletionSource<SharedSaleFrame?> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private SharedSaleFrame? _frame;
    internal Task<SharedSaleFrame?> Result => _ready.Task;
    internal void Capture(EstimateDocument image) => _frame = SharedSaleFrame.Capture(basis, image, row, section, ordinarySale);
    internal void Complete(bool current) => _ready.TrySetResult(current ? _frame : null);
}
