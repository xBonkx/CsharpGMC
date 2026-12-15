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
        var method = code[load..code.IndexOf("internal static List<CostSummaryPreviewRow> BuildSummaryPreview", load, StringComparison.Ordinal)];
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
        Assert.Contains("if (selectedChanged && _attached && generation == _loadGeneration)", method[enable..]);
        Assert.Contains("if (selectedChanged && _attached) _ = ReloadAsync();", method);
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
    [InlineData("CostSummaryPane.xaml.cs", ".Any(GridEditInteraction.HasPendingEdit)")]
    [InlineData("CostSummaryPane.Materials.cs", "GridEditInteraction.HasPendingEdit(MaterialsGrid)")]
    [InlineData("GridViewportOffsets.cs", "GridEditInteraction.HasLayoutBlockingEdit(grid)")]
    [InlineData("ProcurementPane.Loading.cs", "GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)")]
    [InlineData("ProcurementPane.Filtering.cs", "GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)")]
    [InlineData("ShipmentsPane.xaml.cs", "GridEditInteraction.HasPendingEdit(LinesGrid)")]
    [InlineData("ActsEditorView.xaml.cs", "GridEditInteraction.HasPendingEdit(ActGrid)")]
    [InlineData("StagesDialog.xaml.cs", "GridEditInteraction.HasPendingEdit(StagesGrid)")]
    [InlineData("CostSummaryPane.xaml.cs", "SqlServerDatabase.OpenAsync(connectionString, token)")]
    [InlineData("CostSummaryPane.xaml.cs", "SqlServerCostTotals.SummaryAndTotals(conn, contractId, token)")]
    [InlineData("CostSummaryPane.xaml.cs", "SqlServerSmrExpenses.List(conn, contractId, token)")]
    [InlineData("CostSummaryPane.xaml.cs", "cmd.ExecuteScalarAsync(token)")]
    [InlineData("CostSummaryPane.xaml.cs", "BuildMaterialRows(summary, rows, materialOptions, token)")]
    [InlineData("CostSummaryPane.xaml.cs", "data.MaterialOptions == CaptureMaterialOptions()")]
    [InlineData("CostSummaryPane.ViewState.cs", "GridRestoreIdentity.FindUnique(grid.Items.Cast<object>(), wanted,")]
    [InlineData("CostSummaryPane.ViewState.cs", "GridViewportOffsets.RealizedRows(viewport)")]
    [InlineData("EstimateView.CostSummary.cs", "GridViewportOffsets.RealizedRows(viewport)")]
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
    [InlineData("EstimateView.Materials.Projection.cs", "MaterialsTileTotals.CountBySystem(data.Positions, token)")]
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
