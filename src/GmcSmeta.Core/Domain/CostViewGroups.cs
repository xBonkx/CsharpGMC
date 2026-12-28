using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Group the matched rows themselves. Tabs supply their own projection, financial totals and captions.</summary>
internal static class CostViewGroups
{
    // Published row lists are immutable snapshots. Build only the requested
    // mode on the preparation worker. A new list never inherits the old index.
    internal sealed class Membership<T, TKey>(Func<IEnumerable<T>, ILookup<TKey, T>> build)
    {
        private readonly ConditionalWeakTable<IReadOnlyList<T>, ILookup<TKey, T>> snapshots = new();

        internal IEnumerable<T> Members(IReadOnlyList<T> rows, TKey key) =>
            snapshots.GetValue(rows, source => build(source))[key];

        // Synchronous admission must not build an index on the UI thread.
        internal IEnumerable<T>? Existing(IReadOnlyList<T> rows, TKey key) =>
            snapshots.TryGetValue(rows, out var lookup) ? lookup[key] : null;
    }

    internal static readonly Membership<CostSummaryRow, long> SummarySystem =
        new(rows => rows.ToLookup(r => r.SystemId));
    internal static readonly Membership<CostSummaryRow, string> SummarySupplier =
        new(rows => rows.ToLookup(r => r.Supplier, StringComparer.Ordinal));
    internal static readonly Membership<CostSummaryRow, (string, string)> SummarySame =
        new(rows => rows.ToLookup(r => MaterialsMerge.IdentityKey(r.Name, r.Unit)));
    internal static readonly Membership<CostMaterialsPosition, (string, string)> MaterialsSame =
        new(rows => rows.Where(r => r.ParentId is null).ToLookup(r => MaterialsMerge.IdentityKey(r.Name, r.Unit)));
    internal static readonly Membership<CostMaterialsPosition, (string, string?, string)> MaterialsSupplierSame =
        new(rows => rows.Where(r => r.ParentId is null).ToLookup(r =>
        {
            var (name, unit) = MaterialsMerge.IdentityKey(r.Name, r.Unit);
            return (name, r.Supplier, unit);
        }));

    internal static IEnumerable<(string Key, List<T> Members)> BySupplier<T>(
        IEnumerable<T> rows, Func<T, string> supplier, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var groups = InFirstSeenOrder(rows, supplier, token);
        // Membership stays ordinal. Equal lowercase sort keys retain first encounter; unspecified is last.
        return groups.Count < 2 ? groups : groups.OrderBy(g => g.Key.Length == 0)
            .ThenBy(g => g.Key.ToLowerInvariant(), StringComparer.Ordinal);
    }

    internal static List<(TKey Key, List<T> Members)> InFirstSeenOrder<T, TKey>(
        IEnumerable<T> positions, Func<T, TKey> keySelector, CancellationToken token = default)
        where TKey : notnull => FoldInFirstSeenOrder(positions, keySelector,
            static (key, row) => (Key: key, Members: new List<T> { row }),
            static (group, row) => group.Members.Add(row), token);

    // Keep only the state the caller uses: raw members for Materials, a running record for Summary.
    internal static List<TGroup> FoldInFirstSeenOrder<T, TKey, TGroup>(IEnumerable<T> rows, Func<T, TKey> keyOf,
        Func<TKey, T, TGroup> first, Action<TGroup, T> append, CancellationToken token) where TKey : notnull
    {
        var indices = new Dictionary<TKey, int>();
        var groups = new List<TGroup>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var key = keyOf(row);
            ref var index = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(indices, key, out var exists);
            if (exists) append(groups[index], row);
            else
            {
                index = groups.Count;
                groups.Add(first(key, row));
            }
        }
        return groups;
    }
}
