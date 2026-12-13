using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>
/// Search text and flags prepared once for an accepted cost summary snapshot.
/// Filtering retains the original row objects and their original order.
/// </summary>
public sealed class CostSummarySearchIndex
{
    private readonly Entry[] _entries;
    private readonly record struct Entry(CostSummaryRow Row, string SystemLabel, CostMissingPrice Missing);

    public CostSummarySearchIndex(IEnumerable<CostSummaryRow> rows, IReadOnlyDictionary<long, string> labels,
        System.Threading.CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        _entries = rows.Select(row =>
        {
            token.ThrowIfCancellationRequested();
            return CreateEntry(row, labels.GetValueOrDefault(row.SystemId, ""));
        }).ToArray();
    }

    private CostSummarySearchIndex(Entry[] entries) => _entries = entries;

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
        sameMissingFlags = rows.Count == _entries.Length;
        if (!sameMissingFlags) return new(rows, labels, token);

        Entry[]? next = null;
        for (var i = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i];
            var prior = _entries[i];
            var label = labels.GetValueOrDefault(row.SystemId, "");
            if (ReferenceEquals(row, prior.Row) && label == prior.SystemLabel) continue;

            var flags = CostMissingPriceIndex.FlagsOf(row);
            if (row.Id != prior.Row.Id || flags != prior.Missing)
                sameMissingFlags = false;
            next ??= (Entry[])_entries.Clone();
            next[i] = new(row, label, flags);
        }
        return next is null ? this : new(next);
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
