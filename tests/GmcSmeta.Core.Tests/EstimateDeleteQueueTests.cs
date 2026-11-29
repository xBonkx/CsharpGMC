using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateDeleteQueueTests
{
    [Fact]
    public void SerialReceiptsKeepEveryAcceptedBatchInPreview()
    {
        var queue = new EstimateDeleteQueue();
        Assert.True(queue.TryEnqueue(new long[] { 11, 12, 12 }));
        Assert.Equal(new long[] { 11, 12 }, queue.TakeNext());
        Assert.True(queue.TryEnqueue(new long[] { 13 }));
        Assert.False(queue.TryEnqueue(new long[] { 12, 14 }));
        Assert.Null(queue.TakeNext());
        queue.ConfirmActive();
        Assert.Equal(new long[] { 13 }, queue.TakeNext());
        queue.ConfirmActive();
        Assert.Null(queue.TakeNext());
        Assert.Equal(new long[] { 11, 12, 13 }, queue.PreviewIds.Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefusalOrLostReceiptStopsAndDiscardsUnsentRequests(bool uncertain)
    {
        var queue = new EstimateDeleteQueue();
        Assert.True(queue.TryEnqueue(new long[] { 1 }));
        Assert.NotNull(queue.TakeNext());
        queue.ConfirmActive();
        Assert.True(queue.TryEnqueue(new long[] { 2 }));
        Assert.NotNull(queue.TakeNext());
        Assert.True(queue.TryEnqueue(new long[] { 3, 4 }));
        Assert.Equal(uncertain ? new long[] { 1, 2 } : new long[] { 1 }, queue.Stop(uncertain).Order());
        Assert.True(queue.Stopped);
        Assert.Equal(0, queue.WaitingCount);
        Assert.Null(queue.TakeNext());
        Assert.False(queue.TryEnqueue(new long[] { 5 }));
    }

    [Fact]
    public void StopBeforeSendingRestoresAllAndCannotRestart()
    {
        var queue = new EstimateDeleteQueue();
        Assert.True(queue.TryEnqueue(new long[] { 1, 2 }));
        Assert.True(queue.TryEnqueue(new long[] { 3 }));
        Assert.NotNull(queue.TakeNext());
        Assert.Empty(queue.Stop(false));
        Assert.Empty(queue.Stop(true));
        Assert.Null(queue.TakeNext());
        Assert.Throws<InvalidOperationException>(queue.ConfirmActive);
    }

    [Fact]
    public void InvalidOrOversizedBatchNeverPartiallyEnqueues()
    {
        var queue = new EstimateDeleteQueue();
        Assert.False(queue.TryEnqueue(new long[] { 0, 1 }));
        Assert.False(queue.TryEnqueue(Enumerable.Range(1, 10001).Select(i => (long)i).ToArray()));
        Assert.Empty(queue.PreviewIds);
        Assert.True(queue.TryEnqueue(Enumerable.Range(1, 10000).Select(i => (long)i).ToArray()));
        Assert.False(queue.TryEnqueue(new long[] { 10001 }));
        Assert.Equal(10000, queue.PreviewIds.Count);
    }
}
