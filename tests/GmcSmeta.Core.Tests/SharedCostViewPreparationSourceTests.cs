namespace GmcSmeta.Core.Tests;

public sealed class SharedCostViewPreparationSourceTests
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
    public void ExplicitSummaryViewReusesSearchWorkerWithoutDebounceOrWriteReplay()
    {
        var summary = Read("EstimateView.CostSummary.cs");
        var start = summary.IndexOf("private void SummaryRefreshExplicitView(bool forceRebind = true)", StringComparison.Ordinal);
        var end = summary.IndexOf("// ------------------------------------------------------------------ collapse", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var view = summary[start..end];
        foreach (var guard in new[] { "data.Rows.Count >= BackgroundSearchRowThreshold", "!_summaryCellWorkerActive",
            "!_summaryProjection.IsPending", "_summaryRevision == _serverRevision",
            "CanPrepareCostViewInBackground(\"summary\"", "_summarySearchDirty = true;",
            "SummaryUpdateTransferButton();", "RequestSummarySearchProjection(explicitView: true)",
            "SummaryRebuild(forceRebind);" })
            Assert.Contains(guard, view);
        Assert.Contains("_scopedReadNonce is null ? data.Rows.Count >= BackgroundSearchRowThreshold", view);
        Assert.Contains("data.Rows.Count > EstimateRowViewIndex.OpeningViewportRowBudget(grid.ActualHeight, chrome: 38)", view);
        Assert.DoesNotContain("Task.Delay", view);
        Assert.DoesNotContain("Schedule(", view);
        var worker = Read("EstimateView.CostSummary.Projection.cs");
        Assert.Contains("RequestSummarySearchProjection(explicitView: false)", worker);
        Assert.Contains("using var request = _summarySearchProjection.Begin();", worker);
        Assert.Contains("await Task.Run(() => PrepareSummaryProjection", worker);
        Assert.Contains("explicitView && (serverRevision != _serverRevision || _summaryCellWorkerActive", worker);
        Assert.Contains("!SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options)", worker);
        Assert.Contains("PublishSummaryProjection(prepared.Input, prepared.Result, forceRebind: true);", worker);
        Assert.Contains("if (request.IsCurrent)", worker);
        Assert.Contains("request.Dispose();", worker);
        Assert.Contains("!_summarySearchDirty", summary);
    }

    [Fact]
    public void SharedAdmissionProtectsBothExplicitCostViewWorkers()
    {
        var shared = Read("EstimateView.CostTabQueue.cs");
        var start = shared.IndexOf("private bool CanPrepareCostViewInBackground", StringComparison.Ordinal);
        var end = shared.IndexOf("private bool CostTabCanQueue", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var guard = shared[start..end];
        foreach (var check in new[] { "!_detached", "_visibleEstimateMode == mode", "!loading", "!busy",
            "!_refreshing", "!_serverConflict", "_costTabSavingMode is null",
            "Volatile.Read(ref _pendingWrites) == 0", "!HasUnsettledCacheWrites", "!editing" })
            Assert.Contains(check, guard);
        var materials = Read("EstimateView.Materials.Projection.cs");
        Assert.Equal(3, materials.Split("CanPrepareCostViewInBackground(\"materials\"", StringSplitOptions.None).Length - 1);
        Assert.Contains("CanPrepareCostViewInBackground(\"summary\"", Read("EstimateView.CostSummary.Projection.cs"));
        var undo = Read("EstimateView.Undo.cs");
        Assert.Contains("!_materialsViewProjection.IsPending && !_summarySearchProjection.IsPending", undo);
        Assert.Contains("_materialsViewProjection.IsPending || _summarySearchProjection.IsPending", undo);
    }
}
