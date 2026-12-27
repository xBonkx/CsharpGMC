using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class CatalogSnapshotLifecycleTests
{
    [Fact]
    public void RetainedCatalogMutationRejectsRetiredLegacyAdmissionBeforeRevision()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerCatalog.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerCatalog.cs"));
        Assert.DoesNotContain("RequireLegacyCatalogOperation(", source);
        var workspace = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerWorkspace.cs"));
        Assert.Contains("var actual = SqlServerDatabase.LockRevision(conn, tx);", workspace);
        foreach (var signature in new[] { "public static long UpdateCatalogItem", "public static void DeleteCatalogItem" })
        {
            var start = source.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(start >= 0);
            var transaction = source.IndexOf("BeginTransaction(IsolationLevel.Serializable)", start, StringComparison.Ordinal);
            var legacyRevision = source.IndexOf("CheckRevision(conn, tx", start, StringComparison.Ordinal);
            Assert.True(transaction > start && legacyRevision > transaction);
        }
        var preview = source.IndexOf("public static MergePreview PreviewMerge", StringComparison.Ordinal);
        Assert.True(preview >= 0);
        var target = source.IndexOf("var target = ReadMergeTarget(conn, null", preview, StringComparison.Ordinal);
        var firstRevision = source.IndexOf("SqlWriteClientAdmission.ReadLegacyRevision(conn)", preview, StringComparison.Ordinal);
        Assert.True(firstRevision > preview && target > firstRevision);
        var finalRevision = source.IndexOf("SqlWriteClientAdmission.ReadLegacyRevision(conn)", target, StringComparison.Ordinal);
        Assert.True(finalRevision > target);
    }

    [Fact]
    public void CancelledPageDoesNotConnect()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => SqlServerWorkspaceNavigation.CatalogSnapshot(
            "Server=invalid;Database=GmcSmetaPilot_Catalog;Integrated Security=true",
            "клапан", 0, 201, token: cancellation.Token));
    }

    [Fact]
    public void CancelledPriceHistoryDoesNotConnect()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => SqlServerWorkspaceNavigation.PriceHistory(
            "Server=invalid;Database=GmcSmetaPilot_Catalog;Integrated Security=true",
            1, cancellation.Token));
    }

    [Fact]
    public void PickerAndManagerShareRevisionCheckedPageReader()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "CatalogPickerWindow.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var picker = File.ReadAllText(Path.Combine(app, "CatalogPickerWindow.cs"));
        var manager = File.ReadAllText(Path.Combine(app, "WorkspaceQueryWindows.cs"));
        var sql = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerWorkspaceNavigation.cs"));
        Assert.Contains("CatalogSnapshot(", picker);
        Assert.Contains("PageSize + 1, _expectedRevision", picker);
        Assert.Contains("includeUsageCount: false, token: token", picker);
        Assert.Contains("_pageRequest.Cancel();", picker);
        Assert.Contains("using var request = _pageRequest.Begin();", picker);
        Assert.Contains("_delay.Restart();", picker);
        Assert.DoesNotContain("ObservableCollection<CatalogPickRow>", picker);
        Assert.Contains("_rows = page;", picker);
        Assert.Contains("_items.ItemsSource = _rows;", picker);
        Assert.Contains("_add.IsEnabled = false;", picker);
        Assert.Contains("_add.IsEnabled = true;", picker);
        Assert.Contains("if (_closed || !request.IsCurrent) return;", picker);
        Assert.Contains("CatalogSnapshot(", manager);
        var catalog = manager[manager.IndexOf("public sealed partial class CatalogWindow", StringComparison.Ordinal)..];
        Assert.Contains("_pageRequest.Cancel();", catalog);
        var search = catalog[catalog.IndexOf("_filter.TextChanged +=", StringComparison.Ordinal)..
            catalog.IndexOf("_items.SelectionChanged +=", StringComparison.Ordinal)];
        Assert.Contains("if (!InvalidatePage()) return;", search);
        Assert.Contains("_items.ItemsSource = null;", search);
        Assert.True(search.IndexOf("_items.ItemsSource = null;", StringComparison.Ordinal) <
            search.IndexOf("_delay.Restart();", StringComparison.Ordinal));
        Assert.Contains("_historyRequest.Cancel();", catalog);
        Assert.Contains("SqlServerWorkspaceNavigation.CatalogSnapshot(", catalog);
        Assert.Contains("search,skip,201,token:token),token)", catalog.Replace(" ", "", StringComparison.Ordinal));
        Assert.Contains("PriceHistory(_connectionString,id,revision,token),token)", catalog.Replace(" ", "", StringComparison.Ordinal));
        Assert.Contains("catch (System.Data.DBConcurrencyException)", catalog);
        Assert.Contains("Каталог изменился. Нажмите", catalog);
        var history = sql[sql.IndexOf("string? expectedRevision, CancellationToken token = default)", StringComparison.Ordinal)..];
        Assert.Contains("before != expectedRevision", history);
        Assert.Contains("before != Revision()", history);
        Assert.Contains("using var request = _pageRequest.Begin();", catalog);
        Assert.Contains("using var request = _historyRequest.Begin();", catalog);
        Assert.Contains("request.IsCurrent &&", catalog);
        Assert.Contains("revision == _revision && ReferenceEquals(cursor,_catalogCursor)", catalog);
        Assert.Contains("ReferenceEquals(observed,_catalogObservedCursor) && ReferenceEquals(Selected,entry)", catalog);
        Assert.Contains("generation != _request || revision != _revision", catalog);
        Assert.Contains("_writing = true;\n        try", catalog.Replace("\r\n", "\n"));
        Assert.Contains("if (!_closed) await ReloadAsync();", catalog);
        Assert.Contains("before != expectedRevision", sql);
        Assert.Contains("ReadCatalogPage(conn, query, skip, take, includeUsageCount, token)", sql);
        Assert.Contains("before != Revision()", sql);
        Assert.Contains("bool includeUsageCount = true", sql);
        Assert.Contains("includeUsageCount ? \"(SELECT COUNT_BIG(*)", sql);
        var owned=sql[sql.IndexOf("CatalogOwnedPageAsync",StringComparison.Ordinal)..
            sql.IndexOf("// Resolve the stable catalog page",StringComparison.Ordinal)];
        Assert.Contains("RunOwnedSchema32Async",owned);
        Assert.Contains("CaptureSchema32ReadCursor(conn,tx,ct,cursor)",owned);
        Assert.Contains("ReadCatalogPage(conn,null,0,1,true,ct,tx,displayed.Id,includeEstimateOffer)",owned);
        Assert.Contains("current.Count!=1 || current[0]!=displayed",owned);
        Assert.Contains("ReadPriceHistory(conn,tx,displayed.Id,ct)",owned);
        Assert.DoesNotContain("Revision(",owned);
        Assert.Contains("var actual=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,cursor);",owned);
        // A displayed count is only evidence after the page, point row, or same-snapshot rename witness was checked.
        var historyReadAt=owned.IndexOf("displayed.Uses==0 ? Array.Empty<PriceHistoryEntry>() : ReadPriceHistory(",StringComparison.Ordinal);
        foreach (var proof in new[]{"!page.Matches(current,displayed)", "ConfirmsUnusedSelection(nonce,actual,displayed)",
                     "current.Count!=1 || current[0]!=displayed"})
        {
            var proofAt=owned.IndexOf(proof,StringComparison.Ordinal);
            Assert.True(proofAt>=0 && proofAt<historyReadAt);
        }
        Assert.Contains("return (history,actual,rename);",owned);
        Assert.Contains("_writablePilot = ownedNonce is null",catalog);
        Assert.Contains("_catalogRouteCurrent=routeCurrent ?? (() => MainWindow.LegacyServiceAdmissionCurrent(this, connectionString));", catalog);
        Assert.Contains("CatalogOwnedPageAsync(",catalog);
        Assert.Contains("CatalogOwnedHistoryAsync(",catalog);
        Assert.Contains("var floor=RequireCatalogReadFloor(_catalogObservedCursor ?? _catalogCursor);",catalog);
        Assert.Contains("if (ownedNonce is not null && liveCatalogCursor is null)",catalog);
        Assert.Contains("var live = _liveCatalogCursor?.Invoke();",catalog);
        Assert.Contains("if (retained is null || live is null)",catalog);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(retained,live)",catalog);
        var page=catalog[catalog.IndexOf("private async Task ReloadAsync()",StringComparison.Ordinal)..
            catalog.IndexOf("private async Task LoadHistoryAsync()",StringComparison.Ordinal)];
        var pageFloor=page.IndexOf("var floor=RequireCatalogReadFloor(",StringComparison.Ordinal);
        var pageRead=page.IndexOf("await SqlServerWorkspaceNavigation.CatalogOwnedPageAsync(",StringComparison.Ordinal);
        var pageLiveProof=page.IndexOf("!result.Cursor.IsCompletedContinuationOf(RequireCatalogReadFloor(floor))",StringComparison.Ordinal);
        var pagePublish=page.IndexOf("_catalogObservedCursor=_catalogCursor=result.Cursor;",StringComparison.Ordinal);
        Assert.True(pageFloor>=0 && pageFloor<pageRead && pageRead<pageLiveProof && pageLiveProof<pagePublish);
        var shell=File.ReadAllText(Path.Combine(app,"MainWindow.Navigation.cs"));
        Assert.Contains("new CatalogWindow(connection,nonce,Current,nonce is null ? null : RequireScopedShellCursor(),",shell);
        Assert.Contains("() => Current() ? ScopedShellCursor : null) { Owner=this }.ShowDialog();",shell);
        Assert.Contains("_connectionString,nonce,search,skip,201,floor,token",catalog);
        Assert.Contains("_catalogObservedCursor=_catalogCursor=result.Cursor;",catalog);
        var ownedHistory=catalog[catalog.IndexOf("private async Task LoadHistoryAsync()",StringComparison.Ordinal)..
            catalog.IndexOf("private async Task RenameAsync()",StringComparison.Ordinal)];
        Assert.Contains("var floor=observed ?? cursor;",ownedHistory);
        Assert.Contains("_connectionString,nonce,entry,page,verifiedAt,floor,token",ownedHistory);
        var historyFloor=ownedHistory.IndexOf("floor=RequireCatalogReadFloor(floor);",StringComparison.Ordinal);
        var historyRead=ownedHistory.IndexOf("await SqlServerWorkspaceNavigation.CatalogOwnedHistoryAsync(",StringComparison.Ordinal);
        Assert.True(historyFloor>=0 && historyFloor<historyRead);
        var guard=ownedHistory.IndexOf("if (!IsCurrent()) return;",StringComparison.Ordinal);
        var pageProof=ownedHistory.IndexOf("!result.Cursor.IsCompletedContinuationOf(cursor!)",StringComparison.Ordinal);
        var floorProof=ownedHistory.IndexOf("!result.Cursor.IsCompletedContinuationOf(RequireCatalogReadFloor(floor))",StringComparison.Ordinal);
        var advance=ownedHistory.IndexOf("_catalogObservedCursor=result.Cursor;",StringComparison.Ordinal);
        var publish=ownedHistory.IndexOf("_history.ItemsSource=result.Rows;",StringComparison.Ordinal);
        Assert.True(guard>=0 && guard<pageProof && pageProof<floorProof && floorProof<advance && advance<publish);
        Assert.DoesNotContain("_catalogCursor=",ownedHistory);
        Assert.Contains("bool IsCurrent() => OwnsHistoryVisit() && !_writing && _catalogRouteCurrent();",ownedHistory);
        var exact=SqlServerWorkspaceNavigation.CatalogPageSql([],true,exactItem:true);
        Assert.Contains("AND c.id=@catalog_id",exact);
        Assert.DoesNotContain("@catalog_id",SqlServerWorkspaceNavigation.CatalogPageSql([],true));
    }

    [Fact]
    public void CatalogPageStopsPublishingWhenSynchronousBindingSupersedesItsOwner()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "WorkspaceQueryWindows.cs"));
        var invalidate = source[source.IndexOf("private bool InvalidatePage", StringComparison.Ordinal)..
            source.IndexOf("public CatalogWindow(string", StringComparison.Ordinal)];
        var guarded = invalidate.Replace("\r\n", "\n");
        Assert.Contains("_pageRequest.Cancel();\n        if (!Current()) return false;", guarded);
        Assert.Contains("_historyRequest.Cancel();\n        if (!Current()) return false;", guarded);
        Assert.Contains("_history.ItemsSource = null;\n        if (!Current()) return false;", guarded);
        Assert.Contains("_prev.IsEnabled = false;\n        if (!Current()) return false;", guarded);
        Assert.Contains("_next.IsEnabled = false;\n        return Current();", guarded);
        var route = source[source.IndexOf("private async Task ReloadAsync()", StringComparison.Ordinal)..
            source.IndexOf("private async Task LoadHistoryAsync()", StringComparison.Ordinal)];
        Assert.Contains("request.IsCurrent && SamePage()", route);
        Assert.Contains("generation == _request && _catalogRouteCurrent()", route);
        var reload = route.Replace("\r\n", "\n");
        Assert.Contains("_items.ItemsSource = null;\n        if (!SamePage()) return;\n        if (Selected is not null) retainedId = null;\n        using var request", reload);
        Assert.Contains("var visible = rows.Take(200).ToArray();\n            _items.ItemsSource = visible;\n            if (!IsCurrent()) return;", reload);
        Assert.Contains("long? retainedId = _catalogNonce is not null && _renameButton is not null", reload);
        Assert.Contains("previousPage.Query == search && previousPage.Skip == pageNumber * 200", reload);
        Assert.Contains("previousPage.Rows.Take(200).Any(row => ReferenceEquals(row, selected))", reload);
        Assert.Contains("GridSelectionScope.IsCurrentRow(_items, selected) ? selected.Id : null;", reload);
        Assert.Contains("if (!ReferenceEquals(Selected, previousSelection) || !ReferenceEquals(_items.ItemsSource, previousSource)) retainedId = null;", reload);
        Assert.Contains("retainedId is long id && Selected is null && ReferenceEquals(_items.ItemsSource, visible)", reload);
        Assert.Contains("ReferenceEquals(currentPage.Rows, rows)", reload);
        Assert.Contains("visible.Where(row => row.Id == id).Take(2).ToArray()", reload);
        Assert.Contains("if (matches.Length == 1 && IsCurrent()) GridSelectionScope.SelectSingleRow(_items, matches[0]);", reload);
        Assert.Contains("if (!IsCurrent()) return;\n            }\n            _prev.IsEnabled", reload);
        Assert.DoesNotContain("SetRenameBasis(", reload);
        Assert.Contains("_next.IsEnabled = rows.Count > 200;\n            if (!IsCurrent()) return;\n            _count.Text", route.Replace("\r\n", "\n"));
    }

    [Fact]
    public void HistoryReconnectClaimsTheExactVisitBeforeClearingRows()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/WorkspaceQueryWindows.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var route = source[source.IndexOf("private async Task LoadHistoryAsync()", StringComparison.Ordinal)..
            source.IndexOf("private async Task RenameAsync()", StringComparison.Ordinal)].ReplaceLineEndings("\n");
        var begin = route.IndexOf("using var request = _historyRequest.Begin();", StringComparison.Ordinal);
        var clear = route.IndexOf("_history.ItemsSource = null;", StringComparison.Ordinal);
        Assert.True(begin >= 0 && clear > begin, "The existing request slot must own the first WPF binding.");
        Assert.DoesNotContain("_historyRequest.Cancel();", route);
        Assert.Contains("var entry = Selected;", route[..begin]);
        Assert.Contains("var pageGeneration = _request;", route[..begin]);
        Assert.Contains("var floor=observed ?? cursor;", route[..begin]);
        Assert.Contains("pageGeneration == _request && request.IsCurrent", route[begin..clear]);
        Assert.Contains("ReferenceEquals(Selected,entry)", route[begin..clear]);
        Assert.Contains("ReferenceEquals(page,_catalogPage)", route[begin..clear]);
        var ownership = route.IndexOf("bool OwnsHistoryVisit()", begin, StringComparison.Ordinal);
        var readAdmission = route.IndexOf("bool IsCurrent()", begin, StringComparison.Ordinal);
        Assert.True(ownership > begin && readAdmission > ownership && readAdmission < clear);
        Assert.DoesNotContain("_writing", route[ownership..readAdmission]);
        Assert.DoesNotContain("_catalogRouteCurrent()", route[ownership..readAdmission]);
        Assert.Contains("bool IsCurrent() => OwnsHistoryVisit() && !_writing && _catalogRouteCurrent();", route[readAdmission..clear]);
        Assert.Contains("if (!OwnsHistoryVisit()) return;\n        _history.ItemsSource = null;\n        if (!IsCurrent() || entry is null", route);
    }

    [Fact]
    public void OwnedHistoryRevalidatesTheExactDisplayedCatalogPageOnlyOnAnAdvance()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "WorkspaceQueryWindows.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerWorkspaceNavigation.cs"));
        var history = sql[sql.IndexOf("CatalogOwnedHistoryAsync", StringComparison.Ordinal)..
            sql.IndexOf("// Resolve the stable catalog page", StringComparison.Ordinal)];
        var newer = history.IndexOf("if(actual.Version>verifiedAt.Version)", StringComparison.Ordinal);
        Assert.Contains("var includeEstimateOffer = displayed.EstimateOffer is not null;", history);
        var shownPage = history.IndexOf("ReadCatalogPage(conn,page.Query,page.Skip,page.Take,true,ct,tx,", StringComparison.Ordinal);
        var equality = history.IndexOf("page.Matches(current,displayed)", StringComparison.Ordinal);
        var unchanged = history.IndexOf("else", equality >= 0 ? equality : 0, StringComparison.Ordinal);
        var single = history.IndexOf("ReadCatalogPage(conn,null,0,1,true,ct,tx,displayed.Id,includeEstimateOffer)", StringComparison.Ordinal);
        Assert.True(newer>=0 && newer<shownPage && shownPage<equality && equality<unchanged && unchanged<single);
        var app = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "WorkspaceQueryWindows.cs"));
        Assert.Contains("new(search,skip,201,result.Rows)", app);
        Assert.Contains("ReferenceEquals(page,_catalogPage)", app);
        Assert.Contains("_connectionString,nonce,entry,page,verifiedAt,floor,token", app);
    }

    [Fact]
    public void CatalogPageWitnessRejectsChangedPeerRowsOrderingAndPagerLookAhead()
    {
        SqlServerWorkspaceNavigation.CatalogEntry a = new(1, "A", "шт", 10m, 4m, 1);
        var b = a with { Id = 2, Name = "B" };
        var lookAhead = a with { Id = 3, Name = "C" };
        SqlServerWorkspaceNavigation.CatalogPageBasis page = new("", 0, 3, [a,b,lookAhead]);
        Assert.True(page.Matches([a with { },b with { },lookAhead with { }],a));
        Assert.False(page.Matches([a,b with { Price = 11m },lookAhead],a));
        Assert.False(page.Matches([a,b with { PurchasePrice = 7m },lookAhead],a));
        Assert.False(page.Matches([b,a,lookAhead],a));
        Assert.False(page.Matches([a,b],a));
        Assert.False(page.Matches([a,b,lookAhead with { Id = 4 }],a));
        Assert.False(page.Matches([a,b,lookAhead],a with { Id = 9 }));
    }
}
