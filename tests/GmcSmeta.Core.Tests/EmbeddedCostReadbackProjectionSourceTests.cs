namespace GmcSmeta.Core.Tests;

public sealed class EmbeddedCostReadbackProjectionSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void SummaryReadbackPreparesDetachedRowsAndRejectsSupersededOptions()
    {
        var queue = Source("EstimateView.CostSummary.Queue.cs");
        Assert.Contains("var options = CaptureSummaryProjectionOptions();", queue);
        Assert.Contains("var cache = CaptureSummaryPreparationCache();", queue);
        Assert.Contains("var cache = CaptureSummaryPreparationCache();", Source("EstimateView.CostSummary.cs"));
        var main = Source("EstimateView.CostSummary.cs");
        Assert.Contains("var prepared = PrepareSummaryProjection(data, options, token, cache,", main);
        Assert.Contains("firstPaintRows, openingPicker: previewView is not null", main);
        Assert.Contains("if (scopedPrepared is null || !ReferenceEquals(scopedPrepared.Input.Data, scopedData.Data))", main);
        Assert.Contains("PrepareSummaryProjection(scopedData.Data,options,token,exactCache,openingPicker:previewView is not null,rawSales:raw,prepareHeaderRefs:true)", main);
        Assert.Contains("Prepared: PrepareSummaryProjection(data, options, CancellationToken.None, cache)", queue);
        Assert.Contains("_summaryCellQueue.Count == 0 ? observed.Prepared : null", queue);
        var projection = Source("EstimateView.CostSummary.Projection.cs");
        Assert.Contains("!ReferenceEquals(prepared.Input.Data, data)", projection);
        foreach (var guard in new[] { "options.Search != old.Search", "options.Mode != old.Mode",
            "options.Sort != old.Sort", "options.MissingOnly != old.MissingOnly",
            "options.MissingMask != old.MissingMask", "!options.MarkKinds.SetEquals(old.MarkKinds)",
            "!options.Systems.SetEquals(old.Systems)", "!options.CollapsedSystems.SetEquals(old.CollapsedSystems)",
            "!options.CollapsedSuppliers.SetEquals(old.CollapsedSuppliers)" })
            Assert.Contains(guard, projection);
        Assert.Contains("private static PreparedSummaryProjection PrepareSummaryProjection", projection);
        Assert.Contains("opening ?? BuildSummaryProjection(input, token, firstRows, firstPaintRows, aggregateReady,groupWorkLeaves)", projection);
        Assert.Contains("var indices = RefreshSummaryIndices(data, cache?.Indices, token", projection);
        Assert.Contains("Input(indices.Search, indices.Labels) with { OpeningSource = openingPicker ? indices : null }", projection);
        Assert.Contains("TryPublishPreparedSummary(data, forceRebind, continuePublication)) return;", Source("EstimateView.CostSummary.cs"));
    }

    [Fact]
    public void SummaryRawForecastBatchesOnlyUnindexedRowsAndKeepsNativeWitnesses()
    {
        var projection = Source("EstimateView.CostSummary.Projection.cs");
        var start = projection.IndexOf("private static SummaryRawProjection? SummaryRawForecastProjection", StringComparison.Ordinal);
        var end = projection.IndexOf("internal sealed record SummaryProjectionInput", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var raw = projection[start..end];
        Assert.Contains("var batch=byId.Count>1 && (!CostRowPreview.HasMatchingIndex(originalRows,SqlServerCostSummary.PreviewRowId)", raw);
        Assert.Contains("!CostRowPreview.HasMatchingIndex(projected.Rows,SqlServerCostSummary.PreviewRowId)", raw);
        Assert.Contains("SummaryFinancialIndex(opening,source)?.Data.Rows ?? source.Rows", raw);
        Assert.Contains("batch ? CostRowPreview.PrepareUnindexedUniqueLookup(originalRows,touched,SqlServerCostSummary.PreviewRowId,token) : null", raw);
        Assert.Contains("lookup is null ? CostRowPreview.TryGetUniqueById(rows,id,SqlServerCostSummary.PreviewRowId,out row,token)", raw);
        Assert.Contains("lookup.TryGetValue(id,out row) && row is not null", raw);
        Assert.Contains("if(!batch)touched.Add(group.Key)", raw);
        var firstFind = raw.IndexOf("if(!Find(originalRows,originalById,group.Key,out var before))continue;", StringComparison.Ordinal);
        var projectedScan = raw.IndexOf("projectedById=CostRowPreview.PrepareUnindexedUniqueLookup(projected.Rows,touched", StringComparison.Ordinal);
        var projectedFind = raw.IndexOf("if(!Find(projected.Rows,projectedById,group.Key,out var after)", StringComparison.Ordinal);
        Assert.True(firstFind >= 0 && projectedScan > firstFind && projectedFind > projectedScan);
        Assert.Contains("if(batch && !projectedLookupReady)", raw);
        Assert.Contains("projectedLookupReady=true", raw);
        Assert.Contains("if(publication is null || cursor.IsPartial)return null", raw);
        Assert.Contains("after.SystemId!=before.SystemId || after.Name!=before.Name", raw);
        Assert.Contains("after.Unit!=before.Unit || after.Work || after.Kids || after.Fact || !after.ProcurementIdentityKnown || after.NativeProcurementId is not null", raw);
        Assert.Contains("publication.Forecast(source,cursor,before,group.Distinct<SqlWritePreparedCommand>(ReferenceEqualityComparer.Instance).ToArray())", raw);
        Assert.Contains("after.Qty!=Money.FromDouble(forecast.NativeQty) || after.UPrice!=Money.FromDouble(forecast.NativePrice)", raw);
        Assert.Contains("forecasts[after]=forecast", raw);
        Assert.Contains("return new(source,projected,cursor,publication,forecasts,touched)", raw);
    }

    [Fact]
    public void SummaryEqualReadbackOnlySkipsAlreadyPublishedView()
    {
        var queue = Source("EstimateView.CostSummary.Queue.cs");
        var fence = queue.IndexOf("CostTabRevisionPolicy.ReadConfirmedSnapshot(contract, expected,", StringComparison.Ordinal);
        var read = queue.IndexOf("() => SqlServerCostSummary.Summary(conn, contract)", StringComparison.Ordinal);
        var baseline = queue.IndexOf("var data = accepted.Data;", StringComparison.Ordinal);
        var reuse = queue.IndexOf("SqlServerCostSummary.TryReuseEqualReadback(summaryPreview, data)", StringComparison.Ordinal);
        var full = queue.IndexOf("Prepared: PrepareSummaryProjection(data, options, CancellationToken.None, cache)", StringComparison.Ordinal);
        Assert.True(fence >= 0 && read > fence && baseline > read && reuse > baseline && full > reuse);
        Assert.Contains("_summaryConfirmedData = observed.Data;", queue);
        Assert.Contains("CostEditPreview<CostSummaryData>.ApplyPending(observed.Data,", queue);
        foreach (var guard in new[] { "_summaryCellQueue.Count == 0 && observed.Prepared is null",
            "previousDisplay == projection", "!_summaryProjection.IsPending && !_summarySearchDirty",
            "_summaryDeferredRows is null && _summaryPendingView is null",
            "ReferenceEquals(published.Data, previousDisplay)",
            "ReferenceEquals(_summaryIndexedData, previousDisplay)" })
            Assert.Contains(guard, queue);
        Assert.Contains("CostSummaryAmounts.TryUpdateSnapshot(published, projection) is { } rebased", queue);
        Assert.Contains("_summaryPublishedAmounts = rebased;", queue);
        Assert.Contains("_summaryIndexedData = projection;", queue);
        Assert.Contains("else ScheduleSummaryProjection();", queue);
    }

    [Fact]
    public void MaterialsAllViewsUseDetachedProjectionOnlyForExactAcceptedDataAndOrder()
    {
        var queue = Source("EstimateView.CostTabQueue.cs");
        Assert.Contains("materialsOptions is not null && snapshot is CostMaterialsData materials", queue);
        Assert.Contains("PrepareMaterialsProjection(materials, materialsOptions, CancellationToken.None)", queue);
        Assert.Contains("queue.Count == 0 ? observed.Prepared : null", queue);
        var materials = Source("EstimateView.Materials.cs");
        Assert.Contains("PrepareCheckedMaterialsGridAsync(snapshot.data, options, initialFilter", materials);
        Assert.Contains("PrepareMaterialsProjection(data, options, token, filter)", Source("EstimateView.Materials.OpeningViewport.cs"));
        Assert.Contains("ReferenceEquals(prepared.Data, data)", materials);
        foreach (var guard in new[] { "!ReferenceEquals(prepared.Data, data)",
            "prepared.Options.Contract != _contractId", "prepared.Options.Mode != _materialsMode",
            "prepared.Options.Sort != _materialsSort", "prepared.Options.OrderVersion != _materialsOrderVersion" })
            Assert.Contains(guard, materials);
        var preparation = Source("EstimateView.Materials.Projection.cs");
        Assert.Contains("_materialsOrder.Fork()", preparation);
        Assert.Contains("_materialsOrder = prepared.Options.Order;", materials);
        Assert.Contains("private static MaterialsPreparedProjection PrepareMaterialsProjection", preparation);
        Assert.Contains("internal static List<MaterialsRow> MaterialsBuildKp", materials);
        Assert.Contains("private static MaterialsRow MaterialsPositionRow", materials);
        var start = preparation.IndexOf("private static MaterialsPreparedProjection PrepareMaterialsProjection", StringComparison.Ordinal);
        var end = preparation.IndexOf("private sealed class SupplierMaterialDisplay", start, StringComparison.Ordinal);
        Assert.Contains("ReferenceEquals(view.MaterialsGrid?.ItemsSource,(System.Collections.IEnumerable?)_mounted??initial)",preparation[end..]);
        Assert.True(start >= 0 && end > start);
        var worker = preparation[start..end];
        foreach (var forbidden in new[] { "MaterialsGrid", "Dispatcher", "_materials", "ItemsSource" })
            Assert.DoesNotContain(forbidden, worker);
        Assert.Contains("token.ThrowIfCancellationRequested();", worker);
        var groupedStart = materials.IndexOf("internal static List<MaterialsRow> MaterialsBuildOrderedRows", StringComparison.Ordinal);
        var groupedEnd = materials.IndexOf("// ------------------------------------------------------------------ sorting", groupedStart, StringComparison.Ordinal);
        Assert.True(groupedStart >= 0 && groupedEnd > groupedStart);
        var grouped = materials[groupedStart..groupedEnd];
        foreach (var forbidden in new[] { "MaterialsGrid", "Dispatcher", "_materials", "ItemsSource" })
            Assert.DoesNotContain(forbidden, grouped);
        Assert.Contains("AddMerged(members, start)", grouped);
    }
    [Fact]
    public void SparseMaterialsKeepsExistingPublicationAndFullFallback()
    {
        var main = Source("EstimateView.Materials.cs");
        Assert.Contains("preserveRows && isKp && (prepared is null || preparedKp is not null)", main);
        Assert.Contains("ReferenceEquals(exactKp.Source,data.Positions)?exactKp:null", main);
        Assert.Contains("TryPatchMaterialsKp(data, out var patchedCounts,preparedKp)", main);
        Assert.Contains("PublishMaterialsRows(patchedCounts, preserveRows)", main);
        var sparse = Source("EstimateView.Materials.KpPatch.cs");
        Assert.Contains("_materialsKpRowIndex?.Matches(_materialsBuilt)", sparse);
        Assert.Contains("foreach (var (id, position) in plan.Changed)", sparse);
        Assert.Contains("index.Position(id)", sparse);
        Assert.Contains("index.Header(id)", sparse);
        Assert.DoesNotContain("foreach (var row in _materialsBuilt)", sparse);
        Assert.Contains("MaterialsTileTotals.TryApplyExactDelta(previousCounts, plan)", sparse);
        Assert.Contains("plan.FinancialSystems.Count == 0", sparse);
        Assert.Contains("MaterialsTileTotals.CountBySystem(data.Positions)", sparse);
        Assert.Contains("row.ApplyPresentation(next)", sparse);
        Assert.Contains("RememberMaterialsKp(data, totals)", sparse);
        Assert.DoesNotContain("SqlServer", sparse);
    }
    [Fact]
    public void MaterialsSkipsDuplicatePresentationOnlyAfterFencedEqualSqlReadback()
    {
        var queue = Source("EstimateView.CostTabQueue.cs");
        var fence = queue.IndexOf("CostTabRevisionPolicy.ReadConfirmedSnapshot(contract, revisionBeforeReadback,", StringComparison.Ordinal);
        var read = queue.IndexOf("() => read(conn, contract)", StringComparison.Ordinal);
        var baseline = queue.IndexOf("var snapshot = accepted.Data;", StringComparison.Ordinal);
        var reuse = queue.IndexOf("MaterialsProjection.TryReuseEqualReadback(materialsPreview, materialReadback)", StringComparison.Ordinal);
        var full = queue.IndexOf("PrepareMaterialsProjection(materials, materialsOptions, CancellationToken.None)", StringComparison.Ordinal);
        Assert.True(fence >= 0 && read > fence && baseline > read && reuse > baseline && full > reuse);
        Assert.Contains("Data: (T)(object)equivalent, Baseline: accepted.Baseline, Revision: accepted.Revision", queue);
        Assert.Contains("confirmed = observed.Data;", queue);
        Assert.Contains("CostEditPreview<T>.ApplyPending(confirmed, queue, pending => pending.Preview)", queue);
        var publish = Source("EstimateView.Materials.Queue.cs");
        Assert.Contains("_materialsPreparedProjection is null && _materialsData == data", publish);
        Assert.Contains("_materialsData = data;", publish);
        Assert.Contains("_materialsSearchDirty && !_materialsProjection.IsPending", publish);
        Assert.Contains("_materialsSearchDebounce?.Start();", publish);
    }

    [Fact]
    public void MaterialsReusesLookupsAndImmutableSearchPredicates()
    {
        var main = Source("EstimateView.Materials.cs");
        Assert.Contains("ReferenceEquals(_materialsCachedPositions, data.Positions)", main);
        Assert.Contains("MaterialsProjection.TryRefreshLookup(previous, data.Positions, _materialsTop, _materialsById,", main);
        Assert.Contains("topIndices: _materialsTopIndices", main);
        Assert.Contains("_materialsTopIndices = prepared.TopIndices;", main);
        Assert.Contains("MaterialsProjection.BuildLookup(data.Positions, token, bands)", Source("EstimateView.Materials.Projection.cs"));
        Assert.Contains("_materialsCachedPositions = data.Positions;", main);
        Assert.Contains("MaterialsProjection.PreviewRows(data, selected, project)", Source("EstimateView.Materials.Queue.cs"));
        var index = Source("MaterialsVisibleRows.cs");
        Assert.Contains("updated ??= (Entry[])_entries.Clone();", index);
        Assert.Contains("MatchesExpansion(cached.Expansion, query, searchCollapsed)", index);
        Assert.Contains("knownEligibility ?? BuildEligibility", index);
        Assert.Contains("previous?.Eligible", index);
        Assert.Contains("cache.Missing && next.NoCost != e.NoCost", index);
        Assert.Contains("cache.NoPrice && next.NoPrice != e.NoPrice", index);
        Assert.Contains("!ReferenceEquals(r.Parent, e.Parent < 0 ? null : _entries[e.Parent].Row)", index);
    }

    [Fact]
    public void SummaryFilterReusesOnlyThePublishedFinancialSnapshotAmounts()
    {
        var projection = Source("EstimateView.CostSummary.Projection.cs");
        Assert.Contains("ReferenceEquals(cached.Data, data)", projection);
        Assert.Contains("input.CachedAmounts ??", projection);
        Assert.Contains("CostSummaryAmounts.TryUpdateSnapshot(previous, data, token)", projection);
        Assert.Contains("CostSummaryAmounts.PrepareSnapshot(data, token)", projection);
        var main = Source("EstimateView.CostSummary.cs");
        Assert.Contains("_summaryPublishedAmounts = result.AmountSnapshot;", main);
        Assert.Contains("_summaryPublishedAmounts = null;", main);
    }

    [Fact]
    public void SummaryIndicesFollowTheCurrentQueuedSnapshot()
    {
        var projection = Source("EstimateView.CostSummary.Projection.cs");
        Assert.Contains("EnsureSummaryIndices(data);", projection);
        Assert.Contains("ReferenceEquals(previous.Data, data)", projection);
        Assert.Contains("ReferenceEquals(previous.Data.Rows, data.Rows)", projection);
        Assert.Contains("previous.Search.Refresh(data.Rows, labels, out var sameMissingFlags, token)", projection);
        Assert.Contains("previous is not null && previous.Data.Rows.Count==data.Rows.Count", projection);
        Assert.Contains("sameMissingFlags ? previous.Missing : new CostMissingPriceIndex(data.Rows, token)", projection);
        Assert.Contains("CostSummarySearchIndex.PrepareWithMissing(data.Rows, labels, token)",projection);
        Assert.Contains("_summaryIndexedData = indices.Data;", projection);
        var queue = Source("EstimateView.CostSummary.Queue.cs");
        Assert.DoesNotContain("_summarySearchIndex = null;", queue);
        Assert.DoesNotContain("_summaryMissingIndex = new CostMissingPriceIndex", queue);
        var main = Source("EstimateView.CostSummary.cs");
        var feed = Source("EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("ReferenceEquals(observed, _summaryFeedObserved) && ReferenceEquals(data, _costSummaryData)", feed);
        Assert.Contains("_summaryRevision = \"\";", feed);
        Assert.Contains("_summaryPreparedProjection = prepared;", feed);
        Assert.Contains("_summaryMissingIndex = prepared.Missing;", feed);
        Assert.Contains("_summaryLabels = prepared.Input.Labels;", feed);
        Assert.Contains("_summarySearchIndex = prepared.Input.Index;", feed);
        Assert.Contains("_summaryIndexedData = data;", feed);
        var bind = feed.IndexOf("SummaryRebuild(continuePublication: owner is null ? null : ContinuePublication);", StringComparison.Ordinal);
        var evidence = feed.IndexOf("PublishSummaryEvidence(revision, baseline, cursor, owner, owned, kinds);", StringComparison.Ordinal);
        Assert.True(bind >= 0 && evidence > bind);
        Assert.Contains("_summaryIndexedData = null;", main);
    }

    [Fact]
    public void ExactAcceptedSummaryMembershipAvoidsRepeatedMatchingOnDisclosure()
    {
        var projection = Source("EstimateView.CostSummary.Projection.cs");
        Assert.Contains("ReferenceEquals(_data, next.Data) && ReferenceEquals(_labels, next.Labels)", projection);
        Assert.Contains("ReferenceEquals(_index, next.SearchIndex)", projection);
        Assert.Contains("_systems.SetEquals(ids)", projection);
        Assert.Contains("_missing == next.MissingOnly && _mask == next.MissingMask && _marks.SetEquals(next.MarkKinds)", projection);
        Assert.Contains("GridSearchQuery.EquivalentQueries(_query, next.Search)", projection);
        Assert.Contains("var shown = retained?.Shown", projection);
        Assert.Contains("retained is null && ranges is null ? rows.ToLookup", projection);
        Assert.Contains("SameRawSales(next.RawSales)", projection);
        Assert.Contains("ReferenceEquals(raw,input.RawSales) && firstRows is null && input.CachedKpMembership?.Matches(input) == true", projection);
        Assert.Contains("var raw=ReferenceEquals(input.RawSales?.Target,data)?input.RawSales:null", projection);
        Assert.Contains("record.OrdinarySaleCents=raw?.AmountFor(row)", projection);
        Assert.Contains("group.Expand(member => SummaryRowFromRec(DisplayRec(member)", projection);
        Assert.Contains("ReferenceEquals(groupsResult, retained?.Groups)", projection);
        var group = Source("SummaryKpGroupProjection.cs");
        var expand = group.Split("internal SummaryKpGroupProjection Expand(", StringSplitOptions.None)[1]
            .Split("internal bool CanReusePositionTemplates", StringSplitOptions.None)[0];
        Assert.Contains("if (_templates.Count > 1) return this;", expand);
        Assert.Contains("return new(_members, _title, _marks, Amounts, templates,Delta);", expand);
        var main = Source("EstimateView.CostSummary.cs");
        Assert.Contains("_summaryPublishedKpMembership = result.KpMembership;", main);
        Assert.Contains("_summaryPublishedKpMembership = null;", main);
        Assert.Contains("var baseline=result with {Rows=[],KpGroups=null,KpMembership=null,HeaderRefs=null};", main);
    }

    [Fact]
    public void SummaryKpGroupCacheOnlyPublishesDetachedCopiesAndInvalidatesOnReset()
    {
        var projection = Source("EstimateView.CostSummary.Projection.cs");
        Assert.Contains("var withinGroupBudget = data.Rows.Count <= 10000",projection);
        Assert.Contains("input.Mode == \"kp\" && input.Sort == \"kp\" && withinGroupBudget", projection);
        Assert.Contains("group.Matches(members, title, collapsed, markKinds, token)", projection);
        Assert.Contains("group.AppendRows(built, collapsed, ref stripe, token, prefix is not null || headerBuilder is not null || groupWorkLeaves is not null ? CollectFirstRow : null)", projection);
        Assert.Contains("input.PrepareHeaderRefs && cacheTemplates && plain", projection);
        Assert.Contains("PrepareHeaderRefs=prepareHeaderRefs || openingPicker", projection);
        Assert.Contains("headerBuilder?.Add(row)", projection);
        Assert.Contains("IReadOnlySet<long>? groupWorkLeaves=null", projection);
        Assert.Contains("row.PositionId==id && groupWorkLeaves.Contains(id)", projection);
        var aggregate = Source("EstimateView.CostSummary.Aggregates.cs");
        Assert.Contains("candidate is {Complete:true,Text:false,",aggregate);
        Assert.Contains("DisplayWriter:{} groupWriter",aggregate);
        Assert.Contains("groupWriter.Adapter is SqlPurchasePriceKeyCommand command",aggregate);
        Assert.Contains("command.IsIndependentSummaryNumericGroup || command.IsIndependentSummaryLaneScalar",aggregate);
        Assert.Contains("exactMixedGroupOrder && candidate.RootReservation is not null",aggregate);
        Assert.Contains("groupWriter.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} graph && ReferenceEquals(graph.Intent,groupWriter.Intent)",aggregate);
        Assert.Contains("ReferenceEquals(command.Intent,groupWriter.Intent)",aggregate);
        Assert.Contains("ReferenceEquals(candidate.Inputs,groupWriter.Intent.Changes)",aggregate);
        Assert.Contains("var groupWorkDrafts=OrdinaryEstimateMoneyOwner && SameContractBasis()",aggregate);
        Assert.Contains("drafts is [{AwaitStandaloneGroup:true}] && ExactGroupDraft(drafts[0])",aggregate);
        Assert.Contains("groupBurst.Accepted.Count==drafts.Length",aggregate);
        Assert.Contains("groupBurst.Accepted.All(a=>GroupWorkAccepted(groupBurst,a)",aggregate);
        Assert.Contains("ReferenceEquals(own.DisplayWriter,a.Command)",aggregate);
        var basis=aggregate[aggregate.IndexOf("bool SameContractBasis()",StringComparison.Ordinal)..
            aggregate.IndexOf("var tab = _acceptedCellTab;",StringComparison.Ordinal)];
        Assert.Contains("_publishedEstimateRevision == _serverRevision",basis);
        Assert.Contains("ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(owner, _scopedSummaryOwner)",basis);
        Assert.Contains("summaryCursor.IsCompletedContinuationOf(owner) && summaryCursor.Version == owner!.Version",basis);
        Assert.Contains("exact.Rows.Count==0",aggregate);
        Assert.Contains("groupWork.MatchesOwnedGroupComposition(exact.Rows.Keys)",aggregate);
        Assert.Contains("exact.Rows.Count==1 && exact.Rows.ContainsKey(native.Position)",aggregate);
        Assert.Contains("!SqlPositionNumericPolicy.RequiresUnsigned(groupWork.Field) || SqlServerCostSummary.UnsignedMaterialOwner(exactWriter,groupWorkContract)",aggregate);
        Assert.Contains("ProcurementIdentityKnown:true,ComponentCost:0m",aggregate);
        Assert.Contains("proved.UnionWith(exact.Rows.Keys)",aggregate);
        Assert.Contains("if(exactLeaves && proved.SetEquals(touched))groupWorkLeaves=touched;",aggregate);
        // The detached group leaf exposes its exact aggregate work rate
        // only through preview labels; unknown price masks the label.
        var salePreview = Source("EstimateView.CostSummary.SalePreview.cs");
        Assert.Contains("private SummaryRow? AggregateLeafRates => !UnknownPrice && GroupWorkLeaf(this) &&",salePreview);
        Assert.Contains("SummaryAggregateLabels.TryGetValue(this,out var label) && GroupWorkLeaf(label) ? label:null",salePreview);
        Assert.Contains("PreviewText(\"w_ucost\", AggregateLeafRates?.WorkCostText ?? WorkCostText)",salePreview);
        Assert.Contains("PreviewText(\"w_usell\", AggregateLeafRates?.WorkSellText ?? WorkSellText)",salePreview);
        Assert.Contains("if(GroupWorkLeaf(this))NotifyAggregateLeafRates();",aggregate);
        Assert.Contains("if(groupLeaf && (!GroupWorkLeaf(label) || label.PositionId!=row.PositionId ||",aggregate);
        Assert.Contains("label.SystemId!=row.SystemId || label.Name!=row.Name || label.Unit!=row.Unit",aggregate);
        Assert.Contains("row => slots[row] < grid.Items.Count && ReferenceEquals(grid.Items[slots[row]], row)",aggregate);
        Assert.Contains("groupWorkLeaves?.Contains(row.PositionId)==true && GroupWorkLeaf(row)",aggregate);
        Assert.Contains("HeaderRefs = !filtered && groupsResult is not null ? headerBuilder?.Finish(groupsResult,built.Count):null", projection);
        Assert.Contains("group!.ReusePositionTemplate(memberArray[i], records.Count - i, ref prior, token)", projection);
        Assert.Contains("group?.CanReusePositionTemplates(markKinds) == true", projection);
        var cache = Source("SummaryKpGroupProjection.cs");
        Assert.Contains("!ReferenceEquals(_members[i++], member)", cache);
        Assert.Contains("MemberIds = template.MemberIds.ToArray()", cache);
        Assert.Contains("_marks.SetEquals(marks)", cache);
        var main = Source("EstimateView.CostSummary.cs");
        Assert.Contains("_summaryPublishedKpGroups = result.KpGroups;", main);
        Assert.Contains("var baseline=result with {Rows=[],KpGroups=null,KpMembership=null,HeaderRefs=null};", main);
        Assert.Contains("ReferenceEquals(exactRowsSource,SummaryGrid.ItemsSource)", main);
        Assert.Contains("headerVisit==_summaryFeedVisit && headerLoad==_summaryLoadVersion", main);
        Assert.Contains("ReferenceEquals(headerOwner,_scopedCursor) && headerNonce==_scopedReadNonce", main);
        Assert.Contains("exactRowsGeneration==_summaryViewRestoreGeneration", main);
        Assert.Contains("ReferenceEquals(result.AmountSnapshot.Data,_costSummaryData)", main);
        Assert.Contains("refs.Count==SummaryGrid.Items.Count", main);
        var headers = Source("EstimateView.AddressedPurchaseCostTabs.cs");
        Assert.Contains("ReferenceEquals(cached.Items,items) && cached.Generation==generation", headers);
        Assert.Contains("cached.Visit==_summaryFeedVisit && cached.Load==_summaryLoadVersion", headers);
        Assert.Contains("ReferenceEquals(cached.Owner,_scopedCursor) && cached.Nonce==_scopedReadNonce", headers);
        Assert.Contains("_summaryPublishedKpGroups = null;", main);
        Assert.Contains("_summaryPublishedKpTemplateCount = 0;", main);
        Assert.Contains("result.KpGroups?.Values.Sum(group => (long)group.TemplateCount)", main);
        Assert.Contains("_summaryPublishedKpTemplateCount +", Source("EstimateView.xaml.cs"));
    }
}
