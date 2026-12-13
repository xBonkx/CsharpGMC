using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GridSearchRequestSlotTests
{
    [Fact]
    public void PendingStateTracksOnlyTheCurrentOwnerBeforeAndAfterCancel()
    {
        var slot = new GridSearchRequestSlot();
        Assert.False(slot.IsPending);
        using var first = slot.Begin();
        Assert.True(slot.IsPending);
        bool? pendingDuringCancel = null;
        using var callback = first.Token.Register(() => pendingDuringCancel = slot.IsPending);
        using var next = slot.Begin();
        Assert.False(pendingDuringCancel ?? true);
        Assert.True(slot.IsPending);
        first.Dispose();
        Assert.True(slot.IsPending);
        next.Dispose();
        Assert.False(slot.IsPending);
        using var third = slot.Begin();
        slot.Cancel();
        Assert.False(slot.IsPending);
        Assert.True(third.Token.IsCancellationRequested);
    }

    [Fact]
    public void NewQueryCancelsOldAndOldCompletionCannotClearNew()
    {
        var slot = new GridSearchRequestSlot();
        using var first = slot.Begin();
        Assert.True(first.IsCurrent);
        using var latest = slot.Begin();
        Assert.True(first.Token.IsCancellationRequested);
        Assert.False(first.IsCurrent);
        Assert.True(latest.IsCurrent);

        first.Dispose();
        Assert.True(latest.IsCurrent);
        Assert.False(latest.Token.IsCancellationRequested);
    }

    [Fact]
    public void CancellationInvalidatesBeforeCallbacksAndAllowsRestart()
    {
        var slot = new GridSearchRequestSlot();
        using var first = slot.Begin();
        bool? currentDuringCancel = null;
        using var callback = first.Token.Register(() => currentDuringCancel = first.IsCurrent);
        slot.Cancel();
        slot.Cancel();
        Assert.False(currentDuringCancel ?? true);
        Assert.True(first.Token.IsCancellationRequested);
        Assert.False(first.IsCurrent);

        using var next = slot.Begin();
        Assert.True(next.IsCurrent);
        Assert.False(next.Token.IsCancellationRequested);
    }

    [Fact]
    public void CancelledLoadCannotFinishNewLoadOrCancelOtherTab()
    {
        var materials = new GridSearchRequestSlot();
        var summary = new GridSearchRequestSlot();
        using var old = materials.Begin();
        using var other = summary.Begin();
        materials.Cancel();
        using var next = materials.Begin();
        old.Dispose();
        old.Dispose();
        Assert.False(old.IsCurrent);
        Assert.True(old.Token.IsCancellationRequested);
        Assert.True(next.IsCurrent);
        Assert.True(other.IsCurrent);
        next.Dispose(); // explicit release before updating loading state
        Assert.False(next.IsCurrent);
        using var newest = materials.Begin();
        next.Dispose(); // implicit using disposal must not clear the new owner
        Assert.True(newest.IsCurrent);
        Assert.True(other.IsCurrent);
    }

    [Fact]
    public void CompletedRequestNoLongerOwnsPublicationAndSlotsAreIndependent()
    {
        var left = new GridSearchRequestSlot();
        var right = new GridSearchRequestSlot();
        using var first = left.Begin();
        using var other = right.Begin();
        first.Dispose();
        Assert.False(first.IsCurrent);
        left.Cancel();
        Assert.False(first.Token.IsCancellationRequested);
        Assert.True(other.IsCurrent);
        Assert.False(other.Token.IsCancellationRequested);
    }
}
