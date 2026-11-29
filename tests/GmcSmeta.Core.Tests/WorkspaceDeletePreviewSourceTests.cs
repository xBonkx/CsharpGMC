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
        Assert.Contains("DescribeValidatedRows(BuildObjectDump(conn, tx, objectId))", trash);
        Assert.Contains("DescribeValidatedRows(BuildContractDump(conn, tx, contractId, allowStage: false, expectedObjectId: objectId))", trash);
        Assert.Contains("Count(\"agreements\")", trash);
        Assert.Contains("Count(\"systems\"), Count(\"positions\")", trash);
        var preview = Source("GmcSmeta.Core/Db/SqlServerWorkspace.DeletePreview.cs");
        Assert.Equal(2, preview.Split("info.Details.Concat(rows).ToArray()", StringSplitOptions.None).Length - 1);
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
        Assert.Contains("MessageBoxImage.Question, MessageBoxResult.No", ui);
    }
}
