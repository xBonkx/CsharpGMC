using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class WorkspaceNavigationPolicyTests
{
    [Fact]
    public void EmptyFolderRoutingUsesStoredSectionAndNeverOverridesDocumentKinds()
    {
        Assert.Equal(NavigationMode.Contracts, WorkspaceNavigationPolicy.ForObject(false,
            NavigationMode.Kp, Array.Empty<string>(), NavigationMode.Contracts));
        Assert.Equal(NavigationMode.Kp, WorkspaceNavigationPolicy.ForObject(false,
            NavigationMode.Contracts, new[] { "kp" }, NavigationMode.Contracts));
        Assert.Equal(NavigationMode.Archive, WorkspaceNavigationPolicy.ForObject(true,
            NavigationMode.Contracts, Array.Empty<string>(), NavigationMode.Contracts));
        var enumerations = 0;
        IEnumerable<string> Kinds()
        {
            Assert.Equal(1, ++enumerations);
            yield return "unknown";
            yield return "main";
            yield return "kp";
        }
        Assert.Equal(NavigationMode.Contracts, WorkspaceNavigationPolicy.ForObject(false,
            NavigationMode.Contracts, Kinds()));
        Assert.Equal(1, enumerations);
        Assert.Equal(NavigationMode.Contracts, WorkspaceNavigationPolicy.ForObject(false,
            NavigationMode.Kp, new[] { "unknown" }));
        Assert.Equal(NavigationMode.Archive, WorkspaceNavigationPolicy.ForObject(true,
            NavigationMode.Kp, Kinds()));
        Assert.Equal(1, enumerations);
    }

    [Theory]
    [InlineData(true, "kp", NavigationMode.Archive)]
    [InlineData(false, "kp", NavigationMode.Kp)]
    [InlineData(false, "main", NavigationMode.Contracts)]
    [InlineData(false, "dop", NavigationMode.Contracts)]
    public void DocumentRoutePreservesArchiveAndKind(bool archived, string kind, NavigationMode expected) =>
        Assert.Equal(expected, WorkspaceNavigationPolicy.ForDocument(archived, kind));

    [Theory]
    [InlineData(false, NavigationMode.Contracts, "main,kp", NavigationMode.Contracts)]
    [InlineData(false, NavigationMode.Kp, "main,kp", NavigationMode.Kp)]
    [InlineData(false, NavigationMode.Archive, "main,kp", NavigationMode.Kp)]
    [InlineData(false, NavigationMode.Contracts, "kp", NavigationMode.Kp)]
    [InlineData(false, NavigationMode.Kp, "dop", NavigationMode.Contracts)]
    [InlineData(false, NavigationMode.Contracts, "", NavigationMode.Kp)]
    [InlineData(true, NavigationMode.Kp, "main,kp", NavigationMode.Archive)]
    public void ObjectRouteRetainsCurrentAvailableMode(bool archived, NavigationMode current,
        string kinds, NavigationMode expected) =>
        Assert.Equal(expected, WorkspaceNavigationPolicy.ForObject(archived, current,
            kinds.Split(',', StringSplitOptions.RemoveEmptyEntries)));

    [Theory]
    [InlineData(1, 1, "a", "a", false, true)]
    [InlineData(1, 2, "a", "a", false, false)]
    [InlineData(1, 1, "a", "b", false, false)]
    [InlineData(1, 1, "a", null, false, false)]
    [InlineData(1, 1, "a", "a", true, false)]
    public void OldNavigationReadCannotPublish(long captured, long current, string connection,
        string? active, bool closed, bool expected) =>
        Assert.Equal(expected, WorkspaceNavigationPolicy.CanPublishData(captured, current, connection, active, closed));

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    public void CachedEstimateReplacementRequiresSettledEditor(bool transfer, bool unsettled, bool busy, bool expected) =>
        Assert.Equal(expected, WorkspaceNavigationPolicy.CanReplaceCachedEstimate(transfer, unsettled, busy));

    [Fact]
    public void PostWriteRefreshFencesPublicationAndCacheRechecksCurrentMetadata()
    {
        var nav = Source("MainWindow.Navigation.cs");
        var start = nav.IndexOf("private async Task ReloadNavigationDataAsync(", StringComparison.Ordinal);
        var end = nav.IndexOf("private async Task ReloadNavigationAfterWriteAsync", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var read = nav[start..end];
        var worker = read.IndexOf("await Task.Run", StringComparison.Ordinal);
        var guard = read.IndexOf("WorkspaceNavigationPolicy.CanPublishData", StringComparison.Ordinal);
        var publish = read.IndexOf("ApplyNavigationData(loaded.Objects, loaded.Documents)", StringComparison.Ordinal);
        Assert.True(worker >= 0 && guard > worker && publish > guard);

        var main = Source("MainWindow.xaml.cs");
        var probe = main.IndexOf("StartupTrace.Mark(\"estimate_cache_validation_end\")", StringComparison.Ordinal);
        var latest = main.IndexOf("var latest = _docs.FirstOrDefault", probe, StringComparison.Ordinal);
        var reuse = main.IndexOf("cached.MatchesDocumentMetadata(doc)", latest, StringComparison.Ordinal);
        var replace = main.IndexOf("WorkspaceNavigationPolicy.CanReplaceCachedEstimate", reuse, StringComparison.Ordinal);
        var remove = main.IndexOf("_estimateCache.Remove(contractId)", replace, StringComparison.Ordinal);
        Assert.True(probe >= 0 && latest > probe && reuse > latest && replace > reuse && remove > replace);
    }

    [Fact]
    public void BlockedSelectionRestorationBelongsOnlyToTheLatestRetainedView()
    {
        var retainedPage = new object();
        var blockedNode = new object();
        var earlier = new WorkspaceNavigationPolicy.TreeSelectionOwner(10, 4, 9,
            NavigationMode.Contracts, 17, retainedPage, blockedNode, "owned", "server");
        Assert.True(earlier.Matches(earlier));

        var laterBlockedNode = new object();
        var later = earlier with { SelectionVersion = 11, Node = laterBlockedNode };
        Assert.False(earlier.Matches(later));
        Assert.True(later.Matches(later));

        // A -> B -> A does not give a new visit the old queued selection.
        var returnedToSameNode = earlier with { SelectionVersion = 12 };
        Assert.False(earlier.Matches(returnedToSameNode));
        Assert.False(earlier.Matches(earlier with { Visit = 5 }));
        Assert.False(earlier.Matches(earlier with { DataGeneration = 10 }));
        Assert.False(earlier.Matches(earlier with { Page = new object() }));
        Assert.False(earlier.Matches(earlier with { Node = new object() }));
        Assert.False(earlier.Matches(earlier with { DocumentId = null }));
        Assert.False(earlier.Matches(earlier with { Mode = NavigationMode.Archive }));
        Assert.False(earlier.Matches(earlier with { Nonce = "replacement" }));
        Assert.False(earlier.Matches(earlier with { Connection = "new server" }));
    }

    [Fact]
    public void ContractTreeDefersBlockedSelectionAndDoesNotRepeatAnAlreadySelectedNode()
    {
        var shell = Source("MainWindow.xaml.cs");
        var selected = shell.IndexOf("private void NavigationTree_SelectedItemChanged(", StringComparison.Ordinal);
        var end = shell.IndexOf("private DirectorView CreateDirectorView(", selected, StringComparison.Ordinal);
        var handler = shell[selected..end];
        var queue = handler.IndexOf("QueueBlockedNavigationSelection(owner);", StringComparison.Ordinal);
        var open = handler.IndexOf("OpenEstimate(doc.Id);", StringComparison.Ordinal);
        Assert.True(queue >= 0 && open > queue);
        Assert.DoesNotContain(".IsSelected =", handler);
        Assert.DoesNotContain("OldValue", handler);
        var tree = Source("MainWindow.NavigationTree.cs");
        var restore = tree[tree.IndexOf("private void QueueBlockedNavigationSelection(", StringComparison.Ordinal)..
            tree.IndexOf("private void RefreshNavigation()", StringComparison.Ordinal)];
        var worker = restore.IndexOf("Dispatcher.BeginInvoke", StringComparison.Ordinal);
        var fence = restore.IndexOf("!owner.Matches(CaptureTreeSelectionOwner())", StringComparison.Ordinal);
        var toggle = restore.IndexOf("retained.IsSelected = true;", StringComparison.Ordinal);
        Assert.True(worker >= 0 && fence > worker && toggle > fence);
        Assert.Contains("_documentNodes.TryGetValue(id, out var retained)", restore);
        Assert.Contains("finally { _syncingNavigation = wasSyncing; }", restore);
        Assert.DoesNotContain("BringIntoView", restore);
        var sync = shell[shell.IndexOf("private void SynchronizeNavigation(", StringComparison.Ordinal)..
            shell.IndexOf("protected override void OnClosed(", StringComparison.Ordinal)];
        var same = sync.IndexOf("ReferenceEquals(NavigationTree.SelectedItem, alreadySelected) && alreadySelected.IsSelected) return;",
            StringComparison.Ordinal);
        Assert.True(same >= 0 && same < sync.IndexOf("EnsureObjectDocuments(objectNode);", StringComparison.Ordinal));
        Assert.Contains("if (!node.IsSelected) node.IsSelected = true;", sync);
        Assert.Contains("_syncingNavigation = wasSyncing;", sync);
        Assert.Contains("ReferenceEquals(NavigationTree.SelectedItem, node) && node.IsVisible", sync);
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
