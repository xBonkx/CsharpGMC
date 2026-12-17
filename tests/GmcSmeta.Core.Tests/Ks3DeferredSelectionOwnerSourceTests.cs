namespace GmcSmeta.Core.Tests;

public sealed class Ks3DeferredSelectionOwnerSourceTests
{
    [Fact]
    public void DeferredRestoreChecksLivePaneBeforeAndAfterWpfReentrancy()
    {
        var source = Source("AllContractActsWindow.Selection.cs");
        var restore = source[source.IndexOf("private void QueueTreeSelection", StringComparison.Ordinal)..]
            .ReplaceLineEndings("\n");
        Assert.Contains("!_closed && version == _selectionVersion && IsLoaded && IsVisible && CanRead", restore);
        Assert.Contains("Dispatcher.BeginInvoke(new Action(() =>\n        {\n            if (!RequestCurrent()) return;", restore);
        Assert.Contains("parent.IsExpanded = expanded;\n                        if (!RequestCurrent()) return;", restore);
        Assert.Contains("parent.IsExpanded = true;\n                        if (!RequestCurrent()) return;", restore);
        Assert.Contains("parent.UpdateLayout();\n                        if (!RequestCurrent()) return;", restore);
        Assert.Contains("if (!RequestCurrent()) return;\n                if (target is not null) target.IsSelected = true;", restore);
    }

    [Fact]
    public void ShowingTreeAgainQueuesCurrentSelectionAndExpansion()
    {
        var tree = Source("AllContractActsWindow.xaml.cs").ReplaceLineEndings("\n");
        Assert.Contains("if (IsVisible)\n            {\n                QueueTreeSelection(restoreExpansion: true);", tree);
    }

    [Fact]
    public void IdleRestoreKeepsOneExactRequestForAcceptedUnchangedPoll()
    {
        var restore = Source("AllContractActsWindow.Selection.cs").ReplaceLineEndings("\n");
        var feed = Source("AllContractActsWindow.ScopedFeed.cs");
        var loading = restore.IndexOf("if (!_loading)", StringComparison.Ordinal);
        var admitted = restore.IndexOf("if (CanUseScopedIdleOverview()) return true;", StringComparison.Ordinal);
        Assert.True(loading >= 0 && admitted > loading);
        Assert.Contains("_scopedCursor is not { IsPartial: false } cursor", restore[loading..admitted]);
        Assert.Contains("!ReferenceEquals(_scope, _scopedBasis?.Scope)", restore[loading..admitted]);
        Assert.Contains("request != _requestVersion || !ReferenceEquals(source, ActsTree.ItemsSource)", restore);
        Assert.Contains("_resumeIdleTreeSelection = Schedule;", restore);
        Assert.Contains("_resumeIdleTreeSelection = null;\n        resume?.Invoke();", restore);
        var unchanged = feed[feed.IndexOf("if (loaded.Groups is null)", StringComparison.Ordinal)..
            feed.IndexOf("await RefreshActsAsync", StringComparison.Ordinal)];
        var accepted = unchanged.IndexOf("_scopedOverviewFeedCursor=cursor;", StringComparison.Ordinal);
        Assert.True(accepted >= 0);
        Assert.Contains("ResumeIdleTreeSelection();", unchanged[accepted..]);
        var tree = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("QueueTreeSelection(restoreExpansion: true, idleRefresh: true);", tree);
        Assert.Contains("_resumeIdleTreeSelection = null;\n        ++_selectionVersion;", tree.ReplaceLineEndings("\n"));
        Assert.Contains("_resumeIdleTreeSelection = null;\n        _scopedOverviewPollTimer", feed.ReplaceLineEndings("\n"));
        Assert.Contains("!_updatingSelection && CanUseScopedIdleOverview(publishing)", feed);
    }

    private static string Source(string file)
    {
        var path = Path.Combine("src", "GmcSmeta.App", file);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }
}
