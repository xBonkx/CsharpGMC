using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SearchAndExcelPreviewCancellationTests
{
    private static string Source(string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", path)).Replace("\r\n","\n");
    }

    [Fact]
    public void SearchSerializesRequestsAndRejectsLateOrNonRowOpen()
    {
        var code = Source("GmcSmeta.App/WorkspaceQueryWindows.cs");
        var search = code[code.IndexOf("public sealed class GlobalSearchWindow", StringComparison.Ordinal)..
            code.IndexOf("/// <summary>Catalog manage mode", StringComparison.Ordinal)];
        Assert.Contains("await _searchGate.WaitAsync(ct)", search);
        Assert.Contains("finally { _searchGate.Release(); }", search);
        Assert.Contains("bool Current() => OwnsSearch(visit, query) && request.IsCurrent;", search);
        Assert.Contains("if (!Current() || !CheckContext() || !Current()) return;", search);
        Assert.Contains("using var request = _searchRequest.Begin();", search);
        Assert.Contains("_searchRequest.Cancel();", search);
        Assert.Contains("_searchRequest.IsPending || _delay.IsEnabled", search);
        Assert.Contains("GridSearchDebounce.Create(", search);
        Assert.DoesNotContain("new CancellationTokenSource()", search);
        Assert.Contains("ItemsControl.ContainerFromElement(_results, source) is ListBoxItem item", search);
    }

    [Fact]
    public async Task OwnedSearchRejectsUnownedTargetsBeforeSql()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await SqlServerWorkspaceNavigation.SearchOwnedAsync(
                "Server=localhost;Database=master;Integrated Security=true",
                "unowned", null, "Договор", CancellationToken.None));
    }

    [Fact]
    public void OwnedSearchKeepsSnapshotAndContextThroughResultNavigation()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerWorkspaceNavigation.cs");
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed)", sql);
        Assert.Contains("SearchOnConnectionAsync(conn, tx, query, ct)", sql);
        Assert.Contains("reader => AppendAgreementHitsAsync(reader, hits, cancellationToken)", sql);
        Assert.Contains("if (tx is null || words.Length == 0)", sql);
        Assert.Contains("if (words.Length == 0) return hits;", sql);
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn, tx)", sql);
        Assert.Contains("new SqlCommand(objectSql + \";\" +", sql);
        Assert.Contains("(legalEnabled ? AgreementSearchSql(words) + \";\" : \"\")", sql);
        Assert.Contains("contractSql + \";\" + positionSql + \";\"", sql);
        var batch = sql[sql.IndexOf("new SqlCommand(objectSql", StringComparison.Ordinal)..
            sql.IndexOf("else\n        {\n            if (legalEnabled)\n                await ReadOne(AgreementSearchSql(words)", StringComparison.Ordinal)];
        var objects = batch.IndexOf("await ReadObjects(reader)", StringComparison.Ordinal);
        var agreement = batch.IndexOf("await AppendAgreementHitsAsync(reader", StringComparison.Ordinal);
        var contracts = batch.IndexOf("await ReadContracts(reader)", StringComparison.Ordinal);
        var positions = batch.IndexOf("await ReadPositions(reader)", StringComparison.Ordinal);
        Assert.True(objects >= 0 && agreement > objects && contracts > agreement && positions > contracts);
        Assert.Contains("if (!await reader.NextResultAsync(cancellationToken)", batch);
        Assert.Contains("if (await reader.NextResultAsync(cancellationToken)", batch);
        var ui = Source("GmcSmeta.App/WorkspaceQueryWindows.cs");
        Assert.Contains("if (!Current() || !CheckContext() || !Current()) return;", ui);
        Assert.Contains("if (!CurrentHit() || !CheckContext() || !CurrentHit()) return;", ui);
        var search = ui[ui.IndexOf("private async Task SearchAsync()", StringComparison.Ordinal)..
            ui.IndexOf("private void OpenSelected()", StringComparison.Ordinal)];
        var gate = search.IndexOf("await _searchGate.WaitAsync(ct)", StringComparison.Ordinal);
        var capture = search.IndexOf("var live = _liveSearchCursor?.Invoke();", StringComparison.Ordinal);
        var dispatch = search.IndexOf("await SqlServerWorkspaceNavigation.SearchOwnedAsync(", StringComparison.Ordinal);
        var latest = search.IndexOf("_liveSearchCursor?.Invoke() is not { IsPartial: false } latest", StringComparison.Ordinal);
        var proof = search.IndexOf("!cursor.IsCompletedContinuationOf(latest)", StringComparison.Ordinal);
        var observe = search.IndexOf("_observedSearchCursor = cursor;", StringComparison.Ordinal);
        var bind = search.IndexOf("_results.ItemsSource = hits;", StringComparison.Ordinal);
        var exactRows = search.IndexOf("if (!BoundCurrent()) return;", StringComparison.Ordinal);
        var publish = search.IndexOf("_presentedSearch = new(visit, query, hits, cursor);", StringComparison.Ordinal);
        Assert.True(gate >= 0 && gate < capture && capture < dispatch && dispatch < latest && latest < proof &&
            proof < observe && observe < bind && bind < exactRows && exactRows < publish);
        Assert.Contains("if (live.IsCompletedContinuationOf(cursor)) cursor = live;", search);
        Assert.Contains("else if (!cursor.IsCompletedContinuationOf(live))", search);
        Assert.Contains("!cursor.IsCompletedContinuationOf(previous)", search);
        var open = ui[ui.IndexOf("private void OpenSelected()", StringComparison.Ordinal)..
            ui.IndexOf("/// <summary>Catalog manage mode", StringComparison.Ordinal)];
        var owner = open.IndexOf("if (!CurrentHit() || !CheckContext() || !CurrentHit()) return;", StringComparison.Ordinal);
        var scoped = open.IndexOf("if (_scopedNonce is not null &&", StringComparison.Ordinal);
        var shown = open.IndexOf("presented.Cursor is not { IsPartial: false } shown", StringComparison.Ordinal);
        var live = open.IndexOf("_liveSearchCursor?.Invoke() is not { IsPartial: false } latest", StringComparison.Ordinal);
        var current = open.IndexOf("!shown.IsCompletedContinuationOf(latest)", StringComparison.Ordinal);
        var retry = open.IndexOf("if (CurrentHit()) _ = SearchAsync();", StringComparison.Ordinal);
        var handedOffCursor = open.IndexOf("SearchCursor = presented.Cursor;", StringComparison.Ordinal);
        var selected = open.IndexOf("SelectedResult = hit;", StringComparison.Ordinal);
        var reject = open.IndexOf("return;", Math.Max(0, retry), StringComparison.Ordinal);
        var close = open.IndexOf("DialogResult = true;", StringComparison.Ordinal);
        Assert.True(owner >= 0 && owner < scoped && scoped < shown && shown < live && live < current &&
            current < retry && retry < reject && reject < handedOffCursor && handedOffCursor < selected && selected < close);
        var shell = Source("GmcSmeta.App/MainWindow.Navigation.cs");
        Assert.Contains("DocumentFileRouteCurrent(route) &&", shell);
        Assert.Contains("ReferenceEquals(PageHost.Content, host) &&", shell);
        Assert.Contains("Current, () => Current() ? ScopedShellCursor : null)", shell);
        Assert.Contains("ReloadNavigationDataAsync(Current, dialog.SearchCursor)", shell);
        Assert.Contains("Workspace.ReadOwnedNavigationAsync(connection, nonce, token, displayed)", shell);
        Assert.Contains("contextCurrent?.Invoke() == false || nonce != ScopedShellNonce", shell);
    }

    [Fact]
    public void ScopedPositionSearchChecksReusedEditorIdentityBeforeDispatch()
    {
        var shell = Source("GmcSmeta.App/MainWindow.Navigation.cs");
        var reload = shell.IndexOf("await ReloadNavigationDataAsync(Current, dialog.SearchCursor);", StringComparison.Ordinal);
        var guard = shell.IndexOf("!editor.MatchesDocumentIdentity(doc)", StringComparison.Ordinal);
        var clear = shell.IndexOf("ObjectSearch.Clear();", reload, StringComparison.Ordinal);
        Assert.True(reload >= 0 && guard > reload && clear > guard);
        var fence = shell[reload..clear];
        Assert.Contains("route.Nonce is not null && position is not null && _openDocumentId == doc.Id", fence);
        Assert.Contains("editor.ScopedNonce == route.Nonce", fence);
        Assert.Contains("return;", fence);
    }

    [Fact]
    public void CancelledPreviewStopsBeforeSqlOrHashing()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var token = cancellation.Token;
        Assert.Throws<OperationCanceledException>(() => SqlServerExcelExistingUpdate.Read("invalid connection", 1, token));
        Assert.Throws<OperationCanceledException>(() => SqlServerExcelExistingUpdate.Prepare(
            "invalid connection", 1, "missing.xlsx", Array.Empty<ExcelImportBlock>(), token));
        Assert.Throws<OperationCanceledException>(() => ExcelExistingUpdatePlan.Flatten(Array.Empty<ExcelImportBlock>(), token));
        Assert.Throws<OperationCanceledException>(() => ExcelExistingUpdatePlan.Build(
            1, "r", new string('a', 64), Array.Empty<ExcelExistingDbRow>(),
            Array.Empty<ExcelExistingSourceRow>(), Array.Empty<string>(), token: token));
    }

    [Fact]
    public void PreviewCloseCancelsReadAndSelectionFencePrecedesPublication()
    {
        var ui = Source("GmcSmeta.App/ExcelExistingUpdatePreviewWindow.cs");
        Assert.Contains("_previewCancellation?.Cancel();", ui);
        Assert.Contains("new[] { block.Block }, token)", ui);
        var guard = ui.IndexOf("!ReferenceEquals(_contracts.SelectedItem, contract)", StringComparison.Ordinal);
        var publish = ui.IndexOf("PublishPlan(result.Plan, result.HasSafe);", StringComparison.Ordinal);
        Assert.True(guard >= 0 && publish > guard);
        var sql = Source("GmcSmeta.Core/Db/SqlServerExcelExistingUpdate.cs");
        Assert.Contains("SqlReadCancellation.Open(connectionString, token)", sql);
        Assert.Contains("SqlWriteClientAdmission.ReadLegacyRevision(conn, token, tx)", sql);
        Assert.Contains("SHA256.HashDataAsync(stream, token)", sql);
        Assert.Contains("ExcelExistingUpdatePlan.Flatten(blocks, token)", sql);
        Assert.Contains("plan.MappingCandidates(source.Ordinal, token)", ui);
        Assert.Contains("plan.WithExplicitMapping(source.Ordinal, old.Id, token)", ui);
        Assert.Contains("mappingCancellation?.Cancel();", ui);
        var import = Source("GmcSmeta.App/ExcelImportPreviewWindow.cs");
        Assert.Contains("await _reportGate.WaitAsync(token)", import);
        Assert.Contains("!ReferenceEquals(_table.SelectedItem, row)", import);
        Assert.Contains("_reportCancellation?.Cancel();", import);
        var stage = Source("GmcSmeta.App/EstimateView.InlineStages.cs");
        Assert.Contains("_inlineStagesReadCancellation?.Cancel();", stage);
        Assert.Contains("!token.IsCancellationRequested && version == _inlineStagesVersion", stage);
        var bind = stage.IndexOf("published = _inlineStagesData = data;", StringComparison.Ordinal);
        var owner = stage.LastIndexOf("if (!ReadOwnerCurrent()) return false;", bind, StringComparison.Ordinal);
        Assert.True(owner >= 0 && bind > owner);
    }
}
