using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CellEditRecoveryLedgerTests
{
    [Fact]
    public void OutOfOrderContinuationsPreserveExactInputAndSubmissionOrder()
    {
        var ledger = new CellEditRecoveryLedger();
        var ids = new long[] { 11, 12 };
        var saved = ledger.Begin(new long[] { 11 }, "qty", "2", "A");
        var uncertain = ledger.Begin(ids, "price", "=2+3", "Group");
        var skipped = ledger.Begin(new long[] { 11 }, "note", "first\nsecond\tline", "A");
        ids[0] = 999;
        ledger.RecordFailure(skipped, false, "Not sent");
        ledger.RecordFailure(uncertain, true, "Connection lost");
        ledger.RecordFailure(uncertain, false, "Late duplicate");
        var entries = ledger.Snapshot();
        Assert.Equal(new[] { uncertain.Sequence, skipped.Sequence }, entries.Select(e => e.Edit.Sequence));
        Assert.DoesNotContain(entries, e => e.Edit.Sequence == saved.Sequence);
        Assert.Equal(new long[] { 11, 12 }, entries[0].Edit.PositionIds);
        Assert.True(entries[0].UnknownCommit);
        Assert.Equal("Connection lost", entries[0].Error);
        Assert.Equal("=2+3", entries[0].Edit.Input);
        Assert.Equal("first\nsecond\tline", entries[1].Edit.Input);
    }

    [Fact]
    public void AcknowledgingReportDoesNotClearLaterFailures()
    {
        var ledger = new CellEditRecoveryLedger();
        var first = ledger.Begin(new long[] { 1 }, "name", "one", "A");
        var second = ledger.Begin(new long[] { 1 }, "name", "two", "A");
        ledger.RecordFailure(first, false, "Rejected");
        var snapshot = ledger.Snapshot();
        ledger.RecordFailure(second, false, "Rejected");
        ledger.AcknowledgeThrough(snapshot[^1].Edit.Sequence);
        Assert.Equal(second, Assert.Single(ledger.Snapshot()).Edit);
        ledger.AcknowledgeThrough(second.Sequence);
        Assert.Equal(0, ledger.Count);
        Assert.Equal(0L, ledger.LatestSequence);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void TemporaryIdentityIsNotARecoveryTarget(long id)
    {
        var ledger = new CellEditRecoveryLedger();
        Assert.Throws<ArgumentException>(() => ledger.Begin(new[] { id }, "qty", "1", ""));
    }
}
