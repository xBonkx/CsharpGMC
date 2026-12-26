using GmcSmeta.Core.Db;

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
        var copy = code[code.IndexOf("private async void CopySelectedRows()", StringComparison.Ordinal)
            ..code.IndexOf("private async void PasteRows_Click", StringComparison.Ordinal)];
        var format = copy.IndexOf("decimal.Round(d.Qty * d.Price, 2)", StringComparison.Ordinal);
        var overflow = copy.IndexOf("catch (OverflowException)", StringComparison.Ordinal);
        var write = copy.IndexOf("Clipboard.SetDataObject(data, true)", StringComparison.Ordinal);
        var rows = copy.IndexOf("ClipboardRows.AddRange(picked)", StringComparison.Ordinal);
        var arm = copy.IndexOf("ClipboardIsOurs = true", StringComparison.Ordinal);
        Assert.True(format >= 0 && format < overflow && overflow < write && write < rows && rows < arm);
    }

    [Fact]
    public void CopyFreezesNullableCatalogAndSourceRowBeforeAnyTriggerChanges()
    {
        var physical = Source("GmcSmeta.Core", "Db/SqlPositionCopy.cs");
        Assert.Contains("catalog_item_id bigint NULL,source_row bigint NULL", physical.Split("stage.ExecuteNonQuery()", StringSplitOptions.None)[0]);
        Assert.Contains("inserted.catalog_item_id,inserted.source_row{nativeOutput} INTO @made", physical);
        Assert.Contains("formula,catalog_item_id,source_row{nativeColumns} FROM @made", physical);
        var proof = physical.Split("internal static void VerifySectionMap(", StringSplitOptions.None)[1]
            .Split("internal static void VerifyContractMap(", StringSplitOptions.None)[0];
        Assert.Contains("k.catalog_item_id,k.catalog_item_id,k.source_row,k.source_row", proof);
        Assert.Contains("s.catalog_item_id,d.catalog_item_id,s.source_row,d.source_row", proof);
        Assert.Contains("const string nativeColumns =", physical);
        Assert.Contains("const string nativeOutput =", physical);
        Assert.Contains("PositionNativeWitness", proof);
        Assert.Contains("qty_native", SqlPositionCopy.PositionNativeWitness);
    }

    [Fact]
    public void CrossDocumentCopyPublishesNativeMapOnlyAfterTerminalVerification()
    {
        var physical = Source("GmcSmeta.Core", "Db/SqlPositionCopy.cs");
        Assert.Contains("VerifySectionMap(", physical);
        Assert.Contains("inserted.id,{sourceSystem},inserted.system_id,{originalParent},inserted.parent_id", physical);
        Assert.Contains("SELECT src,dst FROM @made;", physical);
        Assert.Contains("JOIN #new_section_order expected ON expected.id=k.dst", physical);
        Assert.Contains("LEFT JOIN dbo.positions d ON d.id=k.dst", physical);
        Assert.Contains("WHERE p.dst IS NULL", physical);
        Assert.Contains("DATALENGTH(d.formulas),CONVERT(varbinary(max),d.formulas)", physical);
        var writer = Source("GmcSmeta.Core", "Db/SqlServerSystemCopy.cs");
        var bump = writer.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal);
        var verify = writer.IndexOf("SqlPositionCopy.VerifySectionMap(", StringComparison.Ordinal);
        var commit = writer.IndexOf("tx.Commit()", StringComparison.Ordinal);
        var publish = writer.IndexOf("PositionMap = positionMap", StringComparison.Ordinal);
        Assert.True(bump >= 0 && bump < verify && verify < commit && commit < publish);
    }

    [Fact]
    public void SameDocumentCopyProvesTheExactSectionAndPositionMapButReturnsThePriorUndoReceipt()
    {
        var writer = Source("GmcSmeta.Core", "Db/SqlServerSystemCopy.cs");
        Assert.Contains("var mappedPositions = new Dictionary<long, long>();", writer);
        Assert.Contains("var targetParent = subsection ? srcParent : null;", writer);
        Assert.Contains("CopyMappedSection(conn, tx, sourceSystemId, newId, mappedPositions)", writer);
        Assert.Contains("CopyMappedSection(conn, tx, subId, subCopy, mappedPositions)", writer);
        var dispatch = writer.IndexOf("var graph = CopyGraphInTransaction", StringComparison.Ordinal);
        var receipt = writer.IndexOf("DocumentWriteReceipt(conn, tx", StringComparison.Ordinal);
        var verify = writer.IndexOf("SqlPositionCopy.VerifySectionMap(", StringComparison.Ordinal);
        var commit = writer.IndexOf("tx.Commit()", StringComparison.Ordinal);
        var publish = writer.IndexOf("PositionMap = positionMap", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && dispatch < receipt && receipt < verify && verify < commit && commit < publish);
        var kernel = writer.Split("internal static CopiedGraph? CopyGraphInTransaction(")[1]
            .Split("private static List<SystemCopySource.Section>")[0];
        Assert.Contains("tx.IsolationLevel == IsolationLevel.Serializable && scoped is null", kernel);
        Assert.Contains("tx.IsolationLevel == IsolationLevel.ReadCommitted && scoped?.OwnsCopy", kernel);
        Assert.Contains("ReferenceEquals(tx.Connection, conn)", kernel);
        Assert.DoesNotContain("BumpPositionRevision", kernel);
        Assert.DoesNotContain("Commit()", kernel);
        Assert.DoesNotContain("BeginTransaction", kernel);
        Assert.DoesNotContain("LockRevision", kernel);
        var begin = kernel.IndexOf("BeginCrossDocumentMap(conn, tx)", StringComparison.Ordinal);
        var insert = kernel.IndexOf("var newId = InsertSystem", StringComparison.Ordinal);
        Assert.True(begin >= 0 && begin < insert);
        Assert.Contains("[sourceSystemId] = newId", kernel);
        Assert.Contains("mappedSections.Add(subId, subCopy)", kernel);
        Assert.Contains("var positionMap = same ? null", writer);
        Assert.DoesNotContain("if (mappedPositions", writer);

        var physical = Source("GmcSmeta.Core", "Db/SqlPositionCopy.cs");
        // Parent equality is independent of whether the source and destination owners are equal.
        // For a same-document root copy, the new child points to newId, not the original root.
        Assert.Contains("SELECT @source,@target,k.src_parent,k.dst_parent,expected.ord", physical);
        Assert.Contains("WHERE k.src_parent IS NULL AND c.src IS NULL", physical);
        Assert.Contains("JOIN dbo.systems child ON child.parent_id=k.dst", physical);
        Assert.Contains("DATALENGTH(d.formulas),CONVERT(varbinary(max),d.formulas)", physical);
        Assert.Contains("AcceptMoveReceipt(result.Save)", Source("GmcSmeta.App", "EstimateView.SystemCopy.cs"));
    }

    [Fact]
    public void SectionNamesAndAmountsAreProvedAgainstPhysicalOutputAfterAudit()
    {
        var copy = Source("GmcSmeta.Core", "Db/SqlServerSystemCopy.cs");
        var insert = copy.Split("private static long InsertSystem(", 2)[1];
        Assert.Contains("OUTPUT @source,INSERTED.id,@sourceParent,INSERTED.parent_id,", insert);
        Assert.Contains("INTO #cross_copy_sections", insert);
        Assert.Contains("SELECT dst FROM #cross_copy_sections WHERE src=@source", insert);
        var positionCopy = Source("GmcSmeta.Core", "Db/SqlPositionCopy.cs");
        var proof = positionCopy.Split("internal static void VerifySectionMap(", 2)[1]
            .Split("internal static void VerifyContractMap(", 2)[0];
        foreach (var column in new[] { "name", "heading", "source_num", "smr_amount" })
        {
            Assert.Contains($"CONVERT(varbinary(max),INSERTED.{column})", insert);
            Assert.Contains($"DATALENGTH(k.dst_{column}),k.dst_{column}", proof);
            Assert.Contains($"DATALENGTH(d.{column}),CONVERT(varbinary(max),d.{column})", proof);
        }
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("UPDATE systems SET [order]=99 WHERE id=2", false)]
    [InlineData("DELETE FROM systems WHERE id=2", false)]
    [InlineData("INSERT INTO systems VALUES (15,7,3)", false)]
    [InlineData("UPDATE systems SET [order]=99 WHERE contract_id=8", true)]
    public void TerminalSystemOrderCoversOldDestinationSectionsAndIgnoresOtherDocuments(string change, bool matches)
    {
        // Execute the two actual relational projections; only translate SQL Server
        // table names. Mutation of a pre-existing, uncopied section is significant.
        var text = Source("GmcSmeta.Core", "Db/SqlPositionCopy.cs");
        var predicate = text.Split("IF EXISTS(SELECT id,ord FROM #new_section_order", 2)[1]
            .Split("THROW 51007,'Section copy destination order changed',1;", 2)[0];
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "CREATE TABLE expected(id INTEGER PRIMARY KEY,ord INTEGER);" +
            "CREATE TABLE systems(id INTEGER PRIMARY KEY,contract_id INTEGER,[order] INTEGER);" +
            "INSERT INTO expected VALUES (2,0),(12,1),(13,2);" +
            "INSERT INTO systems VALUES (2,7,0),(12,7,1),(13,7,2),(14,8,2);";
        cmd.ExecuteNonQuery();
        if (change.Length != 0) { cmd.CommandText = change; cmd.ExecuteNonQuery(); }
        cmd.CommandText = ("SELECT EXISTS(SELECT id,ord FROM #new_section_order" + predicate)
            .Replace("dbo.systems", "systems").Replace("#new_section_order", "expected");
        cmd.Parameters.AddWithValue("@target", 7);
        Assert.Equal(matches ? 0L : 1L, SqlInteger.RequireInt64(cmd.ExecuteScalar()));
    }

    [Fact]
    public void KnownSameDocumentProofMismatchReturnsRefusalBeforeCommitWithoutChangingCrossDocumentErrors()
    {
        var writer = Source("GmcSmeta.Core", "Db/SqlServerSystemCopy.cs");
        var proofStart = writer.IndexOf("try { SqlPositionCopy.VerifySectionMap", StringComparison.Ordinal);
        var mismatch = writer.IndexOf("catch (SqlException ex) when (same && ex.Number == 51007)", StringComparison.Ordinal);
        var refusal = writer.IndexOf("return Fail(\"Скопированные строки или подразделы изменились при сохранении.\");", StringComparison.Ordinal);
        var commit = writer.IndexOf("tx.Commit()", StringComparison.Ordinal);
        var rollback = writer.IndexOf("if (tx.Connection is not null) tx.Rollback();", StringComparison.Ordinal);
        Assert.True(proofStart >= 0 && proofStart < mismatch && mismatch < rollback && rollback < refusal && refusal < commit);
        Assert.Contains("using var tx = conn.BeginTransaction(IsolationLevel.Serializable)", writer);
        Assert.Contains("CopyResult Fail(string message) => new(SqlServerDatabase.SaveResult.Fail(message, rev ?? expectedRevision), null);", writer);
        Assert.DoesNotContain("tx.Commit()", writer[proofStart..refusal]);
    }

    [Fact]
    public void CopyUiTreatsReturnedRefusalAsDefiniteButStillDiscardsHistoryForLostReply()
    {
        var ui = Source("GmcSmeta.App", "EstimateView.SystemCopy.cs");
        var sent = ui.IndexOf("dispatched = true;", StringComparison.Ordinal);
        var received = ui.IndexOf("receiptReceived = true;", StringComparison.Ordinal);
        var refusal = ui.IndexOf("if (!result.Save.Saved", StringComparison.Ordinal);
        var accept = ui.IndexOf("AcceptMoveReceipt(result.Save)", StringComparison.Ordinal);
        var ambiguous = ui.IndexOf("if (dispatched && !receiptReceived)", StringComparison.Ordinal);
        var discard = ui.IndexOf("ForgetAmbiguousDraftHistory()", StringComparison.Ordinal);
        Assert.True(sent >= 0 && sent < received && received < refusal && refusal < accept && accept < ambiguous && ambiguous < discard);
    }

    [Fact]
    public void TerminalProofChecksRemappedPositionEdgesAndSectionOwnership()
    {
        var physical = Source("GmcSmeta.Core", "Db/SqlPositionCopy.cs");
        var proof = physical[physical.IndexOf("internal static void VerifySectionMap", StringComparison.Ordinal)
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
        Assert.Contains("SqlPositionCopy.CopyMappedSection(conn, tx, sourceSystemId, newId,", code);
        var physical = Source("GmcSmeta.Core", "Db/SqlPositionCopy.cs");
        Assert.Contains("!roots[parent].Outside", physical);
        Assert.Contains("OUTPUT {source},inserted.id,{sourceSystem},inserted.system_id", physical);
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
