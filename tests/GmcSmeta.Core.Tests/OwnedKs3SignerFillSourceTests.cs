namespace GmcSmeta.Core.Tests;

public sealed class OwnedKs3SignerFillSourceTests
{
    [Fact]
    public void Ks3CancelsOldExportAndDiscardsItsPackageBeforeAuthoritativeSameOwnerReload()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "KsGroupReportWindow.xaml.cs"));
        var route = code[code.IndexOf("private async Task ExportFileAsync", StringComparison.Ordinal)..];
        var edit = route.IndexOf("PrepareOwnedFillAsync", StringComparison.Ordinal);
        var retire = route.IndexOf("_package = null;", StringComparison.Ordinal);
        var reload = route.IndexOf("await ReadInitialReportAsync((printPackage, floor))", StringComparison.Ordinal);
        var file = route.IndexOf("ContractDocumentSave.Destination", StringComparison.Ordinal);
        Assert.True(edit >= 0 && retire > edit && reload > retire && file > reload);
        Assert.Contains("IsSavedGroup && IsEmbeddedInstalled", route);
        Assert.Contains("printPackage.Report.Acts is [{ Signed: false }]", route);
        Assert.Contains("if (editorFloor is { } floor && !_closed && ReferenceEquals(printPackage, _package))", route);
        Assert.Contains("InitialExport = null;", route);
        Assert.Contains("CanRefreshOwnedSingleActAfterSignerEdit", code);
    }
}
