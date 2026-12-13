namespace GmcSmeta.Core.Tests;

public sealed class SystemCopyTransactionSourceTests
{
    private static string Source(string project, string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", project, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path)).Replace("\r\n", "\n");
    }

    [Fact]
    public void CopyTransactionChecksSameObjectAndExcludesPurchaseOnlyRows()
    {
        var code = Source("GmcSmeta.Core", "Db/SqlServerSystemCopy.cs");
        Assert.Contains("SqlServerWorkspace.RequirePilotDatabase(connectionString)", code);
        Assert.Contains("source.object_id=target.object_id", code);
        Assert.Contains("target.stage_of IS NULL", code);
        Assert.Contains("!roots[parent].Outside", code);
        Assert.Contains("p.note,p.extra_json,p.source_row,p.[order],0", code);
        Assert.Contains("OUTPUT {src},INSERTED.id INTO @made(src,dst)", code);
        Assert.Contains("WHERE p.id={src} AND p.system_id=@source", code);
        Assert.Contains("expected.Remove(src)", code);
        Assert.Contains("!made.TryAdd(src, dst)", code);
        Assert.Contains(".Chunk(128)", code);
        Assert.Contains("SqlServerDatabase.WriteContractSectionOrder", code);
        Assert.Contains("SystemCopySource.InsertCopyOrder", code);
        Assert.Contains("sourceBaseline is null && targetBaseline is null", code);
        Assert.Contains("(!same && targetBaseline is null)", code);
        Assert.Contains("SqlServerDatabase.RequireDocumentBaseline(conn, tx,", code);
        Assert.Contains("SqlServerWorkspace.IsKpArchived(conn, tx, targetContractId)", code);
        Assert.True(code.IndexOf("SqlServerDatabase.DocumentWriteReceipt", StringComparison.Ordinal) <
            code.IndexOf("tx.Commit()", StringComparison.Ordinal));
    }

    [Fact]
    public void CopyDialogCapturesSelectionAndRechecksDestinationBeforeWrite()
    {
        var code = Source("GmcSmeta.App", "EstimateView.SystemCopy.cs");
        Assert.Contains("MoveWriteBaseline(displayedRevision)", code);
        Assert.Contains("SqlServerDatabase.Revision(conn) != revision", code);
        Assert.Contains("ReadCellWriteBaseline(conn, null, target.Id)", code);
        Assert.True(code.IndexOf("targetBaseline = targetScope.Baseline", StringComparison.Ordinal) <
            code.IndexOf("Подтверждение копирования", StringComparison.Ordinal));
        Assert.Contains("displayedRevision, sourceBaseline, targetBaseline", code);
        Assert.Contains("AcceptMoveReceipt(result.Save)", code);
        Assert.Contains("MainWindow.Undo?.Forget(target.Id)", code);
        Assert.Contains("if (dispatched && !receiptReceived)", code);
        Assert.Contains("main.CanReceiveSystemCopy(target, _contractId, _objectId)", code);
        Assert.Contains("await _writeLock.WaitAsync()", code);
        // Проверка актуальности перенесена в общие политики: CanChangeHeader и
        // CommandWriteCurrent сверяют и _serverRevision, и _publishedEstimateRevision.
        Assert.Contains("CanChangeHeader(snapshot, displayedRevision, false)", code);
        Assert.Contains("CommandWriteCurrent(snapshot, displayedRevision)", code);
        Assert.Contains("_focusSystemAfterReload = checked((int)newId)", code);
        Assert.Contains("main.RefreshSystemCopyTarget(target.Id)", code);
    }
}
