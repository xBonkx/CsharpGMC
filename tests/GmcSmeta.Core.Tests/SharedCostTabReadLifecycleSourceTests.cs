namespace GmcSmeta.Core.Tests;

public sealed class SharedCostTabReadLifecycleSourceTests
{
    private static string Read(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Theory]
    [InlineData("EstimateView.Materials.cs", "materials", "LoadMaterialsAsync")]
    [InlineData("EstimateView.CostSummary.cs", "summary", "LoadCostSummaryAsync")]
    [InlineData("EstimateView.CostTotals.cs", "totals", "LoadCostTotalsAsync")]
    public void ReadUsesSharedSlotAndFrozenDocumentIdentity(string file, string tab, string method)
    {
        var source = Read(file);
        Assert.Contains("GridSearchRequestSlot _" + tab + "LoadRequest", source);
        Assert.Contains("_" + tab + "LoadRequest.Cancel();", source);
        Assert.DoesNotContain("_" + tab + "LoadCancellation", source);
        var start = source.IndexOf("private async Task " + method, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("\n    private ", start + 20, StringComparison.Ordinal);
        Assert.True(end > start);
        var load = source[start..end];
        var worker = load.IndexOf("await Task.Run(async () =>", StringComparison.Ordinal);
        Assert.True(worker >= 0);
        var workerEnd = load.IndexOf("}, token);", worker, StringComparison.Ordinal);
        Assert.True(workerEnd > worker);
        // The owned branch publishes separately before the legacy worker.
        // Match the corresponding legacy publication, not that earlier guard.
        var publication = load.IndexOf("!CostReadCurrent(request, version, _" + tab + "LoadVersion, contract, connection)",
            workerEnd, StringComparison.Ordinal);
        Assert.True(worker >= 0 && workerEnd > worker && publication > workerEnd);
        Assert.Contains("var contract = _contractId;", load[..worker]);
        Assert.Contains("var connection = _sqlConnectionString;", load[..worker]);
        Assert.Contains("using var request = _" + tab + "LoadRequest.Begin();", load[..worker]);
        Assert.Contains("SqlServerDatabase.OpenAsync(connection, token)", load[worker..workerEnd]);
        Assert.DoesNotContain("_contractId", load[worker..workerEnd]);
        Assert.DoesNotContain("_sqlConnectionString", load[worker..workerEnd]);
        Assert.Contains("!ConfirmCostTabRevision(expected,", load[publication..]);
        Assert.Contains("if (request.IsCurrent)", load[publication..]);
        Assert.Contains("request.Dispose();", load[publication..]);
    }

    [Fact]
    public void SharedOwnershipChecksKeepMutationReadbackSeparate()
    {
        var shared = Read("EstimateView.CostTabQueue.cs");
        Assert.Contains("request.IsCurrent && version == currentVersion && contract == _contractId", shared);
        Assert.Contains("connection == _sqlConnectionString;", shared);
        Assert.Contains("if (_materialsBusy || !_materialsLoading) return;", Read("EstimateView.Materials.cs"));
        Assert.Contains("if (active != \"summary\" && !_summaryBusy) CancelSummaryRead();", Read("EstimateView.xaml.cs"));
        Assert.Contains("if (_totalsLoading) SupersedeTotalsRead();", Read("EstimateView.CostTotals.cs"));
    }
}
