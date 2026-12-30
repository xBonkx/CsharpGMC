namespace GmcSmeta.Core.Tests;

public sealed class ObjectMoreMenuSourceTests
{
    [Fact]
    public void ObjectTreeMenuHasOneNewDocumentCommandAndClearFolderTerms()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var code = File.ReadAllText(Path.Combine(app, "MainWindow.xaml.cs"));
        var start = code.IndexOf("private void NavigationTree_ContextMenuOpening(", StringComparison.Ordinal);
        var end = code.IndexOf("private TreeViewItem? NavigationNodeUnderMouse", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var menu = code[start..end];
        Assert.Contains("if (target?.Tag is not (ObjectRow or DocRow))", menu);
        Assert.Contains("Новая папка объекта…", menu);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(menu, "Новое КП…").Count);
        Assert.Contains("_ = RunOwnedEmptyKpAsync(obj, nonce, fromTree: true)", menu);
        Assert.Contains("else NewContractFlow(obj.Id)", menu);
        Assert.Contains("Свойства объекта…", menu);
        Assert.DoesNotContain("Свойства карточки…", menu);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(code, "Архивировать папку…").Count);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(code, "Удалить папку со всеми документами…").Count);
        Assert.Contains("Это не архивирование отдельной сметы.", code);
        var deletion = File.ReadAllText(Path.Combine(app, "MainWindow.Deletion.cs"));
        Assert.Contains("Удалить папку", deletion);
        var confirm = File.ReadAllText(Path.Combine(app, "ConfirmDeleteDialog.xaml.cs"));
        Assert.Contains("Удалить папку со всеми документами?", confirm);
    }

    [Fact]
    public void ScopedObjectArchiveChecksPendingRenameAndTransientBusyAtInvocationWithoutStaleGrayOffer()
    {
        var source = AppResourceSource.ReadSource("MainWindow.ObjectArchive.cs").ReplaceLineEndings("\n");
        var offer = source.IndexOf("private bool CanOfferOwnedObjectArchive(", StringComparison.Ordinal);
        var ready = source.IndexOf("private bool ObjectArchiveMutationReady(", StringComparison.Ordinal);
        var begin = source.IndexOf("private bool CanBeginOwnedObjectArchive(", StringComparison.Ordinal);
        var report = source.IndexOf("private void ReportObjectArchiveAdmissionRefusal()", StringComparison.Ordinal);
        var run = source.IndexOf("private async Task RunOwnedObjectArchiveAsync(", StringComparison.Ordinal);
        var recover = source.IndexOf("private async Task RecoverOwnedObjectArchiveAsync(", StringComparison.Ordinal);
        Assert.True(offer >= 0 && ready > offer && begin > ready && report > begin && run > report && recover > run);
        // Card advertisement stays unchanged: transient gates live in invocation only.
        var advertised = source[offer..source.IndexOf("private bool ArchiveObjectHasPendingEditors", offer, StringComparison.Ordinal)];
        Assert.Contains("!_objectArchiveBusy && _objectArchivePending is null && (CurrentMode != NavigationMode.Archive || obj.Archived)", advertised);
        Assert.DoesNotContain("_ownedPageRenameDraft", advertised);
        Assert.DoesNotContain("ObjectArchiveMutationReady", advertised);
        // The idle, exact, editor-clean path is still admitted; each actual busy
        // or transition flag rejects. In-flight Current does not reject its own busy.
        var transient = source[ready..begin];
        Assert.Contains("!_objectCardTransitionPending && _objects.Any(o => Equals(o, obj)) &&\n" +
            "        _ownedPageRenameDraft is null && !_objectHeaderBusy && _objectHeaderPending is null &&\n" +
            "        !ArchiveSharesBusyShell() && !_kpArchiveBusy && _kpArchivePending is null &&\n" +
            "        !ArchiveObjectHasPendingEditors(obj.Id)", transient);
        Assert.DoesNotContain("_objectArchiveBusy", transient);
        Assert.DoesNotContain("_objectArchivePending", transient);
        Assert.Contains("CanOfferOwnedObjectArchive(obj) &&\n        _sqlConnectionString is not null && ScopedShellCursor is not null && ObjectArchiveMutationReady(obj)", source[begin..report]);
        Assert.Contains("if (_startupClosed) return;", source[report..run]);
        Assert.Contains("StatusText.Text = _ownedPageRenameDraft is not null", source[report..run]);
        var invoke = source[run..recover];
        var entry = invoke.IndexOf("if (!CanBeginOwnedObjectArchive(shown)", StringComparison.Ordinal);
        var refusal = invoke.IndexOf("ReportObjectArchiveAdmissionRefusal();", StringComparison.Ordinal);
        var ownBusy = invoke.IndexOf("_objectArchiveBusy = true;", StringComparison.Ordinal);
        var capture = invoke.IndexOf("await ArchiveCommand.CaptureAsync", StringComparison.Ordinal);
        Assert.True(entry >= 0 && refusal > entry && ownBusy > refusal && capture > ownBusy);
        Assert.Contains("changeYear && !shown.Archived", invoke[..ownBusy]);
        Assert.Contains("mode == CurrentMode && ObjectArchiveMutationReady(shown)", invoke[..ownBusy]);
        Assert.Contains("!Current() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor)", invoke[capture..]);
        Assert.Contains("ticket = _shellTrashOrder.Reserve();", invoke);
        Assert.Contains("ack = await queue.EnqueueScoped(prepared, ticket);", invoke);
    }

    [Fact]
    public void ObjectArchiveRecoveryCapturesOwnerBeforeReconciliation()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.ObjectArchive.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "MainWindow.ObjectArchive.cs"))
            .ReplaceLineEndings("\n");
        var finish = source[source.IndexOf("private async Task FinishOwnedObjectArchiveAsync()", StringComparison.Ordinal)..];
        var capture = finish.IndexOf("var generation = _estimateOpenGeneration;", StringComparison.Ordinal);
        var captureMode = finish.IndexOf("var mode = CurrentMode;", capture, StringComparison.Ordinal);
        var capturePage = finish.IndexOf("var page = PageHost.Content;", captureMode, StringComparison.Ordinal);
        var reconcile = finish.IndexOf("ReconcileOwnedSchema32(pending.Connection", capturePage, StringComparison.Ordinal);
        Assert.True(capture >= 0 && captureMode > capture && capturePage > captureMode && reconcile > capturePage);
        var guard = finish.IndexOf("bool SameTarget() => SameShell() && generation == _estimateOpenGeneration &&", reconcile, StringComparison.Ordinal);
        Assert.True(guard > reconcile);
        Assert.Contains("ReferenceEquals(page, PageHost.Content)", finish[guard..]);
        var read = finish.IndexOf("var loaded = await SqlFeedSnapshot.RunOwnedSchema32Async", guard, StringComparison.Ordinal);
        Assert.True(read > guard);
    }

    [Fact]
    public void ObjectMenuChecksContextAndShowsYearOnlyForArchive()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "MainWindow.xaml.cs"));
        var start = code.IndexOf("private void ObjectMore_Click(", StringComparison.Ordinal);
        var end = code.IndexOf("private void FinishSqlServerObject(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var menu = code[start..end];
        Assert.Contains("_selectedObject?.Id != obj.Id", menu);
        Assert.Contains("connection != _sqlConnectionString || mode != CurrentMode", menu);
        Assert.Contains("fresh.Archived != obj.Archived || fresh.ArchivedOn != obj.ArchivedOn", menu);
        Assert.Contains("if (obj.Archived)", menu);
        Assert.Contains("year.Click += (_, _) => Run(ChangeSqlServerObjectArchiveYear, writes: ScopedShellNonce is null);", menu);
        Assert.Contains("delete.Click += (_, _) => Run(DeleteSqlServerObjectFlow);", menu);
        Assert.Contains("action(fresh);", menu);
    }
}
