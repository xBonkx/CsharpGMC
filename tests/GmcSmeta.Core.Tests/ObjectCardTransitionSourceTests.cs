namespace GmcSmeta.Core.Tests;

public sealed class ObjectCardTransitionSourceTests
{
    [Fact]
    public void ObjectPageIsPublishedOnlyAfterReadAndCardsArePrepared()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.ObjectCards.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var cards = File.ReadAllText(Path.Combine(app, "MainWindow.ObjectCards.cs"));
        var main = File.ReadAllText(Path.Combine(app, "MainWindow.xaml.cs"));
        var navigation = File.ReadAllText(Path.Combine(app, "MainWindow.Navigation.cs"));
        var read = cards.IndexOf("await Task.Run", StringComparison.Ordinal);
        Assert.True(read > 0);
        var pending = cards[..read];
        Assert.Contains("PageHost.IsEnabled = false", pending);
        Assert.Contains("SetKeepInputColor(ObjectPage, true)", pending);
        Assert.Contains("ResetCardPositionSearch(keepLayout: _objectCardTransitionPending)", pending);
        Assert.Contains("ObjectPage.ClearValue(ResponsiveToolbarPanel.KeepInputColorProperty)", main);
        Assert.Contains("++_estimateOpenGeneration", pending);
        Assert.Contains("CancelEstimateCacheValidation()", pending);
        Assert.DoesNotContain("ShowPage(ObjectPage)", pending);
        Assert.DoesNotContain("DocumentCards.ItemsSource = null", pending);
        Assert.DoesNotContain("ObjectTotals.Visibility = ObjectCardsScroll.Visibility = Visibility.Collapsed", pending);
        var publish = cards.IndexOf("// A different object/estimate", StringComparison.Ordinal);
        Assert.True(publish > read);
        var success = cards[publish..];
        Assert.Contains("if (!IsCurrent()) return;", success);
        Assert.Contains("_objectCardTransitionPending && _selectedObject?.Id == o.Id", pending);
        var prepared = success.IndexOf("var items = ObjectCardLayout.AppendNewContract", StringComparison.Ordinal);
        var paged = success.IndexOf("PresentObjectCardItems(", StringComparison.Ordinal);
        var published = success.IndexOf("ShowPage(ObjectPage)", StringComparison.Ordinal);
        Assert.True(prepared >= 0 && paged > prepared && published > paged);
        Assert.Contains("documents.Cards, contractActions && !o.Archived || CanOfferEmptyKp(o, mode) ||", success);
        Assert.Contains("SqlWritesEnabled && !o.Archived && mode != NavigationMode.Archive", success);
        Assert.Contains("_objectCardTransitionPending = false", main);
        Assert.Contains("PageHost.IsEnabled = true", main);
        Assert.Contains("await _objectCardReadGate.WaitAsync(token)", cards);
        Assert.Contains("if (entered) _objectCardReadGate.Release();", cards);
        Assert.Contains("SqlServerDatabase.OpenAsync(connectionString, token)", cards);
        Assert.Contains("Workspace.ObjectCardMetadataMatches(read, o, documentsSnapshot, token)", cards);
        Assert.Contains("cached.Revision == before", cards);
        // The click does not scan every workspace document on the UI thread
        // for the owned native read. Legacy still pins the displayed metadata.
        Assert.Matches(@"var documentsSnapshot = nonce is null\s+\? _docs\.Where\(d => d\.ObjectId == o\.Id\)\.ToArray\(\)\s+: Array\.Empty<DocRow>\(\);", pending);
        var owned = cards.IndexOf("if (nonce is not null)", cards.IndexOf("await _objectCardReadGate.WaitAsync(token)", StringComparison.Ordinal), StringComparison.Ordinal);
        var legacy = cards.IndexOf("else loaded = await Task.Run", owned, StringComparison.Ordinal);
        Assert.True(owned >= 0 && legacy > owned);
        Assert.DoesNotContain("documentsSnapshot", cards[owned..legacy]);
        Assert.Contains("Workspace.ReadScopedObjectNavigation(conn, tx, o.Id, null, cursor, ct, mode)", cards[owned..legacy]);
        Assert.Contains("Workspace.ReadObjectDocuments(read, o, documentsSnapshot, mode, token)", cards[legacy..]);
        Assert.Contains("ReferenceEquals(_publishedObjectCardItems, _objectCardItems)", cards);
        Assert.Contains("DocumentCards.ItemsSource = _objectCardItems.Skip(range.First).Take(range.Count).ToArray()", cards);
        Assert.Contains("StartupTrace.Sample(\"object_cards_page_items\", range.Count)", cards);
        Assert.Contains("CancelObjectCardRead();", main);
        Assert.Contains("if (_objectCardTransitionPending || !ReferenceEquals(PageHost.Content, ObjectPage)", main);
        Assert.Contains("var editing = PageHost.Content as EstimateView;", navigation);
        Assert.Contains("editing is not null && _openDocumentId is not null && !editing.CanTransferDocument", navigation);
        Assert.Contains("(doc is null || !editing.MatchesDocumentIdentity(doc))", navigation);
        var editorFence = navigation.IndexOf("if (editing is not null && _openDocumentId is not null && !editing.CanTransferDocument", StringComparison.Ordinal);
        var publishCursor = navigation.IndexOf("if (nonce is not null) RetainScopedNavigationCursor(loaded.Cursor);", editorFence, StringComparison.Ordinal);
        Assert.True(editorFence >= 0 && publishCursor > editorFence);
        Assert.Contains("return;", navigation[editorFence..publishCursor]);
    }

    [Fact]
    public void ObjectTotalsUseCompactHeightHelperAndKeepExplicitChoice()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.ObjectCards.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var cards = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "MainWindow.ObjectCards.cs"));
        Assert.Contains("ObjectPage_SizeChanged", cards);
        Assert.Contains("ObjectCardLayout.ShowTotals(available, ObjectPage.ActualHeight, _objectTotalsUserVisible)", cards);
        Assert.Contains("_objectTotalsUserVisible = ObjectTotals.Visibility != Visibility.Visible", cards);
    }
}
