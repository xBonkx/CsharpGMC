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
}
