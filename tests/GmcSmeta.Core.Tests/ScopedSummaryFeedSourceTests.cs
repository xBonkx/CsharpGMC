namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryFeedSourceTests
{
    [Fact]
    public void SummaryPollingUsesSharedCheckpointAndNeverPublishesAnUnprovedDelta()
    {
        var feed = Source("EstimateView.ScopedFeed.cs");
        Assert.Contains("SummaryPanel.IsVisibleChanged", feed);
        Assert.Contains("await PollScopedSummaryAsync();", feed);
        var summary = Source("EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("!HasGridEdit(SummaryGrid)", summary);
        Assert.Contains("ReferenceEquals(displayed, _scopedSummaryCursor)", summary);
        Assert.Contains("CaptureOwnedProjectionCheckpoint", summary);
        Assert.Contains("_summaryFeedVisit == visit", summary);
        Assert.Contains("_summarySearchProjection.IsPending", summary);
        Assert.Contains("!checkpoint.Unchanged && checkpoint.Cursor.IsCompletedContinuationOf(owner)", summary);
        Assert.Contains("if (!OriginalCurrent() || !SameSummaryProjectionOptions(", summary);
        Assert.Contains("PublishLoadedSummary(data, prepared, revision, null, result.Checkpoint.Cursor, owner)", summary);
        Assert.Contains("PublishLoadedSummary(snapshot.Data, snapshot.Prepared!", Source("EstimateView.CostSummary.cs"));
        Assert.Equal(1, summary.Split("RunOwnedSchema32Async", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("LoadCostSummaryAsync", summary);
        Assert.DoesNotContain("SqlServerDatabase.Revision", summary);
    }

    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }
}
