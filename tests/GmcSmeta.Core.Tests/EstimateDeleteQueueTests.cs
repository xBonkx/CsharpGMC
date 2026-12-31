using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateDeleteQueueTests(Xunit.Abstractions.ITestOutputHelper output)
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

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(128)]
    [InlineData(10000)]
    public void ArrayAdmissionMatchesLegacyOrderBoundsAndDetachedReceipts(int count)
    {
        var legacy = new LegacyQueue();
        var queue = new EstimateDeleteQueue();
        var ids = Enumerable.Range(1, count).Reverse().Select(i => (long)i).ToArray();
        var expected = ids.ToArray();
        void Enqueue(IReadOnlyCollection<long> input, bool accepted)
        {
            Assert.Equal(accepted, legacy.TryEnqueue(input));
            Assert.Equal(accepted, queue.TryEnqueue(input));
            Assert.Equal(legacy.WaitingCount, queue.WaitingCount);
            Assert.Equal(legacy.PreviewIds.ToArray(), queue.PreviewIds.ToArray());
        }
        Enqueue(ids, true);
        ids[0] = 10001; // caller array is not the authoritative queue batch
        Enqueue(new long[] { 0, 10001 }, false);
        Enqueue(new long[] { (long)int.MaxValue + 1, 10001 }, false);
        Enqueue(new long[] { expected[0], 10001 }, false);
        Enqueue(Array.Empty<long>(), false);
        var oldActive = legacy.TakeNext();
        var active = queue.TakeNext();
        Assert.Equal(expected, oldActive);
        Assert.Equal(oldActive, active);
        active![0] = 10001; // receipt caller must not corrupt active identity either
        oldActive![0] = 10001;
        Assert.Null(queue.TakeNext());
        Assert.Null(legacy.TakeNext());
        queue.ConfirmActive();
        legacy.ConfirmActive();
        Enqueue(new long[] { 10001, 10001, 10002 }, count <= 9998);
        Assert.Equal(legacy.Stop(false).ToArray(), queue.Stop(false).ToArray());
        Assert.Equal(expected.Order(), queue.PreviewIds.Order());
        Enqueue(new long[] { 10003 }, false);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SmallAndBulkDuplicateVectorsRetainFirstOccurrenceAndNeverPartiallyEnqueue(bool uncertain)
    {
        var legacy = new LegacyQueue();
        var queue = new EstimateDeleteQueue();
        // More than 32 raw IDs takes the bulk route but fits only two
        // remaining slots; duplicates are not accepted as separate work.
        var prior = Enumerable.Range(1, 9998).Select(i => (long)i).ToArray();
        Assert.True(legacy.TryEnqueue(prior));
        Assert.True(queue.TryEnqueue(prior));
        Assert.Equal(legacy.TakeNext(), queue.TakeNext());
        legacy.ConfirmActive();
        queue.ConfirmActive();
        long[] invalid = [.. Enumerable.Repeat(10000L, 33), 9999, 0];
        Assert.False(legacy.TryEnqueue(invalid));
        Assert.False(queue.TryEnqueue(invalid));
        long[] acceptedAlready = [.. Enumerable.Repeat(10000L, 33), 9999, 1];
        Assert.False(legacy.TryEnqueue(acceptedAlready));
        Assert.False(queue.TryEnqueue(acceptedAlready));
        var oversized = Enumerable.Repeat(10000L, 10001).ToArray();
        Assert.False(legacy.TryEnqueue(oversized));
        Assert.False(queue.TryEnqueue(oversized));
        long[] tooMany = [.. Enumerable.Repeat(10000L, 33), 9999, 10001];
        Assert.False(legacy.TryEnqueue(tooMany));
        Assert.False(queue.TryEnqueue(tooMany));
        Assert.Equal(legacy.PreviewIds.ToArray(), queue.PreviewIds.ToArray());
        long[] distinct = [.. Enumerable.Repeat(10000L, 33), 9999, 10000];
        Assert.True(legacy.TryEnqueue(distinct));
        Assert.True(queue.TryEnqueue(distinct));
        Assert.Equal(new long[] { 10000, 9999 }, queue.TakeNext());
        Assert.Equal(new long[] { 10000, 9999 }, legacy.TakeNext());
        Assert.Equal(legacy.Stop(uncertain).ToArray(), queue.Stop(uncertain).ToArray());
        Assert.Equal(uncertain ? 10000 : 9998, queue.PreviewIds.Count);
    }

    [Fact]
    public void GenericCollectionsKeepLegacyAdmissionAndCopySemantics()
    {
        var legacy = new LegacyQueue();
        var queue = new EstimateDeleteQueue();
        var input = new List<long> { 2, 1, 2, 3 };
        Assert.True(legacy.TryEnqueue(input));
        Assert.True(queue.TryEnqueue(input));
        input.Clear();
        Assert.Equal(new long[] { 2, 1, 3 }, legacy.TakeNext());
        Assert.Equal(new long[] { 2, 1, 3 }, queue.TakeNext());
        Assert.False(legacy.TryEnqueue(new List<long> { 4, 3 }));
        Assert.False(queue.TryEnqueue(new List<long> { 4, 3 }));
        Assert.Equal(legacy.PreviewIds.ToArray(), queue.PreviewIds.ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(32)]
    [InlineData(128)]
    [InlineData(10000)]
    public void ArrayAdmissionAllocatesLessThanLegacy(int count)
    {
        var ids = Enumerable.Range(1, count).Select(i => (long)i).ToArray();
        (long Bytes, int Accepted) Measure(bool legacy, int n)
        {
            int accepted = 0;
            var start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < n; i++)
                if (legacy ? new LegacyQueue().TryEnqueue(ids) : new EstimateDeleteQueue().TryEnqueue(ids))
                    accepted++;
            return (GC.GetAllocatedBytesForCurrentThread() - start, accepted);
        }
        var repeats = count == 10000 ? 64 : 1000;
        _ = Measure(true, repeats);
        _ = Measure(false, repeats);
        var before = Measure(true, repeats);
        var after = Measure(false, repeats);
        Assert.Equal(repeats, before.Accepted);
        Assert.Equal(before.Accepted, after.Accepted);
        output.WriteLine($"{count} raw distinct IDs, {repeats} repetitions: {before.Bytes} -> {after.Bytes} bytes");
        Assert.True(after.Bytes < before.Bytes, $"Expected less allocation: {before.Bytes} -> {after.Bytes} bytes");
    }

    // Verbatim previous queue implementation for behavioral and allocation A/B.
    private sealed class LegacyQueue
    {
        private readonly Queue<long[]> _waiting = new();
        private readonly HashSet<long> _accepted = new();
        private readonly HashSet<long> _confirmed = new();
        private long[]? _active;
        public bool Stopped { get; private set; }
        public int WaitingCount => _waiting.Count;
        public IReadOnlyCollection<long> PreviewIds => _accepted.ToArray();

        public bool TryEnqueue(IReadOnlyCollection<long> ids)
        {
            if (Stopped || ids.Count == 0 || ids.Count > 10_000 ||
                ids.Any(id => id <= 0 || id > int.MaxValue)) return false;
            var batch = ids.Distinct().ToArray();
            if (batch.Any(_accepted.Contains) || _accepted.Count + batch.Length > 10_000) return false;
            _accepted.UnionWith(batch);
            _waiting.Enqueue(batch);
            return true;
        }

        public long[]? TakeNext()
        {
            if (Stopped || _active is not null || _waiting.Count == 0) return null;
            _active = _waiting.Dequeue();
            return _active.ToArray();
        }

        public void ConfirmActive()
        {
            if (Stopped || _active is null) throw new InvalidOperationException("No active deletion.");
            _confirmed.UnionWith(_active);
            _active = null;
        }

        // Only confirmed requests and (if uncertain) the one attempted request
        // remain hidden. Never hide unsent commands after a failure.
        public IReadOnlyCollection<long> Stop(bool uncertainActive)
        {
            if (Stopped) return _accepted.ToArray();
            Stopped = true;
            _accepted.Clear();
            _accepted.UnionWith(_confirmed);
            if (uncertainActive && _active is not null) _accepted.UnionWith(_active);
            _active = null;
            _waiting.Clear();
            return _accepted.ToArray();
        }
    }
}
