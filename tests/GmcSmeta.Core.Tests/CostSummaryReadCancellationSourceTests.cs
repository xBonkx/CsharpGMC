namespace GmcSmeta.Core.Tests;

public sealed class CostSummaryReadCancellationSourceTests
{
    [Fact]
    public void DetachedOrSupersededSummaryCannotPublishAndCancellationDoesNotTouchWrites()
    {
        // The standalone CostSummaryPane no longer exists. Check the actual
        // embedded native/read-only owner and independent search request slots.
        var queue=AppResourceSource.ReadSource("EstimateView.CostTabQueue.cs");
        Assert.Contains("request.IsCurrent && version == currentVersion && contract == _contractId",queue);
        Assert.Contains("connection == _sqlConnectionString;",queue);
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("using var request = _summaryLoadRequest.Begin();",summary);
        Assert.Contains("!_detached && _scopedReadNonce == nonce",summary);
        Assert.Contains("ReferenceEquals(summaryBasis, _summaryFeedBasis)",summary);
        Assert.Contains("ReferenceEquals(observed, _summaryFeedObserved)",summary);
        Assert.Contains("ReferenceEquals(displayed, _scopedCursor)",summary);
        Assert.Contains("result?.IsCompletedContinuationOf(displayed) == true",summary);
        Assert.Contains("Volatile.Read(ref _pendingWrites) == 0 && !HasGridEdit(SummaryGrid)",summary);
        Assert.Contains("previewCancel?.Cancel();",summary);
        Assert.Contains("!ReferenceEquals(scopedPrepared.Input.Data, scopedData.Data)",summary);
        var totals=AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        Assert.Contains("if (financial is null || !ScopedContextCurrent() || !financial.Cursor.IsCompletedContinuationOf(displayed)) return;",totals);
        Assert.Contains("!ReferenceEquals(TotalsGrid?.ItemsSource, opening.Source)",totals);
        Assert.Contains("!ReferenceEquals(financial.Totals, opening.Data)",totals);
        Assert.Contains("!ReferenceEquals(financial.Cursor, opening.Cursor)",totals);
        Assert.Contains("var (costSum, sellSum) = d.ArticleSubtotals();",totals);
        Assert.Contains("Cancelled read is not a failed save.",totals);
        foreach(var (file,method,slot) in new[]
        {
            ("EstimateView.CostSummary.Projection.cs","CancelSummarySearchProjection","_summarySearchProjection"),
            ("EstimateView.Materials.Projection.cs","CancelMaterialsSearchProjection","_materialsSearchProjection")
        })
        {
            var code=AppResourceSource.ReadSource(file).ReplaceLineEndings("\n");
            var at=code.IndexOf("private void "+method+"()",StringComparison.Ordinal);
            Assert.True(at>=0);
            var end=code.IndexOf("\n    }",at,StringComparison.Ordinal);
            Assert.True(end>at);
            var readOnly=code[at..end];
            Assert.Contains(slot+".Cancel();",readOnly);
            Assert.DoesNotContain("SqlWriteExecutor",readOnly);
            Assert.DoesNotContain("_scopedWritePending",readOnly);
            Assert.DoesNotContain("_saveError",readOnly);
        }
    }

    [Fact]
    public void EmbeddedCostRefreshAndFiltersPreserveLiveEditorsAndMandatoryReadback()
    {
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.Projection.cs");
        Assert.Contains("HasGridEdit(grid) || GridEditInteraction.EditingCellContent(grid) is not null",summary);
        Assert.Contains("!ReferenceEquals(grid, SummaryGrid) || !ReferenceEquals(itemsSource, grid.ItemsSource)",summary);
        Assert.Contains("viewGeneration != _summaryViewRestoreGeneration",summary);
        Assert.Contains("!SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options)",summary);
        var materials=AppResourceSource.ReadSource("EstimateView.Materials.Projection.cs");
        Assert.Contains("var prepared = await Task.Run(() => work(token), token);",materials);
        Assert.Contains("!ReferenceEquals(index, DisplayedMaterialsIndex) || options != CaptureMaterialsFilter()",materials);
        Assert.Contains("!_materialsSearchDirty || HasGridEdit(MaterialsGrid)",materials);
        Assert.Contains("if (!index.TryRememberFilter(prepared, _materialsSearchDisclosure.SearchCollapsed))",materials);
        Assert.Contains("PublishMaterialsFilter(index,prepared.Rows);",materials);
        var view=AppResourceSource.ReadSource("EstimateView.Materials.cs");
        Assert.Contains("ReferenceEquals(grid.ItemsSource, source) && !HasGridEdit(grid)",view);
        Assert.Contains("saved.Restore(grid, CostViewportKey, IsCurrent)",view);
        Assert.Contains("if (!GridSelectionScope.RestoreResolvedCells(grid, selected, IsCurrent, currentCell)) return;",view);
        Assert.Contains("viewport?.RestoreReferenceAnchorDeferred(grid, anchor",view);
        // Authoritative writer state is intentionally not cancelled by this
        // read-only display invalidation; unknown write outcome is kept.
        var read=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("CancelSummarySearchProjection(); // only an obsolete display attempt, never the owned native read",read);
        var writes=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("A fence or unknown COMMIT is not a conflict.",writes);
    }

    [Theory]
    [InlineData("EstimateView.CostSummary.cs", "if (_summarySearchDirty) SummaryRebuild();")]
    [InlineData("EstimateView.Materials.cs", "if (_materialsSearchDirty) MaterialsApplyViewFilter();")]
    [InlineData("EstimateView.Materials.cs", "if (!GridSelectionScope.RestoreResolvedCells(grid, selected, IsCurrent, currentCell)) return;")]
    [InlineData("GridViewportOffsets.cs", "GridEditInteraction.HasLayoutBlockingEdit(grid)")]
    [InlineData("ProcurementPane.Loading.cs", "GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)")]
    [InlineData("ProcurementPane.Filtering.cs", "GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)")]
    [InlineData("ShipmentsPane.xaml.cs", "HasShipmentGridEdit()")]
    [InlineData("ActsEditorView.xaml.cs", "GridEditInteraction.HasLayoutBlockingEdit(ActGrid)")]
    [InlineData("GridViewportOffsets.cs", "CaptureReferenceAnchors(grid, currentKey is null ? null : current.Item")]
    [InlineData("GridViewportOffsets.cs", "else if (child is not DataGrid)")]
    [InlineData("EstimateView.InlineStages.cs", "!HasUnsettledCacheWrites && !HasActiveEstimateEdit()")]
    public void SummaryUsesCancellableProjectionAndIdentityRestore(string file, string expected)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        Assert.Contains(expected, File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file)));
    }

    [Theory]
    [InlineData("EstimateView.CostSummary.Projection.cs", "await Task.Run(() => PrepareSummaryProjection(data, options, token,")]
    [InlineData("EstimateView.CostSummary.Projection.cs", "var cache = CaptureSummaryPreparationCache();")]
    [InlineData("EstimateView.CostSummary.Projection.cs", "!SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options)")]
    [InlineData("EstimateView.Materials.Projection.cs", "MaterialsTileTotals.CountBySystem(data.Positions, token, retainedTotal: previousCounts?.Total)")]
    [InlineData("EstimateView.CostSummary.Projection.cs", "!CostReadCurrent(request, version, _summaryLoadVersion, contract, connection)")]
    [InlineData("EstimateView.CostSummary.Projection.cs", "!ReferenceEquals(data, _costSummaryData)")]
    [InlineData("EstimateView.Materials.Projection.cs", "await Task.Run(() => work(token), token)")]
    [InlineData("EstimateView.Materials.Projection.cs", "!CostReadCurrent(request, version, _materialsLoadVersion, contract, connection)")]
    [InlineData("EstimateView.Materials.Projection.cs", "!ReferenceEquals(index, DisplayedMaterialsIndex)")]
    public void EmbeddedInteractiveSearchUsesWorkerAndChecksPublication(string file, string expected)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        Assert.Contains(expected, File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file)));
    }
}
