namespace GmcSmeta.Core.Tests;

public sealed class SharedGridProjectionLifecycleSourceTests
{
    private static string Read(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void MaterialsViewAndSearchOwnSeparateSharedRequests()
    {
        var code = Read("EstimateView.Materials.Projection.cs");
        Assert.Contains("GridSearchRequestSlot _materialsViewProjection", code);
        Assert.Contains("GridSearchRequestSlot _materialsSearchProjection", code);
        Assert.Contains("_materialsViewProjection.Cancel();", code);
        Assert.Contains("using var request = _materialsViewProjection.Begin();", code);
        Assert.Contains("using var request = _materialsSearchProjection.Begin();", code);
        Assert.Contains("if (request.IsCurrent)", code);
        Assert.Contains("request.Dispose();", code);
        Assert.DoesNotContain("ReferenceEquals(_materialsViewProjection, cancellation)", code);
        foreach (var file in new[] { "EstimateView.Materials.cs", "EstimateView.MaterialsHierarchy.cs",
            "EstimateView.Undo.cs", "EstimateView.PendingCostResume.cs", "EstimateView.xaml.cs" })
        {
            var owner = Read(file);
            Assert.Contains("_materialsViewProjection.IsPending", owner);
            Assert.DoesNotContain("_materialsViewProjection is null", owner);
            Assert.DoesNotContain("_materialsViewProjection is not null", owner);
        }
    }

    [Theory]
    [InlineData("EstimateView.Materials.Projection.cs", "_materialsLoadVersion", "_materialsRevision")]
    [InlineData("EstimateView.CostSummary.Projection.cs", "_summaryLoadVersion", "_summaryRevision")]
    public void CostSearchChecksContextBeforePublicationAndError(string file, string version, string revision)
    {
        var source = Read(file);
        var guard = "CostReadCurrent(request, version, " + version + ", contract, connection)";
        Assert.Contains("var contract = _contractId;", source);
        Assert.Contains("var connection = _sqlConnectionString;", source);
        Assert.Contains("if (!" + guard, source);
        Assert.Contains("if (" + guard, source);
        Assert.Contains("revision != " + revision, source);
        Assert.Contains("revision == " + revision, source);
    }

    [Fact]
    public void EstimateSearchRejectsChangedDocumentAndObsoleteErrors()
    {
        var source = Read("EstimateView.SearchIndex.cs");
        Assert.Contains("contract != _contractId || connection != _sqlConnectionString", source);
        Assert.Contains("connection == _sqlConnectionString && revision == _publishedEstimateRevision", source);
        Assert.Contains("ReferenceEquals(display, _deletePreview ?? _movePreview ?? _estimate)", source);
        Assert.Contains("string.Equals(query, EstimateSearch.Text, StringComparison.Ordinal)", source);
    }
}
