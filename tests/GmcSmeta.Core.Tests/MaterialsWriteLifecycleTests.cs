using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsWriteLifecycleTests
{
    [Theory]
    [InlineData("r", "r", "r", false, 0, true)]
    [InlineData("r", "r", "s", false, 0, false)]
    [InlineData("r", "s", "r", false, 0, false)]
    [InlineData("", "", "", false, 0, false)]
    [InlineData("r", "r", "r", true, 0, false)]
    [InlineData("r", "r", "r", false, 1, false)]
    public void ModalCommandRequiresCurrentParentAndMaterialsRevision(
        string captured, string material, string parent, bool blocked, int pending, bool expected) =>
        Assert.Equal(expected, MaterialsEditPolicy.CanContinueWrite(captured, material, parent, blocked, pending));

    [Theory]
    [InlineData("a", "a", "b", false, 0, true)]
    [InlineData("a", "b", "b", false, 0, true)]
    [InlineData("a", "c", "b", false, 0, false)]
    [InlineData("a", "a", "", false, 0, false)]
    [InlineData("", "", "b", false, 0, false)]
    [InlineData("a", "a", "b", true, 0, false)]
    [InlineData("a", "a", "b", false, 1, false)]
    public void WriteReceiptCannotRegressOrBypassPendingParent(
        string expected, string current, string receipt, bool conflict, int pending, bool allowed) =>
        Assert.Equal(allowed, MaterialsEditPolicy.CanAcceptReceipt(expected, current, receipt, conflict, pending));

    [Theory]
    [InlineData("Цена клиенту", false, false, true)]
    [InlineData("Цена клиенту", false, true, false)]
    [InlineData("Наименование", true, false, false)]
    [InlineData("Наценка, %", true, false, false)]
    [InlineData("Факт по счёту", false, true, false)]
    [InlineData("Закуп за ед.", true, true, true)]
    [InlineData("Пометки", false, true, true)]
    public void CellCommitRepeatsLockAndComponentRules(string field, bool sub, bool locked, bool allowed) =>
        Assert.Equal(allowed, MaterialsEditPolicy.CellAllowed(field, sub, locked));

    [Fact]
    public void ClearUsesTheBackgroundQueueAndNeverReplaysMutation()
    {
        var source = Source();
        var start = source.IndexOf("private async Task ClearMaterialsAsync", StringComparison.Ordinal);
        var end = source.IndexOf("private void FillMaterialsColorItems", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var clear = source[start..end];
        var write = clear.IndexOf("SqlServerCostOperations.ClearMaterialCells(", StringComparison.Ordinal);
        var queue = clear.IndexOf("await QueueMaterialsChange(", StringComparison.Ordinal);
        Assert.True(queue >= 0 && write > queue);
        Assert.Contains("return new CostTabReceipt(result.Revision", clear);
        Assert.DoesNotContain("ReloadDocumentAsync()", clear);
        Assert.Contains("!CanContinueMaterialsWrite(revision)", clear);
        // Two delegates are alternatives selected once by the shared FIFO,
        // not a retry after a confirmed or uncertain SQL write.
        Assert.Equal(2, clear.Split("SqlServerCostOperations.ClearMaterialCells(", StringSplitOptions.None).Length - 1);
        Assert.Contains("ClearMaterialCells(connection, contract, ids, field, expected);", clear);
        Assert.Contains("ClearMaterialCells(connection, contract, ids, field, expected, baseline)", clear);
        var fifo = Source("EstimateView.CostTabQueue.cs");
        var scoped = fifo.IndexOf("if (writer is { } compare && cellBaseline is { } baseline)", StringComparison.Ordinal);
        Assert.True(scoped >= 0);
        var scopedCall = fifo.IndexOf("await Task.Run(() => compare(connection, contract, revision, baseline))", scoped, StringComparison.Ordinal);
        var legacyBranch = fifo.IndexOf("else", scopedCall, StringComparison.Ordinal);
        var legacyCall = fifo.IndexOf("await Task.Run(() => edit.Write(connection, contract, revision))", legacyBranch, StringComparison.Ordinal);
        Assert.True(scopedCall > scoped && legacyBranch > scopedCall && legacyCall > legacyBranch);
        Assert.Equal(1, fifo.Split("await Task.Run(() => compare(connection, contract, revision, baseline))", StringSplitOptions.None).Length - 1);
        Assert.Equal(1, fifo.Split("await Task.Run(() => edit.Write(connection, contract, revision))", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void ProcurementRequestDoesNotMarkStaleOrLockedRowsAfterFileExport()
    {
        var source = Source();
        var start = source.IndexOf("private async void MaterialsRequest_Click", StringComparison.Ordinal);
        var end = source.IndexOf("private async void MaterialsExport_Click", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var request = source[start..end];
        Assert.Contains("ProcurementRequestPlanner.ReportKind.Supplier, expectedRevision", request);
        var dialog = request.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        var guard = request.IndexOf("!CanContinueMaterialsWrite(snapshot.Revision) || MaterialsLocked", StringComparison.Ordinal);
        var write = request.IndexOf("SqlServerProcurement.SetProc(", StringComparison.Ordinal);
        Assert.True(dialog >= 0 && guard > dialog && write > guard);
        Assert.Contains("RecordMaterialsWriteReceipt(snapshot.Revision, saved.Revision)", request);
        Assert.Contains("documentBaseline: baseline", request);
        Assert.Contains("_materialsCellBaselineRevision == snapshot.Revision", request);
        Assert.Contains("Excel сохранён, но строки НЕ отмечены заказанными", request);
        var receipt = request.IndexOf("RecordMaterialsWriteReceipt(snapshot.Revision, saved.Revision)", StringComparison.Ordinal);
        Assert.True(request.IndexOf("await LoadMaterialsAsync(force: true)", receipt, StringComparison.Ordinal) > receipt);
        Assert.DoesNotContain("_materialsRevision = saved.Revision", request);
        var helper = Source("EstimateView.Materials.Undo.cs");
        Assert.Contains("result.CellBefore is { } before && result.CellAfter is { } after", helper);
        Assert.DoesNotContain("SqlServerUndo.ReadConsistent", helper);
    }

    private static string Source(string file = "EstimateView.Materials.cs")
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void MaterialPurchaseContinuationRequiresExplicitScopeAndRetainsOverlappingGroups()
    {
        var queue = Source("EstimateView.CostTabQueue.cs");
        var materials = Source("EstimateView.Materials.Queue.cs");
        Assert.Contains("continueAfterConflict: field == \"purchase_price\"", materials);
        Assert.Contains("purchaseBaseline: baseline, afterIsolatedConflict: true", materials);
        Assert.Contains("edit.Recovery.PositionIds.Any(conflictedRows.Contains)", queue);
        Assert.Contains("foreach (var id in edit.Recovery.PositionIds) conflictedRows.Add(id);", queue);
        Assert.Contains("_cellRecovery.RecordFailure(edit.Recovery, false, error);", queue);
        Assert.Contains("var writer = isolatedFailure is null ? edit.CompareAndSave : edit.ContinueAfterConflict;", queue);
        Assert.Contains("if (queue.Count > 0 || isolatedFailure is not null) continue;", queue);
        Assert.Contains("if (failed) RequestRefresh();", queue);
    }
}
