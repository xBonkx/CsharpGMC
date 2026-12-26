namespace GmcSmeta.Core.Tests;

public sealed class WorkspaceDeletePreviewSourceTests
{
    private static string Source(string relative)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", relative)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", relative));
    }

    [Fact]
    public void PreflightUsesValidatedSnapshotCountsAndNoAdditionalMutation()
    {
        var trash = Source("GmcSmeta.Core/Db/SqlServerTrash.cs");
        Assert.Contains("DescribeValidatedRows(BuildObjectDump(conn, tx, objectId, out reviewedSnapshot))", trash);
        Assert.Contains("DescribeValidatedRows(BuildContractDump(conn, tx, contractId, allowStage: false, expectedObjectId: objectId))", trash);
        Assert.Contains("Count(\"agreements\")", trash);
        Assert.Contains("Count(\"systems\"), Count(\"positions\")", trash);
        var preview = Source("GmcSmeta.Core/Db/SqlServerWorkspace.DeletePreview.cs");
        Assert.Equal(2, preview.Split("info.Details.Concat(rows).ToArray()", StringSplitOptions.None).Length - 1);
        Assert.Contains("ReviewedSnapshot = reviewedSnapshot", preview);
    }

    [Fact]
    public void BothConfirmationsUseSameExactTargetAndPreviewDetails()
    {
        var ui = Source("GmcSmeta.App/MainWindow.Deletion.cs");
        Assert.Contains("TargetLabel(info.Name, obj.Id)", ui);
        Assert.Contains("TargetLabel(info.Title, doc.Id)", ui);
        Assert.Contains("TargetLabel(info.ObjectName, doc.ObjectId)", ui);
        Assert.Contains("new ConfirmDeleteDialog(label, info.Details, \"карточка\")", ui);
        Assert.Contains("new ConfirmDeleteDialog(label, details, \"документ\")", ui);
        Assert.Contains("!Current() || !DeletionDocumentsSettled(preview.DocumentIds)", ui);
        Assert.Contains("WorkspaceDeletionDialog.Confirm", ui);
        Assert.Contains("WorkspaceDeletionDialog.Warn", ui);
        Assert.DoesNotContain("MessageBox.Show", ui);
        var dialog = Source("GmcSmeta.App/WorkspaceDeletionDialog.cs");
        Assert.Contains("IsCancel = true, IsDefault = true", dialog);
        Assert.Contains("IsDefault = false", dialog);
        Assert.Contains("Всё равно удалить", dialog);
        Assert.Contains("info.DiscardToken", ui);
        Assert.Contains("info.DiscardLosses", ui);
        var discard = Source("GmcSmeta.Core/Db/SqlServerTrash.ContractDiscard.cs");
        Assert.Contains("TrashRestoreSafety.ValidateSnapshot(snapshot", discard);
        Assert.Contains("RequireNoExternalDependencies(conn, tx, snapshot)", discard);
        Assert.Contains("SHA256.HashData", discard);
        Assert.Contains("preview.Token != confirmedDiscard", Source("GmcSmeta.Core/Db/SqlServerTrash.cs"));
    }
}
