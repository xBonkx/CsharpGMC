using System.Collections;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Copy-on-change projection of immutable cost rows, shared by
/// Materials and Summary. Preserve source order and all matching duplicate IDs;
/// a preview is never a write receipt or a substitute for SQL validation.</summary>
public static class CostRowPreview
{
    // Do not retain a chain of full arrays during rapid edits. Only the exact
    // preceding owned snapshot can prove that other slots are unchanged.
    // Unknown inputs (including external arrays/lists) always use a full scan.
    private const int SparseLimit = 128;
    private const int MinIndexedRows = 2500, MaxIndexedRows = 100_000;

    // Immutable once published in OwnedRows. Common case: one int per ID;
    // only actual duplicate IDs allocate additional lists. No row references.
    private sealed class IdIndex<T> where T : class
    {
        private readonly Func<T, long> _identity;
        private readonly Dictionary<long, int> _first;
        private Dictionary<long, List<int>>? _duplicates;

        internal IdIndex(Func<T, long> identity, int count)
        {
            _identity = identity;
            _first = new(count);
        }

        internal bool Matches(Func<T, long> identity) => ReferenceEquals(_identity, identity);

        internal void Add(long id, int index)
        {
            if (_first.TryAdd(id, index)) return;
            _duplicates ??= new();
            if (!_duplicates.TryGetValue(id, out var extra))
                _duplicates.Add(id, extra = new());
            extra.Add(index);
        }

        internal bool TryFindUnique(long id, out int index) =>
            _first.TryGetValue(id, out index) && !(_duplicates?.ContainsKey(id) ?? false);

        internal IReadOnlyList<int>? Select(IReadOnlySet<long> ids)
        {
            // Only default equality is proved by this index. Custom sets
            // and large selections keep their original Contains semantics.
            if (ids is not HashSet<long> set || !ReferenceEquals(set.Comparer, EqualityComparer<long>.Default)
                || ids.Count > SparseLimit) return null;
            var result = new List<int>(ids.Count);
            foreach (var id in ids)
            {
                if (!_first.TryGetValue(id, out var first)) continue;
                result.Add(first);
                if (_duplicates?.TryGetValue(id, out var extra) == true)
                {
                    if (extra.Count > SparseLimit - result.Count) return null;
                    result.AddRange(extra);
                }
                if (result.Count > SparseLimit) return null;
            }
            result.Sort(); // preserve original order even for duplicate IDs
            return result;
        }
    }

    private sealed class OwnedRows<T> : IReadOnlyList<T> where T : class
    {
        private readonly GridSnapshotBuffer<T> _rows;
        private readonly WeakReference<OwnedRows<T>>? _previous;
        private readonly IReadOnlyList<int>? _changed;
        internal IdIndex<T>? Index { get; }

        internal OwnedRows(GridSnapshotBuffer<T> rows, OwnedRows<T>? previous, List<int>? changed, IdIndex<T>? index)
        {
            _rows = rows;
            Index = index;
            if (previous is not null && changed is not null)
            {
                _previous = new(previous);
                _changed = changed.AsReadOnly();
            }
        }

        public int Count => _rows.Count;
        public T this[int index] => _rows[index];
        public IEnumerator<T> GetEnumerator() => _rows.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        internal GridSnapshotBuffer<T>.Editor Edit() => _rows.Edit();
        internal IReadOnlyList<int>? ChangesFrom(IReadOnlyList<T> previous) =>
            _previous is not null && _previous.TryGetTarget(out var source) &&
            ReferenceEquals(previous, source) ? _changed : null;
    }

    public static IReadOnlyList<T> MapSelected<T>(IReadOnlyList<T> rows, IReadOnlySet<long> ids,
        Func<T, long> identity, Func<T, T> project) where T : class =>
        MapSelectedCore(rows, ids, identity, project, indexStableIds: false);

    // For a verified projection which also needs exact selected references:
    // report the actual buffer row, including a retained equal/no-op row.
    internal static IReadOnlyList<T> MapSelected<T>(IReadOnlyList<T> rows, IReadOnlySet<long> ids,
        Func<T, long> identity, Func<T, T> project, Action<T,T>? selectedRow) where T : class =>
        MapSelectedCore(rows,ids,identity,project,indexStableIds:false,selectedRow:selectedRow);

    // Only domain adapters with a stable, pure ID selector opt in. The same
    // delegate instance must be used for every edit to share the index.
    internal static IReadOnlyList<T> MapSelectedById<T>(IReadOnlyList<T> rows, IReadOnlySet<long> ids,
        Func<T, long> identity, Func<T, T> project) where T : class =>
        MapSelectedCore(rows, ids, identity, project, indexStableIds: true);

    // Build the immutable row buffer and shared index once at a confirmed
    // bootstrap, not on every poll. The caller owns the source until return.
    internal static IReadOnlyList<T> OwnIndexedSnapshot<T>(IReadOnlyList<T> rows,
        Func<T, long> identity, CancellationToken token = default) where T : class
    {
        token.ThrowIfCancellationRequested();
        if (rows is OwnedRows<T> owned && owned.Index is { } cached && cached.Matches(identity))
            return rows;
        if (rows.Count > MaxIndexedRows) throw new ArgumentOutOfRangeException(nameof(rows));
        var index = new IdIndex<T>(identity, rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            index.Add(identity(rows[i]), i);
        }
        var buffer = GridSnapshotBuffer<T>.CopyFrom(rows);
        token.ThrowIfCancellationRequested();
        return new OwnedRows<T>(buffer, null, null, index);
    }

    private static IdIndex<T>? MatchingIndex<T>(IReadOnlyList<T> rows, Func<T, long> identity) where T : class =>
        rows is OwnedRows<T> { Index: { } index } && index.Matches(identity) ? index : null;

    internal static bool HasMatchingIndex<T>(IReadOnlyList<T> rows, Func<T, long> identity) where T : class =>
        MatchingIndex(rows, identity) is not null;

    // An upper bound, not a uniqueness or membership proof. The caller still checks its
    // targets. The same sparse selector as MapSelectedById preserves every duplicate in
    // source order. Never retain or build another index for an unowned/large selection.
    internal static IEnumerable<T> IndexedCandidatesOrAll<T>(IReadOnlyList<T> rows, IReadOnlySet<long> ids,
        Func<T, long> identity) where T : class =>
        MatchingIndex(rows, identity)?.Select(ids) is { } selected ? selected.Select(i => rows[i]) : rows;

    // A SQL readback must reject ambiguous identities, unlike a preview that
    // deliberately maps every duplicate. Reuse an existing stable index only
    // when the selector is the exact one used to build it.
    internal static bool TryGetUniqueById<T>(IReadOnlyList<T> rows, long id, Func<T, long> identity,
        out T? row, CancellationToken token = default) where T : class
    {
        token.ThrowIfCancellationRequested();
        row = null;
        if (MatchingIndex(rows, identity) is { } cached)
        {
            if (!cached.TryFindUnique(id, out var index)) return false;
            row = rows[index];
            return true;
        }
        foreach (var candidate in rows)
        {
            token.ThrowIfCancellationRequested();
            if (identity(candidate) != id) continue;
            if (row is not null) { row = null; return false; }
            row = candidate;
        }
        return row is not null;
    }

    // Detached batch display only. Keep the singleton and exact owned-index
    // lookup paths; on an unindexed snapshot scan once for the requested IDs.
    // Missing IDs are absent, while a null value permanently marks duplicates.
    // The local map is never retained as a new snapshot or native write proof.
    internal static IReadOnlyDictionary<long, T?>? PrepareUnindexedUniqueLookup<T>(IReadOnlyList<T> rows,
        HashSet<long> ids, Func<T, long> identity, CancellationToken token = default) where T : class
    {
        if (ids.Count <= 1 || !ReferenceEquals(ids.Comparer, EqualityComparer<long>.Default) ||
            MatchingIndex(rows, identity) is not null) return null;
        token.ThrowIfCancellationRequested();
        var result = new Dictionary<long, T?>(Math.Min(rows.Count, ids.Count));
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var id = identity(row);
            if (ids.Contains(id) && !result.TryAdd(id, row)) result[id] = null;
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static IReadOnlyList<T> MapSelectedCore<T>(IReadOnlyList<T> rows, IReadOnlySet<long> ids,
        Func<T, long> identity, Func<T, T> project, bool indexStableIds,Action<T,T>? selectedRow=null) where T : class
    {
        if (ids.Count == 0 || rows.Count == 0) return rows;
        GridSnapshotBuffer<T>.Editor? next = null;
        var owned = rows as OwnedRows<T>;
        List<int>? changed = owned is null ? null : new();
        var index = indexStableIds ? MatchingIndex(rows, identity) : null;
        var selected = index?.Select(ids);
        var buildIndex = indexStableIds && index is null && ids.Count <= SparseLimit &&
            rows.Count >= MinIndexedRows && rows.Count <= MaxIndexedRows;
        IdIndex<T>? builder = null;
        var comparer = EqualityComparer<T>.Default;
        foreach (var i in (IEnumerable<int>?)selected ?? Enumerable.Range(0, rows.Count))
        {
            var old = rows[i];
            var oldId = identity(old);
            var updated = old;
            if (ids.Contains(oldId))
            {
                var projected = project(old);
                if (!comparer.Equals(old, projected) || !SameNativeInputs(old, projected))
                {
                    next ??= owned?.Edit() ?? GridSnapshotBuffer<T>.CopyFrom(rows).Edit();
                    next[i] = updated = projected;
                    if (changed is not null)
                    {
                        if (changed.Count < SparseLimit) changed.Add(i);
                        else changed = null;
                    }

                    // A transform changing ID invalidates a reused index;
                    // never let it redirect a later edit to an old slot.
                    if (index is not null && identity(updated) != oldId) index = null;
                    if (buildIndex && builder is null)
                    {
                        builder = new(identity, rows.Count);
                        // No allocation on no-op. The first changed row is
                        // the point at which the original scan builds a map.
                        for (var j = 0; j < i; j++) builder.Add(identity(next[j]), j);
                    }
                }
                selectedRow?.Invoke(old,updated);
            }
            if (builder is not null)
                builder.Add(ReferenceEquals(old, updated) ? oldId : identity(updated), i);
        }
        return next is null ? rows : new OwnedRows<T>(next.Freeze(), owned, changed, builder ?? index);
    }

    // Display equality intentionally ignores raw SQL operands. Do not retain the old
    // authoritative row when an equal-decimal pending projection has lost its witness.
    private static bool SameNativeInputs<T>(T before, T after) where T : class =>
        ReferenceEquals(before, after) || ((before, after) switch
        {
            (CostMaterialsPosition a, CostMaterialsPosition b) => a.SameNativeInputs(b),
            (CostSummaryRow a, CostSummaryRow b) => a.SameNativeInputs(b),
            _ => true,
        });

    /// <summary>Candidate changed slots in original order. Only a direct
    /// immutable copy-on-change successor can skip the full comparison.
    /// Callers must still validate their structural and financial rules.</summary>
    internal static IEnumerable<int> ChangedIndicesOrAll<T>(
        IReadOnlyList<T> previous, IReadOnlyList<T> next) where T : class
    {
        return (IEnumerable<int>?)TryGetChangedIndices(previous, next) ?? Enumerable.Range(0, next.Count);
    }

    internal static IReadOnlyList<int>? TryGetChangedIndices<T>(
        IReadOnlyList<T> previous, IReadOnlyList<T> next) where T : class =>
        ReferenceEquals(previous, next) ? Array.Empty<int>() :
        (next as OwnedRows<T>)?.ChangesFrom(previous);

    internal static bool IsOwnedSnapshot<T>(IReadOnlyList<T> rows) where T : class =>
        rows is OwnedRows<T>;
}
