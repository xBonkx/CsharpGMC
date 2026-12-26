namespace GmcSmeta.Core.Tests;

public sealed class ScopedSupplierWorkbookSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", file))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", file));
    }

    [Fact]
    public void ScopedWorkbookChecksExactProofAndLiveOwnerBeforeAtomicPublicationAndMarkHandoff()
    {
        var dialog = Source("GmcSmeta.App/ProcurementRequestDialog.cs");
        var stage = dialog.IndexOf("ExportFilePublication.Stage", StringComparison.Ordinal);
        var verify = dialog.IndexOf("VerifyOwnedSupplierWorkbookAsync", StringComparison.Ordinal);
        var floor = dialog.IndexOf("verified.IsCompletedContinuationOf(owned.ReadFloor())", StringComparison.Ordinal);
        var commit = dialog.IndexOf("staged.PublishIfProvenAsync(IsCurrent,", StringComparison.Ordinal);
        var result = dialog.IndexOf("onPublished: () => CompleteSave(marked, prepared)", StringComparison.Ordinal);
        Assert.True(stage >= 0 && commit > stage && verify > commit && floor > verify && result > floor);
        Assert.DoesNotContain("await ", dialog[floor..result]);
        var core = Source("GmcSmeta.Core/ExportFilePublication.cs");
        var proof = core.IndexOf("var proof = await prove(token);", StringComparison.Ordinal);
        var finalGuard = core.IndexOf("if (token.IsCancellationRequested || !isCurrent() || !proofIsCurrent(proof)) return false;", StringComparison.Ordinal);
        var publish = core.IndexOf("Publish(overwrite);", StringComparison.Ordinal);
        var handoff = core.IndexOf("onPublished?.Invoke();", StringComparison.Ordinal);
        Assert.True(proof >= 0 && finalGuard > proof && publish > finalGuard && handoff > publish);
        Assert.DoesNotContain("await ", core[finalGuard..handoff]);
        Assert.Contains("ScopedPublication = new(", Source("GmcSmeta.App/ProcurementPane.Requests.cs"));
        Assert.Contains("ScopedPublication = new(", Source("GmcSmeta.App/EstimateView.MaterialsRequest.cs"));
        Assert.Contains("XlsxExport.SaveCreatedWorkbook", dialog);
    }

    [Fact]
    public void ScopedWorkbookDoesNotWaitForViewerOrDeleteTemporaryFileOnDispatcher()
    {
        var dialog = Source("GmcSmeta.App/ProcurementRequestDialog.cs");
        var save = dialog[dialog.IndexOf("private async Task SaveOwnedWorkbookAsync(", StringComparison.Ordinal)..
            dialog.IndexOf("private void CompleteSave(", StringComparison.Ordinal)];
        var destination = save.IndexOf("ContractDocumentSave.Destination", StringComparison.Ordinal);
        var stage = save.IndexOf("await using var staged = await Task.Run(() => ExportFilePublication.Stage", StringComparison.Ordinal);
        var publish = save.IndexOf("staged.PublishIfProvenAsync(IsCurrent,", StringComparison.Ordinal);
        var complete = save.IndexOf("onPublished: () => CompleteSave(marked, prepared)", publish, StringComparison.Ordinal);
        var dispatchViewer = save.IndexOf("_ = Task.Run(() =>", complete, StringComparison.Ordinal);
        var open = save.IndexOf("Process.Start(", dispatchViewer, StringComparison.Ordinal);
        var cleanup = Source("GmcSmeta.Core/ExportFilePublication.cs");
        Assert.True(destination >= 0 && stage > destination && publish > stage &&
            complete > publish && dispatchViewer > complete && open > dispatchViewer);
        Assert.Contains("if (path is null || !IsCurrent()) return;", save[destination..stage]);
        Assert.Contains("using var workbook = render();", save[stage..publish]);
        Assert.Contains("public ValueTask DisposeAsync() => _temporary is null ? default : new(Task.Run(Dispose));", cleanup);
        Assert.Contains("catch", save[open..]);
        Assert.DoesNotContain("staged.Dispose()", save);
    }
}
