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
        var capture=code.IndexOf("var publishedBaseline = nonce is null ? CapturePublishedCostBaseline(expected, false) : null;",expected,StringComparison.Ordinal);
        var loading=code.IndexOf("_totalsLoading = true;",capture,StringComparison.Ordinal);
        var worker=code.IndexOf("var result = await Task.Run(",loading,StringComparison.Ordinal);
        var observed=code.IndexOf("var observed = await SqlServerDatabase.RevisionAsync(conn, token)",worker,StringComparison.Ordinal);
        var expectedGuard=code.IndexOf("if (observed != expected ||",observed,StringComparison.Ordinal);
        var financial=code.IndexOf("CostFinancialSnapshot.ReadTotalsWithBaselineAsync(conn,",expectedGuard,StringComparison.Ordinal);
        var publication=code.IndexOf("!CostReadCurrent(request, version, _totalsLoadVersion, contract, connection)",financial,StringComparison.Ordinal);
        Assert.True(expected>=0 && capture>expected && loading>capture && worker>loading && observed>worker &&
            expectedGuard>observed && financial>expectedGuard && publication>financial);
        Assert.Contains("cachedSummary, cachedRevision, observed, publishedBaseline, token",code[financial..publication]);
        Assert.Equal(1,code[worker..publication].Split("SqlServerDatabase.RevisionAsync(conn, token)").Length-1);
        var shared=Source("../GmcSmeta.Core/Db/CostFinancialSnapshot.cs");
        var start=shared.IndexOf("ReadTotalsWithBaselineAsync(",StringComparison.Ordinal);
        var end=shared.IndexOf("private static (CostSummaryData Summary, CostTotalsData Totals) ReadProjection(",start,StringComparison.Ordinal);
        var method=shared[start..end];
        var projection=method.IndexOf("var projection = ReadProjection(",StringComparison.Ordinal);
        var baseline=method.IndexOf("SqlServerDatabase.ReadCellWriteBaseline(conn, null, contractId, token)",StringComparison.Ordinal);
        var fence=method.IndexOf("SqlServerDatabase.RevisionAsync(conn, token)",StringComparison.Ordinal);
        var confirm=method.IndexOf("Confirm(projection, observedRevision, after, token)",StringComparison.Ordinal);
        Assert.True(projection>=0 && baseline>projection && fence>baseline && confirm>fence);
        Assert.Equal(1,method.Split("SqlServerDatabase.RevisionAsync(conn, token)").Length-1);
        Assert.Contains("publishedBaseline.ContractId == contractId",method);
        Assert.Contains("publishedBaseline.Snapshot.IsSqlReadback",method);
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
