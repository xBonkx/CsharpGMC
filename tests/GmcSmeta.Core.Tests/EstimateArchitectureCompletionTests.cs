using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateArchitectureCompletionTests
{
    [Theory]
    [InlineData("=5", false, "=(5)")]
    [InlineData("=[1]*2", false, "=(3)*2")]
    [InlineData("=0", true, "=0")]
    [InlineData("=1-1", true, null)]
    [InlineData("=[2]", false, null)]
    public void FormulaResolutionRetainsStorageAndStageRules(string text, bool stage, string? expected)
    {
        var result = EstimateCellFormula.ResolveCommit(text, new Dictionary<int, decimal> { [1] = 3m },
            "r", "r", false, 0, stage);
        Assert.Equal(expected, result.Input);
    }

    [Theory]
    [InlineData("r", "s", false, 0)]
    [InlineData("r", "r", true, 0)]
    [InlineData("r", "r", false, 1)]
    [InlineData("", "", false, 0)]
    public void FormulaCannotCommitOnUnconfirmedSnapshot(string captured, string current, bool conflict, int pending) =>
        Assert.Null(EstimateCellFormula.ResolveCommit("=5", new Dictionary<int, decimal>(),
            captured, current, conflict, pending, false).Input);

    [Theory]
    [InlineData("1\n2\n", true, false)]
    [InlineData("1\n\n2\n", false, true)]
    [InlineData("1\tшт\n2\tм", false, false)]
    [InlineData("-1\n2", false, false)]
    [InlineData("1,5\r\n2", true, false)]
    public void ClipboardClassificationPreservesBlankRows(string input, bool numeric, bool gaps)
    {
        Assert.Equal(numeric, EstimateClipboardPolicy.TryParseNumberColumn(input, out _));
        Assert.Equal(gaps, EstimateClipboardPolicy.NumericColumnHasGaps(input));
    }

    [Fact]
    public void SparseTrackerPreservesOrderAndDetectsInterveningWrite()
    {
        var tracker = new EstimateSparseReadbackTracker();
        tracker.Note(3, true);
        tracker.Note(1, true);
        tracker.Note(3, true);
        Assert.Equal(new long[] { 3, 1, 3 }, tracker.Drain());
        Assert.False(tracker.HasChanges);
        tracker.Note(2, true);
        Assert.True(tracker.HasChanges);
        Assert.Equal(new long[] { 2 }, tracker.Drain());
    }

    [Fact]
    public void StructuralOrUnsafeWriteForcesFullReadback()
    {
        var tracker = new EstimateSparseReadbackTracker();
        tracker.Note(1, true);
        tracker.Note(2, false);
        tracker.Note(3, true);
        Assert.True(tracker.HasChanges);
        Assert.Null(tracker.Drain());
        Assert.False(tracker.HasChanges);
        tracker.Note(4, true);
        tracker.Invalidate();
        Assert.Null(tracker.Drain());
        tracker.Note(0, true);
        Assert.Null(tracker.Drain());
        tracker.Note(5, true);
        Assert.Equal(new long[] { 5 }, tracker.Drain());
    }

    [Theory]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, false, false, false, true)]
    [InlineData(false, true, false, false, true)]
    [InlineData(false, false, true, false, true)]
    [InlineData(false, false, false, true, true)]
    public void DetachRetainsUnfinishedReadRequest(bool existing, bool refreshing, bool active, bool timer, bool expected) =>
        Assert.Equal(expected, EstimateEditorPolicy.NeedsReloadOnDetach(existing, refreshing, active, timer));
}
