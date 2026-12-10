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
