using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class OrderedWriteGateTests
{
    [Fact]
    public async Task ReservedCellBeforeDebounceCannotBeOvertakenByStructure()
    {
        var gate = new OrderedWriteGate();
        using var first = gate.Reserve();
        using var structure = gate.Reserve();
        using var second = gate.Reserve();
        var observed = new List<string>();
        var queue = new ContractCellSaveQueue(async (edit, ticket) =>
        {
            await ticket!.WaitQueuedAsync();
            observed.Add("cell-" + edit.PositionId);
            return ContractCellSaveQueue.Receipt.Success("rev-" + edit.PositionId);
        }, TimeSpan.FromMilliseconds(20));
        var structureTurn = structure.WaitAsync();
        Assert.False(structureTurn.IsCompleted);
        var a = queue.Enqueue(new(1, "note", "first"), first);
        Assert.Throws<InvalidOperationException>(() => { _ = first.WaitAsync(); });
        var b = queue.Enqueue(new(2, "note", "second"), second);
        await structureTurn.WaitAsync(TimeSpan.FromSeconds(5));
        observed.Add("structure");
        structure.Dispose();
        Assert.True((await a.WaitAsync(TimeSpan.FromSeconds(5))).Saved);
        Assert.True((await b.WaitAsync(TimeSpan.FromSeconds(5))).Saved);
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "cell-1", "structure", "cell-2" }, observed);
    }

    [Fact]
    public async Task RejectedBurstDiscardsReservationsWithoutOvertakingInterveningOwner()
    {
        var gate = new OrderedWriteGate();
        using var first = gate.Reserve();
        using var structure = gate.Reserve();
        using var skipped = gate.Reserve();
        using var later = gate.Reserve();
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var queue = new ContractCellSaveQueue(async (edit, ticket) =>
        {
            await ticket!.WaitQueuedAsync();
            calls++;
            await release.Task;
            return ContractCellSaveQueue.Receipt.Reject("conflict", "foreign");
        }, TimeSpan.Zero);
        var a = queue.Enqueue(new(1, "note", "first"), first);
        var b = queue.Enqueue(new(2, "note", "second"), skipped);
        var structureTurn = structure.WaitAsync();
        var laterTurn = later.WaitAsync();
        release.SetResult(true);
        Assert.False((await a.WaitAsync(TimeSpan.FromSeconds(5))).Saved);
        Assert.False((await b.WaitAsync(TimeSpan.FromSeconds(5))).Saved);
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await structureTurn.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(laterTurn.IsCompleted);
        structure.Dispose();
        await laterTurn.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ReversedReservationsRejectOlderAndKeepOtherDocumentIndependent()
    {
        var gate = new OrderedWriteGate();
        using var older = gate.Reserve();
        using var newer = gate.Reserve();
        static ContractCellSaveQueue Queue() => new(async (edit, ticket) =>
        {
            await ticket!.WaitQueuedAsync();
            return ContractCellSaveQueue.Receipt.Success("rev-" + edit.PositionId);
        });
        var queue = Queue();
        var accepted = queue.Enqueue(new(2, "note", "newer"), newer);
        using var independentTicket = new OrderedWriteGate().Reserve();
        var independent = Queue();
        Assert.True((await independent.Enqueue(new(3, "note", "other document"), independentTicket)
            .WaitAsync(TimeSpan.FromSeconds(5))).Saved);
        var refused = queue.Enqueue(new(1, "note", "older"), older);
        Assert.False((await refused.WaitAsync(TimeSpan.FromSeconds(5))).Saved);
        Assert.True((await accepted.WaitAsync(TimeSpan.FromSeconds(5))).Saved);
        Assert.True(queue.Blocked);
        Assert.False(independent.Blocked);
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task DiscardedTicketDoesNotOpenNextUntilPredecessorEnds()
    {
        var gate = new OrderedWriteGate();
        using var first = gate.Reserve();
        using var discarded = gate.Reserve();
        using var third = gate.Reserve();
        await first.WaitAsync();
        Assert.False(first.TryAdmitQueue());
        first.DiscardIfUnused(); // must not release an active direct writer
        discarded.DiscardIfUnused();
        Assert.Throws<InvalidOperationException>(() => { _ = discarded.WaitAsync(); });
        var next = third.WaitAsync();
        Assert.False(next.IsCompleted);
        first.Dispose();
        await next.WaitAsync(TimeSpan.FromSeconds(5));
    }
    private static SqlWriteScopePlan ObjectMembership(long id) => new([
        new(new(SqlWriteEntity.Object, id, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive)]);

    [Fact]
    public async Task AddressedDisjointReservationBypassesOnlyAnIndependentOlderTicket()
    {
        var gate = new OrderedWriteGate();
        using var a = gate.Reserve(ObjectMembership(1));
        using var b = gate.Reserve(ObjectMembership(2));
        using var conflicting = gate.Reserve(ObjectMembership(1));
        await a.WaitAsync();
        await b.WaitAsync().WaitAsync(TimeSpan.FromSeconds(2));
        var blocked = conflicting.WaitAsync(); Assert.False(blocked.IsCompleted);
        b.Dispose();
        Assert.False(conflicting.Completion.IsCompleted);
        a.Dispose();
        await blocked.WaitAsync(TimeSpan.FromSeconds(2));
        conflicting.Dispose();
        await conflicting.Completion.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task WildcardWaitsForEveryOlderAddressAndBlocksEveryLaterAddress()
    {
        var gate = new OrderedWriteGate();
        using var a = gate.Reserve(ObjectMembership(1));
        using var b = gate.Reserve(ObjectMembership(2));
        using var wildcard = gate.Reserve();
        using var later = gate.Reserve(ObjectMembership(3));
        await a.WaitAsync(); await b.WaitAsync();
        var barrier = wildcard.WaitAsync(); var after = later.WaitAsync();
        Assert.False(barrier.IsCompleted); Assert.False(after.IsCompleted);
        a.Dispose(); Assert.False(barrier.IsCompleted);
        b.Dispose(); await barrier.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(after.IsCompleted); wildcard.Dispose();
        await after.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task DiscardedConflictingAddressPreservesItsPredecessorButNotIndependentAddress()
    {
        var gate = new OrderedWriteGate();
        using var a = gate.Reserve(ObjectMembership(1));
        using var unused = gate.Reserve(ObjectMembership(1));
        using var b = gate.Reserve(ObjectMembership(2));
        using var c = gate.Reserve(ObjectMembership(1));
        await a.WaitAsync(); unused.DiscardIfUnused();
        await b.WaitAsync().WaitAsync(TimeSpan.FromSeconds(2));
        var last = c.WaitAsync(); Assert.False(last.IsCompleted);
        Assert.Throws<InvalidOperationException>(() => { _ = unused.WaitAsync(); });
        a.Dispose(); await last.WaitAsync(TimeSpan.FromSeconds(2));
    }
}
