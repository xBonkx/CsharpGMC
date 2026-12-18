namespace GmcSmeta.Core.Tests;

public sealed class GlobalSearchPublicationSourceTests
{
    private static string Search()
    {
        const string path = "src/GmcSmeta.App/WorkspaceQueryWindows.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, path)).ReplaceLineEndings("\n");
        return source[source.IndexOf("public sealed class GlobalSearchWindow", StringComparison.Ordinal)..
            source.IndexOf("/// <summary>Catalog manage mode", StringComparison.Ordinal)];
    }

    [Fact]
    public void AcquiredSnapshotNeverAdmitsRowsBeforeOwnSynchronousGroupingAndSelection()
    {
        var search = Search();
        int Before(string pattern) => search.IndexOf(pattern, StringComparison.Ordinal);
        var acquired = Before("_observedSearchCursor = cursor;");
        var group = Before("CollectionViewSource.GetDefaultView(hits)");
        var bind = Before("_results.ItemsSource = hits;");
        var selected = Before("_results.SelectedIndex = 0;");
        var ready = Before("_presentedSearch = new(visit, query, hits, cursor);");
        Assert.True(acquired >= 0 && acquired < group && group < bind && bind < selected && selected < ready);
        Assert.Contains("bool BoundCurrent() => CanPublish() && ReferenceEquals(_results.ItemsSource, hits);", search);
        Assert.Contains("if (!BoundCurrent()) return;", search);
        Assert.DoesNotContain("CollectionViewSource.GetDefaultView(_results.ItemsSource)", search);
    }

    [Fact]
    public void FinalOpenUsesExactlyTheAcceptedHitAndCursorAfterLiveOwnerCallbacks()
    {
        var search = Search();
        var open = search[search.IndexOf("private void OpenSelected()", StringComparison.Ordinal)..];
        Assert.Contains("presented.Hits.Any(item => ReferenceEquals(item, hit))", open);
        Assert.Contains("ReferenceEquals(_results.SelectedItem, hit)", open);
        Assert.Contains("ReferenceEquals(_presentedSearch, presented)", open);
        Assert.Contains("if (CurrentHit()) _ = SearchAsync();", open);
        Assert.Contains("SearchCursor = presented.Cursor;\n        SelectedResult = hit;\n        DialogResult = true;", open);
    }

    [Fact]
    public void InvalidationBeforeReentrantCallbacksCannotClearOrRetryNewerQuery()
    {
        var search = Search();
        Assert.Contains("visit == _searchVisit && _input.Text == query", search);
        Assert.Contains("bool Current() => OwnsSearch(visit, query) && request.IsCurrent;", search);
        Assert.Contains("if (Current() && _presentedSearch is null && hits is not null && ReferenceEquals(_results.ItemsSource, hits))", search);
        Assert.Contains("if (!OwnsSearch(visit, query)) return;", search);
    }
}
