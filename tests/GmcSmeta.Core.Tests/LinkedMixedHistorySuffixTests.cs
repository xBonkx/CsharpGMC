namespace GmcSmeta.Core.Tests;

public sealed class LinkedMixedHistorySuffixTests
{
    private sealed record Owner(string Token);
    private enum Input { Numeric, Text, Uncertified, Invalid }
    private sealed record Step(Input Input, Owner Owner);
    private static readonly Owner Current = new("current");
    private static readonly Owner Other = new("other");

    private static Step[] Make(int count, Input input, Owner? owner = null) =>
        Enumerable.Repeat(new Step(input, owner ?? Current), count).ToArray();

    private static LinkedMixedHistorySuffix.Entry<Owner>? Certified(Step step) => step.Input switch
    {
        Input.Numeric => new(step.Owner, LinkedMixedHistorySuffix.Kind.Numeric),
        Input.Text => new(step.Owner, LinkedMixedHistorySuffix.Kind.Text),
        Input.Invalid => new(step.Owner, (LinkedMixedHistorySuffix.Kind)0),
        _ => null
    };

    private static int Count(params Step[] history) =>
        LinkedMixedHistorySuffix.Count(history, Current, Certified);

    [Fact]
    public void ThirtyNumericAndNineTextRetainThirtyNineInEitherStackOrder()
    {
        Assert.Equal(39, Count([.. Make(30, Input.Numeric), .. Make(9, Input.Text)]));
        Assert.Equal(39, Count([.. Make(9, Input.Text), .. Make(30, Input.Numeric)]));
    }

    [Fact]
    public void EmptyNumericOnlyAndTextOnlyDoNotIncreaseLegacyAllowance()
    {
        Assert.Equal(0, Count());
        Assert.Equal(0, Count(Make(100, Input.Numeric)));
        Assert.Equal(0, Count(Make(9, Input.Text)));
        Assert.Equal(0, Count(Make(40, Input.Text)));
    }

    [Fact]
    public void OrdinaryEntryOrDifferentOwnerEndsTheContiguousSuffix()
    {
        Assert.Equal(0, Count([.. Make(30, Input.Numeric), .. Make(9, Input.Text), .. Make(1, Input.Uncertified)]));
        Assert.Equal(0, Count([.. Make(30, Input.Numeric), .. Make(1, Input.Text, Other)]));
        Assert.Equal(39, Count([.. Make(1, Input.Uncertified), .. Make(30, Input.Numeric), .. Make(9, Input.Text)]));
        Assert.Equal(39, Count([.. Make(1, Input.Text, Other), .. Make(30, Input.Numeric), .. Make(9, Input.Text)]));
        Assert.Equal(10, Count([.. Make(30, Input.Numeric), .. Make(1, Input.Uncertified), .. Make(1, Input.Numeric), .. Make(9, Input.Text)]));
        Assert.Equal(10, Count([.. Make(30, Input.Numeric), .. Make(1, Input.Numeric, Other), .. Make(1, Input.Numeric), .. Make(9, Input.Text)]));
        Assert.Equal(10, Count([.. Make(30, Input.Numeric), .. Make(1, Input.Invalid), .. Make(1, Input.Numeric), .. Make(9, Input.Text)]));
    }

    [Fact]
    public void OwnerComparisonUsesTheCompleteImmutableValueNotItsObjectReference()
    {
        Assert.Equal(2, Count([new(Input.Numeric, new Owner("current")), new(Input.Text, new Owner("current"))]));
        Assert.Equal(0, LinkedMixedHistorySuffix.Count([new Step(Input.Numeric, Current), new Step(Input.Text, Current)], Other, Certified));
    }

    [Fact]
    public void TenTextNeverSkipsTheOldestTextToRetainEarlierNumericEntries()
    {
        Assert.Equal(0, Count([.. Make(30, Input.Numeric), .. Make(10, Input.Text)]));
        Assert.Equal(39, Count([.. Make(1, Input.Text), .. Make(9, Input.Text), .. Make(30, Input.Numeric)]));
        Assert.Equal(10, Count([.. Make(30, Input.Numeric), .. Make(1, Input.Text), .. Make(1, Input.Numeric), .. Make(9, Input.Text)]));
    }

    [Fact]
    public void BoundedScanNeverExaminesAnEntryOlderThanThirtyNineSteps()
    {
        Step[] history = [.. Make(1000, Input.Numeric), .. Make(9, Input.Text)];
        int calls = 0;
        var count = LinkedMixedHistorySuffix.Count(history, Current, step =>
        {
            ++calls;
            return Certified(step);
        });
        Assert.Equal(39, count);
        Assert.Equal(39, calls);
    }
}
