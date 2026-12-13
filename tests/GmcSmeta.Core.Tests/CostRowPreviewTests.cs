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
    public void FailedTransformNeverMutatesOriginal()
    {
        var rows = new[] { new Row(1, 2), new Row(2, 3) };
        Assert.Throws<InvalidOperationException>(() => CostRowPreview.MapSelected(rows,
            new HashSet<long> { 1, 2 }, r => r.Id,
            r => r.Id == 1 ? r with { Value = 9 } : throw new InvalidOperationException()));
        Assert.Equal(new[] { 2, 3 }, rows.Select(r => r.Value));
    }
}
