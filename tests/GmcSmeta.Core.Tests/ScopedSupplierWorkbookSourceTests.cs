namespace GmcSmeta.Core.Tests;

public sealed class ScopedSupplierWorkbookSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void ScopedWorkbookChecksExactProofAndLiveOwnerBeforeAtomicPublicationAndMarkHandoff()
    {
        var dialog = Source("ProcurementRequestDialog.cs");
        var stage = dialog.IndexOf("ExportFilePublication.Stage", StringComparison.Ordinal);
        var verify = dialog.IndexOf("VerifyOwnedSupplierWorkbookAsync", StringComparison.Ordinal);
        var floor = dialog.IndexOf("verified.IsCompletedContinuationOf(owned.ReadFloor())", StringComparison.Ordinal);
        var commit = dialog.IndexOf("staged.Publish();", StringComparison.Ordinal);
        var result = dialog.IndexOf("CompleteSave(marked, prepared);", commit < 0 ? 0 : commit, StringComparison.Ordinal);
        Assert.True(stage >= 0 && verify > stage && floor > verify && commit > floor && result > commit);
        Assert.DoesNotContain("await ", dialog[floor..result]);
        Assert.Contains("ScopedPublication = new(", Source("ProcurementPane.Requests.cs"));
        Assert.Contains("ScopedPublication = new(", Source("EstimateView.MaterialsRequest.cs"));
        Assert.Contains("XlsxExport.SaveCreatedWorkbook", dialog);
    }

    [Fact]
    public void ScopedWorkbookDoesNotWaitForViewerOrDeleteTemporaryFileOnDispatcher()
    {
        var dialog = Source("ProcurementRequestDialog.cs");
        var save = dialog[dialog.IndexOf("private async Task SaveOwnedWorkbookAsync(", StringComparison.Ordinal)..
            dialog.IndexOf("private void CompleteSave(", StringComparison.Ordinal)];
        var destination = save.IndexOf("ContractDocumentSave.Destination", StringComparison.Ordinal);
        var stage = save.IndexOf("staged = await Task.Run(() => ExportFilePublication.Stage", StringComparison.Ordinal);
        var publish = save.IndexOf("staged.Publish();", StringComparison.Ordinal);
        var complete = save.IndexOf("CompleteSave(marked, prepared);", publish, StringComparison.Ordinal);
        var dispatchViewer = save.IndexOf("_ = Task.Run(() =>", complete, StringComparison.Ordinal);
        var open = save.IndexOf("Process.Start(", dispatchViewer, StringComparison.Ordinal);
        var cleanup = save.IndexOf("await Task.Run(staged.Dispose);", open, StringComparison.Ordinal);
        Assert.True(destination >= 0 && stage > destination && publish > stage &&
            complete > publish && dispatchViewer > complete && open > dispatchViewer && cleanup > open);
        Assert.Contains("if (path is null || !IsCurrent()) return;", save[destination..stage]);
        Assert.Contains("using var workbook = render();", save[stage..publish]);
        Assert.Contains("staged = null;", save[complete..dispatchViewer]);
        Assert.Contains("catch", save[open..cleanup]);
        Assert.DoesNotContain("staged.Dispose()", save);
    }
}
