using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CostEditPreviewTests
{
    private sealed record Data(int Own, int Other);

    [Fact]
    public void ConfirmedChainReusesAlreadyComputedPreviews()
    {
        var calls = 0;
        var start = new Data(1, 2);
        var first = new CostEditPreview<Data>(d => { calls++; return d with { Own = 3 }; }, start, out var one);
        var second = new CostEditPreview<Data>(d => { calls++; return d with { Own = 4 }; }, one, out var two);
        Assert.Same(two, second.Apply(first.Apply(start)));
        Assert.Equal(2, calls);
        GC.KeepAlive(one);
    }

    [Fact]
    public void PendingReplayPreservesFifoAndForeignCells()
    {
        var start = new Data(1, 2);
        var first = new CostEditPreview<Data>(v => v with { Own = v.Own + 2 }, start, out var one);
        var second = new CostEditPreview<Data>(v => v with { Own = v.Own * 3 }, one, out var two);
        var pending = new[] { first, second };
        Assert.Same(two, CostEditPreview<Data>.ApplyPending(start, pending, v => v));
        var accepted = new Data(10, 99);
        Assert.Equal(new Data(36, 99), CostEditPreview<Data>.ApplyPending(accepted, pending, v => v));
        Assert.Same(accepted, CostEditPreview<Data>.ApplyPending(accepted,
            Array.Empty<CostEditPreview<Data>>(), v => v));
        GC.KeepAlive(one);
    }

    [Fact]
    public void NewAuthoritativeInputReplaysTransformAndKeepsForeignChanges()
    {
        var calls = 0;
        var start = new Data(1, 2);
        var edit = new CostEditPreview<Data>(d => { calls++; return d with { Own = 3 }; }, start, out var original);
        var foreign = start with { Other = 99 };
        Assert.Equal(new Data(3, 99), edit.Apply(foreign));
        Assert.NotSame(original, edit.Apply(start with { }));
        Assert.Equal(3, calls);
    }
}
