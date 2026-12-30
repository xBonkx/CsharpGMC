using System.Collections;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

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
            checkedShapeCounts = source.KnownShapeCounts; // cardinalities only; never native provenance
            Cells = cells;
        }

        internal Snapshot ProjectCell(SqlWriteChange change) => ProjectCells([change]);

        // Linked membership is immutable at this owner/checkpoint. Share the
        // indexed evidence between the existing price-series capture and the
        // exact addressed proof. Only a structurally proven numeric/map edge
        // may inherit it; any membership/header/act change builds a new index.
        internal LinkedSaleTopology LinkedTopology(CancellationToken token=default)
        {
            token.ThrowIfCancellationRequested();
            if(linkedTopologies.TryGetValue(this,out var cached))return cached;
            if(Cells is AddressedCells edge && edge.Changes.All(c=>c.Target.Entity==SqlWriteEntity.Position &&
                c.Target.Field is "price" or "purchase_price" or "qty" or "formulas") &&
                edge.TryGetSource(out var previous) && linkedTopologies.TryGetValue(previous,out var retained))
                return linkedTopologies.GetValue(this,_=>retained);
            return linkedTopologies.GetValue(this,g=>LinkedSaleTopology.Build(g,token));
        }

        // A root quantity may change its number and its raw formula map atomically.
        // Freeze the exact bounded edge, not two weak intermediate snapshots.
        internal Snapshot ProjectCells(IReadOnlyList<SqlWriteChange> changes)
        {
            if (changes.Count is <1 or >2)
                throw new ArgumentException("Exact one- or two-cell financial projection required.");
            return ProjectCheckedCells(changes);
        }

        // A narrowly addressed root/rest-copy SALE may retain three cells from
        // the independently computed full canonical effect. This is structural
        // sharing only, never a native read or permission to write a stage.
        // Exact complete linked System Work group projection only. Does
        // not widen the ordinary one/two-cell projection.
        internal Snapshot ProjectLinkedSystemWorkCells(long system,string field,IReadOnlyList<SqlWriteChange> changes)
        {
            if(system<=0||field is not ("work_cost" or "work_sell")||changes.Count is <2 or >8||
                Cells.GetValueOrDefault(new(SqlWriteEntity.System,system,"contract_id"))?.MatchesNative(OwnerId)!=true||
                Cells.GetValueOrDefault(new(SqlWriteEntity.System,system,"stage_sys_src"))?.MatchesNative(null)!=true||
                Cells.GetValueOrDefault(new(SqlWriteEntity.Contract,OwnerId,"smr_mode"))?.MatchesNative("sum")!=true||
                changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Position||c.Target.Field!=field||
                    c.Expected.Value is not (null or double)||c.Desired.Value is not (null or double)||
                    c.Expected.Value is double old&&!double.IsFinite(old)||c.Desired.Value is double next&&!double.IsFinite(next))||
                !Cells.Where(p=>p.Key.Entity==SqlWriteEntity.Position&&p.Key.Field=="system_id"&&p.Value.MatchesNative(system))
                    .Select(p=>p.Key.Id).ToHashSet().SetEquals(changes.Select(c=>c.Target.Id)))
                throw new SqlWriteDependencyException("Complete linked System Work projection required.");
            return ProjectCheckedCells(changes);
        }

        internal Snapshot ProjectAddressedRestCopyCells(IReadOnlyList<SqlWriteChange> changes)
        {
            if(changes.Count!=3 || changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Position || c.Target.Field is not ("price" or "formulas")))
                throw new SqlWriteDependencyException("Exact rest-copy literal projection required.");
            var map=changes.SingleOrDefault(c=>c.Target.Field=="formulas");
            var root=map is null?null:changes.SingleOrDefault(c=>c.Target.Field=="price"&&c.Target.Id==map.Target.Id);
            var copy=map is null?null:changes.SingleOrDefault(c=>c.Target.Field=="price"&&c.Target.Id!=map.Target.Id);
            if(root is null || copy is null || !root.Expected.Equals(copy.Expected) ||
                !root.Desired.Equals(copy.Desired) || root.Expected.Equals(root.Desired))
                throw new SqlWriteDependencyException("Exact rest-copy literal edge required.");
            return ProjectCheckedCells(changes);
        }

        // Called only after the standalone system receipt has checked exact
        // current owner, membership and native pre/postimages. A transfer may
        // actually change more than two amounts, but can never alter membership.
        internal Snapshot ProjectSystemAmounts(IReadOnlyList<SqlWriteChange> changes)
        {
            if(changes.Count<1 || changes.Count>SqlSystemSmrTransfer.MaxAmountWitnessSystems+1 ||
                changes.Any(c=>c.Target switch
                {
                    {Entity:SqlWriteEntity.System,Field:"smr_amount"} =>
                        c.Expected.Value is not (null or double) || c.Desired.Value is not (null or double) ||
                        Cells.GetValueOrDefault(new(SqlWriteEntity.System,c.Target.Id,"contract_id"))?.MatchesNative(OwnerId)!=true ||
                        Cells.GetValueOrDefault(new(SqlWriteEntity.System,c.Target.Id,"stage_sys_src"))?.MatchesNative(null)!=true,
                    {Entity:SqlWriteEntity.Contract,Field:"smr_mode"} =>
                        c.Target.Id!=OwnerId || c.Expected.Value is not ("systems" or "sum" or "pos" or "percent") ||
                        c.Desired.Value is not ("systems" or "sum" or "pos" or "percent") ||
                        !c.Expected.MatchesNative("systems") && !c.Desired.MatchesNative("systems"),
                    _ => true
                }))
                throw new ArgumentException("Exact bounded standalone system projection required.");
            return ProjectCheckedCells(changes);
        }

        private Snapshot ProjectCheckedCells(IReadOnlyList<SqlWriteChange> changes)
        {
            if(changes.Select(c=>c.Target).Distinct().Count()!=changes.Count)
                throw new ArgumentException("Distinct financial projection targets required.");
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

    // Only Snapshot's checked projections can publish this map. The original, privately frozen map is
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
        internal bool TryGetSource([NotNullWhen(true)] out Snapshot? before)=>source.TryGetTarget(out before);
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

    private static readonly ConditionalWeakTable<Snapshot,LinkedSaleTopology> linkedTopologies=new();

    // Raw adjacency evidence only: the canonical stage-price and money
    // eligibility policies remain with their current consumers.
    internal sealed class LinkedSaleTopology
    {
        internal IReadOnlyList<(long Id,SqlWriteValue Source)> StageHeaders {get;}
        internal IReadOnlyList<(long Position,long Root)> Links {get;}
        internal IReadOnlySet<long> Parents {get;}
        internal IReadOnlySet<long> ActPositions {get;}
        internal IReadOnlySet<long> ProtectedOwners {get;}
        private readonly FrozenDictionary<long,IReadOnlyList<long>> incoming;

        private LinkedSaleTopology(List<(long Id,SqlWriteValue Source)> stages,List<(long Position,long Root)> links,
            HashSet<long> parents,HashSet<long> actPositions,HashSet<long> protectedOwners)
        {
            StageHeaders=stages.AsReadOnly();Links=links.AsReadOnly();Parents=parents.ToFrozenSet();
            ActPositions=actPositions.ToFrozenSet();ProtectedOwners=protectedOwners.ToFrozenSet();
            incoming=links.GroupBy(p=>p.Root).ToFrozenDictionary(g=>g.Key,
                g=>(IReadOnlyList<long>)Array.AsReadOnly(g.Select(p=>p.Position).ToArray()));
        }

        internal IReadOnlyList<long> Incoming(long root)=>incoming.GetValueOrDefault(root)??Array.Empty<long>();

        internal static LinkedSaleTopology Build(Snapshot graph,CancellationToken token)
        {
            var stages=new List<(long,SqlWriteValue)>();var links=new List<(long,long)>();
            var parents=new HashSet<long>();var actPositions=new HashSet<long>();var protectedOwners=new HashSet<long>();
            foreach(var (key,value) in graph.Cells)
            {
                token.ThrowIfCancellationRequested();
                if(key.Entity==SqlWriteEntity.Contract && key.Field=="stage_of" && key.Id!=graph.OwnerId)stages.Add((key.Id,value));
                else if(key.Entity==SqlWriteEntity.Position && key.Field=="parent_id" && value.Value is long parent)parents.Add(parent);
                else if(key.Entity==SqlWriteEntity.Position && key.Field=="stage_src" && value.Value is long root)links.Add((key.Id,root));
                else if(key.Entity==SqlWriteEntity.ActLine && key.Field=="position_id" && value.Value is long position)actPositions.Add(position);
                else if(key.Entity==SqlWriteEntity.Act && key.Field=="contract_id" && value.Value is long owner &&
                    (!graph.Cells.TryGetValue(new(SqlWriteEntity.Act,key.Id,"signed"),out var signed) || !signed.MatchesNative(false)))
                    protectedOwners.Add(owner);
            }
            return new(stages,links,parents,actPositions,protectedOwners);
        }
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
