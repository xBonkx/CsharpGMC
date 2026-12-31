using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CostRowPreviewTests
{
    private sealed record Row(long Id, int Value);

    [Fact]
    public void OnlySelectedRowsAreTransformedInSourceOrder()
    {
        var rows = new[] { new Row(2, 1), new Row(1, 2), new Row(2, 3), new Row(3, 4) };
        var visited = new List<int>();
        var next = CostRowPreview.MapSelected(rows, new HashSet<long> { 1, 2 }, r => r.Id, r =>
        {
            visited.Add(r.Value);
            return r.Value == 2 ? r with { } : r with { Value = r.Value * 10 };
        });
        Assert.Equal(new[] { 1, 2, 3 }, visited);
        Assert.Equal(new[] { 10, 2, 30, 4 }, next.Select(r => r.Value));
        Assert.Same(rows[1], next[1]);
        Assert.Same(rows[3], next[3]);
        Assert.Equal(new[] { 1, 2, 3, 4 }, rows.Select(r => r.Value));
    }

    [Fact]
    public void EmptyAndUnchangedSelectionsKeepExactSource()
    {
        var rows = new[] { new Row(1, 2), new Row(2, 3) };
        Assert.Same(rows, CostRowPreview.MapSelected(rows, new HashSet<long>(),
            _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException()));
        Assert.Same(rows, CostRowPreview.MapSelected(rows, new HashSet<long> { 99 },
            r => r.Id, _ => throw new InvalidOperationException()));
        Assert.Same(rows, CostRowPreview.MapSelected(rows, new HashSet<long> { 1, 2 },
            r => r.Id, r => r with { }));
    }

    [Fact]
    public void DirectOwnedSuccessorProvesOnlyItsChangedSlots()
    {
        var original = Enumerable.Range(1, 5000).Select(i => new Row(i, i)).ToArray();
        var first = CostRowPreview.MapSelected(original, new HashSet<long> { 1 }, r => r.Id, r => r with { Value = 0 });
        var next = CostRowPreview.MapSelected(first, new HashSet<long> { 4000, 7 }, r => r.Id, r => r with { Value = -1 });
        Assert.Equal(new[] { 6, 3999 }, CostRowPreview.ChangedIndicesOrAll(first, next));
        Assert.Equal(5000, CostRowPreview.ChangedIndicesOrAll(original, first).Count());
        Assert.Equal(5000, CostRowPreview.ChangedIndicesOrAll(original, next).Count());
        Assert.Equal(5000, CostRowPreview.ChangedIndicesOrAll(first.ToArray(), next).Count());
        Assert.Empty(CostRowPreview.ChangedIndicesOrAll(next, next));
        Assert.Equal(7, first[6].Value);
        Assert.Equal(-1, next[6].Value);
        Assert.False(next is IList<Row>);
        original[6] = new Row(7, 999);
        Assert.Equal(7, first[6].Value);
    }

    [Fact]
    public void LargeOrSkippedPreviewUsesFullProofAndDuplicatesKeepAllChangedSlots()
    {
        var source = Enumerable.Range(1, 500).Select(i => new Row(i % 250, i)).ToArray();
        var first = CostRowPreview.MapSelected(source, new HashSet<long> { 1 }, r => r.Id, r => r with { Value = -1 });
        var next = CostRowPreview.MapSelected(first, new HashSet<long> { 2 }, r => r.Id, r => r with { Value = -2 });
        Assert.Equal(new[] { 1, 251 }, CostRowPreview.ChangedIndicesOrAll(first, next));
        var third = CostRowPreview.MapSelected(next, new HashSet<long> { 3 }, r => r.Id, r => r with { Value = -3 });
        Assert.Equal(500, CostRowPreview.ChangedIndicesOrAll(first, third).Count());
        var bulk = CostRowPreview.MapSelected(third, Enumerable.Range(1, 100).Select(i => (long)i).ToHashSet(),
            r => r.Id, r => r with { Value = 0 });
        Assert.Equal(500, CostRowPreview.ChangedIndicesOrAll(third, bulk).Count());
    }

    [Fact]
    public void IndexedSmallEditsVisitOnlySelectedSlotsInOrder()
    {
        var source = Enumerable.Range(1, 5000).Select(i => new Row(i % 2500, i)).ToArray();
        var visits = 0;
        Func<Row, long> identity = r => { visits++; return r.Id; };
        var first = CostRowPreview.MapSelectedById(source, new HashSet<long> { 2 }, identity, r => r with { Value = 0 });
        visits = 0;
        var projected = new List<int>();
        var next = CostRowPreview.MapSelectedById(first, new HashSet<long> { 2499, 3 }, identity, r =>
        {
            projected.Add(r.Value);
            return r with { Value = -1 };
        });
        Assert.Equal(new[] { 3, 2499, 2503, 4999 }, projected);
        Assert.Equal(8, visits); // one ID check before and after each changed row
        Assert.Equal(new[] { 2, 2498, 2502, 4998 }, CostRowPreview.ChangedIndicesOrAll(first, next));
        visits = 0;
        Assert.Same(next, CostRowPreview.MapSelectedById(next, new HashSet<long> { 99999 }, identity, r => throw new Exception()));
        Assert.Equal(0, visits);
    }

    [Fact]
    public void ChangedIdentityAndDifferentSelectorNeverReuseStaleIndex()
    {
        var source = Enumerable.Range(1, 2500).Select(i => new Row(i, i)).ToArray();
        Func<Row, long> identity = r => r.Id;
        var first = CostRowPreview.MapSelectedById(source, new HashSet<long> { 1 }, identity, r => r with { Value = 0 });
        var moved = CostRowPreview.MapSelectedById(first, new HashSet<long> { 2500 }, identity, r => r with { Id = 1 });
        var both = CostRowPreview.MapSelectedById(moved, new HashSet<long> { 1 }, identity, r => r with { Value = -2 });
        Assert.Equal(-2, both[0].Value);
        Assert.Equal(-2, both[^1].Value);
        var another = CostRowPreview.MapSelectedById(first, new HashSet<long> { 0 }, r => r.Value, r => r with { Value = 99 });
        Assert.Equal(99, another[0].Value);
        Assert.Equal(0, first[0].Value);
    }

    private sealed class ModuloComparer : IEqualityComparer<long>
    {
        public bool Equals(long x, long y) => x % 1000 == y % 1000;
        public int GetHashCode(long value) => (value % 1000).GetHashCode();
    }

    [Fact]
    public void CustomEqualityAndBulkSelectionRetainFullScanSemantics()
    {
        var source = Enumerable.Range(1, 3000).Select(i => new Row(i, i)).ToArray();
        Func<Row, long> identity = r => r.Id;
        var first = CostRowPreview.MapSelectedById(source, new HashSet<long> { 1 }, identity, r => r with { Value = 0 });
        var ids = new HashSet<long>(new[] { 2L }, new ModuloComparer());
        var next = CostRowPreview.MapSelectedById(first, ids, identity, r => r with { Value = -1 });
        Assert.Equal(new[] { 1, 1001, 2001 }, CostRowPreview.ChangedIndicesOrAll(first, next));
        var bulk = Enumerable.Range(1, 200).Select(i => (long)i).ToHashSet();
        Assert.Equal(CostRowPreview.MapSelected(next, bulk, identity, r => r with { Value = 99 }).ToArray(),
            CostRowPreview.MapSelectedById(next, bulk, identity, r => r with { Value = 99 }).ToArray());
    }

    [Fact]
    public void RepeatedIndexedEditsAcrossPageBoundariesKeepPriorViewsAndExactSlots()
    {
        var source = Enumerable.Range(0, 5000).Select(i => new Row(i, i)).ToArray();
        Func<Row, long> identity = r => r.Id;
        var first = CostRowPreview.MapSelectedById(source, new HashSet<long> { 0 }, identity, r => r with { Value = -1 });
        var next = CostRowPreview.MapSelectedById(first, new HashSet<long> { 255, 256, 4999 },
            identity, r => r with { Value = -2 });
        Assert.Equal(new[] { 255, 256, 4999 }, CostRowPreview.ChangedIndicesOrAll(first, next));
        Assert.Equal(-1, next[0].Value);
        Assert.Equal(-2, next[255].Value);
        Assert.Equal(-2, next[256].Value);
        Assert.Equal(-2, next[4999].Value);
        Assert.Equal(256, first[256].Value);
        Assert.Same(first[257], next[257]);
        Assert.Throws<InvalidOperationException>(() => CostRowPreview.MapSelectedById(next,
            new HashSet<long> { 0, 4999 }, identity, r => r.Id == 0 ? r with { Value = -3 } : throw new InvalidOperationException()));
        Assert.Equal(-1, next[0].Value);
        Assert.Equal(-2, next[4999].Value);
    }

    [Fact]
    public void FailedTransformNeverMutatesOriginal()
    {
        var rows = new[] { new Row(1, 2), new Row(2, 3) };
        Assert.Throws<InvalidOperationException>(() => CostRowPreview.MapSelected(rows,
            new HashSet<long> { 1, 2 }, r => r.Id,
            r => r.Id == 1 ? r with { Value = 9 } : throw new InvalidOperationException()));
        Assert.Equal(new[] { 2, 3 }, rows.Select(r => r.Value));
    }
    [Theory]
    [InlineData(300,1,false,false)]
    [InlineData(300,2,false,false)]
    [InlineData(300,32,false,false)]
    [InlineData(300,128,false,false)]
    [InlineData(2500,1,false,false)]
    [InlineData(2500,2,false,false)]
    [InlineData(2500,32,false,false)]
    [InlineData(2500,128,false,false)]
    [InlineData(2500,32,true,false)]
    [InlineData(2500,32,false,true)]
    [InlineData(2500,128,true,true)]
    public void UnindexedBatchLookupMatchesIndividualLookupsWithOneScanPerUnindexedSide(
        int count, int targets, bool indexedOriginal, bool indexedProjected)
    {
        var visits = 0;
        Func<Row, long> identity = r => { visits++; return r.Id; };
        IReadOnlyList<Row> original = Enumerable.Range(1, count).Select(i => new Row(i, i)).ToArray();
        IReadOnlyList<Row> projected = original.Select(row => row with { Value = -row.Value }).ToArray();
        if (indexedOriginal) original = CostRowPreview.OwnIndexedSnapshot(original, identity);
        if (indexedProjected) projected = CostRowPreview.OwnIndexedSnapshot(projected, identity);
        // Request descending distinct IDs to prove caller order and actual reference retention.
        var ordered = Enumerable.Range(1, targets).Select(i => (long)i).Reverse().ToArray();
        var ids = ordered.ToHashSet();
        visits = 0;
        var expected = new List<(Row? Before, Row? After)>();
        foreach (var id in ordered)
        {
            Assert.True(CostRowPreview.TryGetUniqueById(original, id, identity, out var before));
            Assert.True(CostRowPreview.TryGetUniqueById(projected, id, identity, out var after));
            expected.Add((before, after));
        }
        var unindexedSides = (indexedOriginal ? 0 : 1) + (indexedProjected ? 0 : 1);
        Assert.Equal(count * targets * unindexedSides, visits);
        visits = 0;
        var beforeMap = CostRowPreview.PrepareUnindexedUniqueLookup(original, ids, identity);
        var afterMap = CostRowPreview.PrepareUnindexedUniqueLookup(projected, ids, identity);
        Assert.Equal(indexedOriginal || targets == 1, beforeMap is null);
        Assert.Equal(indexedProjected || targets == 1, afterMap is null);
        Row? Find(IReadOnlyList<Row> rows, IReadOnlyDictionary<long, Row?>? map, long id)
        {
            if (map is not null) return map.GetValueOrDefault(id);
            Assert.True(CostRowPreview.TryGetUniqueById(rows, id, identity, out var row));
            return row;
        }
        for (var i = 0; i < ordered.Length; i++)
        {
            Assert.Same(expected[i].Before, Find(original, beforeMap, ordered[i]));
            Assert.Same(expected[i].After, Find(projected, afterMap, ordered[i]));
        }
        Assert.Equal(count * unindexedSides, visits);
    }

    [Fact]
    public void UnindexedBatchLookupRejectsDuplicatesMissingIdsAndNeverPublishesPartialCancellation()
    {
        var rows = new[] { new Row(2, 1), new Row(3, 2), new Row(1, 3), new Row(2, 4), new Row(2, 5), new Row(4, 6) };
        var ids = new HashSet<long> { 2, 99, 1, 3 };
        Func<Row,long> identity = r => r.Id;
        var lookup = CostRowPreview.PrepareUnindexedUniqueLookup(rows, ids, identity)!;
        Assert.Equal(3, lookup.Count);
        Assert.Null(lookup[2]);
        Assert.False(lookup.ContainsKey(99));
        Assert.False(lookup.ContainsKey(4));
        foreach (var id in ids)
        {
            var unique = CostRowPreview.TryGetUniqueById(rows, id, identity, out var row);
            Assert.Equal(unique, lookup.GetValueOrDefault(id) is not null);
            Assert.Same(row, lookup.GetValueOrDefault(id));
        }
        Assert.Null(CostRowPreview.PrepareUnindexedUniqueLookup(rows, new HashSet<long>(), identity));
        Assert.Null(CostRowPreview.PrepareUnindexedUniqueLookup(rows, new HashSet<long> { 1 }, identity));
        Assert.Null(CostRowPreview.PrepareUnindexedUniqueLookup(rows, new HashSet<long>(ids, new ModuloComparer()), identity));
        var indexed = CostRowPreview.OwnIndexedSnapshot(rows, identity);
        var otherSelector = CostRowPreview.PrepareUnindexedUniqueLookup(indexed, new HashSet<long> { 1, 4 }, r => r.Value)!;
        Assert.Same(indexed[0], otherSelector[1]);
        Assert.Same(indexed[3], otherSelector[4]);
        using var cts = new CancellationTokenSource();
        var visits = 0;
        Assert.Throws<OperationCanceledException>(() => CostRowPreview.PrepareUnindexedUniqueLookup(rows, ids, r =>
        {
            if (++visits == 3) cts.Cancel();
            return r.Id;
        }, cts.Token));
        Assert.Equal(3, visits);
        Assert.Throws<OperationCanceledException>(() => CostRowPreview.PrepareUnindexedUniqueLookup(rows, ids, identity, cts.Token));
    }

    [Fact]
    public void UniqueReadbackIdentityUsesStableIndexAndRejectsDuplicateTargets()
    {
        var source = Enumerable.Range(1, 5000).Select(i => new Row(i, i)).ToArray();
        source[4999] = new Row(1, 5000);
        var visits = 0;
        Func<Row, long> identity = r => { visits++; return r.Id; };
        var first = CostRowPreview.MapSelectedById(source, new HashSet<long> { 2 }, identity, r => r with { Value = 0 });
        visits = 0;
        Assert.False(CostRowPreview.HasMatchingIndex(source, identity));
        Assert.False(CostRowPreview.HasMatchingIndex(first, r => r.Value));
        Assert.True(CostRowPreview.HasMatchingIndex(first, identity));
        Assert.True(CostRowPreview.TryGetUniqueById(first, 4000, identity, out var unique));
        Assert.Same(first[3999], unique);
        Assert.False(CostRowPreview.TryGetUniqueById(first, 1, identity, out var duplicate));
        Assert.Null(duplicate);
        Assert.False(CostRowPreview.TryGetUniqueById(first, 99999, identity, out _));
        Assert.Equal(0, visits);
        Assert.True(CostRowPreview.TryGetUniqueById(first, 5000, r => r.Value, out var otherSelector));
        Assert.Same(first[4999], otherSelector);
        var moved = CostRowPreview.MapSelectedById(first, new HashSet<long> { 4000 }, identity, r => r with { Id = 1 });
        Assert.False(CostRowPreview.TryGetUniqueById(moved, 4000, identity, out _));
        Assert.False(CostRowPreview.TryGetUniqueById(moved, 1, identity, out _));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => CostRowPreview.TryGetUniqueById(first, 4000, identity, out _, cts.Token));
    }

}
