namespace GmcSmeta.Core.Tests;

public sealed class EstimateHeaderMutationSourceTests
{
    private static string Source(string project, string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", project, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path));
    }

    [Fact]
    public void PhaseMenuUsesOriginalSnapshotAndRevisionAndSharedWriter()
    {
        var code = Source("GmcSmeta.App", "EstimateView.Header.cs");
        Assert.Contains("!_doc.IsStage && !_doc.StageRest", code);
        Assert.Contains("OpenKpPhaseMenu(button, snapshot.KpPhase, phase => PreviewKpPhaseAsync(snapshot, phase,", code);
        Assert.Contains("() => SaveKpPhaseAsync(snapshot, revision, phase)));", code);
        var preview = code[code.IndexOf("private Task PreviewKpPhaseAsync", StringComparison.Ordinal)..
            code.IndexOf("private Task PreviewKpNameAsync", StringComparison.Ordinal)];
        Assert.Contains("!ReferenceEquals(snapshot, _estimate)", preview);
        Assert.Contains("phase == (snapshot.KpPhase ?? \"\")", preview);
        Assert.Contains("PreviewHeaderLabelAsync(snapshot, phase, null, _ => save())", preview);
        Assert.Contains("await save(phaseKey)", code);
        Assert.Contains("await save(\"\")", code);
        Assert.Contains("return SaveHeaderMutationAsync(snapshot, revision, false,", code);
        Assert.Contains("await _writeLock.WaitAsync()", code);
        Assert.Contains("revision != _serverRevision", code);
        Assert.Contains("await Task.Run(writer)", code);
        Assert.Contains("_saveAwaitingReadback = true", code);
        Assert.Contains("await ReloadDocumentAsync()", code);
    }

    [Fact]
    public void LockConfirmationDefaultsNoAndCannotUnlockComputedRest()
    {
        var code = Source("GmcSmeta.App", "EstimateView.Header.cs");
        Assert.Contains("MessageBoxImage.Question, MessageBoxResult.No", code);
        Assert.Contains("SaveHeaderMutationAsync(snapshot, revision, true", code);
        var sql = Source("GmcSmeta.Core", "Db/SqlServerWorkspace.cs");
        Assert.Contains("Расчётный остаток нельзя разблокировать или подписать.", sql);
    }

    [Fact]
    public void ActionsMenuReflectsActualLockAndDocumentKind()
    {
        var code = Source("GmcSmeta.App", "EstimateView.DocumentActions.cs");
        Assert.Contains("snapshot.Locked ? \"Снять блокировку сметы\"", code);
        Assert.Contains("!_doc.StageRest && (!_isKp || snapshot.Locked)", code);
        Assert.Contains("if (_isKp && toLock) return;", Source("GmcSmeta.App", "EstimateView.Header.cs"));
        Assert.Contains("var kp = ordinary && _isKp", code);
        Assert.Contains("var annex = ordinary && _doc.Kind == \"main\"", code);
        Assert.Contains("DeleteContract_Click, \"Trash\", () => _scopedReadNonce is null && ordinary && Write(false)", code);
    }

    [Fact]
    public void DirectHeaderEditsUsePublishedRevisionAndCurrentPage()
    {
        var code = Source("GmcSmeta.App", "EstimateView.Header.cs");
        Assert.Contains("revision == _publishedEstimateRevision && CanTransferDocument", code);
        Assert.Contains("main.IsCurrentEstimatePage(_contractId, _objectId, this)", code);
        Assert.Contains("CanChangeHeader(snapshot, displayedRevision, false)", code);
        Assert.Contains("SaveTotalsFieldAsync(field, value, caption, displayedRevision)", code);
        Assert.Contains("snapshot.MoneyFromStages || !CanChangeHeader(snapshot, revision, false)", code);
        Assert.Contains("SqlServerSmrMode.SetSmrMode(_sqlConnectionString, _contractId, mode, revision)", code);
        Assert.Contains("SaveHeaderMutationAsync(snapshot, revision, false, () =>", code);
        Assert.Contains("CanChangeHeader(snapshot, _serverRevision, false)", code);
    }

    [Fact]
    public void ChildKpTitleUsesGuardedStageRenameNotOrdinaryProperties()
    {
        var code = Source("GmcSmeta.App", "EstimateView.Header.cs");
        Assert.Contains("await RenameChildKpAsync(snapshot, _serverRevision)", code);
        Assert.Contains("document.StageOf is not int fullId", code);
        Assert.Contains("Workspace.ReadDocumentMetadata(conn, fullId)", code);
        Assert.Contains("StageMutationPolicy.Operation.Rename", code);
        Assert.Contains("StageMutationPolicy.EditableName(parent.Name, stage.Name)", code);
        Assert.Contains("SqlServerStages.RenameStage(_sqlConnectionString, fullId, document.Id, newName, revision)", code);
        Assert.Contains("await SaveHeaderMutationAsync(snapshot, revision, false", code);
        var menu = Source("GmcSmeta.App", "EstimateView.DocumentActions.cs");
        Assert.Contains("Add(\"Название этапа…\", EditTitle_Click, \"Edit\", () => _scopedReadNonce is null", menu);
        Assert.Contains("? Write(false) : Current() && CanStartScopedChildStageRename(snapshot), document.IsStage && !document.StageRest", menu);
    }

    [Fact]
    public void MetadataAndEstimateAreReconciledAtTheSameRevision()
    {
        var view = Source("GmcSmeta.App", "EstimateView.xaml.cs");
        Assert.Contains("Workspace.ReadDocumentMetadata(read, _contractId, token, snapshotTx)", view);
        Assert.Contains("return new EstimateLoad(document, after, checkpoint, specHead,", view);
        Assert.Contains("metadata, stageParent, cellBaseline);", view);
        Assert.Contains("if (before == after)", view);
        Assert.Contains("if (!identityChanged) _doc = metadata;", view);
        Assert.Contains("if (identityChanged) IsEnabled = false;", view);
        Assert.Contains("metadataOwner.PublishEstimateMetadata(this, metadata);", view);
        var main = Source("GmcSmeta.App", "MainWindow.DocumentMutation.cs");
        Assert.Contains("Materials = previous.Materials", main);
        Assert.Contains("++_navigationDataGeneration;", main);
        Assert.Contains("SynchronizeNavigation(updated, rebuildTree: true);", main);
        Assert.Contains("cached.MatchesDocumentMetadata(doc) && cached.CanReuseCacheRevision(revision)",
            Source("GmcSmeta.App", "MainWindow.xaml.cs"));
        Assert.Contains("if (!estimate.MatchesDocumentIdentity(doc))",
            Source("GmcSmeta.App", "MainWindow.Navigation.cs"));
    }

    [Fact]
    public void TransferAndExportKeepTheRevisionThatOpenedTheCommand()
    {
        var header = Source("GmcSmeta.App", "EstimateView.Header.cs");
        Assert.Contains("revision, () => CanChangeHeader(snapshot, revision, false)", header);
        Assert.Contains("writer => ApplyRateTransferAsync(snapshot, revision, writer)", header);
        var writer = Source("GmcSmeta.App", "EstimateView.RateTransfer.cs");
        Assert.Contains("await _writeLock.WaitWithoutBaselineAsync();", writer);
        Assert.Contains("_serverRevision = receipt.Revision;", writer);
        Assert.Contains("RecordChange(_contractId, receipt.Before, receipt.After)", writer);
        Assert.Contains("if (!dialog.WriteAttempted) return;", header);
        Assert.Contains("pdf: pdf, vatLine: vatLine, expectedRevision: nonce is null ? revision : null", header);
        var dialog = Source("GmcSmeta.App", "RateTransferDialog.xaml.cs");
        Assert.Contains("revision != _expectedRevision || !_canApply()", dialog);
        Assert.Contains("WriteAttempted = true;", dialog);
        Assert.Contains("DialogResult = false;", dialog);
        var export = Source("GmcSmeta.App", "MainWindow.ContractExport.cs");
        Assert.Contains("cursor is { IsPartial: false } && cursor == _scopedCursor && ScopedEstimateReady(snapshot)", header);
        Assert.Contains("startRevision != expectedRevision", export);
        Assert.Contains("LoadKpPrintData(connectionString, doc, expectedRevision, nonce, displayed)", export);
    }
}
