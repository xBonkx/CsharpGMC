using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class CostTabRevisionPolicyTests
{
    [Theory]
    [InlineData("r", "r", "r", false, true)]
    [InlineData("r", "r", "foreign", false, false)]
    [InlineData("r", "old", "r", false, false)]
    [InlineData("", "", "", false, false)]
    [InlineData("r", "r", "r", true, false)]
    public void ReuseRequiresLiveObservedRevision(string expected, string cached, string observed, bool forced, bool reuse) =>
        Assert.Equal(reuse, CostTabRevisionPolicy.CanReuse(expected, cached, observed, forced));

    [Theory]
    [InlineData("r", "r", "r", 0, true, false)]
    [InlineData("r", "r", "foreign", 0, false, true)]
    [InlineData("r", "new", "r", 0, false, false)]
    [InlineData("r", "r", "r", 1, false, false)]
    [InlineData("r", "r", "foreign", 1, false, false)]
    [InlineData("", "", "", 0, false, false)]
    public void PublicationRejectsForeignOrPendingRevision(string expected, string current, string observed,
        int pending, bool publish, bool reconcile)
    {
        Assert.Equal(publish, CostTabRevisionPolicy.CanPublish(expected, current, observed, pending));
        Assert.Equal(reconcile, CostTabRevisionPolicy.NeedsParentReadback(expected, current, observed, pending));
    }

    [Theory]
    [InlineData(1, "r", "r", "r", true, false, true, true)]
    [InlineData(2, "r", "r", "r", true, false, true, false)]
    [InlineData(1, "r", "old", "r", true, false, true, false)]
    [InlineData(1, "r", "r", "old", true, false, true, false)]
    [InlineData(1, "r", "r", "r", false, false, true, false)]
    [InlineData(1, "r", "r", "r", true, true, true, false)]
    [InlineData(1, "r", "r", "r", true, false, false, false)]
    [InlineData(1, "", "", "", true, false, true, false)]
    public void PublishedBaselineReuseRequiresCompleteSettledMatchingParent(
        int contract, string expected, string published, string baselineRevision,
        bool hasBaseline, bool forced, bool settled, bool reuse)
    {
        var baseline = hasBaseline
            ? new CellWriteBaseline(new UndoSnapshot(1, new()), "same")
            : null;
        Assert.Equal(reuse, CostTabRevisionPolicy.CanReusePublishedBaseline(contract,
            expected, published, baselineRevision, baseline, forced, settled));
    }

    [Theory]
    [InlineData("", 0, 0)]
    [InlineData("foreign", 0, 0)]
    [InlineData("r", 1, 1)]
    public void ReadbackWithoutReceiptRequiresExpectedRevision(string observed, int dataReads, int baselineReads)
    {
        var baseline = new CellWriteBaseline(new UndoSnapshot(1, new()), "same");
        int dataCount = 0, baselineCount = 0;
        var accepted = CostTabRevisionPolicy.ReadConfirmedSnapshot(1, "r", null, null,
            () => observed, () => ++dataCount, () => { baselineCount++; return baseline; });
        Assert.Equal(dataReads, dataCount);
        Assert.Equal(baselineReads, baselineCount);
        if (observed == "r")
        {
            Assert.NotNull(accepted);
            Assert.Same(baseline, accepted!.Baseline);
            Assert.False(accepted.Independent);
        }
        else Assert.Null(accepted);
    }

    [Fact]
    public void ReadbackReusesReceiptAndRetriesOnlyTornRevisionFence()
    {
        var receipt = new CellWriteBaseline(new UndoSnapshot(1, new()), "same");
        var revisions = new Queue<string>(new[] { "r", "torn", "r", "r" });
        int reads = 0;
        var accepted = CostTabRevisionPolicy.ReadConfirmedSnapshot(1, "r", receipt, null,
            () => revisions.Dequeue(), () => ++reads,
            () => throw new InvalidOperationException("Same revision reuses receipt."));
        Assert.NotNull(accepted);
        Assert.Equal(2, accepted!.Data);
        Assert.Same(receipt, accepted.Baseline);
        Assert.False(accepted.Independent);
        Assert.Empty(revisions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadbackRejectsForeignDocumentEvenAtSameRevision(bool hasReceipt)
    {
        var foreign = new CellWriteBaseline(new UndoSnapshot(2, new()), "same");
        int baselineReads = 0;
        var accepted = CostTabRevisionPolicy.ReadConfirmedSnapshot(1, "r",
            hasReceipt ? foreign : null, null, () => "r", () => 1,
            () => { baselineReads++; return foreign; });
        Assert.Null(accepted);
        Assert.Equal(1, baselineReads);
    }

    [Theory]
    [InlineData(true, true, 0)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    public void ProjectionRequiresSqlReceiptAndFallsBackOnUnsupportedShape(bool sqlReceipt, bool supported, int expectedReads)
    {
        var receipt = new CellWriteBaseline(new UndoSnapshot(1, new(), sqlReadback: sqlReceipt), "same");
        int revisions = 0, reads = 0, projections = 0;
        var accepted = CostTabRevisionPolicy.ReadConfirmedSnapshot(1, "r", receipt, null,
            () => { revisions++; return "r"; }, () => { reads++; return "sql"; },
            () => throw new InvalidOperationException("Same revision reuses receipt."),
            (image, head) => { projections++; Assert.Same(receipt, image); Assert.Equal("r", head); return (supported, "projected"); });
        Assert.NotNull(accepted);
        Assert.Equal(expectedReads, reads);
        Assert.Equal(sqlReceipt ? 1 : 0, projections);
        Assert.Equal(2, revisions);
        Assert.Equal(expectedReads == 0 ? "projected" : "sql", accepted.Data);
        Assert.Same(receipt, accepted.Baseline);
    }

    [Fact]
    public void TornProjectedReadbackFallsBackWhenAnotherRevisionArrives()
    {
        var receipt = new CellWriteBaseline(new UndoSnapshot(1, new(), sqlReadback: true), "same");
        var fresh = new CellWriteBaseline(new UndoSnapshot(1, new(), sqlReadback: true), "same");
        var revisions = new Queue<string>(new[] { "r", "foreign", "foreign", "foreign" });
        int reads = 0, baselines = 0, projections = 0;
        var accepted = CostTabRevisionPolicy.ReadConfirmedSnapshot(1, "r", receipt, null,
            () => revisions.Dequeue(), () => { reads++; return "fresh SQL"; },
            () => { baselines++; return fresh; },
            (_, _) => { projections++; return (true, "old projection"); });
        Assert.NotNull(accepted);
        Assert.Equal("fresh SQL", accepted.Data);
        Assert.Same(fresh, accepted.Baseline);
        Assert.Equal("foreign", accepted.Revision);
        Assert.Equal(1, reads); Assert.Equal(1, baselines); Assert.Equal(1, projections);
        Assert.Empty(revisions);
    }

    [Fact]
    public void ThreeTornReadsFailClosedAndNoBaselineAlsoFails()
    {
        var receipt = new CellWriteBaseline(new UndoSnapshot(1, new()), "same");
        var revisions = new Queue<string>(new[] { "r", "x", "r", "y", "r", "z" });
        int reads = 0;
        Assert.Null(CostTabRevisionPolicy.ReadConfirmedSnapshot(1, "r", receipt, null,
            () => revisions.Dequeue(), () => ++reads,
            () => throw new InvalidOperationException("Same revision reuses receipt.")));
        Assert.Equal(3, reads);
        Assert.Empty(revisions);
        Assert.Null(CostTabRevisionPolicy.ReadConfirmedSnapshot(1, "r", null, null,
            () => "r", () => 1, () => null));
    }

    [Theory]
    [InlineData(1, "r", "r", true, true)]
    [InlineData(2, "r", "r", true, false)]
    [InlineData(1, "r", "foreign", true, false)]
    [InlineData(1, "", "", true, false)]
    [InlineData(1, "r", "r", false, false)]
    public void CommittedBaselineReuseRequiresSameDocumentAndRevision(
        int contract, string expected, string observed, bool hasReceipt, bool reuse)
    {
        var receipt = hasReceipt
            ? new CellWriteBaseline(new UndoSnapshot(1, new()), "same")
            : null;
        Assert.Equal(reuse, CostTabRevisionPolicy.CanReuseCommittedBaseline(contract, expected, observed, receipt));
    }
}
