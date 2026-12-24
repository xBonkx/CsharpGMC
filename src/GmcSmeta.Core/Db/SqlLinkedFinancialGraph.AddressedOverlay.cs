using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace GmcSmeta.Core.Db;

internal static partial class SqlLinkedFinancialGraph
{
    internal sealed partial class Snapshot
    {
        // This is a projection, never a native SQL read, even for an equal replacement.
        private Snapshot(Snapshot source, AddressedCells cells)
        {
            OwnerId = source.OwnerId;
            hasOtherContract = source.hasOtherContract; // same immutable set of keys
            Cells = cells;
        }

        internal Snapshot ProjectCell(SqlWriteChange change)
        {
            if (!Cells.TryGetValue(change.Target, out var current) || !current.Equals(change.Expected) || change.Desired is null)
                throw new SqlWriteDependencyException("Изменилась адресная ячейка финансового графа.");
            return new(this, new AddressedCells(this, change with { Expected = current }));
        }
    }

    // Only Snapshot.ProjectCell can publish this map. The original, privately frozen map is
    // shared; a persistent index for edited values avoids a lookup/enumeration chain in a burst.
    private sealed class AddressedCells : IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>
    {
        private static readonly ImmutableDictionary<SqlWriteTarget, SqlWriteValue> Empty =
            ImmutableDictionary<SqlWriteTarget, SqlWriteValue>.Empty.WithComparers(null, ReferenceEqualityComparer.Instance);
        internal readonly SqlWriteChange Change;
        private readonly WeakReference<Snapshot> source;
        private readonly IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> original;
        private readonly ImmutableDictionary<SqlWriteTarget, SqlWriteValue> replacements;

        internal AddressedCells(Snapshot before, SqlWriteChange change)
        {
            source = new(before);
            Change = change;
            var previous = before.Cells as AddressedCells;
            original = previous?.original ?? before.Cells;
            var values = previous?.replacements ?? Empty;
            replacements = ReferenceEquals(original[change.Target], change.Desired)
                ? values.Remove(change.Target) : values.SetItem(change.Target, change.Desired);
        }

        internal bool IsFrom(Snapshot before) => source.TryGetTarget(out var parent) && ReferenceEquals(parent, before);
        public int Count => original.Count;
        public IEnumerable<SqlWriteTarget> Keys => original.Keys;
        public IEnumerable<SqlWriteValue> Values => this.Select(p => p.Value);
        public SqlWriteValue this[SqlWriteTarget key] => replacements.TryGetValue(key, out var value) ? value : original[key];
        public bool ContainsKey(SqlWriteTarget key) => original.ContainsKey(key);
        public bool TryGetValue(SqlWriteTarget key, [MaybeNullWhen(false)] out SqlWriteValue value) =>
            replacements.TryGetValue(key, out value) || original.TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<SqlWriteTarget, SqlWriteValue>> GetEnumerator()
        {
            foreach (var pair in original)
                yield return replacements.TryGetValue(pair.Key, out var value) ? new(pair.Key, value) : pair;
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // A structural certificate requires the actual parent reference, not a matching scalar,
    // owner, digest or count. The reverse edge is valid for this command's own inverse.
    private static bool TryOverlayChange(Snapshot before, Snapshot after, [NotNullWhen(true)] out SqlWriteChange? change)
    {
        if (after.Cells is AddressedCells forward && forward.IsFrom(before)) { change = forward.Change; return true; }
        if (before.Cells is AddressedCells reverse && reverse.IsFrom(after))
        {
            var c = reverse.Change;
            change = new(c.Target, c.Desired, c.Expected);
            return true;
        }
        change = null;
        return false;
    }

    internal static bool IsExactCellChange(Snapshot before, Snapshot after, SqlWriteChange expected) =>
        TryOverlayChange(before, after, out var actual) && actual == expected && !actual.Expected.Equals(actual.Desired);
}
