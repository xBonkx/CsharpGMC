using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlAddressedGraphOverlayTests
{
    private static SqlWriteTarget Price(long id) => new(SqlWriteEntity.Position, id, "purchase_price");
    private static SqlWriteValue V(object? value) => SqlWriteValue.From(value);
    private static SqlWriteChange Inverse(SqlWriteChange c) => new(c.Target, c.Desired, c.Expected);

    [Fact]
    public void OverlaySharesFrozenKeysAndMatchesFullEnumerationAndReceiptInBothDirections()
    {
        var a = Price(1); var b = Price(2); var missing = Price(3);
        var map = new Dictionary<SqlWriteTarget, SqlWriteValue> { [a] = V(null), [b] = V(17d) };
        var basis = new SqlLinkedFinancialGraph.Snapshot(8, map);
        var first = new SqlWriteChange(a, V(null), V(20d));
        var after = basis.ProjectCell(first);
        map.Clear(); // a caller cannot mutate the basis or the overlay through the original dictionary
        var full = new SqlLinkedFinancialGraph.Snapshot(8, new Dictionary<SqlWriteTarget, SqlWriteValue> { [a] = V(20d), [b] = V(17d) });
        Assert.Same(basis.Cells.Keys, after.Cells.Keys);
        Assert.Equal(2, after.Cells.Count);
        Assert.Equal(full.Cells.Keys.ToArray(), after.Cells.Keys.ToArray());
        Assert.Equal(full.Cells.Values.ToArray(), after.Cells.Values.ToArray());
        Assert.Equal(full.Cells.ToArray(), after.Cells.ToArray());
        Assert.Equal(V(null), basis.Cells[a]);
        Assert.True(after.Cells.ContainsKey(a));
        Assert.True(after.Cells.TryGetValue(a, out var current));
        Assert.Equal(first.Desired, current);
        Assert.Same(basis.Cells[b], after.Cells[b]);
        Assert.False(after.Cells.ContainsKey(missing));
        Assert.False(after.Cells.TryGetValue(missing, out _));
        Assert.Throws<KeyNotFoundException>(() => after.Cells[missing]);
        Assert.False(after.Cells is IDictionary<SqlWriteTarget, SqlWriteValue>);
        Assert.Equal(SqlLinkedFinancialGraph.Digest(full), SqlLinkedFinancialGraph.Digest(after));
        Assert.True(SqlLinkedFinancialGraph.Same(after, full));
        Assert.False(SqlLinkedFinancialGraph.Same(basis, after));
        Assert.Equal(first, Assert.Single(SqlLinkedFinancialGraph.Changes(basis, after)));
        Assert.Equal(Inverse(first), Assert.Single(SqlLinkedFinancialGraph.Changes(after, basis)));
        Assert.True(SqlLinkedFinancialGraph.IsExactCellChange(basis, after, first));
        Assert.True(SqlLinkedFinancialGraph.IsExactCellChange(after, basis, Inverse(first)));
        Assert.False(SqlLinkedFinancialGraph.IsExactCellChange(basis, full, first));
        Assert.False(SqlLinkedFinancialGraph.IsExactCellChange(after, basis, first));
    }

    [Fact]
    public void BranchesAndLaterEditsCannotImpersonateAnImmediateChange()
    {
        var a = Price(1); var b = Price(2);
        var basis = new SqlLinkedFinancialGraph.Snapshot(8, new Dictionary<SqlWriteTarget, SqlWriteValue> { [a] = V(null), [b] = V(9d) });
        var ca = new SqlWriteChange(a, V(null), V(3d));
        var cb = new SqlWriteChange(b, V(9d), V(-0d));
        var one = basis.ProjectCell(ca); var sibling = basis.ProjectCell(ca); var two = one.ProjectCell(cb);
        Assert.False(SqlLinkedFinancialGraph.IsExactCellChange(sibling, two, cb));
        Assert.False(SqlLinkedFinancialGraph.IsExactCellChange(basis, two, ca));
        Assert.False(SqlLinkedFinancialGraph.IsExactCellChange(one, two, ca));
        Assert.True(SqlLinkedFinancialGraph.IsExactCellChange(one, two, cb));
        Assert.Equal(new[] {ca, cb}, SqlLinkedFinancialGraph.Changes(basis, two).ToArray());
        var undone = two.ProjectCell(Inverse(cb));
        Assert.True(SqlLinkedFinancialGraph.Same(one, undone));
        Assert.Equal(SqlLinkedFinancialGraph.Digest(one), SqlLinkedFinancialGraph.Digest(undone));
        Assert.Equal(V(9d), one.Cells[b]); Assert.Equal(V(-0d), two.Cells[b]);
        var noChange = new SqlWriteChange(a, V(3d), V(3d));
        var unchanged = one.ProjectCell(noChange);
        Assert.NotSame(one, unchanged);
        Assert.Empty(SqlLinkedFinancialGraph.Changes(one, unchanged));
        Assert.True(SqlLinkedFinancialGraph.Same(one, unchanged));
        Assert.False(SqlLinkedFinancialGraph.IsExactCellChange(one, unchanged, noChange));
        Assert.Throws<SqlWriteDependencyException>(() => basis.ProjectCell(new(Price(3), V(null), V(1d))));
        Assert.Throws<SqlWriteDependencyException>(() => one.ProjectCell(ca)); // stale
        Assert.Throws<SqlWriteDependencyException>(() => two.ProjectCell(new(b, V(+0d), V(1d)))); // bit-exact native scalar
    }

    [Fact]
    public void ThirtyAddressedEditsOn79000CellsDoNotAllocateFullGraphCopies()
    {
        var old = V(3d); var desired = V(19d);
        var cells = Enumerable.Range(1, 79000).ToDictionary(i => Price(i), _ => old);
        var graph = new SqlLinkedFinancialGraph.Snapshot(8, cells);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1; i <= 30; i++)
        {
            var c = new SqlWriteChange(Price(i), old, desired);
            var next = graph.ProjectCell(c);
            var exact = SqlLinkedFinancialGraph.IsExactCellChange(graph, next, c);
            var forward = SqlLinkedFinancialGraph.Changes(graph, next);
            var reverse = SqlLinkedFinancialGraph.Changes(next, graph);
            Assert.True(exact && forward.Count == 1 && reverse.Count == 1);
            graph = next;
        }
        // One 79k-cell dictionary copy alone exceeds this margin; no timing assumptions.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - start, 0L, 2_000_000L);
        Assert.Equal(desired, graph.Cells[Price(1)]); Assert.Equal(old, graph.Cells[Price(31)]);
    }

    [Fact]
    public void HundredExactRestCopyEdgesShareOneFrozenGraphAndKeepCanonicalOrder()
    {
        SqlWriteTarget Sale(long id)=>new(SqlWriteEntity.Position,id,"price");
        SqlWriteTarget Map(long id)=>new(SqlWriteEntity.Position,id,"formulas");
        var old=V(3d);var next=V(19d);var map=V("{}");
        var cells=Enumerable.Range(1,79000).ToDictionary(i=>Price(i),_=>old);
        for(int i=1;i<=100;i++){cells[Sale(i)]=old;cells[Sale(1000+i)]=old;cells[Map(i)]=map;}
        var basis=new SqlLinkedFinancialGraph.Snapshot(8,cells);var graph=basis;
        long start=GC.GetAllocatedBytesForCurrentThread();
        for(int i=1;i<=100;i++)
        {
            var a=new SqlWriteChange(Sale(i),old,next);var b=new SqlWriteChange(Sale(1000+i),old,next);
            var witness=new SqlWriteChange(Map(i),map,map);
            SqlWriteChange[] edge=[a,b,witness];
            var after=graph.ProjectAddressedRestCopyCells(edge);
            Assert.Same(basis.Cells.Keys,after.Cells.Keys);
            Assert.True(SqlLinkedFinancialGraph.IsExactCellChanges(graph,after,edge));
            Assert.True(SqlLinkedFinancialGraph.IsExactCellChanges(after,graph,edge.Select(Inverse).ToArray()));
            Assert.Equal(new[]{a,b},SqlLinkedFinancialGraph.Changes(graph,after));
            Assert.Equal(new[]{Inverse(a),Inverse(b)},SqlLinkedFinancialGraph.Changes(after,graph));
            graph=after;
        }
        // Bounded immutable edges, not one full 79k-cell copy per history step.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread()-start,0L,5_000_000L);
        Assert.Equal(next,graph.Cells[Sale(1)]);Assert.Equal(next,graph.Cells[Sale(1100)]);
        Assert.Equal(old,graph.Cells[Price(1)]);Assert.Equal(old,basis.Cells[Sale(1)]);
        var root=new SqlWriteChange(Sale(1),old,next);var copy=new SqlWriteChange(Sale(1001),old,next);
        var witness1=new SqlWriteChange(Map(1),map,map);
        Assert.Throws<SqlWriteDependencyException>(()=>basis.ProjectAddressedRestCopyCells([root,copy with {Desired=V(20d)},witness1]));
        Assert.Throws<SqlWriteDependencyException>(()=>basis.ProjectAddressedRestCopyCells([root,copy,new(Price(1),old,next)]));
        Assert.Throws<SqlWriteDependencyException>(()=>basis.ProjectAddressedRestCopyCells([root,copy,witness1,root]));
        Assert.Throws<SqlWriteDependencyException>(()=>graph.ProjectAddressedRestCopyCells([root,copy,witness1])); // stale
    }

    [Fact]
    public void NativeQuantityPairHasAnExactFrozenForwardAndInverseEdge()
    {
        var qty=new SqlWriteTarget(SqlWriteEntity.Position,1,"qty");
        var map=new SqlWriteTarget(SqlWriteEntity.Position,1,"formulas");
        var basis=new SqlLinkedFinancialGraph.Snapshot(8,new Dictionary<SqlWriteTarget,SqlWriteValue>
            {[qty]=V(2d),[map]=V("{\"qty\":\"=2\"}"),[Price(1)]=V(5d)});
        var a=new SqlWriteChange(qty,V(2d),V(3d));var b=new SqlWriteChange(map,basis.Cells[map],V("{}"));
        SqlWriteChange[] changes=[a,b];
        var after=basis.ProjectCells(changes);
        changes[0]=new(qty,V(2d),V(99d));
        Assert.Same(basis.Cells.Keys,after.Cells.Keys);
        Assert.True(SqlLinkedFinancialGraph.IsExactCellChanges(basis,after,[a,b]));
        Assert.True(SqlLinkedFinancialGraph.IsExactCellChanges(after,basis,[Inverse(a),Inverse(b)]));
        Assert.Equal(new[]{a,b},SqlLinkedFinancialGraph.Changes(basis,after));
        Assert.Equal(new[]{Inverse(a),Inverse(b)},SqlLinkedFinancialGraph.Changes(after,basis));
        Assert.False(SqlLinkedFinancialGraph.IsExactCellChange(basis,after,a));
        Assert.False(SqlLinkedFinancialGraph.IsExactCellChanges(basis,after,[a,a]));
        Assert.True(SqlLinkedFinancialGraph.Same(after,new SqlLinkedFinancialGraph.Snapshot(8,after.Cells.ToDictionary())));
        Assert.Equal(V(5d),after.Cells[Price(1)]);
    }

}
