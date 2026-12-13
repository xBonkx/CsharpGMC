using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GridProjectionSlotTests
{
    [Fact]
    public void MultipleRequestsPublishLatestStateOnce()
    {
        var slot = new GridProjectionSlot();
        var queue = new Queue<Action>();
        var state = 0;
        var seen = new List<int>();
        for (var i = 1; i <= 2500; i++)
        {
            state = i;
            slot.Schedule(queue.Enqueue, () => seen.Add(state));
        }
        Assert.True(slot.IsPending);
        Assert.Single(queue);
        queue.Dequeue()();
        Assert.False(slot.IsPending);
        Assert.Equal(new[] { 2500 }, seen);
    }

    [Fact]
    public void TabsAreIndependentAndPublicationCanQueueAnotherUpdate()
    {
        var queue = new Queue<Action>();
        var a = new GridProjectionSlot();
        var b = new GridProjectionSlot();
        var seen = new List<string>();
        a.Schedule(queue.Enqueue, () =>
        {
            Assert.False(a.IsPending);
            seen.Add("a");
            a.Schedule(queue.Enqueue, () => seen.Add("a2"));
        });
        b.Schedule(queue.Enqueue, () => seen.Add("b"));
        queue.Dequeue()();
        Assert.True(a.IsPending);
        Assert.True(b.IsPending);
        queue.Dequeue()();
        queue.Dequeue()();
        Assert.Equal(new[] { "a", "b", "a2" }, seen);
        Assert.False(a.IsPending);
        Assert.False(b.IsPending);
    }

    [Fact]
    public void FailedPostDoesNotBlockNextRequestOrLetOldCallbackPublish()
    {
        var slot = new GridProjectionSlot();
        var queue = new Queue<Action>();
        var seen = 0;
        Assert.Throws<InvalidOperationException>(() => slot.Schedule(action =>
        {
            queue.Enqueue(action);
            throw new InvalidOperationException();
        }, () => seen = -1));
        Assert.False(slot.IsPending);
        slot.Schedule(queue.Enqueue, () => seen = 1);
        queue.Dequeue()();
        Assert.True(slot.IsPending);
        Assert.Equal(0, seen);
        queue.Dequeue()();
        Assert.Equal(1, seen);
    }

    [Fact]
    public void FailedPublicationReleasesSlot()
    {
        var slot = new GridProjectionSlot();
        var queue = new Queue<Action>();
        slot.Schedule(queue.Enqueue, () => throw new InvalidOperationException());
        Assert.Throws<InvalidOperationException>(() => queue.Dequeue()());
        Assert.False(slot.IsPending);
        slot.Schedule(queue.Enqueue, () => { });
        Assert.Single(queue);
    }
}
