namespace GmcSmeta.Core.Tests;

public sealed class EstimateScopedCatalogContextSourceTests
{
    [Fact]
    public void RightClickCatalogUsesTheSameScopedPickerAndRechecksTheCapturedScope()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "GmcSmeta.slnx"))) dir=dir.Parent;
        Assert.NotNull(dir);
        var app = Path.Combine(dir.FullName, "src", "GmcSmeta.App");
        var source = File.ReadAllText(Path.Combine(app, "EstimateView.TemporaryView.cs"));
        var begin = source.IndexOf("var catalogNonce", StringComparison.Ordinal);
        Assert.True(begin >= 0, "The row context menu still gates catalog on the legacy checker.");
        var route = source[begin..source.IndexOf("Add(\"Добавить систему\"", begin, StringComparison.Ordinal)];
        Assert.Contains("catalogNonce == _scopedReadNonce", route);
        Assert.Contains("catalogVisit == _scopedEstimateVisit", route);
        Assert.Contains("CanOpenScopedCatalogFromEstimate()", route);
        Assert.Contains("AddFromCatalog_Click", route);
        Assert.Contains("ordinaryAnchor && CatalogReady()", route);
        Assert.Contains("writeGuard: CatalogReady", route);
    }
}
