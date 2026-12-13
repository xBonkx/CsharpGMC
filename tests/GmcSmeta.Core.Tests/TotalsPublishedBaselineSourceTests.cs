namespace GmcSmeta.Core.Tests;

public sealed class TotalsPublishedBaselineSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file))) root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }

    [Fact]
    public void CapturePrecedesLoadingAndWorkerAndRetainsFallbackAndRevisionFences()
    {
        var code=Source("EstimateView.CostTotals.cs");
        var expected=code.IndexOf("var expected = _serverRevision;",StringComparison.Ordinal);
        var capture=code.IndexOf("var publishedBaseline = CapturePublishedCostBaseline(expected, false);",expected,StringComparison.Ordinal);
        var loading=code.IndexOf("_totalsLoading = true;",capture,StringComparison.Ordinal);
        var worker=code.IndexOf("var result = await Task.Run(",loading,StringComparison.Ordinal);
        var observed=code.IndexOf("var observed = await SqlServerDatabase.RevisionAsync(conn, token)",worker,StringComparison.Ordinal);
        var expectedGuard=code.IndexOf("if (observed != expected ||",observed,StringComparison.Ordinal);
        var financial=code.IndexOf("CostFinancialSnapshot.ReadTotalsAsync(conn,",expectedGuard,StringComparison.Ordinal);
        var baseline=code.IndexOf("publishedBaseline ?? SqlServerDatabase.ReadCellWriteBaseline(conn, null, contract, token)",financial,StringComparison.Ordinal);
        var fence=code.IndexOf("if (baseline is null || snapshot.Revision != await SqlServerDatabase.RevisionAsync(conn, token)",baseline,StringComparison.Ordinal);
        Assert.True(fence>baseline,"The SQL revision fence after the baseline must be retained.");
        var publication=code.IndexOf("!CostReadCurrent(request, version, _totalsLoadVersion, contract, connection)",fence,StringComparison.Ordinal);
        Assert.True(expected>=0 && capture>expected && loading>capture && worker>loading && observed>worker &&
            expectedGuard>observed && financial>expectedGuard && baseline>financial && fence>baseline && publication>fence);
        Assert.Contains("_detached || !ConfirmCostTabRevision(expected, result.Revision)",code[publication..]);
        Assert.Contains("_totalsCellBaseline = result.Baseline;",code[publication..]);
        Assert.Contains("_totalsCellBaselineRevision = result.Revision;",code[publication..]);
    }

    [Fact]
    public void SharedCaptureStillRequiresPublishedSettledParentInsteadOfQueueReceipt()
    {
        var code=Source("EstimateView.CostTabQueue.cs");
        var start=code.IndexOf("private CellWriteBaseline? CapturePublishedCostBaseline",StringComparison.Ordinal);
        var end=code.IndexOf("private bool CostTabCanQueue",start,StringComparison.Ordinal);
        var capture=code[start..end];
        foreach(var guard in new[]{"!_detached", "!_serverConflict", "_serverRevision == expected",
            "!CacheReadOrWriteInProgress", "!HasUnsettledCacheWrites", "!HasNestedCacheActivity",
            "!HasActiveEstimateEdit()", "_publishedEstimateRevision", "_cellWriteBaselineRevision",
            "CostTabRevisionPolicy.CanReusePublishedBaseline"}) Assert.Contains(guard,capture);
    }
}
