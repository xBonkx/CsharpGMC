namespace GmcSmeta.Core.Tests;

/// <summary>
/// The cost-tab writers skip the whole-document read under the writer lock only for an image the
/// client read at the revision the lock returns; every other case keeps the locked read, the
/// comparison, the receipt read in the same transaction and the commit confirmation.
/// </summary>
public sealed class KnownDocumentImageSourceTests
{
    [Fact]
    public void SummaryWriterSkipsTheLockedReadOnlyForAFreshImageAndKeepsTheFallback()
    {
        var writer = Read("src/GmcSmeta.Core/Db/SqlServerCostSummary.cs");
        var start = writer.IndexOf("public static SqlServerDatabase.SaveResult SaveSummaryCells(", StringComparison.Ordinal);
        var end = writer.IndexOf("revisionTrace?.Checkpoint(\"scope_and_baseline\");", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var scope = writer[start..end];
        // Lock first, then the freshness proof; a writer without a baseline never used the read.
        var locked = scope.IndexOf("var revision = SqlServerDatabase.LockRevision(conn, tx);", StringComparison.Ordinal);
        var fresh = scope.IndexOf(
            "if (purchaseBaseline is not null || documentBaseline is not null)\n" +
            "            fenced = SqlServerDatabase.FreshImage(currentDocument, currentDocumentRevision, contractId, revision);",
            StringComparison.Ordinal);
        Assert.True(locked >= 0 && fresh > locked);
        // Without a fresh image the document is read under the writer lock exactly as before.
        var purchase = scope.IndexOf("if (purchaseBaseline is not null)\n        {\n", StringComparison.Ordinal);
        var fallback = scope.IndexOf("before ??= fenced ?? SqlServerDatabase.ReadCellWriteBaseline(conn, tx, contractId);", purchase, StringComparison.Ordinal);
        Assert.True(purchase >= 0 && fallback > purchase && fallback < end);
        // The comparison itself is untouched.
        Assert.Contains("var conflict = purchaseBaseline.PurchaseConflict(before, edits, out var isolated,", scope);
        Assert.Contains("SqlServerDatabase.RequireDocumentBaseline(conn, tx, contractId, expectedRevision, revision, documentBaseline, current: fenced);", scope);
        Assert.Contains("field, edits[0].Input, revision, out before, current: fenced);", scope);
    }

    [Fact]
    public void ReceiptStillReadsTheWrittenRowsInsideTheSameTransaction()
    {
        var writer = Read("src/GmcSmeta.Core/Db/SqlServerCostSummary.cs");
        var start = writer.IndexOf("public static SqlServerDatabase.SaveResult SaveSummaryCells(", StringComparison.Ordinal);
        var tail = writer[start..];
        var receipt = tail.IndexOf("SqlServerDatabase.ReadPurchaseReceiptBaseline(conn, tx, before, edits.Select(e => e.PositionId).ToHashSet())", StringComparison.Ordinal);
        var commit = tail.IndexOf("tx.Commit();", receipt, StringComparison.Ordinal);
        var receiptProjection = tail.IndexOf("revisionTrace?.Checkpoint(\"receipt_read\");", StringComparison.Ordinal);
        Assert.True(receipt >= 0 && commit > receipt && receiptProjection > receipt && receiptProjection < commit);
        Assert.Contains("CellBefore = before.Snapshot, CellAfter = after.Snapshot,", tail);
        Assert.Contains("CommittedDocumentBaseline = after, MergedConcurrentChanges = merged", tail);
    }

    [Theory]
    [InlineData("src/GmcSmeta.App/EstimateView.CostSummary.Queue.cs", "await edit.Write(revision, cellBaseline)", 1)]
    [InlineData("src/GmcSmeta.App/EstimateView.CostTabQueue.cs", "var scoped = await Task.Run(() => compare(connection, contract, revision, baseline));", 1)]
    public void DrainsHandTheConfirmedImageToTheWriterAndClearItAfterwards(string file, string writeCall, int writes)
    {
        var source = Read(file);
        var handed = source.IndexOf("_knownDocument = currentDocument;", StringComparison.Ordinal);
        var call = source.IndexOf(writeCall, StringComparison.Ordinal);
        Assert.True(handed >= 0 && call > handed);
        Assert.Equal(writes, Count(source, "_knownDocument = currentDocument;"));
        // The image is always the one SQL confirmed for the stored revision.
        Assert.Contains("currentDocument = result.CommittedDocumentBaseline;", source);
        Assert.Contains("currentDocumentRevision = result.CommittedDocumentBaseline is null ? null : result.Revision;", source);
        Assert.Contains("currentDocument = observed.Baseline;", source);
        Assert.Contains("currentDocumentRevision = observed.Revision;", source);
        var finallyBlock = source.LastIndexOf("finally", StringComparison.Ordinal);
        Assert.True(finallyBlock >= 0);
        var tail = source[finallyBlock..];
        Assert.True(tail.IndexOf("_knownDocument = null;", StringComparison.Ordinal) >= 0 &&
            tail.IndexOf("_knownDocument = null;", StringComparison.Ordinal) < tail.IndexOf("Release();", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("src/GmcSmeta.App/EstimateView.CostSummary.cs", 2)]
    [InlineData("src/GmcSmeta.App/EstimateView.Materials.Queue.cs", 3)]
    public void QueueWritersPassTheHandedImageAndItsRevision(string file, int calls)
    {
        var source = Read(file);
        Assert.Equal(calls, Count(source, "currentDocument: _knownDocument, currentDocumentRevision: _knownDocumentRevision"));
        // The pair is the only way the image reaches a writer: never the image alone.
        Assert.Equal(calls, Count(source, "currentDocument: _knownDocument,"));
        Assert.Equal(0, Count(source, "currentDocument: _knownDocument)"));
    }


    [Fact]
    public void EstimateCellWriterUsesOnlyAnImageCertifiedUnderTheRevisionLock()
    {
        var writer = Read("src/GmcSmeta.Core/Db/SqlServerDatabase.cs");
        var start = writer.IndexOf("public static SaveResult SaveCell(", StringComparison.Ordinal);
        var end = writer.IndexOf("internal static string? ValidateCellInput", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var scope = writer[start..end];
        var locked = scope.IndexOf("currentRev = Convert.ToString(revCmd.ExecuteScalar()", StringComparison.Ordinal);
        var fresh = scope.IndexOf("FreshImage(currentDocument, currentDocumentRevision, baseline.ContractId, currentRev)", StringComparison.Ordinal);
        var compare = scope.IndexOf("field, input, currentRev, out before, afterIsolatedConflict, current: fenced)", StringComparison.Ordinal);
        var receipt = scope.IndexOf("ReadCellReceiptBaseline(conn, tx, before, positionId, field)", StringComparison.Ordinal);
        Assert.True(locked >= 0 && fresh > locked && compare > fresh && receipt > compare);
        Assert.Contains("CommittedDocumentBaseline = after", scope);
        Assert.Contains("baseline.Advance(after, positionId, field)", scope);
    }

    [Fact]
    public void EstimateQueueKeepsCommittedImageSeparateAndClearsItOnReconciliation()
    {
        var queue = Read("src/GmcSmeta.App/EstimateView.QueueSave.cs");
        Assert.Contains("var baseline = _cellWriteBaselineRevision == revision ? _cellWriteBaseline : null;", queue);
        Assert.Contains("known.Revision == revision", queue);
        Assert.Contains("currentDocument: current, currentDocumentRevision: revision", queue);
        Assert.Contains("_cellCommittedImage = result.CommittedDocumentBaseline is { } committed", queue);
        Assert.Contains("_cellCommittedImage = null;", queue);
        Assert.Contains("_cellCommittedImage = null;", Read("src/GmcSmeta.App/EstimateView.xaml.cs"));
        Assert.Contains("_cellCommittedImage = null;", Read("src/GmcSmeta.App/EstimateView.BatchMove.cs"));
        Assert.Contains("_cellCommittedImage = null;", Read("src/GmcSmeta.App/EstimateView.SystemCopy.cs"));
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    private static string Read(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "GmcSmeta.Core.csproj")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, file)).Replace("\r\n", "\n");
    }
}
