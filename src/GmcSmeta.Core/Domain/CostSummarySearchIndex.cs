using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>
/// Search text and flags prepared once for an accepted cost summary snapshot.
/// Filtering retains the original row objects and their original order.
/// </summary>
public sealed class CostSummarySearchIndex
{
    private readonly GridSnapshotBuffer<Entry> _entries;
    private readonly SqlServerCostSummary.OpeningRows? _openingRows;
    // Keep provenance for native opening rows and privately owned preview lists.
    // Labels are copied so a caller mutating a dictionary cannot invalidate
    // the proof used to skip unchanged row slots.
    private readonly IReadOnlyList<CostSummaryRow>? _ownedSource;
    private readonly IReadOnlyDictionary<long, string>? _labelSnapshot;
    private readonly record struct Entry(CostSummaryRow Row, string SystemLabel, CostMissingPrice Missing);

    public CostSummarySearchIndex(IEnumerable<CostSummaryRow> rows, IReadOnlyDictionary<long, string> labels,
        System.Threading.CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        _openingRows = rows as SqlServerCostSummary.OpeningRows;
        _entries = GridSnapshotBuffer<Entry>.TakeArray(rows.Select(row =>
        {
            token.ThrowIfCancellationRequested();
            return CreateEntry(row, labels.GetValueOrDefault(row.SystemId, ""));
        }).ToArray());
        if (rows is IReadOnlyList<CostSummaryRow> list && CostRowPreview.IsOwnedSnapshot(list))
            _ownedSource = list;
        if (_ownedSource is not null || _openingRows is not null)
            _labelSnapshot = new Dictionary<long, string>(labels);
    }

    private CostSummarySearchIndex(GridSnapshotBuffer<Entry> entries, IReadOnlyList<CostSummaryRow> rows,
        IReadOnlyDictionary<long, string> labels, IReadOnlyDictionary<long, string>? reusableLabels)
    {
        _entries = entries;
        _openingRows = rows as SqlServerCostSummary.OpeningRows;
        if (CostRowPreview.IsOwnedSnapshot(rows))
            _ownedSource = rows;
        if (_ownedSource is not null || _openingRows is not null)
            _labelSnapshot = reusableLabels ?? new Dictionary<long, string>(labels);
    }

    // A cold (or resized) Summary needs both indexes of the same captured rows.
    // Keep the existing missing-price fold, and take its flags as the search
    // entries are created. No second source enumeration or FlagsOf calculation.
    internal static (CostSummarySearchIndex Search,CostMissingPriceIndex Missing) PrepareWithMissing(
        IReadOnlyList<CostSummaryRow> rows,IReadOnlyDictionary<long,string> labels,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var entries=new Entry[rows.Count];var index=0;
        var missing=new CostMissingPriceIndex(rows,token,(row,flags)=>
        {
            if(index>=entries.Length)throw new InvalidOperationException("Summary row count changed during index preparation.");
            entries[index++]=new(row,labels.GetValueOrDefault(row.SystemId,""),flags);
        });
        token.ThrowIfCancellationRequested();
        if(index!=entries.Length)throw new InvalidOperationException("Summary row count changed during index preparation.");
        return (new(GridSnapshotBuffer<Entry>.TakeArray(entries),rows,labels,null),missing);
    }

    private static Entry CreateEntry(CostSummaryRow row, string label) =>
        new(row, label, CostMissingPriceIndex.FlagsOf(row));

    /// <summary>Rebase onto the exact next immutable snapshot, keeping normalized
    /// entries for unchanged inputs. A true sameMissingFlags proves that
    /// the previous histogram and per-ID unions are still correct, including
    /// duplicate IDs. The old index remains safe for an in-flight search.</summary>
    public CostSummarySearchIndex Refresh(IReadOnlyList<CostSummaryRow> rows,
        IReadOnlyDictionary<long, string> labels, out bool sameMissingFlags,
        System.Threading.CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        sameMissingFlags = rows.Count == _entries.Count;
        if (!sameMissingFlags) return new(rows, labels, token);

        var sameLabels = _labelSnapshot is not null &&
            CostReadbackEquality.Mapping(_labelSnapshot, labels, token);
        var changed = sameLabels && _ownedSource is not null
            ? CostRowPreview.TryGetChangedIndices(_ownedSource, rows) : null;
        GridSnapshotBuffer<Entry>.Editor? next = null;
        foreach (var i in (IEnumerable<int>?)changed ?? Enumerable.Range(0, rows.Count))
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            var prior = _entries[i];
            var label = labels.GetValueOrDefault(row.SystemId, "");
            if (ReferenceEquals(row, prior.Row) && label == prior.SystemLabel) continue;

            var flags = CostMissingPriceIndex.FlagsOf(row);
            if (row.Id != prior.Row.Id || flags != prior.Missing)
                sameMissingFlags = false;
            next ??= _entries.Edit();
            next[i] = new(row, label, flags);
        }
        // A new owned list with identical entries can still be the exact
        // predecessor of the next edit. Retain its identity without cloning entries.
        if (next is null && (!CostRowPreview.IsOwnedSnapshot(rows) || ReferenceEquals(_ownedSource, rows)) &&
            (rows is not SqlServerCostSummary.OpeningRows || ReferenceEquals(_openingRows, rows) && sameLabels))
            return this;
        return new(next?.Freeze() ?? _entries, rows, labels, sameLabels ? _labelSnapshot : null);
    }

    // Filtered first paint needs both the exact native membership and the
    // labels used by the search (a label alone can create or remove a match).
    internal bool OwnsOpening(CostSummaryData data, IReadOnlyDictionary<long, string> labels,
        System.Threading.CancellationToken token) =>
        _openingRows is { } native && ReferenceEquals(data.Rows, native) && native.IsOwner(data) &&
        _labelSnapshot is not null && CostReadbackEquality.Mapping(_labelSnapshot, labels, token);

    // A cold owned SQL Summary already certified the contiguous system ranges while
    // finalizing precisely these rows. Never infer them from IDs or equal contents.
    private IEnumerable<Entry> SearchEntries(IReadOnlySet<long>? systems, CostSummaryData? owner,
        System.Threading.CancellationToken token)
    {
        if (owner is null || _openingRows is not { } native || !ReferenceEquals(owner.Rows, native) ||
            !native.IsOwner(owner) || systems is null || systems.Count > 64) return _entries;

        var ranges = new List<(int Start, int Count)>(systems.Count);
        var selected = 0;
        foreach (var system in systems)
        {
            token.ThrowIfCancellationRequested();
            var range = native.For(system);
            if (range.Count == 0) continue;
            selected += range.Count;
            if (selected > _entries.Count / 2) return _entries; // broad filter: sequential pages
            ranges.Add(range);
        }
        token.ThrowIfCancellationRequested();
        // Picker order is not document order (a parent may add more selected systems).
        if (ranges.Count > 1) ranges.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        return InSourceOrder();

        IEnumerable<Entry> InSourceOrder()
        {
            foreach (var (start, count) in ranges)
                for (var i = start; i < start + count; i++) yield return _entries[i];
        }
    }

    public IEnumerable<CostSummaryRow> Filter(string? query, IReadOnlySet<long>? systems,
        bool missingOnly, CostMissingPrice missingMask, System.Threading.CancellationToken token = default) =>
        Filter(query, systems, missingOnly, missingMask, token, owner: null);

    internal IEnumerable<CostSummaryRow> Filter(string? query, IReadOnlySet<long>? systems,
        bool missingOnly, CostMissingPrice missingMask, System.Threading.CancellationToken token, CostSummaryData? owner)
    {
        token.ThrowIfCancellationRequested();
        // Impossible filters must not scan the snapshot or tokenize the query.
        if (systems is { Count: 0 } ||
            (missingOnly && missingMask == CostMissingPrice.None)) yield break;

        var words = GridSearchQuery.Words(query);
        foreach (var entry in SearchEntries(systems, owner, token))
        {
            token.ThrowIfCancellationRequested();
            if (systems is not null && !systems.Contains(entry.Row.SystemId)) continue;
            if (missingOnly && (entry.Missing & missingMask) == 0) continue;
            if (GridSearchQuery.MatchesAll(words, entry.Row.Name, entry.SystemLabel, entry.Row.Supplier))
                yield return entry.Row;
        }
    }
}
