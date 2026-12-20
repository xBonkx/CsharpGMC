namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryBulkMarkupOwnershipTests
{
    [Fact]
    public void ConfirmedMarkupReservesEditorDuringWorkerPreparationAndReleasesItBeforeOneFifoWrite()
    {
        var owner = BulkMarkup();
        var accepted = owner.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        var reserve = owner.IndexOf("Interlocked.Increment(ref _pendingWrites)", StringComparison.Ordinal);
        var worker = owner.IndexOf("await Task.Run", StringComparison.Ordinal);
        var prepare = owner.IndexOf("SqlFinancialGraphCommand.CreateSummaryMarkup(financial.Original, planIds, percent", StringComparison.Ordinal);
        var release = owner.IndexOf("Interlocked.Decrement(ref _pendingWrites)", StringComparison.Ordinal);
        var queue = owner.IndexOf("SubmitScopedCellAsync(prepared, planIds", StringComparison.Ordinal);
        Assert.True(accepted >= 0 && accepted < reserve && reserve < worker && worker < prepare &&
            prepare < release && release < queue);
        Assert.Contains("AttachSaveCloseGuard();", owner[accepted..reserve]);
        Assert.Contains("_scopedWritePending = true;", owner[accepted..reserve]);
        Assert.Contains("finally", owner[prepare..release]);
        Assert.Contains("_scopedWritePending = false;", owner[prepare..release]);
        Assert.Contains("if (!Ready())", owner[release..queue]);
        Assert.Single(owner.Split("SubmitScopedCellAsync(", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void RecreatedObserverAtSameWatermarkIsHarmlessButPeerOrSelectionChangeDoesNotPass()
    {
        var markup = BulkMarkup();
        var start = markup.IndexOf("bool OwnerCurrent()", StringComparison.Ordinal);
        var end = markup.IndexOf("bool Ready()", StringComparison.Ordinal);
        var owner = markup[start..end];
        Assert.Contains("ReferenceEquals(observed, _summaryFeedObserved)", owner);
        Assert.Contains("currentObserved.Version == observed.Version", owner);
        Assert.Contains("currentObserved.IsCompletedContinuationOf(observed)", owner);
        Assert.Contains("ReferenceEquals(financial, _scopedSummaryFinancial)", owner);
        Assert.Contains("ReferenceEquals(cursor, _scopedSummaryCursor)", owner);
        Assert.Contains("ReferenceEquals(owner, _scopedSummaryOwner)", owner);
        Assert.Contains("ReferenceEquals(data, _costSummaryData)", owner);
        Assert.Contains("selectedIds.SetEquals(SummarySelectedIds())", owner);
        Assert.DoesNotContain("ScopedSummaryInputReady", owner);
    }

    private static string BulkMarkup()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.CostSummary.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var summary = File.ReadAllText(Path.Combine(root!.FullName, relative));
        return summary[summary.IndexOf("private async Task ApplyScopedSummaryMarkupAsync(", StringComparison.Ordinal)..
            summary.IndexOf("private async Task SummaryMarkupAsync(", StringComparison.Ordinal)];
    }
}
