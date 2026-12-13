using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class StartupReadLeaseTests
{
    private sealed class Resource : IDisposable
    {
        public int Disposals;
        public void Dispose() => Interlocked.Increment(ref Disposals);
    }

    [Fact]
    public async Task ClaimTransfersSuccessfulResultWithoutDisposal()
    {
        var value = new Resource();
        var lease = new StartupReadLease<Resource>(Task.FromResult(value));
        Assert.Same(value, await lease.Claim());
        await lease.AbandonAsync(r => r.Dispose());
        Assert.Equal(0, value.Disposals);
        value.Dispose();
        Assert.Throws<InvalidOperationException>(() => { _ = lease.Claim(); });
    }

    [Fact]
    public async Task AbandonCompletedReadReleasesExactlyOnce()
    {
        var value = new Resource();
        var lease = new StartupReadLease<Resource>(Task.FromResult(value));
        await lease.AbandonAsync(r => r.Dispose());
        await lease.AbandonAsync(r => r.Dispose());
        Assert.Equal(1, value.Disposals);
        Assert.Throws<InvalidOperationException>(() => { _ = lease.Claim(); });
    }

    [Fact]
    public async Task CloseBeforeReadFinishesDisposesTheLateResult()
    {
        var source = new TaskCompletionSource<Resource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lease = new StartupReadLease<Resource>(source.Task);
        var cleanup = lease.AbandonAsync(r => r.Dispose());
        Assert.False(cleanup.IsCompleted);
        Assert.Throws<InvalidOperationException>(() => { _ = lease.Claim(); });
        var value = new Resource();
        source.SetResult(value);
        await cleanup.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, value.Disposals);
    }

    [Fact]
    public async Task AbandonNeverDisposesAnAlreadyClaimedPendingResult()
    {
        var source = new TaskCompletionSource<Resource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lease = new StartupReadLease<Resource>(source.Task);
        var claimed = lease.Claim();
        await lease.AbandonAsync(r => r.Dispose());
        var value = new Resource();
        source.SetResult(value);
        Assert.Same(value, await claimed);
        Assert.Equal(0, value.Disposals);
    }

    [Fact]
    public async Task EarlyFailureIsObservedAndStillReachesTheConsumer()
    {
        var error = new IOException("failed read");
        var lease = new StartupReadLease<Resource>(Task.FromException<Resource>(error));
        await lease.Completion;
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => lease.Claim()));
    }

    [Fact]
    public async Task FailedAndCancelledUnclaimedReadsHaveNoSuccessfulResourceToRelease()
    {
        var releases = 0;
        var failed = new StartupReadLease<Resource>(Task.FromException<Resource>(new IOException()));
        await failed.AbandonAsync(_ => releases++);
        var cancelled = new StartupReadLease<Resource>(Task.FromCanceled<Resource>(new CancellationToken(true)));
        await cancelled.AbandonAsync(_ => releases++);
        await Task.WhenAll(failed.Completion, cancelled.Completion);
        Assert.Equal(0, releases);
    }

    [Fact]
    public async Task CleanupFailureRemainsObservable()
    {
        var lease = new StartupReadLease<Resource>(Task.FromResult(new Resource()));
        await Assert.ThrowsAsync<IOException>(() => lease.AbandonAsync(_ => throw new IOException()));
    }

    [Fact]
    public async Task CompetingClaimAndCloseLeaveOneOwner()
    {
        for (var i = 0; i < 32; i++)
        {
            var value = new Resource();
            var lease = new StartupReadLease<Resource>(Task.FromResult(value));
            Resource? claimed = null;
            var claim = Task.Run(async () =>
            {
                try { claimed = await lease.Claim(); }
                catch (InvalidOperationException) { }
            });
            var abandon = Task.Run(() => lease.AbandonAsync(r => r.Dispose()));
            await Task.WhenAll(claim, abandon);
            if (claimed is not null) { Assert.Equal(0, value.Disposals); claimed.Dispose(); }
            Assert.Equal(1, value.Disposals);
        }
    }
}
