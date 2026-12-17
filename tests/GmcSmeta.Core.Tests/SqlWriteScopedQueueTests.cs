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

    [Theory]
    [InlineData(SqlWriteExecutionState.Rejected, 1205, false, "взаимоблокировки")]
    [InlineData(SqlWriteExecutionState.Unconfirmed, 1205, true, "COMMIT требует сверки")]
    [InlineData(SqlWriteExecutionState.Rejected, 1222, false, "SQL Server отклонил операцию")]
    public async Task DeadlockMessageRequiresProvenRejectionAndNeverRetriesOrLosesQueuedInput(
        SqlWriteExecutionState state, int sqlError, bool unknown, string message)
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var attempts = 0;
        var execution = new SqlWriteExecutionResult(state, sqlErrorNumber: sqlError);
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, _ =>
        {
            attempts++;
            return Task.FromResult(execution);
        }));
        var first = Command(session, epoch, 1);
        var second = Command(session, epoch, 2);
        var a = queue.EnqueueScoped(first, gate.Reserve());
        var b = queue.EnqueueScoped(second, gate.Reserve());
        hold.Dispose();
        var results = await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(5));
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, attempts);
        Assert.False(results[0].Saved);
        Assert.Equal(unknown, results[0].UnknownCommit);
        Assert.Contains(message, results[0].Error);
        Assert.Same(first.Intent, results[0].ScopedIntent);
        Assert.Same(execution, results[0].ScopedResult);
        Assert.False(results[0].IsolatedConflict);
        Assert.False(results[1].Saved);
        Assert.False(results[1].UnknownCommit);
        Assert.Same(second.Intent, results[1].ScopedIntent);
        Assert.Null(results[1].ScopedResult);
        Assert.True(queue.Blocked);
    }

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
        var reservations = commands.Select(_ => gate.Reserve()).ToArray();
        var tasks = commands.Select((c, i) => queue.EnqueueScoped(c, reservations[i])).ToArray();
        // The hold keeps the prefix pending. A direct writer cannot steal an
        // admitted ticket even if the scoped consumer has not claimed it yet.
        Assert.Throws<InvalidOperationException>(() => { _ = reservations[^1].WaitAsync(); });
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
        Assert.True(results[0].RequiresScopedReconciliation(session, first.Intent));
        Assert.False(results[1].RequiresScopedReconciliation(session, second.Intent));
        Assert.True(queue.Blocked);
        Assert.Throws<InvalidOperationException>(queue.ResumeAfterReadback);
    }

    [Theory]
    [InlineData("missing-result")]
    [InlineData("missing-receipt")]
    [InlineData("foreign-receipt")]
    [InlineData("contradictory-fence")]
    [InlineData("applied-conflict")]
    [InlineData("applied-error")]
    [InlineData("fenced-conflict")]
    [InlineData("fenced-error")]
    [InlineData("rejected-recorded")]
    [InlineData("rejected-sql-conflict")]
    [InlineData("rejected-transport-conflict")]
    [InlineData("foreign-conflict-target")]
    [InlineData("foreign-conflict-original")]
    [InlineData("foreign-conflict-input")]
    [InlineData("unchanged-conflict-value")]
    [InlineData("missing-conflict-current")]
    [InlineData("missing-conflict-target")]
    [InlineData("unconfirmed-conflict")]
    [InlineData("invalid-state")]
    [InlineData("worker-exception")]
    public async Task InvalidDispatchOutcomeCannotEscapeAsTerminalOrLoseUnsentInputs(string fault)
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var first = Command(session, epoch, 1);
        var second = Command(session, epoch, 2);
        var attempts = new List<Guid>();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, c =>
        {
            attempts.Add(c.Intent.OperationId);
            var change = c.Intent.Changes[0];
            var conflict = new SqlWriteConflict(change.Target, change.Expected,
                SqlWriteValue.From("foreign"), change.Desired, true);
            return fault switch
            {
                "missing-result" => Task.FromResult<SqlWriteExecutionResult>(null!),
                "missing-receipt" => Task.FromResult(new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied)),
                "foreign-receipt" => Task.FromResult(Confirm(second)),
                "contradictory-fence" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.ConfirmedFenced, Confirm(c).Receipt)),
                "applied-conflict" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.ConfirmedApplied, Confirm(c).Receipt, conflict: conflict)),
                "applied-error" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.ConfirmedApplied, Confirm(c).Receipt, errorType: "SqlException")),
                "fenced-conflict" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.ConfirmedFenced, conflict: conflict)),
                "fenced-error" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.ConfirmedFenced, sqlErrorNumber: 1205)),
                "rejected-recorded" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.Rejected, alreadyRecorded: true)),
                "rejected-sql-conflict" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.Rejected, sqlErrorNumber: 1205, conflict: conflict)),
                "rejected-transport-conflict" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.Rejected, errorType: "IOException", conflict: conflict)),
                "foreign-conflict-target" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.Rejected, conflict: conflict with { Target = second.Intent.Changes[0].Target, Isolated = false })),
                "foreign-conflict-original" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.Rejected, conflict: conflict with { Expected = SqlWriteValue.From("not original") })),
                "foreign-conflict-input" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.Rejected, conflict: conflict with { Entered = SqlWriteValue.From("not entered") })),
                "unchanged-conflict-value" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.Rejected, conflict: conflict with { Current = change.Expected })),
                "missing-conflict-current" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.Rejected, conflict: conflict with { Current = null! })),
                "missing-conflict-target" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.Rejected, conflict: conflict with { Target = null! })),
                "unconfirmed-conflict" => Task.FromResult(new SqlWriteExecutionResult(
                    SqlWriteExecutionState.Unconfirmed, conflict: conflict)),
                "invalid-state" => Task.FromResult(new SqlWriteExecutionResult((SqlWriteExecutionState)99)),
                "worker-exception" => Task.FromException<SqlWriteExecutionResult>(new IOException("Lost worker outcome")),
                _ => throw new ArgumentOutOfRangeException(nameof(fault))
            };
        }));
        var a = queue.EnqueueScoped(first, gate.Reserve());
        var b = queue.EnqueueScoped(second, gate.Reserve());
        hold.Dispose();
        var results = await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(5));
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { first.Intent.OperationId }, attempts);
        Assert.False(results[0].Saved);
        Assert.True(results[0].UnknownCommit);
        Assert.Same(first.Intent, results[0].ScopedIntent);
        Assert.Equal(SqlWriteExecutionState.Unconfirmed, results[0].ScopedResult!.State);
        Assert.Null(results[0].ScopedResult!.Receipt);
        Assert.Null(results[0].ScopedResult!.Conflict);
        Assert.False(results[0].ScopedResult!.AlreadyRecorded);
        Assert.False(results[1].Saved);
        Assert.False(results[1].UnknownCommit);
        Assert.Same(second.Intent, results[1].ScopedIntent);
        Assert.Null(results[1].ScopedResult);
        Assert.True(results[0].RequiresScopedReconciliation(session, first.Intent));
        Assert.False(results[1].RequiresScopedReconciliation(session, second.Intent));
        Assert.True(queue.Blocked);
        Assert.True(queue.FirstFailure!.Value.UnknownCommit);
        Assert.Throws<InvalidOperationException>(queue.ResumeAfterReadback);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExactConflictRemainsRejectedWithOriginalEvidence(bool sqlNull)
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        // SQL NULL is an ordinary native value, not missing CLR evidence.
        var first = sqlNull
            ? SqlWriteExecutor.Prepare(new(Guid.NewGuid(), session, "queue_probe",
                [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))],
                protocolEpoch: epoch), new Adapter())
            : Command(session, epoch, 1);
        var change = first.Intent.Changes[0];
        var conflict = new SqlWriteConflict(change.Target, change.Expected,
            SqlWriteValue.From(sqlNull ? null : "foreign"), change.Desired, false);
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, _ =>
            Task.FromResult(new SqlWriteExecutionResult(SqlWriteExecutionState.Rejected, conflict: conflict))));
        var receipt = await queue.EnqueueScoped(first, gate.Reserve()).WaitAsync(TimeSpan.FromSeconds(5));
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(receipt.Saved);
        Assert.False(receipt.UnknownCommit);
        Assert.Same(first.Intent, receipt.ScopedIntent);
        Assert.Equal(SqlWriteExecutionState.Rejected, receipt.ScopedResult!.State);
        Assert.Same(conflict, receipt.ScopedResult.Conflict);
        Assert.True(queue.Blocked);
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
        Assert.True(queue.Blocked);
        var later = Command(session, epoch, 3);
        Assert.Same(later.Intent, (await queue.EnqueueScoped(later, gate.Reserve())).ScopedIntent);
        Assert.Equal(0, attempts);
        queue.ResumeAfterReadback();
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

    [Fact]
    public async Task DuplicateReservationCannotReleaseInFlightWriteOrAdmitLaterInput()
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, async c =>
        {
            entered.TrySetResult(true);
            await finish.Task.ConfigureAwait(false);
            return Confirm(c);
        }));
        var first = Command(session, epoch, 1);
        var reservation = gate.Reserve();
        var pending = queue.EnqueueScoped(first, reservation);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var duplicate = Command(session, epoch, 2);
            var legacyAttempts = 0;
            var legacy = new ContractCellSaveQueue(_ =>
            {
                legacyAttempts++;
                return Task.FromResult(ContractCellSaveQueue.Receipt.Success("legacy"));
            });
            Assert.False((await legacy.Enqueue(new(2, "note", "wrong protocol"), reservation)).Saved);
            Assert.True(legacy.Blocked);
            Assert.Equal(0, legacyAttempts);
            Assert.Throws<InvalidOperationException>(() => { _ = legacy.EnqueueScoped(duplicate, reservation); });
            Assert.Throws<InvalidOperationException>(() => { _ = queue.Enqueue(new(2, "note", "wrong protocol"), reservation); });
            var rejected = await queue.EnqueueScoped(duplicate, reservation);
            Assert.False(rejected.Saved);
            Assert.Same(duplicate.Intent, rejected.ScopedIntent);
            Assert.True(queue.Blocked);
            using var next = gate.Reserve();
            var waiting = next.WaitAsync();
            Assert.False(waiting.IsCompleted);
            finish.TrySetResult(true);
            Assert.True((await pending.WaitAsync(TimeSpan.FromSeconds(5))).Saved);
            await waiting.WaitAsync(TimeSpan.FromSeconds(5));
            await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(queue.Blocked);
        }
        finally { finish.TrySetResult(true); }
    }

    [Fact]
    public async Task DifferentGateAndReversedReservationsAreRefusedWithoutLosingInput()
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        var other = new OrderedWriteGate();
        var dispatched = new List<Guid>();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, c =>
        {
            dispatched.Add(c.Intent.OperationId);
            return Task.FromResult(Confirm(c));
        }));
        using var hold = gate.Reserve();
        var earlier = gate.Reserve();
        var accepted = Command(session, epoch, 2);
        var pending = queue.EnqueueScoped(accepted, gate.Reserve());
        var reversed = Command(session, epoch, 1);
        var reversedResult = await queue.EnqueueScoped(reversed, earlier);
        Assert.False(reversedResult.Saved);
        Assert.Same(reversed.Intent, reversedResult.ScopedIntent);
        Assert.True(queue.Blocked);
        hold.Dispose();
        Assert.True((await pending.WaitAsync(TimeSpan.FromSeconds(5))).Saved);
        await queue.WhenIdleAsync();
        queue.ResumeAfterReadback();
        var foreign = Command(session, epoch, 3);
        var foreignResult = await queue.EnqueueScoped(foreign, other.Reserve());
        Assert.False(foreignResult.Saved);
        Assert.Same(foreign.Intent, foreignResult.ScopedIntent);
        Assert.True(queue.Blocked);
        Assert.Equal(new[] { accepted.Intent.OperationId }, dispatched);
    }

    [Fact]
    public async Task ClaimedReservationIsRefusedWithoutReleasingItsOriginalOwner()
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        using var original = gate.Reserve();
        await original.WaitAsync();
        var attempts = 0;
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, c =>
        {
            attempts++;
            return Task.FromResult(Confirm(c));
        }));
        var command = Command(session, epoch, 1);
        var rejected = await queue.EnqueueScoped(command, original);
        Assert.False(rejected.Saved);
        Assert.Same(command.Intent, rejected.ScopedIntent);
        using var successor = gate.Reserve();
        var waiting = successor.WaitAsync();
        Assert.False(waiting.IsCompleted);
        original.Dispose();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, attempts);

        // The inverse direction must also preserve the accepted legacy ticket.
        var legacyGate = new OrderedWriteGate();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var legacy = new ContractCellSaveQueue(async (_, ticket) =>
        {
            await ticket!.WaitQueuedAsync();
            entered.TrySetResult(true);
            await finish.Task;
            return ContractCellSaveQueue.Receipt.Success("legacy");
        });
        var legacyTicket = legacyGate.Reserve();
        var pending = legacy.Enqueue(new(1, "note", "original"), legacyTicket);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False((await queue.EnqueueScoped(command, legacyTicket)).Saved);
            Assert.False((await legacy.Enqueue(new(2, "note", "duplicate"), legacyTicket)).Saved);
            using var next = legacyGate.Reserve();
            var nextWait = next.WaitAsync();
            Assert.False(nextWait.IsCompleted);
            finish.TrySetResult(true);
            Assert.True((await pending.WaitAsync(TimeSpan.FromSeconds(5))).Saved);
            await nextWait.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, attempts);
        }
        finally { finish.TrySetResult(true); }
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SealStopsAdmissionsButDrainsAcceptedPrefixWithoutCancellingCommit(bool unknown)
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var attempts = new List<Guid>();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, c =>
        {
            attempts.Add(c.Intent.OperationId);
            return Task.FromResult(unknown
                ? new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed)
                : Confirm(c));
        }));
        var first = Command(session, epoch, 1);
        var second = Command(session, epoch, 2);
        var a = queue.EnqueueScoped(first, gate.Reserve());
        var b = queue.EnqueueScoped(second, gate.Reserve());
        var closed = queue.SealScopedAndDrainAsync();
        Assert.False(closed.IsCompleted);
        Assert.True(queue.Blocked);
        Assert.Same(closed, queue.SealScopedAndDrainAsync());
        var late = Command(session, epoch, 3);
        var lateReceipt = await queue.EnqueueScoped(late, gate.Reserve());
        Assert.False(lateReceipt.Saved);
        Assert.Same(late.Intent, lateReceipt.ScopedIntent);
        Assert.Null(lateReceipt.ScopedResult);
        hold.Dispose();
        await closed.WaitAsync(TimeSpan.FromSeconds(5));
        var receipts = await Task.WhenAll(a, b);
        Assert.Equal(0, queue.PendingCount);
        Assert.Equal(unknown ? 1 : 2, attempts.Count);
        Assert.Equal(unknown, receipts[0].UnknownCommit);
        Assert.Equal(!unknown, receipts[1].Saved);
        Assert.Same(second.Intent, receipts[1].ScopedIntent);
        if (unknown) Assert.True(queue.FirstFailure!.Value.UnknownCommit);
        else Assert.Null(queue.FirstFailure);
        Assert.Throws<InvalidOperationException>(queue.ResumeAfterReadback);
        Assert.True(queue.SealScopedAndDrainAsync().IsCompletedSuccessfully);
    }

    [Fact]
    public async Task SealEmptyScopedContextCannotBeReopened()
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch,
            c => Task.FromResult(Confirm(c))));
        Assert.True(queue.SealScopedAndDrainAsync().IsCompletedSuccessfully);
        Assert.True(queue.Blocked);
        Assert.Throws<InvalidOperationException>(queue.ResumeAfterReadback);
        var input = Command(session, epoch, 1);
        var rejected = await queue.EnqueueScoped(input, new OrderedWriteGate().Reserve());
        Assert.False(rejected.Saved);
        Assert.Same(input.Intent, rejected.ScopedIntent);
        Assert.Null(rejected.ScopedResult);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProtectedPositionSubmissionRetainsInputUntilOwnerResolution(bool unknown)
    {
        var session = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var gate = new OrderedWriteGate();
        using var hold = gate.Reserve();
        var publication = new SqlNoteFeedPublicationGate(new(7, [1, 2]), new(epoch, 10, 2, 1));
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, c =>
            Task.FromResult(unknown ? new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed) : Confirm(c))));
        var intent = new SqlWriteIntent(Guid.NewGuid(), session, "queue_probe",
            [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))],
            [new(new(SqlWriteEntity.Position, 1, "system_id"), SqlWriteValue.From(11L)),
             new(new(SqlWriteEntity.System, 11, "contract_id"), SqlWriteValue.From(7L))],
            protocolEpoch: epoch);
        var stale = publication.TryBegin()!;
        var submission = queue.EnqueueProtectedPosition(SqlWriteExecutor.Prepare(intent, new Adapter()), gate, publication);
        Assert.Same(intent, submission.Intent);
        Assert.Throws<InvalidOperationException>(submission.ReleaseAfterOwnerResolution);
        Assert.Null(publication.TryBegin());
        publication.Release(stale);
        var current = publication.TryBegin()!;
        Assert.Contains(current.Pending, pending => pending == (1L, SqlPositionFeedFields.Note));
        hold.Dispose();
        // Keep this test on the gate's owner thread; the actual queue uses a worker.
        var receipt = submission.Completion.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Assert.Equal(!unknown, receipt.Saved);
        Assert.Equal(unknown, receipt.UnknownCommit);
        Assert.Same(intent, receipt.ScopedIntent);
        publication.Release(current);
        current = publication.TryBegin()!;
        Assert.Contains(current.Pending, pending => pending == (1L, SqlPositionFeedFields.Note));
        publication.Release(current);
        if (!unknown)
        {
            // Simulate successful local receipt publication by the owner.
            submission.ReleaseAfterOwnerResolution();
            Assert.Empty(publication.TryBegin()!.Pending);
        }
        else
        {
            // No journal reconciliation in this pure test: keep protection and input.
            Assert.True(queue.Blocked);
            Assert.Contains(publication.TryBegin()!.Pending, pending => pending == (1L, SqlPositionFeedFields.Note));
            publication.Close();
        }
    }

}
