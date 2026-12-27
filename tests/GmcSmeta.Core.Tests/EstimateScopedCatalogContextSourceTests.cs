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
        Assert.Contains("menuVisit == _scopedEstimateVisit", route);
        Assert.Contains("CanOpenScopedCatalogFromEstimate()", route);
        Assert.Contains("AddFromCatalog_Click", route);
        Assert.Contains("var catalogBlockBrowse = catalogNonce is not null && allReal && selection.Length > 1;", route);
        Assert.Contains("if(catalogBlockBrowse) await OpenScopedCatalogFromEstimateAsync(browseOnly:true);", route);
        Assert.Contains("(ordinaryAnchor || catalogBlockBrowse || catalogNonce is not null && emptyDocument) && CatalogReady()", route);
        Assert.Contains("needsAnchor: !emptyDocument && !catalogBlockBrowse", route);
        Assert.Contains("writeGuard: CatalogReady", route);
        var insert = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedCatalogInsert.cs"));
        Assert.Contains("SqlRootPositionInsertCommand.Original? section=null;", insert);
        Assert.Contains("if (!browseOnly && placement is not null && anchor is { IsVirtual:false, IsAreaSummary:false }", insert);
        Assert.Contains("if (!browseOnly && section is null && firstSection is not null && IsEmptyScopedDocument(estimate, firstSection))", insert);
        var browse = insert.IndexOf("if(section is null || !SameInsertOwner())", StringComparison.Ordinal);
        var picker = insert.IndexOf("var picker=new CatalogPickerWindow", StringComparison.Ordinal);
        Assert.True(browse >= 0 && picker > browse);
        Assert.Contains("new CatalogWindow(connection,nonce,Current,displayed", insert[browse..picker]);
        Assert.Contains("readOnlyHint:", insert[browse..picker]);
        Assert.Contains("return;", insert[browse..picker]);
        Assert.Contains("EstimateGrid.SelectedItems.Count==1 && CommandSelectionCurrent([anchor]);", insert);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission", insert);
    }
}
