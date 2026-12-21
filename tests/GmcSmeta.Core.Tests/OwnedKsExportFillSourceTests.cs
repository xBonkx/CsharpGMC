namespace GmcSmeta.Core.Tests;

public sealed class OwnedKsExportFillSourceTests
{
    [Fact]
    public void FillFromExportHasAnOwnedProofAndCancelsTheOldExport()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string Source(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));

        var export = Source("ActsEditorView.Export.cs");
        Assert.Contains("PrepareOwnedFillAsync", export);
        Assert.Contains("openOwnedFill: openOwnedFill", export);
        Assert.True(export.IndexOf("PrepareOwnedFillAsync", StringComparison.Ordinal) <
            export.IndexOf("ExportFilePublication.Stage", StringComparison.Ordinal));
        var dialog = Source("KsExportRequisitesDialog.cs");
        Assert.Contains("else if (allowFill", dialog);
        Assert.Contains("return false; // Never publish the old snapshot", dialog);
        Assert.Contains("IsCompletedContinuationOf(currentFloor())", dialog);
        Assert.Contains("PrepareOwnedFillAsync", dialog);
        Assert.Contains("ReadOwnedEditableSnapshotAsync", dialog);
        Assert.Contains("PublishPreparedOwned", Source("KsRequisitesWindow.xaml.cs"));
    }
}
