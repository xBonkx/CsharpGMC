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
    public void EquivalentSummaryQuerySkipsOnlyAnIdlePublishedProjectionAndStillExpiresCommandOwner()
    {
        var source = Read("EstimateView.CostSummary.cs");
        var handler = source.Split("internal void SummarySearch_TextChanged(")[1].Split("internal void SummaryMissing_Changed")[0];
        var guard = handler.Split("CancelSummarySearchProjection();")[0];
        Assert.Contains("++_summaryTransportFilterVersion;", guard.Split("GridSearchQuery.EquivalentQueries")[0]);
        foreach (var check in new[] { "rendered.View == _summaryViewRestoreGeneration",
            "GridSearchQuery.EquivalentQueries(rendered.Query, SummarySearch.Text)", "SummarySnapshotReady",
            "ReferenceEquals(data, _summaryPublishedAmounts?.Data)", "!_scopedWritePending", "!_summaryCellWorkerActive",
            "!_summaryDocumentReadbackPending", "!_summaryProjection.IsPending", "!_summarySearchProjection.IsPending",
            "_summaryDeferredRows is null", "_summaryPendingView is null", "HasGridEdit(grid)", "EditingCellContent(grid) is null) return;" })
            Assert.Contains(check, guard);
        Assert.Contains("_summarySearchDirty = true;", handler.Split("CancelSummarySearchProjection();")[1]);
        var publish = source.Split("private void PublishSummaryProjection(")[1].Split("private static string? SummarySelectionKey(")[0];
        Assert.Contains("_summaryRenderedSearch = null;", publish.Split("SummaryReplaceRows(")[0]);
        Assert.Contains("_summaryRenderedSearch = (input.Search, _summaryViewRestoreGeneration);",
            publish.Split("SummaryUpdateTransferButton();")[1].Split("ReferenceEquals(result.AmountSnapshot, _summaryPublishedAmounts)")[1]);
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
    public void SummaryTransferReadinessIsReevaluatedAfterCurrentSearchRequestReleases()
    {
        var worker = Read("EstimateView.CostSummary.Projection.cs").ReplaceLineEndings("\n")
            .Split("private async void RequestSummarySearchProjection(bool explicitView)")[1]
            .Split("internal static SummaryProjection BuildSummaryProjection")[0];
        var cleanup = worker.Split("finally")[1];
        Assert.Contains("if (request.IsCurrent)\n            {\n                request.Dispose();\n                if (!_detached)", cleanup);
        Assert.Contains("SummaryUpdateTransferButton();", cleanup.Split("request.Dispose();")[1]);
        var summary = Read("EstimateView.CostSummary.cs");
        var ready = summary.Split("private bool ScopedSummaryInputReady(EstimateDocument estimate)")[1]
            .Split("private bool ScopedSummaryUnfiltered")[0];
        Assert.Contains("!_summarySearchProjection.IsPending", ready);
        var transfer = summary.Split("private bool ScopedSummaryTransferReady(EstimateDocument estimate)")[1]
            .Split("private async Task ApplyScopedSummaryTransferAsync()")[0];
        Assert.Contains("ScopedSummaryInputReady(estimate)", transfer);
        Assert.Contains("_summaryFeedKinds?.Contains(SqlSystemSmrTransferCommand.FixtureKind) == true", transfer);
        Assert.Contains("original.ContractId==_contractId",transfer);
        Assert.Contains("original.ProtocolEpoch==_scopedSummaryCursor?.ProtocolEpoch",transfer);
        Assert.Contains("_scopedSummaryTransfer is null && _scopedSummaryDeferredTransfer is {HasSources:true,Identity:{} identity}",transfer);
        Assert.Contains("identity.ContractId==_contractId && identity.ProtocolEpoch==_scopedSummaryCursor?.ProtocolEpoch",transfer);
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
        var deferred=materials[materials.IndexOf("private bool DeferredMaterialsViewReady(",StringComparison.Ordinal)..
            materials.IndexOf("private void TryResumeDeferredMaterialsView()",StringComparison.Ordinal)];
        Assert.Contains("DeferredMaterialsViewCurrent(choice) && CanPrepareCostViewInBackground(\"materials\"", deferred);
        Assert.Contains("_scopedCellBurst is null && !_scopedWritePending && _scopedConfirmedReadback is null && !_saveAwaitingReadback", deferred);
        Assert.Contains("_scopedUnresolved is null && _saveError is null", deferred);
        Assert.Contains("cursor.IsCompletedContinuationOf(owner) && ReferenceEquals(cursor,_materialsFeedBasis)", deferred);
        Assert.Contains("_materialsFeedObserved?.IsCompletedContinuationOf(cursor)==true", deferred);
        Assert.Contains("CanPrepareCostViewInBackground(\"materials\"", Read("EstimateView.Materials.cs"));
        Assert.Contains("CanPrepareCostViewInBackground(\"summary\"", Read("EstimateView.CostSummary.Projection.cs"));
        var undo = Read("EstimateView.Undo.cs");
        Assert.Contains("!_materialsViewProjection.IsPending && !_summarySearchProjection.IsPending", undo);
        Assert.Contains("_materialsViewProjection.IsPending || _summarySearchProjection.IsPending", undo);
    }
}
