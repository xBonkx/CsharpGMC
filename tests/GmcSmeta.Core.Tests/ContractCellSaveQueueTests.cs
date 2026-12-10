using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

/// <summary>Pure deterministic fixtures: no SQL connections and no real user data.</summary>
public sealed class ContractCellSaveQueueTests
{
    private static ContractCellSaveQueue.Edit Edit(long id) => new(id, "note", "synthetic-" + id);

    [Fact]
    public async Task BurstWrites_AreFifo_AndOnlyOneWriterRuns()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<long>();
        var active = 0;
        var peak = 0;
        var queue = new ContractCellSaveQueue(async edit =>
        {
            var now = Interlocked.Increment(ref active);
            peak = Math.Max(peak, now);
            order.Add(edit.PositionId);
            if (edit.PositionId == 1)
            {
                started.TrySetResult(true);
                await release.Task;
            }
            Interlocked.Decrement(ref active);
            return ContractCellSaveQueue.Receipt.Success("rev-" + edit.PositionId);
        }, TimeSpan.Zero);

        var a = queue.Enqueue(Edit(1));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var b = queue.Enqueue(Edit(2));
        var c = queue.Enqueue(Edit(3));
        Assert.Equal(3, queue.PendingCount);
        Assert.Equal(new long[] { 1 }, order);
        release.TrySetResult(true);
        var receipts = await Task.WhenAll(a, b, c).WaitAsync(TimeSpan.FromSeconds(5));
        await queue.WhenIdleAsync();

        Assert.Equal(new long[] { 1, 2, 3 }, order);
        Assert.Equal(1, peak);
        Assert.All(receipts, receipt => Assert.True(receipt.Saved));
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public async Task Rejection_StopsQueue_WithoutSendingLaterCells()
    {
        var attempted = new List<long>();
        var queue = new ContractCellSaveQueue(edit =>
        {
            attempted.Add(edit.PositionId);
            return Task.FromResult(edit.PositionId == 1
                ? ContractCellSaveQueue.Receipt.Reject("stale meta.rev", "foreign")
                : ContractCellSaveQueue.Receipt.Success("unexpected"));
        }, TimeSpan.FromMilliseconds(30));

        var first = queue.Enqueue(Edit(1));
        var second = queue.Enqueue(Edit(2));
        Assert.False((await first).Saved);
        Assert.False((await second).Saved);
        await queue.WhenIdleAsync();
        Assert.Equal(new long[] { 1 }, attempted);
        Assert.True(queue.Blocked);
        Assert.False((await queue.Enqueue(Edit(3))).Saved);
        Assert.Equal(1, attempted.Count);
        queue.ResumeAfterReadback();
        Assert.False(queue.Blocked);
    }

    [Fact]
    public async Task NetworkError_IsUnknownCommit_NoBlindRetry()
    {
        var attempts = 0;
        var queue = new ContractCellSaveQueue(_ =>
        {
            attempts++;
            throw new IOException("lost COMMIT acknowledgement");
        }, TimeSpan.Zero);

        var first = await queue.Enqueue(Edit(1));
        Assert.False(first.Saved);
        Assert.True(first.UnknownCommit);
        Assert.Contains("lost COMMIT", first.Error);
        Assert.Equal(1, attempts);
        var skipped = await queue.Enqueue(Edit(2));
        Assert.False(skipped.Saved);
        Assert.False(skipped.UnknownCommit);
        Assert.Equal(first, queue.FirstFailure!.Value);
        Assert.Equal(1, attempts);
        await queue.WhenIdleAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoppedBurstRetainsOriginalFailureBeforeAnyContinuation(bool unknownCommit)
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempted = new List<long>();
        var queue = new ContractCellSaveQueue(async edit =>
        {
            attempted.Add(edit.PositionId);
            started.TrySetResult(true);
            await release.Task;
            if (unknownCommit) throw new IOException("lost acknowledgement");
            return ContractCellSaveQueue.Receipt.Reject("foreign revision", "rev-remote");
        }, TimeSpan.Zero);

        var first = queue.Enqueue(Edit(1));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Repeated edits to the same cell must still stop after the first failure.
        var second = queue.Enqueue(new ContractCellSaveQueue.Edit(1, "note", "newer value"));
        var third = queue.Enqueue(Edit(3));
        release.TrySetResult(true);
        var failed = await first.WaitAsync(TimeSpan.FromSeconds(5));
        var skipped = await Task.WhenAll(second, third).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(unknownCommit, failed.UnknownCommit);
        Assert.Equal(failed, queue.FirstFailure!.Value);
        Assert.Equal(failed.Error, queue.LastError);
        Assert.All(skipped, r =>
        {
            Assert.False(r.Saved);
            Assert.False(r.UnknownCommit);
            Assert.Contains("не отправлена", r.Error);
        });
        Assert.Equal(new long[] { 1 }, attempted);
        await queue.WhenIdleAsync();
        queue.ResumeAfterReadback();
        Assert.Null(queue.FirstFailure);
        Assert.Null(queue.LastError);
    }

    [Fact]
    public async Task CannotResumeBeforeSqlWriteFinishes()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new ContractCellSaveQueue(async _ =>
        {
            started.TrySetResult(true);
            await release.Task;
            return ContractCellSaveQueue.Receipt.Success("rev");
        }, TimeSpan.Zero);
        var pending = queue.Enqueue(Edit(1));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Throws<InvalidOperationException>(() => queue.ResumeAfterReadback());
        release.TrySetResult(true);
        Assert.True((await pending).Saved);
        await queue.WhenIdleAsync();
        queue.ResumeAfterReadback();
    }

    [Fact]
    public async Task LargeBurst_WhenOneCellFails_DropsRemainingEditsWithoutBlindRetry()
    {
        const int size = 2500;
        const int firstFailed = 37;
        var attempted = new List<long>();
        var queue = new ContractCellSaveQueue(edit =>
        {
            attempted.Add(edit.PositionId);
            return Task.FromResult(edit.PositionId == firstFailed
                ? ContractCellSaveQueue.Receipt.Reject("conflicting meta.rev", "remote-rev")
                : ContractCellSaveQueue.Receipt.Success("rev-" + edit.PositionId));
        }, TimeSpan.FromMilliseconds(30));

        var receipts = await Task.WhenAll(Enumerable.Range(1, size)
            .Select(i => queue.Enqueue(Edit(i)))).WaitAsync(TimeSpan.FromSeconds(10));
        await queue.WhenIdleAsync();

        Assert.Equal(firstFailed, attempted.Count);
        Assert.Equal(Enumerable.Range(1, firstFailed).Select(i => (long)i), attempted);
        Assert.Equal(firstFailed - 1, receipts.Count(r => r.Saved));
        Assert.All(receipts.Skip(firstFailed - 1), r => Assert.False(r.Saved));
        Assert.Equal(0, queue.PendingCount);
        Assert.True(queue.Blocked);
        Assert.False((await queue.Enqueue(Edit(size + 1))).Saved);
        Assert.Equal(firstFailed, attempted.Count);

        queue.ResumeAfterReadback();
        Assert.True((await queue.Enqueue(Edit(size + 2))).Saved);
        await queue.WhenIdleAsync();
    }

    [Fact]
    public async Task EveryIdleNotificationAllowsImmediateReadbackAndNextBurst()
    {
        var queue = new ContractCellSaveQueue(edit =>
            Task.FromResult(ContractCellSaveQueue.Receipt.Success("rev-" + edit.PositionId)),
            TimeSpan.Zero);

        for (var i = 1; i <= 500; i++)
        {
            var receipt = queue.Enqueue(Edit(i));
            await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            queue.ResumeAfterReadback();
            Assert.True((await receipt).Saved);
            Assert.Equal(0, queue.PendingCount);
        }
    }

    [Fact]
    public async Task LargeSuccessfulBurstPreservesEveryReceiptAndOrder()
    {
        const int size = 2500;
        var attempted = new List<long>();
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new ContractCellSaveQueue(async edit =>
        {
            if (edit.PositionId == 1) await release.Task;
            attempted.Add(edit.PositionId);
            return ContractCellSaveQueue.Receipt.Success("rev-" + edit.PositionId);
        }, TimeSpan.Zero);

        var pending = Enumerable.Range(1, size).Select(i => queue.Enqueue(Edit(i))).ToArray();
        var idle = queue.WhenIdleAsync();
        Assert.False(idle.IsCompleted);
        release.TrySetResult(true);
        var receipts = await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(10));
        await idle.WaitAsync(TimeSpan.FromSeconds(5));
        queue.ResumeAfterReadback();
        Assert.Equal(Enumerable.Range(1, size).Select(i => (long)i), attempted);
        Assert.Equal(Enumerable.Range(1, size).Select(i => "rev-" + i),
            receipts.Select(r => r.Revision));
        Assert.All(receipts, r => Assert.True(r.Saved));
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public void SameServerDatabaseContract_UsesSameGate()
    {
        var first = ContractSqlWriteLock.For(
            @"Server=.\\SQLEXPRESS;Database=GmcSmetaPilot_Test;Trusted_Connection=True", 42);
        var second = ContractSqlWriteLock.For(
            @"Server=.\\SQLEXPRESS;Database=gmcsmetapilot_test;Trusted_Connection=True", 42);
        var different = ContractSqlWriteLock.For(
            @"Server=.\\SQLEXPRESS;Database=GmcSmetaPilot_Test;Trusted_Connection=True", 43);
        Assert.Same(first, second);
        Assert.NotSame(first, different);
        Assert.Throws<InvalidOperationException>(() =>
            ContractSqlWriteLock.For(@"Server=.;Trusted_Connection=True", 1));
    }

    [Fact]
    public async Task EmptyQueue_IsImmediatelyIdle()
    {
        var queue = new ContractCellSaveQueue(_ =>
            Task.FromResult(ContractCellSaveQueue.Receipt.Success("synthetic")));
        await queue.WhenIdleAsync();
        Assert.False(queue.Blocked);
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public async Task IsolatedConflict_OnlyIndependentQueuedRowsContinue_AndNewEditsBlocked()
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempted = new List<ContractCellSaveQueue.Edit>();
        var gate = new OrderedWriteGate();
        var queue = new ContractCellSaveQueue(async edit =>
        {
            attempted.Add(edit);
            if (edit.PositionId == 1)
            {
                entered.TrySetResult(true);
                await release.Task;
                return ContractCellSaveQueue.Receipt.Reject("same cell", "remote") with { IsolatedConflict = true };
            }
            return ContractCellSaveQueue.Receipt.Success("own");
        }, TimeSpan.Zero);
        var a = queue.Enqueue(Edit(1), gate.Reserve());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var b = queue.Enqueue(new(1, "purchase_price", "10"), gate.Reserve());
        var c = queue.Enqueue(new(2, "qty", "12"), gate.Reserve());
        release.TrySetResult(true);
        var results = await Task.WhenAll(a, b, c).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(results[0].Saved);
        Assert.False(results[1].Saved);
        Assert.True(results[2].Saved);
        Assert.Equal(new long[] { 1, 2 }, attempted.Select(e => e.PositionId));
        Assert.True(attempted[1].AfterIsolatedConflict);
        Assert.Equal("qty", attempted[1].Field);
        Assert.True(queue.Blocked);
        Assert.False((await queue.Enqueue(Edit(3), gate.Reserve())).Saved);
        await queue.WhenIdleAsync();
        queue.ResumeAfterReadback();
        Assert.True((await queue.Enqueue(Edit(4), gate.Reserve())).Saved);
        Assert.False(attempted[^1].AfterIsolatedConflict);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IsolatedConflict_DoesNotCrossStructuralReservationOrDependentCell(bool structuralGap)
    {
        var gate = new OrderedWriteGate();
        var attempted = new List<long>();
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new ContractCellSaveQueue(async edit =>
        {
            attempted.Add(edit.PositionId);
            await release.Task;
            return ContractCellSaveQueue.Receipt.Reject("same cell", "remote") with { IsolatedConflict = true };
        }, TimeSpan.Zero);
        var a = queue.Enqueue(Edit(1), gate.Reserve());
        using var structural = structuralGap ? gate.Reserve() : null;
        var b = queue.Enqueue(new(2, structuralGap ? "note" : "name", "10"), gate.Reserve());
        var c = queue.Enqueue(Edit(3), gate.Reserve());
        release.TrySetResult(true);
        var results = await Task.WhenAll(a, b, c).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.All(results, r => Assert.False(r.Saved));
        Assert.Equal(new long[] { 1 }, attempted);
        Assert.True(queue.Blocked);
        await queue.WhenIdleAsync();
    }

    [Fact]
    public async Task UnknownCommitAfterIsolatedConflict_StopsAndTakesPrecedence()
    {
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempted = new List<long>();
        var queue = new ContractCellSaveQueue(async edit =>
        {
            attempted.Add(edit.PositionId);
            await release.Task;
            if (edit.PositionId == 2) throw new IOException("lost COMMIT");
            return ContractCellSaveQueue.Receipt.Reject("same cell", "remote") with { IsolatedConflict = true };
        }, TimeSpan.Zero);
        var a = queue.Enqueue(Edit(1));
        var b = queue.Enqueue(Edit(2));
        var c = queue.Enqueue(Edit(3));
        release.TrySetResult(true);
        var results = await Task.WhenAll(a, b, c).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(results[0].IsolatedConflict);
        Assert.True(results[1].UnknownCommit);
        Assert.False(results[2].Saved);
        Assert.Equal(new long[] { 1, 2 }, attempted);
        Assert.True(queue.FirstFailure!.Value.UnknownCommit);
        await queue.WhenIdleAsync();
    }
}
