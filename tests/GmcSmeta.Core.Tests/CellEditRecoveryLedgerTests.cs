using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CellEditRecoveryLedgerTests
{
    [Fact]
    public void ContractFieldRetainsIdentityWithoutInventingPositionIds()
    {
        var ledger = new CellEditRecoveryLedger();
        var edit = ledger.BeginContract(9, "t_sell", "123,45", "Транспорт");
        ledger.RecordFailure(edit, false, "Not sent");
        var failure = Assert.Single(ledger.Snapshot());
        Assert.Equal(9, failure.Edit.ContractId);
        Assert.Empty(failure.Edit.PositionIds);
        Assert.False(failure.Edit.IsDraft);
        Assert.Equal("123,45", failure.Edit.Input);
    }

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
        ledger.Acknowledge(snapshot);
        Assert.Equal(second, Assert.Single(ledger.Snapshot()).Edit);
        ledger.Acknowledge(ledger.Snapshot());
        Assert.Equal(0, ledger.Count);
        Assert.Empty(ledger.Snapshot());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LateFailureOfEarlierInputIsStillUnseenAfterReport(bool acknowledge)
    {
        var ledger = new CellEditRecoveryLedger();
        var earlier = ledger.BeginContract(12, "price", "1,23", "Ранее");
        var later = ledger.BeginContract(12, "qty", "4", "Позже");
        ledger.RecordFailure(later, false, "Not sent");
        var shown = ledger.Snapshot();
        var shownVersion = ledger.ReportVersion;
        ledger.RecordFailure(later, false, "Duplicate");
        Assert.Equal(shownVersion, ledger.ReportVersion);
        ledger.RecordFailure(earlier, true, "Unknown COMMIT");
        if (acknowledge) ledger.Acknowledge(shown);
        Assert.True(ledger.ReportVersion > shownVersion);
        Assert.Equal(acknowledge ? 1 : 2, ledger.Count);
        var unseen = ledger.Snapshot()[0];
        Assert.Equal(earlier, unseen.Edit);
        Assert.True(unseen.UnknownCommit);
        Assert.Equal("1,23", unseen.Edit.Input);
    }

    [Fact]
    public void DraftRecoveryKeepsOrderAndOnlyResolvesConfirmedIdentity()
    {
        var ledger = new CellEditRecoveryLedger();
        var first = ledger.BeginDraft(-5, "qty", "=2+3", "New row");
        var second = ledger.BeginDraft(-5, "note", "first\nsecond\tline", "New row");
        var mapped = CellEditRecoveryLedger.ResolveDraft(first, 123);
        ledger.RecordFailure(second, false, "Insert not confirmed");
        ledger.RecordFailure(mapped, true, "Cell COMMIT unknown");
        var entries = ledger.Snapshot();
        Assert.Equal(first.Sequence, entries[0].Edit.Sequence);
        Assert.False(entries[0].Edit.IsDraft);
        Assert.Equal(new long[] { 123 }, entries[0].Edit.PositionIds);
        Assert.Equal("=2+3", entries[0].Edit.Input);
        Assert.True(entries[0].UnknownCommit);
        Assert.True(entries[1].Edit.IsDraft);
        Assert.Equal(new long[] { -5 }, entries[1].Edit.PositionIds);
        Assert.Equal("first\nsecond\tline", entries[1].Edit.Input);
        Assert.False(entries[1].UnknownCommit);
        Assert.Throws<ArgumentException>(() => CellEditRecoveryLedger.ResolveDraft(first, -5));
        Assert.Throws<ArgumentException>(() => CellEditRecoveryLedger.ResolveDraft(mapped, 123));
        Assert.Throws<ArgumentException>(() => ledger.BeginDraft(123, "qty", "2", ""));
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
