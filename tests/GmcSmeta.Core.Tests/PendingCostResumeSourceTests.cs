namespace GmcSmeta.Core.Tests;

public sealed class PendingCostResumeSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file)))root=root.Parent;
        Assert.NotNull(root);return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }
    [Fact]
    public void OwnCostResumeIsNarrowAndRetainsIdentityAndFailureGates()
    {
        var code=Source("EstimateView.PendingCostResume.cs");
        foreach(var gate in new[]{"EstimateWriteStateCurrent()", "Volatile.Read(ref _pendingWrites) == 1",
            "_cellSaveQueue.PendingCount == 0", "!_cellSaveQueue.Blocked", "!_serverConflict", "!_saveAwaitingReadback",
            "_saveError is null", "!HasCellRecovery", "!_refreshing", "_reloadCancellation is null", "!_reloadAfterAttach",
            "!HasActiveEstimateEdit()", "!HasActiveCostGridEdit()", "_costTabSavingMode == \"materials\"",
            "_summaryCellWorkerActive", "_materialsRevision == _serverRevision", "_summaryRevision == _serverRevision",
            "_sqlConnectionString != connection", "ReferenceEquals(_saveClosingHost, host)", "host.OwnsAcceptedCostWrite"})
            Assert.Contains(gate,code);
    }
    [Fact]
    public void SameMetadataFastPathPrecedesExistingBlockingValidationWithoutReplacingIt()
    {
        var flow=Source("MainWindow.xaml.cs");var cache=flow.IndexOf("if (_estimateCache.TryGetValue(contractId, out cached))",StringComparison.Ordinal);
        var resume=flow.IndexOf("TryResumePendingCostQueue(doc, cached)",cache,StringComparison.Ordinal);
        var disabled=flow.IndexOf("cached.IsEnabled = false;",resume,StringComparison.Ordinal);
        Assert.True(cache>=0 && resume>cache && disabled>resume);
        Assert.Contains("!showStages && !showActs && focusPosition is null",flow[cache..disabled]);
        var helper=Source("MainWindow.PendingCostResume.cs");
        Assert.Contains("cached.MatchesDocumentMetadata(doc)",helper);
        Assert.Contains("cached.TryPreparePendingCostResume(this, _sqlConnectionString!)",helper);
        Assert.Contains("cached.IsEnabled = true;",helper);
        Assert.DoesNotContain("CanReuseCacheRevision",helper);
        Assert.Contains("cached.CanReuseCacheRevision(revision)",flow[disabled..]);
    }
    [Fact]
    public void AttachKeepsOwnPendingPresentationAndSettledRaceUsesAuthoritativeReload()
    {
        var code=Source("EstimateView.xaml.cs");var start=code.IndexOf("Loaded += (_, _) =>",StringComparison.Ordinal);
        var resume=code.IndexOf("if (pendingCostResume && PendingCostQueueCanResume) return;",start,StringComparison.Ordinal);
        var race=code.IndexOf("if (pendingCostResume) _reloadAfterAttach = true;",resume,StringComparison.Ordinal);
        var preferences=code.IndexOf("_uiSettings.RefreshColumnPreferences();",race,StringComparison.Ordinal);
        Assert.True(start>=0 && resume>start && race>resume && preferences>race);
        Assert.Contains("_pendingCostResumeOnAttach = false;",code[start..resume]);
    }
    [Fact]
    public void SummaryDoesNotEraseQueueRevisionByStartingCompetingLoad()
    {
        var code=Source("EstimateView.CostSummary.cs");var load=code.IndexOf("private async Task LoadCostSummaryAsync",StringComparison.Ordinal);
        var guard=code.IndexOf("if (_summaryLoading || _summaryCellWorkerActive) return;",load,StringComparison.Ordinal);
        var clear=code.IndexOf("_summaryRevision = \"\";",guard,StringComparison.Ordinal);
        Assert.True(load>=0 && guard>load && clear>guard);
    }
}
