using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>
/// Search text and flags prepared once for an accepted cost summary snapshot.
/// Filtering retains the original row objects and their original order.
/// </summary>
public sealed class CostSummarySearchIndex
{
    private readonly GridSnapshotBuffer<Entry> _entries;
    // Keep provenance only for privately owned immutable preview lists.
    // Labels are copied so a caller mutating a dictionary cannot invalidate
    // the proof used to skip unchanged row slots.
    private readonly IReadOnlyList<CostSummaryRow>? _ownedSource;
    private readonly IReadOnlyDictionary<long, string>? _labelSnapshot;
    private readonly record struct Entry(CostSummaryRow Row, string SystemLabel, CostMissingPrice Missing);

    public CostSummarySearchIndex(IEnumerable<CostSummaryRow> rows, IReadOnlyDictionary<long, string> labels,
        System.Threading.CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        _entries = GridSnapshotBuffer<Entry>.TakeArray(rows.Select(row =>
        {
            token.ThrowIfCancellationRequested();
            return CreateEntry(row, labels.GetValueOrDefault(row.SystemId, ""));
        }).ToArray());
        if (rows is IReadOnlyList<CostSummaryRow> list && CostRowPreview.IsOwnedSnapshot(list))
        {
            _ownedSource = list;
            _labelSnapshot = new Dictionary<long, string>(labels);
        }
    }

    private CostSummarySearchIndex(GridSnapshotBuffer<Entry> entries, IReadOnlyList<CostSummaryRow> rows,
        IReadOnlyDictionary<long, string> labels, IReadOnlyDictionary<long, string>? reusableLabels)
    {
        _entries = entries;
        if (CostRowPreview.IsOwnedSnapshot(rows))
        {
            _ownedSource = rows;
            _labelSnapshot = reusableLabels ?? new Dictionary<long, string>(labels);
        }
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
        if (next is null && (!CostRowPreview.IsOwnedSnapshot(rows) || ReferenceEquals(_ownedSource, rows)))
            return this;
        return new(next?.Freeze() ?? _entries, rows, labels, sameLabels ? _labelSnapshot : null);
    }

    public IEnumerable<CostSummaryRow> Filter(string? query, IReadOnlySet<long>? systems,
        bool missingOnly, CostMissingPrice missingMask, System.Threading.CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        // Impossible filters must not scan the snapshot or tokenize the query.
        if (systems is { Count: 0 } ||
            (missingOnly && missingMask == CostMissingPrice.None)) yield break;

        var words = GridSearchQuery.Words(query);
        foreach (var entry in _entries)
        {
            token.ThrowIfCancellationRequested();
            if (systems is not null && !systems.Contains(entry.Row.SystemId)) continue;
            if (missingOnly && (entry.Missing & missingMask) == 0) continue;
            if (GridSearchQuery.MatchesAll(words, entry.Row.Name, entry.SystemLabel, entry.Row.Supplier))
                yield return entry.Row;
        }
    }
}
