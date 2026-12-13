using System.Collections;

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

    private sealed class OwnedRows<T> : IReadOnlyList<T> where T : class
    {
        private readonly T[] _rows;
        private readonly WeakReference<OwnedRows<T>>? _previous;
        private readonly IReadOnlyList<int>? _changed;

        internal OwnedRows(T[] rows, OwnedRows<T>? previous, List<int>? changed)
        {
            _rows = rows;
            if (previous is not null && changed is not null)
            {
                _previous = new(previous);
                _changed = changed.AsReadOnly();
            }
        }

        public int Count => _rows.Length;
        public T this[int index] => _rows[index];
        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_rows).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        internal T[] Copy() => (T[])_rows.Clone();
        internal IReadOnlyList<int>? ChangesFrom(IReadOnlyList<T> previous) =>
            _previous is not null && _previous.TryGetTarget(out var source) &&
            ReferenceEquals(previous, source) ? _changed : null;
    }

    public static IReadOnlyList<T> MapSelected<T>(IReadOnlyList<T> rows, IReadOnlySet<long> ids,
        Func<T, long> identity, Func<T, T> project) where T : class
    {
        if (ids.Count == 0 || rows.Count == 0) return rows;
        T[]? next = null;
        var owned = rows as OwnedRows<T>;
        List<int>? changed = owned is null ? null : new();
        var comparer = EqualityComparer<T>.Default;
        for (var i = 0; i < rows.Count; i++)
        {
            var old = rows[i];
            if (!ids.Contains(identity(old))) continue;
            var updated = project(old);
            if (comparer.Equals(old, updated)) continue;
            next ??= owned?.Copy() ?? rows.ToArray();
            next[i] = updated;
            if (changed is not null)
            {
                if (changed.Count < SparseLimit) changed.Add(i);
                else changed = null;
            }
        }
        return next is null ? rows : new OwnedRows<T>(next, owned, changed);
    }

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
