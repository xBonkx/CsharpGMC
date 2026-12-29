namespace GmcSmeta.Core.Tests;

public sealed class MaterialsViewMenuSourceTests
{
    [Fact]
    public void ExplicitViewChoiceRefreshesFrozenKeysAndUsesPythonResetIcon()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var code = File.ReadAllText(Path.Combine(app, "EstimateView.Materials.cs"));
        var start = code.IndexOf("private void MaterialsSetView(", StringComparison.Ordinal);
        var end = code.IndexOf("private void MaterialsGrouping_Click(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var method = code[start..end];
        Assert.Contains("_materialsOrder.Reset();", method);
        Assert.Contains("MaterialsRebuild(preserveRows: true);", method);
        Assert.Contains("RequestMaterialsViewProjectionAsync(mode, sort)", method);
        Assert.Contains("_costTabSavingMode == \"materials\" || _materialsProjection.IsPending", method);
        var projectionSource = File.ReadAllText(Path.Combine(app, "EstimateView.Materials.Projection.cs"));
        Assert.Contains("await Task.Run(() => PrepareMaterialsProjection(data, options, token,", projectionSource);
        Assert.Contains("previousCounts: previousCounts), token)", projectionSource);
        Assert.Contains("var previousCounts = CaptureMaterialsPreparationCounts();", projectionSource);
        var patchSource = File.ReadAllText(Path.Combine(app, "EstimateView.Materials.KpPatch.cs"));
        Assert.Contains("_materialsKpPublished = data;", patchSource);
        Assert.Contains("!ReferenceEquals(_materialsKpCounts?.Source, _materialsData?.Positions)", patchSource);
        Assert.Contains("!ReferenceEquals(_materialsKpCounts?.Source, data.Positions)", patchSource);
        Assert.Contains("MaterialsTileTotals.TryReuseGrouped(data.Positions, previousCounts?.Grouped, token)", projectionSource);
        Assert.Contains("MaterialsTileTotals.TryReuseTotal(data.Positions, previousCounts?.Total, previousCounts?.Grouped, token)", projectionSource);
        foreach (var guard in new[] { "!CostReadCurrent(request, version, _materialsLoadVersion, contract, connection)",
            "orderVersion != _materialsOrderVersion",
            "revision != _materialsRevision", "serverRevision != _serverRevision",
            "options.Contract != _contractId", "!ReferenceEquals(data, _materialsData)",
            "CanPrepareCostViewInBackground(\"materials\", _materialsLoading, _materialsBusy, HasGridEdit(MaterialsGrid))" })
            Assert.Contains(guard, projectionSource);
        Assert.Contains("orderVersion + 1, new MaterialsOrder()", projectionSource);
        Assert.Contains("CancelMaterialsViewProjection();", code);
        Assert.Contains("!_materialsViewProjection.IsPending &&", code);
        var order = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Domain", "MaterialsOrder.cs"));
        Assert.Contains("if (!_materialsFrozenKeys.TryGetValue(p.Id, out var key))", order);
        Assert.Contains("key = MaterialsSortKey(p, i, sort, colors);", order);
        Assert.Contains("_materialsFrozenKeys.Add(p.Id, key);", order);
        Assert.Contains("top.OrderBy(p => Frozen(p.Id)).ToList()", order);
        Assert.Contains("if (_materialsFrozenDoc != doc)", order);
        Assert.Contains("_materialsFrozenDoc = null;", order);
        Assert.Contains("_materialsOrder.Order(_contractId, _materialsMode, _materialsSort, _materialsTop, MatRowColors)", code);
        Assert.Contains("MaterialsTileTotals.CountBySystem(data.Positions)", code);
        var bands = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Domain", "MaterialsProjection.cs"));
        Assert.Contains("row.ParentId is long parent ? (true, parent) : (false, row.SystemId)", bands);
        Assert.Contains("MaterialsProjection.KpBands.From(data.Positions, token)", code);
        Assert.Contains("var members = bands.Get(false, id)", code);
        Assert.Contains("foreach (var kid in bands.Get(true, p.Id))", code);
        Assert.Contains("void AddMerged(List<CostMaterialsPosition> membersInOrder", code);
        Assert.Contains("Add(group);", code);
        Assert.Contains("MaterialsVisibleRows.SameReferences(existing, result)", code);
        var grouped = File.ReadAllText(Path.Combine(app, "EstimateView.Groups.cs"));
        Assert.DoesNotContain("materialsGrid.ItemsSource", grouped);
        Assert.DoesNotContain("MaterialsGrid.ItemsSource", grouped);
        var stages = File.ReadAllText(Path.Combine(app, "EstimateView.InlineStages.cs"));
        Assert.Contains("StageFilterAncestors.Mark(rows.Count,", stages);
        Assert.Contains("if (_inlineStagesFilter == filter) return;", stages);
        Assert.Contains("row.HasStagePresentation(_inlineStagesVersion)", stages);
        Assert.Contains("_inlineStageColumnKeys.SequenceEqual(keys)", stages);
        Assert.Contains("if (!keep[i]) continue;", stages);
        Assert.Contains("FillInlineStageCells(rows[i]);", stages);
        Assert.Contains("StageAllocationPresentation.Summarize(stages.Count,", stages);
        var temporary = File.ReadAllText(Path.Combine(app, "EstimateView.TemporaryView.cs"));
        Assert.Contains("ApplyFilter(expandAllGroups: true);", temporary);
        Assert.DoesNotContain("EstimateGroups.Build(", temporary);
        Assert.Contains("if (expandAllGroups)", grouped);
        var main = File.ReadAllText(Path.Combine(app, "EstimateView.xaml.cs"));
        Assert.Contains("ApplyGroupedFilter(expandAllGroups, deleteReadback: deleteReadback, moveReadback: moveReadback,bulkReadback:bulkReadback)", main);
        Assert.Contains("RowViewIndex.FindSection(systemId)", main);
        Assert.Contains("!ReferenceEquals(EstimateGrid.SelectedItem, selected)", main);
        Assert.Contains("if (MaterialsGrid is null || _materialsUpdatingSystemFilter) return;", code);
        Assert.Contains("GridSortMenu.ShowGrouping(button, modes", code);
        Assert.Contains("AddCommand(\"Вернуть как в КП\", \"X\", reset)",
            File.ReadAllText(Path.Combine(app, "GridSortMenu.cs")));
        var icons = File.ReadAllText(Path.Combine(app, "Theme", "ToolbarIcons.xaml"));
        Assert.Contains("x:Key=\"GlyphX\" Figures=\"M6 6l12 12M18 6 6 18\"", icons);
    }
    [Fact]
    public void BackgroundMaterialSearchMemoRequiresCurrentRequestAndDisclosure()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.Projection.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.Projection.cs"));
        var guard = source.IndexOf("!ReferenceEquals(index, DisplayedMaterialsIndex)", StringComparison.Ordinal);
        var cache = source.IndexOf("index.TryRememberFilter(", StringComparison.Ordinal);
        var publish = source.IndexOf("PublishMaterialsFilter(index,prepared.Rows);", StringComparison.Ordinal);
        Assert.True(guard >= 0 && cache > guard && publish > cache);
        Assert.Contains("revision != _materialsRevision", source[Math.Max(0, guard - 200)..cache]);
        Assert.Contains("options != CaptureMaterialsFilter()", source[guard..cache]);
        Assert.Contains("var work = index.CaptureFilterWork(", source[..guard]);
        Assert.Contains("Task.Run(() => work(token), token)", source[..guard]);
        var index = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MaterialsVisibleRows.cs"));
        Assert.Contains("!ReferenceEquals(result.Owner, _filterOwner)", index);
        Assert.Contains("!MatchesExpansion(result.Expansion, result.Query, searchCollapsed)", index);
        Assert.Contains("previous?.Eligible", index);
        Assert.Contains("knownEligibility ?? BuildEligibility", index);
        Assert.Contains("_lastUiFilter = result;", index);
    }

    [Fact]
    public void ExplicitMaterialsFiltersDeferMembershipReplacementDuringRowEdit()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var panel = File.ReadAllText(Path.Combine(app, "EstimateView.MaterialsPanel.cs"));
        Assert.Contains("MaterialsNoCostToggle.Checked += MaterialsFilter_Click", panel);
        Assert.Contains("MaterialsNoCostToggle.Unchecked += MaterialsFilter_Click", panel);
        Assert.Contains("MaterialsNoPriceToggle.Checked += MaterialsFilter_Click", panel);
        Assert.Contains("MaterialsNoPriceToggle.Unchecked += MaterialsFilter_Click", panel);
        Assert.Contains("MaterialsSystemFilter.SelectionChanged += MaterialsSystemFilter_Changed", panel);
        Assert.Contains("view.MaterialsGrid.RowEditEnding +=", panel);
        Assert.Contains("new Action(FlushMaterialsCellFilter)", panel);
        var source = File.ReadAllText(Path.Combine(app, "EstimateView.Materials.cs"));
        var start = source.IndexOf("private void MaterialsRefreshExplicitFilter()", StringComparison.Ordinal);
        var next = source.IndexOf("private void MaterialsFilter_Click", start, StringComparison.Ordinal);
        Assert.Contains("MaterialsApplyViewFilter(deferWhileEditing: true);", source[start..next]);
        var closing = source.IndexOf("private void MaterialsGrid_CellEditEnding", StringComparison.Ordinal);
        Assert.Contains("FlushMaterialsCellFilter);", source[closing..start]);
        var deferred = File.ReadAllText(Path.Combine(app, "EstimateView.Materials.Queue.cs"));
        Assert.Contains("if (_materialsFilterDeferred && !HasGridEdit(MaterialsGrid))", deferred);
    }

    [Fact]
    public void IndependentToolbarAxesUseOnlyTheCurrentRequestedPair()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var menu = File.ReadAllText(Path.Combine(app, "EstimateView.Materials.cs"));
        Assert.Contains("key => MaterialsSetView(key, LatestMaterialsViewChoice().Sort)", menu);
        Assert.Contains("key => MaterialsSetView(LatestMaterialsViewChoice().Mode, key)", menu);
        var source = File.ReadAllText(Path.Combine(app, "EstimateView.Materials.Projection.cs"));
        var chooser = source[source.IndexOf("private (string Mode,string Sort) LatestMaterialsViewChoice()", StringComparison.Ordinal)..
            source.IndexOf("private async Task<bool> PrepareLatestOpeningMaterialsFilterAsync", StringComparison.Ordinal)];
        foreach (var guard in new[] {"opening.Version==_materialsLoadVersion", "!opening.Token.IsCancellationRequested",
            "opening.Current()", "ReferenceEquals(MaterialsGrid?.ItemsSource,opening.Source)",
            "DeferredMaterialsViewCurrent(deferred)", "requested.Current()", "return (_materialsMode,_materialsSort);"})
            Assert.Contains(guard, chooser);
        Assert.DoesNotContain("_materialsMode =", chooser);
        Assert.DoesNotContain("_materialsSort =", chooser);
        var start=source.IndexOf("private async Task RequestMaterialsViewProjectionAsync",StringComparison.Ordinal);
        var end=source.IndexOf("private readonly GridSearchRequestSlot _materialsSearchProjection",start,StringComparison.Ordinal);
        var worker=source[start..end];
        var begin=worker.IndexOf("using var request = _materialsViewProjection.Begin();",StringComparison.Ordinal);
        var desired=worker.IndexOf("if (request.IsCurrent) _requestedMaterialsView=requested;",StringComparison.Ordinal);
        var awaitWork=worker.IndexOf("await Task.Run",StringComparison.Ordinal);
        var publish=worker.IndexOf("_materialsMode = options.Mode;",StringComparison.Ordinal);
        Assert.True(begin>=0&&desired>begin&&awaitWork>desired&&publish>awaitWork);
        foreach (var guard in new[] {"()=>!Obsolete()", "!CostReadCurrent(request, version, _materialsLoadVersion, contract, connection)",
            "orderVersion != _materialsOrderVersion", "revision != _materialsRevision", "serverRevision != _serverRevision",
            "!ReferenceEquals(data, _materialsData)", "!MayPrepare()", "visit==_materialsFeedVisit",
            "session==_scopedSession", "nonce==_scopedReadNonce"})
            Assert.Contains(guard, worker);
        Assert.Contains("if (Obsolete()) return;", worker[..publish]);
        // Both explicit cancel and only that worker's finally retire its
        // exact desired options, not a newer request from another click.
        var retire="if (ReferenceEquals(_requestedMaterialsView,requested)) _requestedMaterialsView=null;";
        Assert.Contains(retire,worker[worker.IndexOf("finally",StringComparison.Ordinal)..]);
        var cancelStart=source.IndexOf("private void CancelMaterialsViewProjection()",StringComparison.Ordinal);
        var cancel=source[cancelStart..source.IndexOf("private sealed record DeferredMaterialsView",cancelStart,StringComparison.Ordinal)];
        Assert.Contains("var requested=_requestedMaterialsView;",cancel);
        Assert.Contains("_materialsViewProjection.Cancel();",cancel);
        Assert.Contains(retire,cancel);
    }

    [Fact]
    public void MaterialsRefreshDoesNotReviveAnAnchorMissingFromTheOldView()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var source = File.ReadAllText(Path.Combine(app, "EstimateView.Materials.cs"));
        var start = source.IndexOf("private void PublishMaterialsFilter(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var swap = source.IndexOf("grid.ItemsSource = source;", start, StringComparison.Ordinal);
        var next = source.IndexOf("private void MaterialsSyncFilters(", start, StringComparison.Ordinal);
        Assert.True(swap > start && next > swap);
        Assert.Contains("if (!HasGridEdit(grid)) return true;", source[start..swap]);
        Assert.Contains("_materialsFilterDeferred = true;", source[start..swap]);
        Assert.Contains("!ReferenceEquals(previousSource, grid.ItemsSource)", source[start..swap]);
        Assert.Contains("if(!ReferenceEquals(index,DisplayedMaterialsIndex))return;", source[start..swap]);
        var chevrons = source.IndexOf("// Updating the disclosure chevrons", start, StringComparison.Ordinal);
        var recheck = source.IndexOf("if (!ContinueStructure()) return;", chevrons, StringComparison.Ordinal);
        Assert.True(chevrons >= start && recheck > chevrons && recheck < swap);
        // The reused row may be absent from Items before the filter and valid
        // after the swap: post-swap validation alone cannot prove its anchor.
        Assert.Contains("GridSelectionScope.IsCurrentVisibleCell(grid, current) ? current.Item as MaterialsRow : null", source[start..swap]);
        var afterSwap = source[swap..next];
        Assert.Contains("DataGridCellInfo? currentCell = currentItem is not null ? current : null;", afterSwap);
        Assert.Contains("GridSelectionScope.RestoreResolvedCells(grid, selected, IsCurrent, currentCell)", afterSwap);
        Assert.DoesNotContain("current.Item is MaterialsRow", afterSwap);
        Assert.DoesNotContain("GridSelectionScope.RestoreCurrentCell", afterSwap);
    }

    [Fact]
    public void MaterialsHierarchyIsViewOnlyAndReportDoesNotDuplicateMembers()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.MaterialsHierarchy.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var hierarchy = File.ReadAllText(Path.Combine(app, "EstimateView.MaterialsHierarchy.cs"));
        Assert.Contains("HasGridEdit(grid)", hierarchy);
        Assert.Contains("Items.Contains(item)", hierarchy);
        Assert.DoesNotContain("SqlServer", hierarchy);
        var view = File.ReadAllText(Path.Combine(app, "EstimateView.Materials.cs"));
        Assert.Contains("AddMerged(members, start)", view);
        Assert.Contains("MaterialsPositionRow(p, \"\", labels.GetValueOrDefault(p.SystemId), group,ordinarySale?.Invoke(p),ordinaryForecast?.Invoke(p))", view);
        Assert.Contains("export: true", view);
        Assert.Contains("if (row.IsSystemHeader) { e.Cancel = true; return; }", view);
        var projection = File.ReadAllText(Path.Combine(app, "MaterialsVisibleRows.cs"));
        Assert.Contains("_entries = new Entry[rows.Count];", projection);
        Assert.Contains("_entries[i] = CaptureEntry(row, parent)", projection);
        Assert.DoesNotContain("var entries = new List<Entry>()", projection);
        Assert.DoesNotContain("_entries = entries.ToArray()", projection);
        Assert.Contains("eligible[e.Parent] = true", projection);
        Assert.Contains("if (export ? parent.IsGroup && !parent.IsSystemHeader :", projection);
        Assert.Contains("!(expanded is null ? EffectiveExpanded(parent.Row, searching, null) : expanded[e.Parent]))", projection);
        Assert.Contains("? !GridSearchDisclosure.SectionCollapsed(searching, !row.IsExpanded,", projection);
        Assert.Contains(": row.IsExpanded;", projection);
    }
}
