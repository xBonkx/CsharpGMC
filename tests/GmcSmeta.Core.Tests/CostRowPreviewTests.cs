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
    public void FailedTransformNeverMutatesOriginal()
    {
        var rows = new[] { new Row(1, 2), new Row(2, 3) };
        Assert.Throws<InvalidOperationException>(() => CostRowPreview.MapSelected(rows,
            new HashSet<long> { 1, 2 }, r => r.Id,
            r => r.Id == 1 ? r with { Value = 9 } : throw new InvalidOperationException()));
        Assert.Equal(new[] { 2, 3 }, rows.Select(r => r.Value));
    }
}
