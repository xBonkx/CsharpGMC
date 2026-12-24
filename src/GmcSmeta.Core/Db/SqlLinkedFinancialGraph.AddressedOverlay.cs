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

        internal Snapshot ProjectCell(SqlWriteChange change) => ProjectCells([change]);

        // A root quantity may change its number and its raw formula map atomically.
        // Freeze the exact bounded edge, not two weak intermediate snapshots.
        internal Snapshot ProjectCells(IReadOnlyList<SqlWriteChange> changes)
        {
            if (changes.Count is <1 or >2 || changes.Select(c=>c.Target).Distinct().Count()!=changes.Count)
                throw new ArgumentException("Exact one- or two-cell financial projection required.");
            var frozen=new SqlWriteChange[changes.Count];
            for(int i=0;i<changes.Count;i++)
            {
                var change=changes[i];
                if (!Cells.TryGetValue(change.Target, out var current) || !current.Equals(change.Expected) || change.Desired is null)
                    throw new SqlWriteDependencyException("Изменилась адресная ячейка финансового графа.");
                frozen[i]=change with {Expected=current};
            }
            return new(this,new AddressedCells(this,frozen));
        }
    }

    // Only Snapshot.ProjectCells can publish this map. The original, privately frozen map is
    // shared; a persistent index for edited values avoids a lookup/enumeration chain in a burst.
    private sealed class AddressedCells : IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>
    {
        private static readonly ImmutableDictionary<SqlWriteTarget, SqlWriteValue> Empty =
            ImmutableDictionary<SqlWriteTarget, SqlWriteValue>.Empty.WithComparers(null, ReferenceEqualityComparer.Instance);
        internal readonly IReadOnlyList<SqlWriteChange> Changes;
        private readonly WeakReference<Snapshot> source;
        private readonly IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> original;
        private readonly ImmutableDictionary<SqlWriteTarget, SqlWriteValue> replacements;

        internal AddressedCells(Snapshot before, SqlWriteChange[] changes)
        {
            source = new(before);
            Changes = Array.AsReadOnly(changes);
            var previous = before.Cells as AddressedCells;
            original = previous?.original ?? before.Cells;
            var values = previous?.replacements ?? Empty;
            foreach(var change in changes)
                values = ReferenceEquals(original[change.Target], change.Desired)
                    ? values.Remove(change.Target) : values.SetItem(change.Target, change.Desired);
            replacements=values;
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
    private static bool TryOverlayChanges(Snapshot before, Snapshot after,
        [NotNullWhen(true)] out IReadOnlyList<SqlWriteChange>? changes)
    {
        if (after.Cells is AddressedCells forward && forward.IsFrom(before)) { changes = forward.Changes; return true; }
        if (before.Cells is AddressedCells reverse && reverse.IsFrom(after))
        {
            changes=reverse.Changes.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected)).ToArray();
            return true;
        }
        changes=null;
        return false;
    }

    internal static bool IsExactCellChange(Snapshot before, Snapshot after, SqlWriteChange expected) =>
        TryOverlayChanges(before,after,out var actual) && actual.Count==1 && actual[0]==expected &&
        !expected.Expected.Equals(expected.Desired);

    internal static bool IsExactCellChanges(Snapshot before,Snapshot after,IReadOnlyList<SqlWriteChange> expected)
    {
        if(!TryOverlayChanges(before,after,out var actual) || actual.Count!=expected.Count ||
            !expected.Any(c=>!c.Expected.Equals(c.Desired)))return false;
        return expected.Select(c=>c.Target).Distinct().Count()==expected.Count && expected.All(actual.Contains);
    }
}
