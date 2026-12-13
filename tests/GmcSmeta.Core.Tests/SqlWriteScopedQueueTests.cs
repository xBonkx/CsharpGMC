using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteScopedQueueTests
{
    private sealed class Adapter : ISqlWriteAdapter
    {
        public string Kind => "queue_probe";
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => new(intent.Changes.Select(c =>
            new SqlWriteScopeRequest(new(c.Target.Entity, c.Target.Id, SqlWriteScopeRole.Field, c.Target.Field), SqlWriteLockMode.Exclusive)));
        public void Validate(SqlConnection c, SqlTransaction t, SqlWriteIntent intent) => throw new InvalidOperationException();
        public SqlWriteReceipt Apply(SqlConnection c, SqlTransaction t, SqlWriteIntent intent) => throw new InvalidOperationException();
    }

    private static SqlWritePreparedCommand Command(Guid session, Guid epoch, long id, string input = "new") =>
        SqlWriteExecutor.Prepare(new(Guid.NewGuid(), session, "queue_probe",
            [new(new(SqlWriteEntity.Position, id, "note"), SqlWriteValue.From(null), SqlWriteValue.From(input))],
            protocolEpoch: epoch), new Adapter());

    private static SqlWriteExecutionResult Confirm(SqlWritePreparedCommand command) =>
        new(SqlWriteExecutionState.ConfirmedApplied, new(command.Intent,
            command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));

    [Fact]
    public async Task ScopedModeUsesExistingFifoAndPreservesExactReceipts()
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var seen = new List<Guid>();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, command =>
        {
            seen.Add(command.Intent.OperationId);
            return Task.FromResult(Confirm(command));
        }));
        var commands = Enumerable.Range(1, 10).Select(i => Command(session, epoch, i)).ToArray();
        var tasks = commands.Select(c => queue.EnqueueScoped(c, gate.Reserve())).ToArray();
        Assert.Equal(10, queue.PendingCount);
        Assert.Empty(seen);
        hold.Dispose();
        var receipts = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(commands.Select(c => c.Intent.OperationId), seen);
        for (var i = 0; i < commands.Length; i++)
        {
            Assert.True(receipts[i].Saved);
            Assert.Same(commands[i].Intent, receipts[i].ScopedIntent);
            Assert.Equal(commands[i].Intent.OperationId, receipts[i].ScopedResult!.Receipt!.OperationId);
        }
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public async Task UnknownCommitRetainsExactInputStopsBurstAndCannotBeClearedByReloadAlone()
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var attempts = 0;
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, _ =>
        {
            attempts++;
            return Task.FromResult(new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed));
        }));
        var first = Command(session, epoch, 1);
        var second = Command(session, epoch, 2);
        var a = queue.EnqueueScoped(first, gate.Reserve());
        var b = queue.EnqueueScoped(second, gate.Reserve());
        hold.Dispose();
        var results = await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(5));
        await queue.WhenIdleAsync();
        Assert.Equal(1, attempts);
        Assert.True(results[0].UnknownCommit);
        Assert.Same(first.Intent, results[0].ScopedIntent);
        Assert.False(results[1].UnknownCommit);
        Assert.Same(second.Intent, results[1].ScopedIntent);
        Assert.Null(results[1].ScopedResult);
        Assert.True(queue.Blocked);
        Assert.Throws<InvalidOperationException>(queue.ResumeAfterReadback);
    }

    [Fact]
    public async Task CountBudgetRejectsExcessWithoutLosingInputAndReleasesCapacityAfterDrain()
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, c => Task.FromResult(Confirm(c))));
        var tasks = Enumerable.Range(1, SqlWriteQueueMode.MaxPendingCommands)
            .Select(i => queue.EnqueueScoped(Command(session, epoch, i), gate.Reserve())).ToArray();
        var excess = Command(session, epoch, 999);
        var rejected = await queue.EnqueueScoped(excess, gate.Reserve());
        Assert.False(rejected.Saved);
        Assert.Same(excess.Intent, rejected.ScopedIntent);
        Assert.Null(rejected.ScopedResult);
        Assert.Equal(SqlWriteQueueMode.MaxPendingCommands, queue.PendingCount);
        hold.Dispose();
        Assert.All(await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5)), r => Assert.True(r.Saved));
        await queue.WhenIdleAsync();
        Assert.True(queue.Blocked);
        Assert.False((await queue.EnqueueScoped(Command(session, epoch, 1000), gate.Reserve())).Saved);
        queue.ResumeAfterReadback();
        // An explicit new action after readback has a new operation identity.
        Assert.True((await queue.EnqueueScoped(Command(session, epoch, 999), gate.Reserve()).WaitAsync(TimeSpan.FromSeconds(5))).Saved);
    }

    [Fact]
    public async Task PayloadBudgetCountsEncodedBytesWithoutAllocatingSerializedCopies()
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, c => Task.FromResult(Confirm(c))));
        var text = new string('x', SqlWriteBinaryCodec.MaxTextLength);
        var commands = Enumerable.Range(1, 9).Select(i => Command(session, epoch, i, text)).ToArray();
        Assert.All(commands, c => Assert.True(c.Intent.EncodedPayloadBytes > 2_000_000));
        var tasks = commands.Take(8).Select(c => queue.EnqueueScoped(c, gate.Reserve())).ToArray();
        var rejected = await queue.EnqueueScoped(commands[8], gate.Reserve());
        Assert.False(rejected.Saved);
        Assert.Same(commands[8].Intent, rejected.ScopedIntent);
        Assert.Equal(8, queue.PendingCount);
        hold.Dispose();
        Assert.All(await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5)), r => Assert.True(r.Saved));
        await queue.WhenIdleAsync();
    }

    [Fact]
    public async Task OverflowCannotHideLaterUnknownCommit()
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch,
            _ => Task.FromResult(new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed))));
        var commands = Enumerable.Range(1, SqlWriteQueueMode.MaxPendingCommands)
            .Select(i => Command(session, epoch, i)).ToArray();
        var pending = commands.Select(c => queue.EnqueueScoped(c, gate.Reserve())).ToArray();
        var refused = await queue.EnqueueScoped(Command(session, epoch, 999), gate.Reserve());
        Assert.False(refused.Saved);
        Assert.False(refused.UnknownCommit);
        hold.Dispose();
        await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5));
        await queue.WhenIdleAsync();
        Assert.True(queue.FirstFailure!.Value.UnknownCommit);
        Assert.Same(commands[0].Intent, queue.FirstFailure.Value.ScopedIntent);
        Assert.Throws<InvalidOperationException>(queue.ResumeAfterReadback);
    }

    [Fact]
    public async Task WrongContextAndDisposedReservationNeverReachSql()
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        var attempts = 0;
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, c =>
        { attempts++; return Task.FromResult(Confirm(c)); }));
        var foreign = Command(Guid.NewGuid(), epoch, 1);
        Assert.Same(foreign.Intent, (await queue.EnqueueScoped(foreign, gate.Reserve())).ScopedIntent);
        using var discarded = gate.Reserve();
        discarded.Dispose();
        var command = Command(session, epoch, 2);
        var receipt = await queue.EnqueueScoped(command, discarded).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(receipt.Saved);
        Assert.False(receipt.UnknownCommit);
        Assert.Null(receipt.ScopedResult);
        Assert.Same(command.Intent, receipt.ScopedIntent);
        Assert.Equal(0, attempts);
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.Enqueue(new ContractCellSaveQueue.Edit(2, "note", "legacy"), gate.Reserve()));
    }
}
