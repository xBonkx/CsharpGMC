namespace GmcSmeta.Core.Tests;

public sealed class MaterialsOpeningViewportSourceTests
{
    [Fact]
    public void TheFirstLiveRowsUseExactAmountsAndTheCanonicalFormatter()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var build = route[route.IndexOf("internal static List<MaterialsRow> MaterialsBuildKp(", StringComparison.Ordinal)..];
        var sums = build.IndexOf("var countsBySystem = groupedCounts().BySystem;", StringComparison.Ordinal);
        var offer = build.IndexOf("gridOpening!(first.ToArray())", StringComparison.Ordinal);
        Assert.True(sums >= 0 && offer > sums);
        Assert.Contains("countsBySystem.GetValueOrDefault(id)", build);
        Assert.Contains("if (first is not null && !position.IsExpanded)", build);
        Assert.Contains("grouped ??= MaterialsTileTotals.CountBySystem(data.Positions, token, retainedTotal: previousCounts?.Total)",
            AppResourceSource.ReadSource("EstimateView.Materials.Projection.cs"));
    }

    [Fact]
    public void OrderedAndFilteredOpeningsUseActualMembersAndTheCanonicalFilter()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        Assert.Contains("supplierPublication is null && CanOfferMaterialsPrefix(options, initialFilter)", route);
        var handoff = AppResourceSource.ReadSource("EstimateView.Materials.OpeningViewport.cs");
        Assert.Contains("filter == ExportFilter()", handoff);
        Assert.Contains("prewarm || nativeRead is not null || grid.IsVisible", handoff);
        Assert.Contains("filter = CaptureMaterialsFilter();", handoff);
        Assert.Contains("scoped.Cursor.IsCompletedContinuationOf(owner) && !ScopedLoadInvalid(), token, prewarm: prewarm)", route);
        Assert.Contains("!CanOfferMaterialsPrefix(options, filter)", handoff);
        var preparation = AppResourceSource.ReadSource("EstimateView.Materials.Projection.cs");
        Assert.Contains("!data.Systems.Any(s => s.Id == selected)", preparation);
        Assert.Contains("var flat = bands is null && options.Mode == \"kp\";", preparation);
        Assert.Contains("MaterialsVisibleRows.OpeningLeafFilter", preparation);
        Assert.Contains("linked: stream", preparation);
        Assert.Contains("!stream && gridOpening is not null", preparation);
        Assert.Contains("gridOpening(visible.PreparedVisibleRows.Take(openingRows).ToArray())", preparation);
        var order = preparation.IndexOf("options.Order.Order(", StringComparison.Ordinal);
        Assert.True(order >= 0 && preparation.IndexOf("MaterialsBuildOrderedRows(ordered", order, StringComparison.Ordinal) > order);
        Assert.Contains("if (gridOpening is not null) header.HasChildren = group.Members.Count != 0", route);
        Assert.Contains("if (gridOpening is not null) group.HasChildren = true", route);
        var visible = AppResourceSource.ReadSource("MaterialsVisibleRows.cs");
        Assert.Contains("PositionMatches(CaptureEntry(row, -1), words", visible);
        Assert.Contains("eligible[i] |= PositionMatches(e, words", visible);
        Assert.Contains("EffectiveExpanded(parent, false, null)", visible);
    }

    [Fact]
    public void SupplierFilterProvesNativeDescendantsBeforeFormattingItsVisiblePrefix()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var builder = route.Split("internal static List<MaterialsRow> MaterialsBuildOrderedRows")[1]
            .Split("private static MaterialsRow MaterialsSupplierHeader")[0];
        Assert.Contains("!members.Any(MatchesNative)", builder);
        Assert.Contains("openingNativeFilter is not null && !MatchesNative(p)", builder);
        Assert.Contains("rows[start + i + 1] ??= SupplierPosition(group.Members[i], header)", builder);
        Assert.Contains("MaterialsSupplierHeader(group.Supplier, group.Members, group.Cost)", builder);
        Assert.Contains("List<(int Start, MaterialsProjection.SupplierGroup Group, bool HeaderOnly)>? deferred", builder);
        var finish = builder.IndexOf("List<MaterialsRow> Finish()", StringComparison.Ordinal);
        Assert.True(builder.IndexOf("gridOpening!(first.ToArray())", finish, StringComparison.Ordinal) <
            builder.IndexOf("foreach (var (start, group, headerOnly) in deferred)", finish, StringComparison.Ordinal));
        var preparation = AppResourceSource.ReadSource("EstimateView.Materials.Projection.cs");
        Assert.Contains("MaterialsVisibleRows.OpeningNativeFilter(labels, selectedFilter.Query", preparation);
        Assert.Contains("openingNativeFilter: nativeFilter", preparation);
        var filter = AppResourceSource.ReadSource("MaterialsVisibleRows.cs");
        Assert.Contains("MaterialsProjection.MissingFlags(row, row.UnitCost)", filter);
        Assert.Contains("PositionMatches(words, missing, noPrice, system, row.SystemId, row.Name", filter);
    }

    [Fact]
    public void MergedFilterUsesOneCompleteGroupingAndDefersCollapsedMembers()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var builder = route.Split("internal static List<MaterialsRow> MaterialsBuildOrderedRows")[1]
            .Split("private static MaterialsRow MaterialsSupplierHeader")[0];
        Assert.Contains("foreach (var ps in MaterialsMerge.Groups(membersInOrder))", builder);
        Assert.Contains("openingNativeFilter is not null && !ps.Any(MatchesNative)", builder);
        Assert.Contains("AddMerged(members, start, parentVisible: false)", builder);
        Assert.Contains("AddMerged(members, start);", builder);
        Assert.Contains("AddMerged(top);", builder);
        Assert.Contains("rows[start + i + 1] ??= MergedPosition(members[i], group, member: true)", builder);
        var finish = builder.IndexOf("List<MaterialsRow> Finish()", StringComparison.Ordinal);
        Assert.True(builder.IndexOf("foreach (var (start, group, headerOnly) in deferred)", finish, StringComparison.Ordinal) <
            builder.IndexOf("foreach (var (start, members, parent) in deferredMerged)", finish, StringComparison.Ordinal));
        var preparation = AppResourceSource.ReadSource("EstimateView.Materials.Projection.cs");
        Assert.Contains("var orderedGroups = options.Mode is \"sup\" or \"same\" or \"sup_same\";", preparation);
        Assert.Contains("stream && !plain && nativeHierarchy", preparation);
        var header = route.Split("private static MaterialsRow MaterialsMergedHeader")[1];
        Assert.Contains("var p0 = ps[0];", header);
        Assert.Contains("Name = p0.Name,", header);
        Assert.Contains("IsExpanded = false,", header);
    }

    [Fact]
    public void KpFilterProvesNativeParentsAndSectionsBeforeOpeningRealRows()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var builder = route.Split("internal static List<MaterialsRow> MaterialsBuildKp")[1]
            .Split("private void MaterialsComputeSystemLabels")[0];
        Assert.Contains("MatchesNative(p) || bands.Get(true, p.Id).Any(MatchesNative)", builder);
        Assert.Contains("!MaterialsVisibleRows.SystemMatches(id, openingSystemId) || !members.Any(RootMatches)", builder);
        Assert.Contains("if (first is not null && openingNativeFilter is not null && !RootMatches(p))", builder);
        Assert.Contains("if (first is not null && !position.IsExpanded)", builder);
        Assert.Contains("openingNativeFilter is not null && !MatchesNative(kid)", builder);
        Assert.Contains("rows[i++] ??= Child(kid, position)", builder);
        var offer = builder.LastIndexOf("gridOpening!(first.ToArray())", StringComparison.Ordinal);
        Assert.True(offer >= 0 && builder.IndexOf("foreach (var (start, id, name, isSub, number) in deferredSections)", offer, StringComparison.Ordinal) > offer);
        var preparation = AppResourceSource.ReadSource("EstimateView.Materials.Projection.cs");
        Assert.Contains("var nativeHierarchy = bands is not null || orderedGroups;", preparation);
        Assert.Contains("nativeFilter, initialFilter?.SystemId", preparation);
        var filter = AppResourceSource.ReadSource("MaterialsVisibleRows.cs");
        Assert.Contains("eligible[i] &= e.IsGroup || SystemMatches(e.SystemId, allowedId)", filter);
        Assert.Contains("&& SystemMatches(id, system) &&", filter);
    }

    [Fact]
    public void CheckedColdRowsStayInTheRealGridUntilAuthoritativeHandoff()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var completeRead = route.IndexOf("scoped = await read;", StringComparison.Ordinal);
        var cascade = route.IndexOf("await PrepareCheckedMaterialsGridAsync(scoped.Data", completeRead, StringComparison.Ordinal);
        var publish = route.IndexOf("PublishScopedMaterialsSnapshot(scoped", cascade, StringComparison.Ordinal);
        Assert.True(completeRead >= 0 && cascade > completeRead && publish > cascade);
        Assert.Contains("!scoped.HistoryLost && !scoped.Cursor.IsPartial", route[cascade..publish]);
        Assert.Contains("scoped.Cursor.IsCompletedContinuationOf(owner) && !ScopedLoadInvalid()", route[cascade..publish]);
        Assert.Contains("ReferenceEquals(opening.Data, data) && ReferenceEquals(opening.Source, MaterialsGrid.ItemsSource)", route);

        var handoff = AppResourceSource.ReadSource("EstimateView.Materials.OpeningViewport.cs");
        Assert.Contains("ReferenceEquals(visit, _checkedMaterialsOpening)", handoff);
        Assert.Contains("!visit.ViewChanged && Visible() && Eligible()", handoff);
        Assert.Contains("BindOpeningRows(grid, prefix, Live", handoff);
        Assert.Contains("OpeningGridRows.MeasuredViewportBudget(grid)", handoff);
        Assert.Contains("OpeningGridRows.RowHeightBound(grid)", handoff);
        Assert.Contains("OpeningGridRows.TryTrimToViewport(grid, mounted, Live)", handoff);
        Assert.DoesNotContain("OpeningViewportRowBudget(grid.ActualHeight, 64)", handoff);
        // The shared binder checks its owner on each tail Add. Both scoped producers use
        // ScopedLoadInvalid's editor check; the legacy producer must supply the same fence.
        Assert.Contains("bool Current() => ownerAndEditorIdle()", handoff);
        Assert.DoesNotContain("HasGridEdit(", handoff);
        Assert.Contains("Volatile.Read(ref _pendingWrites) != 0 || HasGridEdit(MaterialsGrid)", route);
        Assert.Contains("() => LegacyOwner() && Volatile.Read(ref _pendingWrites) == 0 && !HasGridEdit(MaterialsGrid)", route);
        Assert.DoesNotContain("PublishScopedMaterialsEvidence", handoff);
        Assert.Contains("=> OpeningGridRows.Bind(grid, rows, current, undo", AppResourceSource.ReadSource("EstimateView.OpeningViewport.cs"));
        var grid = AppResourceSource.ReadSource("OpeningGridRows.cs");
        Assert.Contains("grid.BeginningEdit += BlockEdit;", grid);
        Assert.Contains("if (ReferenceEquals(grid.ItemsSource, visible)) e.Cancel = true;", grid);
        Assert.Contains("mounted?.Invoke(visible);", grid);
        Assert.Contains("if (!current() || grid.ItemsSource is not null) return false;", grid);
        Assert.Contains("if (!ReferenceEquals(visible[i], rows[i])) return false;", grid);
        Assert.Contains("return await AppendPortions(rows.Count, () => visible.Count, Owns,", grid);
        Assert.Contains("stillOwned() && ReferenceEquals(grid.ItemsSource, visible)", grid);
        Assert.Contains("while (count() < end && stillOwned()) append();", grid);
        Assert.Contains("if (count() != end) return false;", grid);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, visible) && retained?.Invoke() != true", grid);
    }

    [Fact]
    public void RapidColdFilterRetainsExactRowsAndReusesTheUnpublishedIndex()
    {
        var route = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        // The guard must precede viewport retirement under either valid checkout line ending.
        Assert.Contains("if (DeferColdMaterialsFilter()) return;\n        HideMaterialsOpeningViewport", route.ReplaceLineEndings("\n"));
        Assert.Contains("(opening.Complete || opening.ViewChanged) && ReferenceEquals(opening.Data, data)", route);
        Assert.Contains("LatestMaterialsOpeningAsync(prepared, () => !ScopedLoadInvalid(), token)", route);
        Assert.Contains("GridViewportOffsets.CaptureReferenceAnchors(grid, currentItem)", route);
        Assert.Contains("RestoreReferenceAnchorDeferred(grid, anchor", route);
        var handoff = AppResourceSource.ReadSource("EstimateView.Materials.OpeningViewport.cs");
        Assert.Contains("opening.ViewChanged = true", handoff);
        Assert.Contains("!_materialsLoading || _materialsData is not null || _materialsBuilt.Count != 0", handoff);
        Assert.Contains("_detached || _visibleEstimateMode != \"materials\"", handoff);
        Assert.Contains("ReferenceEquals(source, MaterialsGrid?.ItemsSource)", handoff);
        Assert.Contains("ReferenceEquals(prepared.Data, original.Data)", handoff);
        Assert.Contains("mounted: source => visit.Source = source", handoff);
        Assert.Contains("visit.ViewChanged && visit.Source is not null", handoff);
        Assert.Contains("!confirmed || !visit.Complete && !interrupted", handoff);
        var preparation = AppResourceSource.ReadSource("EstimateView.Materials.Projection.cs");
        var refresh = preparation.Split("private async Task<bool> PrepareLatestOpeningMaterialsFilterAsync")[1]
            .Split("private void CancelMaterialsViewProjection")[0];
        Assert.Contains("prepared.InitialVisibility is not { } index", refresh);
        Assert.Contains("index.PrepareOpeningFilter", refresh);
        Assert.Contains("index.PreparedFilterMatches(filter.Query, filter.NoCost, filter.NoPrice, filter.SystemId)", refresh);
        Assert.Contains("ReferenceEquals(opening, _checkedMaterialsOpening)", refresh);
        Assert.Contains("request.IsCurrent && Current() && filter == OpeningMaterialsFilter(prepared.Data, CaptureMaterialsFilter())", refresh);
        Assert.Contains("ReferenceEquals(source, grid?.ItemsSource)", refresh);
        Assert.DoesNotContain("PrepareMaterialsProjection(", refresh);
        Assert.DoesNotContain("MaterialsVisibleRows.PrepareDetached", refresh);
        var offsets = AppResourceSource.ReadSource("GridViewportOffsets.cs");
        Assert.Contains("GridSelectionScope.IsCurrentRow(grid, current.Item)", offsets);
        Assert.Contains("GridEditInteraction.HasLayoutBlockingEdit(grid)", offsets);
        Assert.Contains("SummaryViewportAnchor.Offset(scroll.VerticalOffset, y, anchor.Y, scroll.ScrollableHeight)", offsets);
    }

    [Fact]
    public void EarlyOwnedTableAndCheckedFallbackUseOneGridAndOnlyConfirmedEvidence()
    {
        var xaml = AppResourceSource.ReadSource("EstimateMaterialsPanel.xaml");
        Assert.DoesNotContain("MaterialsOpeningLayer", xaml);
        Assert.DoesNotContain("MaterialsOpeningRows", xaml);
        Assert.Contains("x:Name=\"MaterialsGrid\"", xaml);
        var route = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var read = route.IndexOf("var read = SqlFeedSnapshot.RunOwnedSchema32Async", StringComparison.Ordinal);
        var race = route.IndexOf("await Task.WhenAny(source.Task, read)", read, StringComparison.Ordinal);
        var start = route.IndexOf("PrepareCheckedMaterialsGridAsync(table", race, StringComparison.Ordinal);
        var join = route.IndexOf("scoped = await read;", start, StringComparison.Ordinal);
        var publish = route.IndexOf("PublishScopedMaterialsSnapshot(scoped", join, StringComparison.Ordinal);
        Assert.True(read >= 0 && race > read && start > race && join > start && publish > join);
        Assert.Contains("!checkpoint.HistoryLost && checkpoint.Cursor.IsCompletedContinuationOf(owner)", route[read..race]);
        Assert.Contains("ReferenceEquals(snapshot.Data, table)", route[race..start]);
        Assert.Contains("!ScopedLoadInvalid()", route[race..start]);
        Assert.Contains("earlyCancel?.Cancel();", route[join..publish]);
        Assert.Contains("early is not null && !SameTable(scoped)", route[join..publish]);
        Assert.Contains("if (ScopedLoadInvalid()) return;", route[join..publish]);
        var feed = AppResourceSource.ReadSource("EstimateView.ScopedMaterialsFeed.cs");
        var ready = feed.IndexOf("graphAndMarkup: financial, displayReady: displayReady", StringComparison.Ordinal);
        Assert.True(ready >= 0 && feed.IndexOf("ReadScopedMaterialsCells(conn, tx", ready, StringComparison.Ordinal) > ready);
        var layer = AppResourceSource.ReadSource("EstimateView.Materials.OpeningViewport.cs");
        Assert.Contains("if (HiddenPrewarm()) _prewarmedMaterialsOpening", layer);
        Assert.Contains("if (pending.Version == _materialsLoadVersion) pending.Show();", layer);
        Assert.Contains("if (nativeRead is not null) await nativeRead;", layer);
        Assert.DoesNotContain("PublishScopedMaterialsEvidence(", layer);
        Assert.DoesNotContain("SqlFeedSnapshot.", layer);
    }
}
