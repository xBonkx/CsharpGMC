namespace GmcSmeta.Core.Tests;

public sealed class CostSummaryReadCancellationSourceTests
{
    [Fact]
    public void DetachedOrSupersededSummaryCannotPublishAndCancellationDoesNotTouchWrites()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "CostSummaryPane.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "CostSummaryPane.xaml.cs"));
        Assert.Equal(2, code.Split("_costReadCancellation?.Cancel();", StringSplitOptions.None).Length - 1);
        Assert.Contains("ReadCostSnapshot(_connectionString, _contractId, materialOptions,", code);
        var read = code.IndexOf("private static CostLoadSnapshot ReadCostSnapshot", StringComparison.Ordinal);
        var load = code.IndexOf("private async Task ReloadAsync(bool allowReuse = false, CostDeltaRequest? delta = null)", StringComparison.Ordinal);
        Assert.True(read >= 0 && load > read);
        Assert.True(code[read..load].Split("token.ThrowIfCancellationRequested();", StringSplitOptions.None).Length >= 7);
        Assert.Contains("ReferenceEquals(same.Summary, summary)", code[read..load]);
        Assert.Contains("CostSummaryAmounts.CalculateForTotals(summary, token, out _)", code[read..load]);
        Assert.Contains("var amounts = data.Amounts;", code[load..]);
        Assert.DoesNotContain("summary.TotalCost", code[load..]);
        Assert.DoesNotContain("summary.TotalSell", code[load..]);
        Assert.Contains("if (token.IsCancellationRequested || !_attached || generation != _loadGeneration) return;", code);
        Assert.Contains("if (ReferenceEquals(_costReadCancellation, cancellation)) _costReadCancellation = null;", code);
        var end = code.IndexOf("private static List<CostSummaryPreviewRow> BuildSummaryPreview", load, StringComparison.Ordinal);
        Assert.True(end > load);
        var method = code[load..end];
        Assert.Contains("CostTabs.IsEnabled = false;\n        if (!_attached || generation != _loadGeneration) return;", method);
        Assert.Contains("if (token.IsCancellationRequested || !_attached || generation != _loadGeneration) return false;", method);
        Assert.Contains("if (CostTabs.SelectedIndex != activeTab)", method);
        Assert.Contains("ReplaceCostRows(MaterialsGrid, data.Materials);\n                        if (!CanPublish()) return;", method);
        Assert.Contains("ReferenceEquals(MaterialsGrid.ItemsSource, data.Materials)", method);
        var bind = method.IndexOf("switch (activeTab)", StringComparison.Ordinal);
        var status = method.IndexOf("SetStatus(\"СМР документа:", StringComparison.Ordinal);
        var publish = method.IndexOf("_cachedCostSnapshot = data;", StringComparison.Ordinal);
        var enable = method.IndexOf("CostTabs.IsEnabled = true;", StringComparison.Ordinal);
        Assert.True(bind >= 0 && status > bind && publish > status && enable > publish);
        Assert.Contains("if (!CanPublish()) return;", method[bind..status]);
        Assert.Contains("if (!CanPublish()) return;", method[status..publish]);
        Assert.Contains("if (!CanPublish())", method[enable..]);
        Assert.Contains("if ((selectedChanged || editorBlocked) && _attached && generation == _loadGeneration)", method[enable..]);
        Assert.Contains("if (selectedChanged && _attached && generation == _loadGeneration) _ = ReloadAsync();", method);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var smr = File.ReadAllText(Path.Combine(app, "CostSummaryPane.Smr.cs"));
        Assert.Contains("generation == _loadGeneration && CostTabs.SelectedIndex == 1", smr);
        Assert.Contains("ReplaceCostRows(SmrWorkGrid, work);\n        if (!IsCurrent() || !ReferenceEquals(SmrWorkGrid.ItemsSource, work)) return;", smr);
        Assert.Contains("ReferenceEquals(SmrExpenseGrid.ItemsSource, articles)", smr);
        Assert.Contains("if (!OwnsRows()) return;\n        SmrModeCaption.Text", smr);
        Assert.Contains("if (!OwnsRows()) return;\n            if ((string?)item.Tag == mode)", smr);
        var total = File.ReadAllText(Path.Combine(app, "CostSummaryWindow.Totals.cs"));
        Assert.Contains("generation == _loadGeneration && CostTabs.SelectedIndex == 3", total);
        Assert.Contains("bool OwnsRows() => IsCurrent() && ReferenceEquals(TotalsGrid.ItemsSource, items)", total);
        Assert.Contains("if (!OwnsRows()) return;\n        TotMarginValue.Text", total);
        Assert.Contains("if (OwnsRows()) _totalsData = d;", total);
        Assert.True(total.IndexOf("ReplaceCostRows(TotalsGrid, items);", StringComparison.Ordinal) <
            total.IndexOf("_totalsData = d;", StringComparison.Ordinal));
        Assert.Contains("owner.ReloadAsync(); // includes failed/unknown COMMIT; never replay the write", code);
        foreach (var owner in new[] { "EstimateView.CostTotals.cs", "CostSummaryWindow.Totals.cs" })
        {
            var totals = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", owner));
            Assert.Contains("var (costSum, sellSum) = d.ArticleSubtotals();", totals);
        }
    }

    [Fact]
    public void StandaloneCostRefreshAndFiltersPreserveLiveEditorsAndMandatoryReadback()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "CostSummaryPane.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var code = File.ReadAllText(Path.Combine(app, "CostSummaryPane.xaml.cs"));
        var start = code.IndexOf("private async Task ReloadAsync", StringComparison.Ordinal);
        var end = code.IndexOf("private static List<CostSummaryPreviewRow> BuildSummaryPreview", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var reload = code[start..end];
        var yield = reload.IndexOf("await System.Windows.Threading.Dispatcher.Yield", StringComparison.Ordinal);
        var idle = reload.IndexOf("HasCostGridEdit() && !TryFinishCostIdleRows(RequestCurrent)", StringComparison.Ordinal);
        var invalidate = reload.IndexOf("_revision = \"\";", StringComparison.Ordinal);
        var disable = reload.IndexOf("CostTabs.IsEnabled = false;", StringComparison.Ordinal);
        Assert.True(yield >= 0 && idle > yield && invalidate > idle && disable > invalidate);
        Assert.Contains("if (!RequestCurrent()) return;", reload[yield..idle]);
        Assert.Contains("if (requiredReadback)", reload[idle..invalidate]);
        Assert.Contains("_needsReloadAfterAttach = true;", reload[idle..invalidate]);
        Assert.Contains("startAttachment == _attachmentGeneration && startTab == CostTabs.SelectedIndex", reload);
        Assert.Contains("startOperation == _operationActive", reload);
        Assert.Contains("!_operationActive && !_needsReloadAfterAttach && _revision.Length > 0", code);
        Assert.Contains("owner._needsReloadAfterAttach = true;\n                _ = owner.ReloadAsync();", code);
        var helperStart = code.IndexOf("private bool TryFinishCostIdleRows", StringComparison.Ordinal);
        var helperEnd = code.IndexOf("public void RefreshFromSqlServer()", helperStart, StringComparison.Ordinal);
        var helper = code[helperStart..helperEnd];
        Assert.Contains("grids.Any(g => GridEditInteraction.EditingCellContent(g) is not null) ||\n                !GridEditInteraction.FinishIdleRowEdit(grid)", helper);
        Assert.Contains("return current() && !grids.Any(GridEditInteraction.HasLayoutBlockingEdit);", helper);
        Assert.DoesNotContain("TryCommitEditor", helper);
        Assert.Contains("if (HasCostGridEdit())\n            {\n                editorBlocked = true;\n                return false;", reload);
        Assert.Contains("if (_publishedCostTab >= 0 && HasCostGridEdit())", code);
        var filter = code[code.IndexOf("private void ApplyFilter()", StringComparison.Ordinal)..code.IndexOf("private void Filter_Changed", StringComparison.Ordinal)];
        Assert.True(filter.IndexOf("if (_attached && HasCostGridEdit())", StringComparison.Ordinal) <
            filter.IndexOf("ReplaceCostRows(SummaryGrid, visible)", StringComparison.Ordinal));
        Assert.Contains("DeferSummaryFilter();", filter);
        Assert.Contains("GridSearchDebounce.Create(ApplyFilter,", filter);
        var materials = File.ReadAllText(Path.Combine(app, "CostSummaryPane.Materials.cs"));
        var materialFilter = materials[materials.IndexOf("private void ReloadMaterialView()", StringComparison.Ordinal)..materials.IndexOf("private sealed record MaterialOptions", StringComparison.Ordinal)];
        Assert.True(materialFilter.IndexOf("if (HasCostGridEdit())", StringComparison.Ordinal) <
            materialFilter.IndexOf("ReplaceCostRows(MaterialsGrid, result);", StringComparison.Ordinal));
        Assert.Contains("MaterialProjectionDebounce().Restart();", materialFilter);
        Assert.Contains("!ReferenceEquals(MaterialsGrid.ItemsSource, result) || HasCostGridEdit()", materialFilter);
        var view = File.ReadAllText(Path.Combine(app, "CostSummaryPane.ViewState.cs"));
        Assert.Contains("if (generation != _loadGeneration || GridEditInteraction.HasLayoutBlockingEdit(grid)) return;\n        grid.ItemsSource = source;", view);
    }

    [Theory]
    [InlineData("CostSummaryPane.xaml.cs", "SqlServerCostSummary.ReadChangedCostRow(conn, contractId")]
    [InlineData("CostSummaryPane.xaml.cs", "delta.Revision == before")]
    [InlineData("CostSummaryPane.xaml.cs", "await ReloadAsync(delta: delta)")]
    [InlineData("CostSummaryPane.Materials.cs", "GridSearchDebounce.Create(ReloadMaterialView,")]
    [InlineData("EstimateView.CostSummary.cs", "if (_summarySearchDirty) SummaryRebuild();")]
    [InlineData("EstimateView.Materials.cs", "if (_materialsSearchDirty) MaterialsApplyViewFilter();")]
    [InlineData("EstimateView.Materials.cs", "if (!GridSelectionScope.RestoreResolvedCells(grid, selected, IsCurrent, currentCell)) return;")]
    [InlineData("CostSummaryPane.xaml.cs", "activeTab == 1 && expenses is null")]
    [InlineData("CostSummaryPane.xaml.cs", "activeTab == 3 && totals is null")]
    [InlineData("CostSummaryPane.xaml.cs", "activeTab == 0 && materials is null")]
    [InlineData("CostSummaryPane.xaml.cs", "cached.Culture == CultureInfo.CurrentCulture.Name")]
    [InlineData("CostSummaryPane.xaml.cs", "_publishedCostTab == CostTabs.SelectedIndex")]
    [InlineData("CostSummaryPane.xaml.cs", "CostTabs.SelectedIndex != activeTab")]
    [InlineData("CostSummaryPane.xaml.cs", "CostEditGrids().Any(GridEditInteraction.HasLayoutBlockingEdit)")]
    [InlineData("CostSummaryPane.Materials.cs", "() => _operationActive || _loadingCosts || HasCostGridEdit()")]
    [InlineData("GridViewportOffsets.cs", "GridEditInteraction.HasLayoutBlockingEdit(grid)")]
    [InlineData("ProcurementPane.Loading.cs", "GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)")]
    [InlineData("ProcurementPane.Filtering.cs", "GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)")]
    [InlineData("ShipmentsPane.xaml.cs", "HasShipmentGridEdit()")]
    [InlineData("ActsEditorView.xaml.cs", "GridEditInteraction.HasLayoutBlockingEdit(ActGrid)")]
    [InlineData("StagesDialog.xaml.cs", "GridEditInteraction.HasPendingEdit(StagesGrid)")]
    [InlineData("CostSummaryPane.xaml.cs", "SqlServerDatabase.OpenAsync(connectionString, token)")]
    [InlineData("CostSummaryPane.xaml.cs", "SqlServerCostTotals.SummaryAndTotals(conn, contractId, token)")]
    [InlineData("CostSummaryPane.xaml.cs", "SqlServerSmrExpenses.List(conn, contractId, token)")]
    [InlineData("CostSummaryPane.xaml.cs", "cmd.ExecuteScalarAsync(token)")]
    [InlineData("CostSummaryPane.xaml.cs", "BuildMaterialRows(summary, rows, materialOptions, token)")]
    [InlineData("CostSummaryPane.xaml.cs", "data.MaterialOptions == CaptureMaterialOptions()")]
    [InlineData("CostSummaryPane.ViewState.cs", "GridRestoreIdentity.FindUnique(grid.Items.Cast<object>(), wanted,")]
    [InlineData("CostSummaryPane.ViewState.cs", "GridViewportOffsets.RealizedRows(viewport)")]
    [InlineData("GridViewportOffsets.cs", "CaptureReferenceAnchors(grid, currentKey is null ? null : current.Item")]
    [InlineData("GridViewportOffsets.cs", "else if (child is not DataGrid)")]
    [InlineData("CostSummaryPane.ViewState.cs", "GridEditInteraction.HasLayoutBlockingEdit(grid)")]
    [InlineData("CostSummaryPane.ViewState.cs", "group.MemberIds.OrderBy(id => id)")]
    [InlineData("CostSummaryPane.ViewState.cs", "generation != _loadGeneration")]
    [InlineData("CostSummaryPane.ViewState.cs", "ReferenceEquals(grid.ItemsSource, source)")]
    [InlineData("CostSummaryPane.ViewState.cs", "target.ScrollToVerticalOffset(vertical)")]
    [InlineData("CostSummaryPane.Materials.cs", "ReplaceCostRows(MaterialsGrid, result)")]
    [InlineData("CostSummaryPane.Materials.cs", "_materialGroups.Get(_summaryData, options.Mode, options.Sort)")]
    [InlineData("CostSummaryPane.Materials.cs", "ReferenceEquals(MaterialsGrid.ItemsSource, _lastMaterialSource)")]
    [InlineData("CostSummaryPane.xaml.cs", "ResetMaterialProjection();")]
    [InlineData("CostSummaryPane.xaml.cs", "StartupTrace.Measure(\"cost_smr_bind\")")]
    [InlineData("CostSummaryPane.xaml.cs", "StartupTrace.Measure(\"cost_totals_bind\")")]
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
    [InlineData("EstimateView.Materials.Projection.cs", "await Task.Run(() => index.Filter")]
    [InlineData("EstimateView.Materials.Projection.cs", "!CostReadCurrent(request, version, _materialsLoadVersion, contract, connection)")]
    [InlineData("EstimateView.Materials.Projection.cs", "!ReferenceEquals(index, _materialsVisibleRows)")]
    public void EmbeddedInteractiveSearchUsesWorkerAndChecksPublication(string file, string expected)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        Assert.Contains(expected, File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file)));
    }
}
