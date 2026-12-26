namespace GmcSmeta.Core.Tests;

public sealed class WorkspaceDestructiveScopeSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", file));
    }

    [Fact]
    public void MainWindowDeletionChecksSamePageAndEveryAffectedEditor()
    {
        var ui = Source("GmcSmeta.App/MainWindow.Deletion.cs");
        Assert.Contains("editor.CanTransferDocument", ui);
        Assert.Contains("navigation == _estimateOpenGeneration && data == _navigationDataGeneration", ui);
        Assert.Contains("ReferenceEquals(page, PageHost.Content)", ui);
        Assert.Contains("!Current() || !DeletionDocumentsSettled(preview.DocumentIds)", ui);
        Assert.Contains("Closing += preventClose", ui);
        Assert.Contains("Closing -= preventClose", ui);
        Assert.Contains("return await Task.Run(operation)", ui);
        Assert.Contains("SqlServerWorkspace.DeleteObject(target.Connection, obj.Id, target.Revision, preview.DocumentIds, preview.ReviewedSnapshot)", ui);
        Assert.Contains("SqlServerWorkspace.DeleteContract(captured.Connection, doc.Id, captured.Revision, doc.ObjectId, info.DiscardToken)", ui);
        Assert.Contains("_workspaceDeletionUncertain = true", ui);
        Assert.Contains("Undo?.Forget(key)", ui);
        Assert.Contains("WorkspaceDeletionDialog.Confirm(this, \"Удаление\", question, discard: info.DiscardToken is not null)", ui);
        var prompt = Source("GmcSmeta.App/WorkspaceDeletionDialog.cs");
        Assert.Contains("IsCancel = true, IsDefault = true", prompt);
        Assert.Contains("IsDefault = false", prompt);
        Assert.Contains("Loaded += (_, _) => close.Focus()", prompt);
    }

    [Fact]
    public void PreviewAndDeleteShareRestorableSnapshotAndScopeGuards()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerWorkspace.DeletePreview.cs");
        Assert.Contains("SqlServerTrash.ValidateObjectDeletion(conn, tx, id, out var reviewedSnapshot)", sql);
        Assert.Contains("SqlServerTrash.ValidateContractDeletion(conn, tx, id, objectId)", sql);
        Assert.Contains("CheckRevision(conn, tx, revision)", sql);
        Assert.Contains("c.locked=0 AND c.stage_of IS NULL", sql);
        Assert.Contains("a.contract_id NOT IN", sql);
        Assert.Contains("stage_sys_src IN", sql);
        Assert.Contains("stage_src IN", sql);
        Assert.Contains("throw new TrashCommitUnknownException(ex)", sql);
        var trash = Source("GmcSmeta.Core/Db/SqlServerTrash.cs");
        Assert.Contains("BuildObjectDump(conn, tx, objectId, out var currentSnapshot)", trash);
        Assert.Contains("BuildContractDump(conn, tx, contractId, allowStage, expectedObjectId,", trash);
        Assert.Contains("allowStageAgreement: stageProof is not null", trash);
        Assert.Contains("TrashRestoreSafety.ValidateSnapshot", trash);
        var write = Source("GmcSmeta.Core/Db/SqlServerWorkspace.cs");
        var ids = write.IndexOf("var documentIds = ReadDeletionDocumentIds(conn, tx, objectId);", StringComparison.Ordinal);
        var compare = write.IndexOf("expectedDocuments is not null && !documentIds.SequenceEqual(expectedDocuments.OrderBy(id => id))", StringComparison.Ordinal);
        var save = write.IndexOf("SqlServerTrash.KeepObject(conn, tx, objectId, reviewedSnapshot)", StringComparison.Ordinal);
        Assert.True(ids >= 0 && compare > ids && save > compare);
        Assert.Contains("SqlServerKsExplicitGroups.RequireDocumentCanBeRemoved(conn, tx, documentId)", write[compare..save]);
        Assert.Contains("SqlServerTrash.KeepContractWithPayload(conn, tx, contractId,", write);
        Assert.Contains("expectedObjectId: expectedObjectId, confirmedDiscard: confirmedDiscard);", write);
        Assert.Contains("RequireSingleDeletion(conn, tx, \"objects\", objectId)", write);
        Assert.Contains("RequireSingleDeletion(conn, tx, \"contracts\", contractId)", write);
    }

    [Fact]
    public void ConfirmAndTrashNeverDefaultToDestructiveAction()
    {
        var dialog = Source("GmcSmeta.App/ConfirmDeleteDialog.xaml");
        Assert.Contains("IsCancel=\"True\" Click=\"Cancel_Click\"", dialog);
        Assert.DoesNotContain("IsDefault=\"True\"", dialog);
        Assert.Contains("IsEnabled=\"False\" IsDefault=\"False\" Click=\"Delete_Click\"", dialog);
        Assert.Contains("PreviewKeyDown=\"AnswerBox_PreviewKeyDown\"", dialog);
        var code = Source("GmcSmeta.App/ConfirmDeleteDialog.xaml.cs").ReplaceLineEndings("\n");
        Assert.Contains("if (e.Key == Key.Enter)\n            e.Handled = true;", code);
        Assert.Contains("if (AnswerConfirmed && DeleteButton.IsEnabled) DialogResult = true;", code);
        Assert.Contains("Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;", code);

        var trash = Source("GmcSmeta.App/TrashWindow.xaml.cs").ReplaceLineEndings("\n");
        Assert.Contains("if (!_commitUncertain && _canWrite && (_scopedNonce is not null || LegacyAdmissionCurrent))", trash);
        var scopedStart = trash.IndexOf("private async Task SelectScopedStageAsync(", StringComparison.Ordinal);
        var legacyStart = trash.IndexOf("private async Task ForgetAsync()", StringComparison.Ordinal);
        Assert.True(scopedStart >= 0 && legacyStart > scopedStart);
        var scoped = trash[scopedStart..legacyStart];
        var legacy = trash[legacyStart..];
        Assert.Contains("MessageBoxButton.YesNo, forget ? MessageBoxImage.Warning : MessageBoxImage.Question,\n" +
            "                MessageBoxResult.No) != MessageBoxResult.Yes) return;\n" +
            "            accepted = SameSelection();", scoped);
        Assert.Contains("if (accepted && SameSelection())", scoped);
        Assert.Contains("ReferenceEquals(TrashGrid.SelectedItem, row) && ReferenceEquals(_scopedDisplayedCursor, shown)", scoped);
        Assert.Contains("MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;", legacy);
        Assert.Contains("!ReferenceEquals(TrashGrid.SelectedItem, row) || _commitUncertain) return;", legacy);
        var restore = Source("GmcSmeta.Core/Db/SqlServerTrashRestore.cs");
        Assert.Contains("WHERE id=@id AND archived=0", restore);
    }
}
