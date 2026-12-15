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
    public void CopyPublishesRowsOnlyAfterPreparingAndWritingWindowsClipboard()
    {
        // A SQL FLOAT quantity and price may each fit decimal while their
        // product does not. The previous token must never point at new rows.
        var large = 1_000_000_000_000_000m;
        Assert.Throws<OverflowException>(() => decimal.Round(large * large, 2));
        var code = Source("GmcSmeta.App", "EstimateView.Clipboard.cs");
        var copy = code[code.IndexOf("private void CopySelectedRows()", StringComparison.Ordinal)
            ..code.IndexOf("private void CopyRows_Click", StringComparison.Ordinal)];
        var format = copy.IndexOf("decimal.Round(d.Qty * d.Price, 2)", StringComparison.Ordinal);
        var overflow = copy.IndexOf("catch (OverflowException)", StringComparison.Ordinal);
        var write = copy.IndexOf("Clipboard.SetDataObject(data, true)", StringComparison.Ordinal);
        var rows = copy.IndexOf("ClipboardRows.AddRange(picked)", StringComparison.Ordinal);
        var arm = copy.IndexOf("ClipboardIsOurs = true", StringComparison.Ordinal);
        Assert.True(format >= 0 && format < overflow && overflow < write && write < rows && rows < arm);
    }

    [Fact]
    public void CrossDocumentCopyPublishesNativeMapOnlyAfterTerminalVerification()
    {
        var physical = Source("GmcSmeta.Core", "Db/SqlPositionCopy.cs");
        Assert.Contains("VerifyCrossDocumentMap(", physical);
        Assert.Contains("inserted.id,{sourceSystem},inserted.system_id,{originalParent},inserted.parent_id", physical);
        Assert.Contains("SELECT src,dst FROM @made;", physical);
        Assert.Contains("JOIN #new_section_order expected ON expected.id=k.dst", physical);
        Assert.Contains("LEFT JOIN dbo.positions d ON d.id=k.dst", physical);
        Assert.Contains("WHERE p.dst IS NULL", physical);
        Assert.Contains("DATALENGTH(d.formulas),CONVERT(varbinary(max),d.formulas)", physical);
        var writer = Source("GmcSmeta.Core", "Db/SqlServerSystemCopy.cs");
        var bump = writer.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal);
        var verify = writer.IndexOf("SqlPositionCopy.VerifyCrossDocumentMap(", StringComparison.Ordinal);
        var commit = writer.IndexOf("tx.Commit()", StringComparison.Ordinal);
        var publish = writer.IndexOf("PositionMap = positionMap", StringComparison.Ordinal);
        Assert.True(bump >= 0 && bump < verify && verify < commit && commit < publish);
    }

    [Fact]
    public void TerminalProofChecksRemappedPositionEdgesAndSectionOwnership()
    {
        var physical = Source("GmcSmeta.Core", "Db/SqlPositionCopy.cs");
        var proof = physical[physical.IndexOf("internal static void VerifyCrossDocumentMap", StringComparison.Ordinal)
            ..physical.IndexOf("private static void CopyCore", StringComparison.Ordinal)];
        Assert.Contains("LEFT JOIN #cross_copy_sections section ON section.src=k.src_system AND section.dst=k.dst_system", proof);
        Assert.Contains("LEFT JOIN #cross_copy_positions parent ON parent.src=k.src_parent AND parent.dst=k.dst_parent", proof);
        Assert.Contains("OR section.src IS NULL", proof);
        Assert.Contains("(k.src_parent IS NULL AND k.dst_parent IS NOT NULL)", proof);
        Assert.Contains("(k.src_parent IS NOT NULL AND (parent.src IS NULL OR parent.src_parent IS NOT NULL", proof);
        Assert.Contains("OR parent.src_system<>k.src_system OR parent.dst_system<>k.dst_system", proof);
    }

    [Fact]
    public void CopyTransactionChecksSameObjectAndExcludesPurchaseOnlyRows()
    {
        var code = Source("GmcSmeta.Core", "Db/SqlServerSystemCopy.cs");
        Assert.Contains("SqlServerWorkspace.RequirePilotDatabase(connectionString)", code);
        Assert.Contains("source.object_id=target.object_id", code);
        Assert.Contains("target.stage_of IS NULL", code);
        Assert.Contains("SqlPositionCopy.Copy(conn, tx, srcSystemId, dstSystemId)", code);
        var physical = Source("GmcSmeta.Core", "Db/SqlPositionCopy.cs");
        Assert.Contains("!roots[parent].Outside", physical);
        Assert.Contains("OUTPUT {source},inserted.id INTO @made(src,dst)", physical);
        Assert.Contains("p.id={source} AND p.system_id={sourceSystem}", physical);
        Assert.Contains("expected.Remove(source)", physical);
        Assert.Contains("!made.TryAdd(source, target)", physical);
        Assert.Contains("ordered.Chunk(BatchSize)", physical);
        Assert.Contains("internal const int BatchSize = 128", physical);
        Assert.Contains("earlier.Contains(parentId)", physical);
        Assert.Contains("IF NOT EXISTS(SELECT 1 FROM @made WHERE src=", physical);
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
    public void CopyProjectionReusesSystemBindingsAndDoesNotRegroupEntireContract()
    {
        var physical = Source("GmcSmeta.Core", "Db/SqlPositionCopy.cs");
        Assert.Contains("ORDER BY sy.[order],sy.id,p.[order],p.id", physical);
        Assert.Contains("rows[end].System == rows[start].System", physical);
        Assert.DoesNotContain("rows.GroupBy", physical);
        Assert.Contains("root.System != row.System", physical);
        Assert.Contains("systemParameters.TryGetValue(row.System, out var bound)", physical);
        Assert.Contains("Value = row.System", physical);
        Assert.Contains("Value = systems[row.System]", physical);
        Assert.Contains("var (sourceSystem, targetSystem) = bound", physical);
        Assert.Contains("p.id={source} AND p.system_id={sourceSystem}", physical);
        Assert.Contains("foreach (var child in children[root.Id]) yield return child", physical);
        Assert.Contains("var parentPredicate = \"p.parent_id IS NULL\"", physical);
        Assert.Contains("parentPredicate = \"p.parent_id=\" + oldParent", physical);
        Assert.Contains("AND {parentPredicate}", physical);
        Assert.DoesNotContain("row.Parent is long original ? original : DBNull.Value", physical);
        Assert.DoesNotContain("!roots[parent].Outside).ToArray()", physical);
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
