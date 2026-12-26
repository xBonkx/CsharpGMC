namespace GmcSmeta.Core.Tests;

public sealed class SharedGridSortMenuSourceTests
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
    [InlineData("EstimateView.TemporaryView.cs", "estimate")]
    [InlineData("EstimateView.Materials.cs", "materials")]
    [InlineData("EstimateView.CostSummary.cs", "summary")]
    public void SortMenusShareOwnerGuardAndKeepDomainAdapters(string file, string mode)
    {
        var source = Read(file);
        Assert.Contains("GridSortMenu.Show(button, sorts", source);
        Assert.Contains("_contractId == contract && _visibleEstimateMode == \"" + mode + "\"", source);
        var menu = Read("GridSortMenu.cs");
        Assert.Contains("if (CanInvoke(owner, isCurrent)) apply(key);", menu);
        Assert.Contains("owner.IsLoaded && owner.IsVisible && owner.IsEnabled && isCurrent()", menu);
        Assert.Contains("IsChecked = current == key", menu);
        Assert.Contains("Select(resetKey)", menu);
        Assert.Contains("if (frozenOrder)", menu);
    }

    [Theory]
    [InlineData("EstimateView.TemporaryView.cs", "estimate")]
    [InlineData("EstimateView.Materials.cs", "materials")]
    [InlineData("EstimateView.CostSummary.cs", "summary")]
    public void GroupingUsesSameChoicesAndGuardsAsSorting(string file, string mode)
    {
        var source = Read(file);
        Assert.Contains("GridSortMenu.ShowGrouping(button, modes", source);
        Assert.Contains("_contractId == contract && _visibleEstimateMode == \"" + mode + "\"", source);
        Assert.DoesNotContain("Как группировать", source);
        var menu = Read("GridSortMenu.cs");
        Assert.Contains("AddChoices(menu, choices, current, Select)", menu);
        Assert.Contains("AddChoices(menu, choices, current, key =>", menu);
        Assert.Contains("if (CanInvoke(owner, isCurrent)) action();", menu);
        Assert.Contains("NameWrapPreference.AddMenuItem(menu, ", menu);
    }

    [Fact]
    public void ProcurementUsesSharedMenusWithoutChangingSortPolicy()
    {
        var source = Read("ProcurementPane.Navigation.cs");
        Assert.Contains("GridSortMenu.ShowGrouping(button, ProcurementViewPlanner.Modes, _viewMode", source);
        Assert.Contains("GridSortMenu.Show(button, ProcurementViewPlanner.Sorts, _viewSort, \"kp\"", source);
        Assert.Contains("attachment == _attachmentGeneration && !_batchBusy", source);
        Assert.Contains("nameWrap: true", source);
        Assert.Contains("key => { _viewSort = key; RequestBuyFilter(); }", source);
        Assert.DoesNotContain("frozenOrder: true", source);
    }

    [Fact]
    public void CostTabsShareVisibleCellCaptureAndCurrentCellRestore()
    {
        Assert.Contains("GridSelectionScope.CaptureVisibleCells<MaterialsRow>(grid)", Read("EstimateView.Materials.cs"));
        Assert.Contains("GridViewportOffsets.KeyedView.Capture(grid, CostViewportKey)", Read("EstimateView.CostSummary.cs"));
        Assert.Contains("GridSelectionScope.CaptureVisibleCells<object>(grid)", Read("GridViewportOffsets.cs"));
        foreach (var file in new[] { "EstimateView.Materials.cs", "EstimateView.CostSummary.cs" })
        {
            Assert.DoesNotContain("GridSelectionScope.RestoreCurrentCell(grid,", Read(file));
            Assert.Contains(file == "EstimateView.CostSummary.cs" ? "GridSelectionScope.TryReplaceResolvedCellsAndCurrent(grid," : "GridSelectionScope.RestoreResolvedCells(grid,",
                Read(file == "EstimateView.CostSummary.cs" ? "GridViewportOffsets.cs" : file));
        }
        var scope = Read("GridSelectionScope.cs");
        Assert.Contains("columns.Contains(cell.Column)", scope);
        Assert.Contains("using var fence = new CellRestoreFence(grid);", scope);
        Assert.Contains("_items.CollectionChanged += Changed;", scope);
        Assert.Contains("_items.CollectionChanged -= Changed;", scope);
        Assert.Contains("grid.Columns.CollectionChanged += Changed;", scope);
        Assert.Contains("ReferenceEquals(_grid.ItemsSource, _source)", scope);
        Assert.Contains("OwnsSource && _isCurrent?.Invoke() != false", scope);
        Assert.Contains("OwnsSource && !GridEditInteraction.HasLayoutBlockingEdit(_grid) && OwnsSource", scope);
        Assert.Contains("if (!fence.IsCurrent) return false;\n        grid.UnselectAllCells();", scope.Replace("\r\n", "\n"));
        Assert.Contains("ToHashSet(CellReferenceComparer.Instance)", scope);
        Assert.Contains("GridRowSequence.MissingReferences(grid.Items.Cast<object>(), rows)", scope);
        Assert.DoesNotContain("grid.Items.Cast<object>().ToHashSet", scope);
        Assert.Contains("if (missing.Remove(row) && missing.Count == 0) return null;", Read("GridRowSequence.cs"));
        Assert.Contains("if (!fence.IsCurrent) return false;", scope);
        Assert.Contains("!IsCurrentRow(grid, item)", scope);
        var restore = scope[scope.IndexOf("internal static bool RestoreResolvedCells", StringComparison.Ordinal)
            ..scope.IndexOf("internal static bool RestoreResolvedRows", StringComparison.Ordinal)];
        Assert.Contains("using var fence = new CellRestoreFence(grid, isCurrent);", restore);
        Assert.Contains("return fence.IsCurrent;", restore);
        Assert.Contains("var missing = MissingCurrentRows(grid, wanted);", restore);
        Assert.DoesNotContain("RestoreCell(grid, cell.Item, cell.Column)", restore);
        Assert.Contains("GridSelectionScope.RestoreResolvedCells(grid, selected, IsCurrent, currentCell)", Read("EstimateView.Materials.cs"));
    }

    [Fact]
    public void EmbeddedCellRestoreFencesBothAnchorOrdersAcrossSynchronousViewChanges()
    {
        var scope = Read("GridSelectionScope.cs");
        var restore = scope[scope.IndexOf("internal static bool RestoreResolvedCells", StringComparison.Ordinal)
            ..scope.IndexOf("internal static bool RestoreResolvedRows", StringComparison.Ordinal)];
        var fence = restore.IndexOf("new CellRestoreFence(grid, isCurrent)", StringComparison.Ordinal);
        var anchorFirst = restore.IndexOf("if (currentFirst) RestoreAnchor();", StringComparison.Ordinal);
        var afterAnchor = restore.IndexOf("if (!fence.IsCurrent) return false;", Math.Max(0, anchorFirst), StringComparison.Ordinal);
        var selected = restore.IndexOf("grid.SelectedCells.Add(live);", StringComparison.Ordinal);
        Assert.Contains("var live = new DataGridCellInfo(cell.Item, cell.Column);", restore);
        var anchorLast = restore.IndexOf("if (!currentFirst) RestoreAnchor();", StringComparison.Ordinal);
        Assert.True(fence >= 0 && fence < anchorFirst && anchorFirst < afterAnchor &&
            afterAnchor < selected && selected < anchorLast);
        Assert.Contains("return fence.IsCurrent;", restore[anchorLast..]);
        Assert.Contains("TryReplaceResolvedCellsAndCurrent(grid,", Read("GridViewportOffsets.cs"));
        Assert.Contains("RestoreResolvedCells(grid, selected, IsCurrent, currentCell)", Read("EstimateView.Materials.cs"));
    }

    [Fact]
    public void GroupDisclosureSharesStateWithoutMixingDocumentKeys()
    {
        var buy = Read("ProcurementPane.Navigation.cs");
        Assert.Contains("GridGroupExpansion<string> _procurementGroups", buy);
        Assert.Contains("_procurementGroups.Restore(key,", buy);
        Assert.Contains("_procurementGroups.Record(key,", buy);
        var shipment = Read("ShipmentsPane.xaml.cs");
        Assert.Contains("GridGroupExpansion<(long Contract, long System)> _shipmentGroups", shipment);
        Assert.Contains("_shipmentGroups.Restore((group.ContractId, group.SystemId)", shipment);
        Assert.Contains("_shipmentGroups.Record((group.ContractId, group.SystemId)", shipment);
        Assert.Contains("!ReferenceEquals(sender, e.OriginalSource)", shipment);
    }

    [Fact]
    public void SelectionRestoreRechecksExactSourceAfterTheOwnerCallback()
    {
        var scope = Read("GridSelectionScope.cs");
        var start = scope.IndexOf("private sealed class CellRestoreFence", StringComparison.Ordinal);
        var end = scope.IndexOf("private static bool ReplaceCells(", start, StringComparison.Ordinal);
        var fence = scope[start..end];
        var guard = fence.IndexOf("_isCurrent?.Invoke()", StringComparison.Ordinal);
        var edit = fence.IndexOf("GridEditInteraction.HasLayoutBlockingEdit", guard, StringComparison.Ordinal);
        Assert.Contains("OwnsSource", fence[..guard]);
        Assert.Contains("OwnsSource", fence[guard..edit]);
        Assert.Contains("OwnsSource", fence[(edit + "GridEditInteraction.HasLayoutBlockingEdit".Length)..]);
        Assert.Contains("!_changed && ReferenceEquals(_grid.ItemsSource, _source)", fence);
    }

    [Fact]
    public void ViewportLookupUsesOneOuterViewerPolicy()
    {
        Assert.Contains("GridViewportOffsets.FindScrollViewer(EstimateGrid)", Read("EstimateView.ColumnLayout.cs"));
        Assert.Contains("GridViewportOffsets.FindScrollViewer(_grid)", Read("SummaryColumnFit.cs"));
        Assert.Contains("GridViewportOffsets.FindScrollViewer(TotalsGrid)", Read("EstimateTotalsPanel.xaml.cs"));
        var viewport = Read("GridViewportOffsets.cs");
        Assert.Contains("FindOuterViewer(grid)", viewport);
        Assert.Contains("if (child is DataGrid or DataGridRow or DataGridCell) continue;", viewport);
        var deferred = viewport[viewport.IndexOf("internal void RestoreDeferred(DataGrid grid", StringComparison.Ordinal)..];
        var pending = deferred.IndexOf("var viewer = FindScrollViewer(grid);", StringComparison.Ordinal);
        var dispatch = deferred.IndexOf("grid.Dispatcher.BeginInvoke", StringComparison.Ordinal);
        Assert.True(pending >= 0 && dispatch > pending);
        Assert.Contains("RestoreCore(grid, () => isCurrent() && ReferenceEquals(grid.ItemsSource, source)", viewport);
        Assert.Contains("(template is null || ReferenceEquals(grid.Template, template)), viewer);", viewport);
        Assert.Contains("(expectedViewer is not null && !ReferenceEquals(scroll, expectedViewer))", viewport);
        Assert.Contains("!GridEditInteraction.HasLayoutBlockingEdit(grid)", viewport);
        var restoreCore = viewport[viewport.IndexOf("private void RestoreCore", StringComparison.Ordinal)..];
        var vertical = restoreCore.IndexOf("scroll.ScrollToVerticalOffset(Vertical);", StringComparison.Ordinal);
        var horizontal = restoreCore.IndexOf("scroll.ScrollToHorizontalOffset(Horizontal);", StringComparison.Ordinal);
        Assert.True(vertical >= 0 && horizontal > vertical);
        Assert.Contains("if (!CanRestore() || !ReferenceEquals(FindScrollViewer(grid), scroll)) return;",
            restoreCore[vertical..horizontal]);
        Assert.Contains("viewport?.Restore(grid, IsCurrent);", Read("EstimateView.Materials.cs"));
        var edit = Read("GridEditInteraction.cs");
        Assert.Contains("HasPendingEdit(grid) || EditingCellContent(grid) is not null", edit);
        Assert.Contains("Ancestor<DataGridCell>(element) is not { IsEditing: true } cell", edit);
    }

    [Fact]
    public void NativeSortResetKeepsAnOrderRestoredDuringRefresh()
    {
        var source = Read("GridSortInteraction.cs");
        var reset = source.IndexOf("view.SortDescriptions.Clear();", StringComparison.Ordinal);
        var arrows = source.IndexOf("column.SortDirection = null;", StringComparison.Ordinal);
        Assert.True(reset >= 0 && arrows > reset);
        var beforeArrows = source[reset..arrows];
        Assert.Contains("generation.Value != requested", beforeArrows);
        Assert.Contains("!ReferenceEquals(grid.ItemsSource, itemsSource)", beforeArrows);
        Assert.Contains("!ReferenceEquals(CollectionViewSource.GetDefaultView(itemsSource), view)", beforeArrows);
        Assert.Contains("view.SortDescriptions.Count != 0", beforeArrows);
        Assert.Contains("view.CustomSort is not null", beforeArrows);
        Assert.Contains("view.GroupDescriptions.Count != 0", beforeArrows);
    }

    [Fact]
    public void NativeSortResetRechecksOwnershipAfterEachColumnNotification()
    {
        var source = Read("GridSortInteraction.cs");
        var snapshot = source.IndexOf("var columns = grid.Columns.ToArray();", StringComparison.Ordinal);
        var reset = source.IndexOf("view.SortDescriptions.Clear();", StringComparison.Ordinal);
        var loop = source.IndexOf("for (var index = 0; index < columns.Length; index++)", StringComparison.Ordinal);
        var arrows = source.IndexOf("column.SortDirection = null;", StringComparison.Ordinal);
        Assert.True(snapshot >= 0 && reset > snapshot && loop > reset && arrows > loop);
        var guard = source[loop..arrows];
        Assert.Contains("!CanClearIndicators()", guard);
        Assert.Contains("grid.Columns.Count != columns.Length", guard);
        Assert.Contains("!ReferenceEquals(grid.Columns[index], column)", guard);
    }

    [Fact]
    public void EstimateHeaderSortKeepsHierarchyAndGuardsDraftView()
    {
        var source = Read("EstimateView.Sorting.cs");
        Assert.Contains("e.Handled = true;", source);
        Assert.Contains("!grid.Columns.Contains(e.Column)", source);
        Assert.Contains("!CanChangeEstimateView()) return;", source);
        Assert.Contains("EstimateViewProjection.NextSort(_temporarySort, field)", source);
        Assert.Contains("_frozenTemporaryOrder.Clear();", source);
        Assert.Contains("_frozenGroupedOrder.Clear();", source);
        Assert.Contains("ApplyFilter();", source);
    }
}
