using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlNoteFeedReadbackTests
{
    private static SqlWriteFeedCursor Cursor() => new(Guid.NewGuid(), 10, 2, 1);
    private static SqlWriteTarget Note(long id) => new(SqlWriteEntity.Position, id, "note");
    private static SqlWriteFeedPage Page(SqlNoteFeedReadTicket ticket, params SqlWriteTarget[][] targets)
    {
        var next = new SqlWriteFeedCursor(ticket.Cursor.ProtocolEpoch, ticket.Cursor.Version + 1,
            ticket.Cursor.TrackingStartVersion, ticket.Cursor.JournalTableObjectId);
        return new(next, targets.Select(t => new SqlWriteNotification(Guid.NewGuid(), Guid.NewGuid(),
            ticket.Cursor.ProtocolEpoch, new string('A', 64), next.Version, t)));
    }

    [Fact]
    public void ScopeFiltersOtherRowsAndDeduplicatesRepeatedChanges()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2, 3]), Cursor());
        var ticket = gate.TryBegin()!;
        var plan = SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(1), Note(10)], [Note(1), Note(2)]));
        Assert.Equal(SqlNoteFeedRefreshState.Ready, plan.State);
        Assert.Equal(new long[] { 1, 2 }, plan.Positions);
        Assert.Empty(SqlNoteFeedReadback.Plan(ticket, Page(ticket, [Note(100)])).Positions);
    }

    [Fact]
    public void PendingOverlapDefersWholePageButIndependentPageRemainsEligible()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2]), Cursor());
        gate.SetPending(1, true);
        var ticket = gate.TryBegin()!;
        var mixed = Page(ticket, [Note(1), Note(2)]);
        var plan = SqlNoteFeedReadback.Plan(ticket, mixed);
        Assert.Equal(SqlNoteFeedRefreshState.DeferredPendingInput, plan.State);
        Assert.Empty(plan.Positions);
        Assert.True(gate.Reject(new(ticket, mixed, plan.State, [])));
        Assert.Same(ticket.Cursor, gate.Cursor);
        var next = gate.TryBegin()!;
        Assert.Equal(new long[] { 2 }, SqlNoteFeedReadback.Plan(next, Page(next, [Note(2)])).Positions);
    }

    [Fact]
    public void LocalEditOrViewRetirementRejectsLateReadAndStaleRelease()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1, 2]), Cursor());
        var stale = gate.TryBegin()!;
        Assert.Null(gate.TryBegin());
        gate.SetPending(1, true);
        Assert.Null(gate.TryBegin()); // Retired worker still owns the physical slot.
        gate.Release(stale);
        var current = gate.TryBegin()!;
        gate.Release(stale);
        Assert.Null(gate.TryBegin());
        var oldResult = new SqlNoteFeedRefreshResult(stale, Page(stale, [Note(2)]), SqlNoteFeedRefreshState.Ready, []);
        Assert.False(gate.CanPublish(oldResult));
        Assert.False(gate.ConfirmPublished(oldResult));
        Assert.Same(stale.Cursor, gate.Cursor);
        var result = new SqlNoteFeedRefreshResult(current, Page(current, [Note(2)]), SqlNoteFeedRefreshState.Ready, []);
        Assert.True(gate.CanPublish(result));
        gate.Close();
        Assert.False(gate.ConfirmPublished(result));
        Assert.Null(gate.TryBegin());
    }

    [Fact]
    public void SuccessfulPublicationAdvancesExactlyOnceAndResyncCannotSilentlyAdvance()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1]), Cursor());
        var ticket = gate.TryBegin()!;
        var page = Page(ticket, [Note(100)]);
        var result = new SqlNoteFeedRefreshResult(ticket, page, SqlNoteFeedRefreshState.Ready, []);
        Assert.True(gate.ConfirmPublished(result));
        Assert.Same(page.Cursor, gate.Cursor);
        Assert.False(gate.ConfirmPublished(result));
        var next = gate.TryBegin()!;
        var unknown = Page(next, [new(SqlWriteEntity.Contract, 99, "locked")]);
        var plan = SqlNoteFeedReadback.Plan(next, unknown);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync, plan.State);
        Assert.True(gate.Reject(new(next, unknown, plan.State, [])));
        Assert.Same(page.Cursor, gate.Cursor);
        Assert.Null(gate.TryBegin());
    }

    [Fact]
    public async Task CancelledBackgroundReadDoesNotOpenAnyConnection()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, [1]), Cursor());
        var ticket = gate.TryBegin()!;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SqlNoteFeedReadback.ReadAsync("invalid connection must not be opened", ticket, cts.Token));
    }

    [Fact]
    public void OversizedPageDoesNotAllocateUnboundedReadbackOrAdvanceCursor()
    {
        var gate = new SqlNoteFeedPublicationGate(new(7, Enumerable.Range(1, 500).Select(i => (long)i)), Cursor());
        var ticket = gate.TryBegin()!;
        var plan = SqlNoteFeedReadback.Plan(ticket, Page(ticket,
            Enumerable.Range(1, 150).Select(i => Note(i)).ToArray(),
            Enumerable.Range(151, 150).Select(i => Note(i)).ToArray()));
        Assert.Equal(SqlNoteFeedRefreshState.ReducePageSize, plan.State);
        Assert.Empty(plan.Positions);
        Assert.Equal(SqlNoteFeedRefreshState.RequiresResync,
            SqlNoteFeedReadback.Plan(ticket, Page(ticket, Enumerable.Range(1, 300).Select(i => Note(i)).ToArray())).State);
    }
}
