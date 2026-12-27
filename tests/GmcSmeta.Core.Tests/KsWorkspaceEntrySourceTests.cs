namespace GmcSmeta.Core.Tests;

public sealed class KsWorkspaceEntrySourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void DocumentMenuReusesExistingEstimateRouteAndAccessGuard()
    {
        var sql = Source("MainWindow.SqlServer.cs");
        var start = sql.IndexOf("private void OpenActs(DocRow doc)", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = sql.IndexOf("private void OpenCompare", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var method = sql[start..end];
        var guard = method.IndexOf("if (!CanOpenContractWorkspace(doc)) return;", StringComparison.Ordinal);
        var open = method.IndexOf("OpenEstimate(doc.Id, showActs: true);", StringComparison.Ordinal);
        Assert.True(guard >= 0 && open > guard);
        Assert.DoesNotContain("new ActsWindow", method);
        Assert.Contains("OpenOwnedTreeWorkspace(doc, \"acts\")", method);
        Assert.Contains("RunDocumentWrite(() => OpenActs(doc))", Source("MainWindow.xaml.cs"));
        Assert.Contains("RunDocumentCommand(() => OpenActs(doc))", Source("MainWindow.xaml.cs"));
        var scoped = method[method.IndexOf("private async void OpenOwnedTreeWorkspace", StringComparison.Ordinal)..];
        Assert.Contains("CaptureDocumentFileRoute(connection)", scoped);
        Assert.Contains("DocumentFileRouteCurrent(route)", scoped);
        Assert.Contains("ReferenceEquals(page, PageHost.Content)", scoped);
        Assert.Contains("var cursor = route.Cursor;", scoped);
        Assert.Contains("var ownerCursor = route.ScopedOwner?.ScopedCursor;", scoped);
        Assert.Contains("route.ScopedOwner is null || ReferenceEquals(ownerCursor, route.ScopedOwner.ScopedCursor)", scoped);
        var initial = scoped.IndexOf("if (!Current()) return;", StringComparison.Ordinal);
        var metadataRead = scoped.IndexOf("await Workspace.ReadOwnedDocumentLinkMetadataAsync", StringComparison.Ordinal);
        var afterMetadata = scoped.IndexOf("if (!Current()) return;", initial + 1, StringComparison.Ordinal);
        var workspaceOpen = scoped.IndexOf("OpenEstimate(fullId ?? doc.Id, showStages: stages, showActs: !stages)", StringComparison.Ordinal);
        Assert.True(initial >= 0 && metadataRead > initial && afterMetadata > metadataRead && workspaceOpen > afterMetadata);
        Assert.Contains("doc.Id, cursor, fullId, token)", scoped);
        Assert.Contains("!token.IsCancellationRequested", scoped);
        Assert.Contains("ReferenceEquals(_ownedTreeWorkspaceRead, cancellation)", scoped);
        Assert.Contains("_ownedTreeWorkspaceRead?.Cancel();", Source("MainWindow.Navigation.cs"));
        Assert.Contains("!Equals(DocumentMetadata(actual), DocumentMetadata(doc))", scoped);
        Assert.Contains("!Equals(DocumentMetadata(actualFull), DocumentMetadata(full))", scoped);
        Assert.Contains("OpenEstimate(fullId ?? doc.Id, showStages: stages, showActs: !stages)", scoped);
        Assert.DoesNotContain("SqlServerDatabase.Revision", scoped);
        Assert.DoesNotContain("CanOpenContractWorkspace", scoped);
    }

    [Fact]
    public void OwnedTreeWorkspaceDoesNotDispatchAgainstAStaleShellFloor()
    {
        var shell = Source("MainWindow.SqlServer.cs");
        var start = shell.IndexOf("private async void OpenOwnedTreeWorkspace", StringComparison.Ordinal);
        var end = shell.IndexOf("private void OpenCompare", start, StringComparison.Ordinal);
        var scoped = shell[start..end];
        var read = scoped.IndexOf("await Workspace.ReadOwnedDocumentLinkMetadataAsync", StringComparison.Ordinal);
        var route = scoped.IndexOf("if (!Current()) return;", read, StringComparison.Ordinal);
        var proof = scoped.IndexOf("if (!snapshot.Cursor.IsCompletedContinuationOf(ScopedShellCursor))", route, StringComparison.Ordinal);
        var refusal = scoped.IndexOf("throw new SqlWriteDependencyException", proof < 0 ? route : proof, StringComparison.Ordinal);
        Assert.True(read >= 0 && route > read && proof > route && refusal > proof);
        foreach (var dispatch in new[] { "new ProcurementWindow", "new ShipmentsWindow", "OpenEstimate(fullId ?? doc.Id" })
            Assert.True(scoped.IndexOf(dispatch, StringComparison.Ordinal) > refusal, dispatch);
    }

    [Fact]
    public void CacheValidationDefersTabIntentAndRetryKeepsIt()
    {
        var code = Source("MainWindow.xaml.cs");
        Assert.Contains("if (actsPage.IsEnabled) actsPage.RequestContractActs();", code);
        Assert.Contains("else _pendingEstimateActs = true;", code);
        Assert.Contains("_pendingEstimateActs = showActs;", code);
        Assert.Contains("var retryActs = _pendingEstimateActs;", code);
        Assert.Contains("OpenEstimate(contractId, retryFocus, showStages, retryActs)", code);
        var enabled = code.IndexOf("cached.IsEnabled = true;", StringComparison.Ordinal);
        var complete = code.IndexOf("CompleteEstimateOpen(doc, cached);", StringComparison.Ordinal);
        Assert.True(enabled >= 0 && complete > enabled);
        var callback = code[code.IndexOf("private void CompleteEstimateOpen", StringComparison.Ordinal)..];
        Assert.Contains("_pendingEstimateActs = false;", callback);
        Assert.Contains("page.RequestContractActs();", callback);
    }

    [Fact]
    public void ColdOpenWaitsForAuthoritativeSnapshotAndUsesExistingLazyHost()
    {
        var view = Source("EstimateView.xaml.cs");
        Assert.Contains("if (!_isContract || _detached || !IsEnabled) return;", view);
        Assert.Contains("ContractActsTab.IsChecked = true;", view);
        Assert.Contains("if (_isContract && !_detached && ContractActsTab.IsChecked == true &&", view);
        Assert.Contains("if (host.Child is ContractActsWorkspace existing) return existing;", view);
        var bind = view[view.IndexOf("private void BindContractActsWorkspace()",StringComparison.Ordinal)..
            view.IndexOf("private void CompleteCoveredContractActs()",StringComparison.Ordinal)];
        Assert.Contains("var ks=EnsureContractActsWorkspace(ContractActsPanel);", bind);
        Assert.Contains("ks.Bind(_sqlConnectionString, _contractId, _estimate!.Title);", bind);
        Assert.Contains("_scopedCursor is not { IsPartial:false } ksCursor", bind);
        Assert.Contains("ks.BindOwnedKs2(_sqlConnectionString, ksNonce, _contractId, _estimate!.Title, ksCursor,", bind);
        Assert.Contains("_scopedReadNonce == ksNonce && _estimate is { } shown", bind);
        Assert.Contains("(_scopedFeedCursor ?? _scopedCursor) is { IsPartial: false } floor", bind);
        Assert.Contains("? new(_doc, shown.Title, floor) : null", bind);
        Assert.Contains("if(coverActs is null)BindContractActsWorkspace();", view);
        var covered = view[view.IndexOf("private void CompleteCoveredContractActs()",StringComparison.Ordinal)..
            view.IndexOf("private void SetContractWorkspace(",StringComparison.Ordinal)];
        var ready=covered.IndexOf("_scopedCursor?.IsCompletedContinuationOf(source.Burst.Cursor)!=true",StringComparison.Ordinal);
        var coveredBind=covered.IndexOf("BindContractActsWorkspace();",StringComparison.Ordinal);
        var recheck=covered.IndexOf("!CoveredContractActsCurrent(source)",coveredBind,StringComparison.Ordinal);
        var visible=covered.IndexOf("ContractActsPanel.Visibility=Visibility.Visible;",StringComparison.Ordinal);
        Assert.True(ready>=0&&coveredBind>ready&&recheck>coveredBind&&visible>recheck);
        Assert.Contains("!ScopedEstimateReady(document) || HasScopedCloseBarrier", covered);
        Assert.Contains("if (!_isContract || _estimate is null || ContractActsPanel is null ||", view);
    }
}
