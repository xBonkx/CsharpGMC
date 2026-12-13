using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GridSnapshotBufferTests
{
    [Fact]
    public void SparseChangesShareUntouchedPagesAndKeepEverySnapshotIndependent()
    {
        var original = Enumerable.Range(0, 5000).ToArray();
        var before = GridSnapshotBuffer<int>.CopyFrom(original);
        var edit = before.Edit();
        edit[0] = -1;
        edit[255] = -2; // same page, including its boundary
        edit[4999] = -3; // partial final page
        var after = edit.Freeze();
        Assert.Equal(18, before.SharedPageCount(after)); // 20 pages, two touched
        Assert.Equal(original, before.ToArray());
        var expected = original.ToArray();
        expected[0] = -1; expected[255] = -2; expected[4999] = -3;
        Assert.Equal(expected, after.ToArray());
        Assert.Throws<InvalidOperationException>(() => { edit[0] = 77; });
        Assert.Throws<InvalidOperationException>(() => edit.Freeze());
        original[256] = 99;
        Assert.Equal(256, after[256]);

        var secondEdit = after.Edit();
        secondEdit[256] = -4;
        var third = secondEdit.Freeze();
        Assert.Equal(19, after.SharedPageCount(third));
        Assert.Equal(17, before.SharedPageCount(third));
        Assert.Equal(256, after[256]);
        Assert.Equal(-4, third[256]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2499)]
    [InlineData(2500)]
    [InlineData(100001)]
    public void BoundarySizesPreserveOrderAndBounds(int count)
    {
        var values = Enumerable.Range(0, count).ToArray();
        var snapshot = GridSnapshotBuffer<int>.TakeArray(values);
        Assert.Equal(count, snapshot.Count);
        Assert.Equal(Enumerable.Range(0, count), snapshot);
        Assert.Throws<ArgumentOutOfRangeException>(() => snapshot[-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => snapshot[count]);
        if (count == 0) return;
        var editor = snapshot.Edit();
        editor[count - 1] = -1;
        var next = editor.Freeze();
        Assert.Equal(count - 1, snapshot[count - 1]);
        Assert.Equal(-1, next[count - 1]);
        Assert.Equal(Enumerable.Range(0, count - 1), next.Take(count - 1));
    }

    [Fact]
    public void ExactComparisonVisitsOnlyChangedPagesAndStillChecksCancellation()
    {
        var before = GridSnapshotBuffer<int>.CopyFrom(Enumerable.Range(0, 2501).ToArray());
        var editor = before.Edit();
        editor[2500] = 2500; // a private copy with identical values on last page
        var equal = editor.Freeze();
        var comparisons = 0;
        Assert.True(before.SameValues(equal, (a, b) => { comparisons++; return a == b; }));
        Assert.Equal(197, comparisons);
        var changed = equal.Edit();
        changed[2500] = -1;
        Assert.False(before.SameValues(changed.Freeze(), (a, b) => a == b));
        Assert.False(before.SameValues(GridSnapshotBuffer<int>.CopyFrom(new[] { 1 }), (a, b) => a == b));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => before.SameValues(before, (a, b) => a == b, cancel.Token));
    }

    [Fact]
    public void AbandonedEditorNeverChangesSourceAndSeparateEditorsCannotInterfere()
    {
        var snapshot = GridSnapshotBuffer<int>.CopyFrom(Enumerable.Range(0, 5000).ToArray());
        var abandoned = snapshot.Edit();
        abandoned[300] = -1;
        var other = snapshot.Edit();
        other[301] = -2;
        var next = other.Freeze();
        Assert.Equal(300, snapshot[300]);
        Assert.Equal(301, snapshot[301]);
        Assert.Equal(300, next[300]);
        Assert.Equal(-2, next[301]);
        Assert.Equal(19, snapshot.SharedPageCount(next));
    }
}
