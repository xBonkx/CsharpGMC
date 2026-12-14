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
        var checkpoint = summary.IndexOf("CaptureOwnedProjectionCheckpoint", StringComparison.Ordinal);
        var guard = summary.IndexOf("if (!OriginalCurrent()) return;", checkpoint, StringComparison.Ordinal);
        var quiet = summary.IndexOf("if (checkpoint.Unchanged)", guard, StringComparison.Ordinal);
        var reload = summary.IndexOf("await LoadCostSummaryAsync(force: true);", quiet, StringComparison.Ordinal);
        Assert.True(checkpoint >= 0 && guard > checkpoint && quiet > guard && reload > quiet);
        Assert.Contains("return;", summary[quiet..reload]);
        Assert.Contains("refreshed.IsCompletedContinuationOf(checkpoint.Cursor)", summary);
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
