namespace GmcSmeta.Core.Tests;

public sealed class NavigationMutationFenceSourceTests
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
    public void FreshLegacyNavigationReadsRecheckAdmissionAfterOpening()
    {
        var nav = Source("MainWindow.Navigation.cs");
        var first = nav.IndexOf("using var read = SqlServerDatabase.OpenAsync(connection, token)", StringComparison.Ordinal);
        Assert.True(first >= 0);
        var second = nav.IndexOf("using var read = SqlServerDatabase.OpenAsync(connection, token)", first + 1, StringComparison.Ordinal);
        Assert.True(second > first);
        foreach (var open in new[] { first, second })
        {
            var project = nav.IndexOf("Workspace.ReadConsistentNavigation(read, token)", open, StringComparison.Ordinal);
            Assert.True(project > open);
            Assert.DoesNotContain("RequireLegacyWorkspace(read, token)", nav[open..project]);
        }
        Assert.Contains("await Workspace.ReadOwnedNavigationAsync(connection, nonce, token, RequireScopedShellCursor())", nav);
        Assert.Contains("await Workspace.ReadOwnedNavigationAsync(connection, nonce, token, displayed)", nav);
        Assert.Equal(2, nav.Split("await Workspace.ReadOwnedNavigationAsync(", StringSplitOptions.None).Length - 1);
        // Both whole-navigation publications must validate the exact SQL snapshot
        // against the current shell, not just the nonce captured before await.
        var publications = nav.Split("if (nonce is not null) RetainScopedNavigationCursor(loaded.Cursor);", StringSplitOptions.None);
        Assert.Equal(3, publications.Length);
        Assert.Contains("ApplyNavigationData(loaded.Objects, loaded.Documents)", publications[1]);
        Assert.Contains("ApplyNavigationData(loaded.Objects, loaded.Documents)", publications[2]);
        var sql = Source("MainWindow.SqlServer.cs");
        Assert.Contains("if (_ownedShellBindingInvalid) return null;", sql);
        Assert.Contains("if (current.IsPartial) return null;", sql);
        Assert.Contains("return _ownedShellCursor = current;", sql);
        Assert.Contains("_ownedShellBindingInvalid = true;", sql);
        Assert.Contains("!cursor.IsCompletedContinuationOf(RequireScopedShellCursor())", sql);
        var page = Source("MainWindow.xaml.cs");
        Assert.True(page.IndexOf("RetainScopedShellBinding();", StringComparison.Ordinal) <
            page.IndexOf("PageHost.Content = page;", StringComparison.Ordinal));
    }

    [Fact]
    public void AdmittedShellCannotRemountLegacyOrPublishDelayedForeignProtocolNavigation()
    {
        var shell = Source("MainWindow.SqlServer.cs");
        Assert.Contains("ScopedShellNonce => _ownedShellNonce ??=", shell);
        Assert.Contains("SqlWritesEnabled => ScopedShellNonce is null", shell);
        var page = Source("MainWindow.xaml.cs");
        var mount = page.IndexOf("private void ShowPage(", StringComparison.Ordinal);
        var pin = page.IndexOf("RetainScopedShellBinding();", mount, StringComparison.Ordinal);
        var reject = page.IndexOf("if (page is EstimateView estimate && estimate.ScopedNonce != nonce ||", pin, StringComparison.Ordinal);
        var replace = page.IndexOf("PageHost.Content = page;", reject, StringComparison.Ordinal);
        Assert.True(mount >= 0 && pin > mount && reject > pin && replace > reject);
        Assert.Contains("page is DirectorView director && director.OwnedNonce != nonce", page[reject..replace]);
        Assert.Contains("nonce is not null && page is AgreementCardView", page[reject..replace]);
        Assert.Contains("throw new InvalidOperationException", page[reject..replace]);
        var open = page.IndexOf("private async void OpenEstimate(", StringComparison.Ordinal);
        var owned = page.IndexOf("if (ScopedShellNonce is { } nonce)", open, StringComparison.Ordinal);
        var cursor = page.IndexOf("if (ScopedShellCursor is null)", owned, StringComparison.Ordinal);
        var same = page.IndexOf("current.ScopedNonce == nonce", cursor, StringComparison.Ordinal);
        var cache = page.IndexOf("if (_estimateCache.TryGetValue(contractId, out cached))", same, StringComparison.Ordinal);
        var resume = page.IndexOf("TryResumePendingCostQueue(doc, cached)", cache, StringComparison.Ordinal);
        var read = page.IndexOf("SqlServerDatabase.RevisionAsync(conn, token)", resume, StringComparison.Ordinal);
        var construct = page.IndexOf("new EstimateView(_serverConn, doc, _sqlConnectionString!)", read, StringComparison.Ordinal);
        Assert.True(open >= 0 && owned > open && cursor > owned && same > cursor &&
            cache > same && resume > cache && read > resume && construct > read);
        Assert.Contains("cached.ScopedNonce is not null || ScopedShellNonce is not null", page[cache..resume]);
        Assert.Contains("if (ScopedShellNonce is not null) return;", page[read..construct]);
        Assert.Contains("!_startupClosed && ScopedShellNonce is null && cached.ScopedNonce is null", page);
        var cards = Source("MainWindow.ObjectCards.cs");
        Assert.Contains("connectionString == _sqlConnectionString && nonce == ScopedShellNonce", cards);
        var stage = shell[shell.IndexOf("internal async void NavigateToStageEstimate(", StringComparison.Ordinal)..];
        Assert.Contains("if (nonce != ScopedShellNonce) return;", stage);
        Assert.Contains("nonce == ScopedShellNonce && source.ScopedNonce == nonce", stage);
        var nav = Source("MainWindow.Navigation.cs");
        var reload = nav[nav.IndexOf("private async void ReloadAndSelect(", StringComparison.Ordinal)..];
        Assert.Contains("bool Current() => nonce == ScopedShellNonce", reload);
        Assert.Contains("await ReloadNavigationDataAsync(CanPublishSelection);", reload);
    }

    [Fact]
    public void ReloadAndSelectKeepsUnsettledScopedEditorBeforePublishingOrDetaching()
    {
        var nav = Source("MainWindow.Navigation.cs").ReplaceLineEndings("\n");
        var reload = nav.IndexOf("private async void ReloadAndSelect(", StringComparison.Ordinal);
        var end = nav.IndexOf("private bool ApplyNavigationData(", reload, StringComparison.Ordinal);
        var route = nav[reload..end];
        var read = route.IndexOf("await ReloadNavigationDataAsync(CanPublishSelection);", StringComparison.Ordinal);
        var detach = route.IndexOf("ShowEmptyPage();", StringComparison.Ordinal);
        Assert.True(read >= 0 && detach > read);
        Assert.Contains("if (_sqlConnectionString is not { } connection || !CanLeaveScopedEstimate()) return;", route[..read]);
        Assert.Contains("bool CanPublishSelection() => Current() && CanLeaveScopedEstimate();", route[..read]);
        Assert.Contains("if (CanPublishSelection()) StatusText.Text", route[read..detach]);
        Assert.Contains("if (!Current()) return;\n        if (!CanLeaveScopedEstimate()) return;", route[read..detach]);
        Assert.Contains("RefreshNavigation();\n            if (nonce is not null && !CanPublishSelection()) return;", route[read..detach]);

        var readerStart = nav.IndexOf("private async Task ReloadNavigationDataAsync(", StringComparison.Ordinal);
        var reader = nav[readerStart..reload];
        var recheck = reader.IndexOf("contextCurrent?.Invoke() == false", StringComparison.Ordinal);
        var forbidden = reader.IndexOf("throw new OperationCanceledException", recheck, StringComparison.Ordinal);
        var cursor = reader.IndexOf("RetainScopedNavigationCursor(loaded.Cursor)", StringComparison.Ordinal);
        var publish = reader.IndexOf("ApplyNavigationData(loaded.Objects, loaded.Documents)", StringComparison.Ordinal);
        Assert.True(recheck >= 0 && forbidden > recheck && cursor > forbidden && publish > cursor);
    }

    [Fact]
    public void ObjectDialogsKeepPreConfirmationRevisionAndSafeDefault()
    {
        var code = Source("MainWindow.xaml.cs");
        Assert.Contains("Workspace.Objects(_serverConn).FirstOrDefault(row => row.Id == obj.Id)", code);
        Assert.Contains("revision != SqlServerDatabase.Revision(_serverConn)", code);
        Assert.Contains("target.Connection, obj.Id, !obj.Archived, target.Revision", code);
        Assert.Contains("target.Connection, obj.Id, dialog.Year, target.Revision", code);
        // 32324fdf: удаление карточки переехало в MainWindow.Deletion.cs с pre-confirmation ревизией.
        var deletion = Source("MainWindow.Deletion.cs");
        Assert.Contains("SqlServerWorkspace.DeleteObject(target.Connection, obj.Id, target.Revision, preview.DocumentIds, preview.ReviewedSnapshot)", deletion);
        Assert.Contains("!Current() || !DeletionDocumentsSettled(preview.DocumentIds)", deletion);
        Assert.Contains("WorkspaceDeletionDialog.Confirm(this, \"Удаление папки\", question)", deletion);
        var prompt = Source("WorkspaceDeletionDialog.cs");
        Assert.Contains("IsCancel = true, IsDefault = true", prompt);
        Assert.Contains("IsDefault = false", prompt);
    }

    [Fact]
    public void RenameKeepsOriginalObjectAndRevisionAcrossFocusAndModalChanges()
    {
        var code = Source("MainWindow.xaml.cs");
        Assert.Contains("_pageRenameTarget = (obj, target.Connection, target.Revision, target.Mode)", code);
        Assert.Contains("_selectedObject?.Id != captured.Object.Id", code);
        Assert.Contains("SaveObjectRename(captured.Object.Id, name, captured.Revision)", code);
        Assert.Contains("SaveObjectRename(obj.Id, dialog.Value.Trim(), captured.Revision)", code);
        var sql = Source("MainWindow.SqlServer.cs");
        Assert.Contains("current with { Name = name }, expectedRevision", sql);
    }

    [Fact]
    public void TreeMenuRechecksConnectionAndParentAndDisablesLockedRateTransfer()
    {
        var code = Source("MainWindow.xaml.cs");
        Assert.Contains("menuConnection == _sqlConnectionString", code);
        Assert.Contains("_objects.Any(row => Equals(row, parent))", code);
        Assert.Contains("!doc.Locked && !doc.IsStage && !doc.StageRest", code);
        Assert.DoesNotContain("ContextMenuIcons.Create(\"Скопировать расценки…\", \"Copy\", editable)", code);
        var editor = Source("EstimateView.DocumentActions.cs");
        Assert.Contains("TransferRates_Click, \"Download\"", editor);
        Assert.Contains("() => Current() && CanOpenRateTransfer(), kp", editor);
        var header = Source("EstimateView.Header.cs");
        Assert.Contains("private bool CanOpenRateTransfer() => _estimate is { } snapshot && _isKp && !_doc.IsStage && !_doc.StageRest", header);
        Assert.Contains("_scopedReadNonce is null ? CanChangeHeader(snapshot, _publishedEstimateRevision, false) : CanOpenScopedRateTransfer()", header);
        Assert.Contains("e.CanExecute = CanOpenRateTransfer();", header);
        Assert.Contains("if (!CanOpenRateTransfer() || _estimate is not { } snapshot)", header);
        var scoped = Source("EstimateView.ScopedRateTransfer.cs");
        Assert.Contains("private bool CanOpenScopedRateTransfer() => !_scopedRateTransferOpen && ScopedRateTransferReady();", scoped);
        Assert.Contains("_estimate is { Locked: false, MoneyFromStages: false } snapshot && ScopedEstimateReady(snapshot)", scoped);
        Assert.Contains("CanTransferDocument && SqlServerRateTransfer.IsOwnedOrdinaryRateKp(_doc)", scoped);
        Assert.Contains("_scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true", scoped);
        Assert.Contains("CanChangeHeader(snapshot, revision, allowLocked)", editor);
    }
}
