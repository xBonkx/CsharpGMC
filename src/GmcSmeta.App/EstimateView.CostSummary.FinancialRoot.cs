using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record CrossSummaryPainted(SummaryProjection Result,CostMissingPriceIndex Missing,SummaryProjectionOptions Options,
        IReadOnlyDictionary<long,CostSummaryGroupDelta> Deltas);
    internal sealed record CrossSummaryHeader(SummaryRow Header,SummaryRow Total,long SystemId,string Title,long[] Members,bool Collapsed,
        long[] MountedMembers,SummaryRow DetachedHeader,CostSummaryGroupDelta? Delta,
        IReadOnlyDictionary<long,SummaryKpGroupProjection> MountedGroups,SummaryKpMembership? MountedMembership)
    {
        internal int HeaderSlot { get; init; } = -1;
        internal int TotalSlot { get; init; } = -1;
    }
    internal sealed record CrossSummarySparse(SummaryProjection Projection,IReadOnlyDictionary<SummaryRow,SummaryRow> Labels,
        CostMissingPriceIndex Missing,IReadOnlyDictionary<long,CostSummaryGroupDelta> Deltas);
    private sealed record CrossSummaryFinancialFrame(CrossFinancialCostSource Source,CostSummaryData Data,SummaryProjection Baseline,
        SummaryRow Row,SummaryRow Paint,CrossSummaryPainted Projection,
        IReadOnlyDictionary<SummaryRow,SummaryRow> Labels,EstimateDeletePreview.RootSaleProjection Parent,Func<bool> Owner)
    {
        internal CrossFinancialProjectionPrefix<CrossSummarySparse> Prefix=new(
            new(Projection.Result,Labels,Projection.Missing,Projection.Deltas),Parent,1,Source.Ticket);
        internal SummaryProjectionOptions Options=>Projection.Options;
    }
    private sealed record CrossSummaryJoint(CrossSummaryFinancialFrame Frame,
        CrossFinancialProjectionPrefix<CrossSummarySparse> Before,CrossFinancialProjectionPrefix<CrossSummarySparse> After,
        CrossSummaryHeader Scope)
    {
        internal void Commit()=>CrossFinancialProjectionPrefix<CrossSummarySparse>.Commit(Frame.Source,ref Frame.Prefix,Before,After);
    }
    private CrossSummaryFinancialFrame? _crossSummaryFinancialFrame;

    private bool PublishCrossSummaryMoney(SummaryProjection projection,CostMissingPriceIndex missing,
        IReadOnlyDictionary<SummaryRow,SummaryRow> labels,ContractTotals? contract,Func<bool> owner)
    {
        if(SummaryGrid is not {} grid)return false;
        // The exact KP projection already owns these aggregate slots. Borrow
        // only that completed mounted index; never enumerate/build it on Enter.
        // The hint still checks the actual slot reference at every callback.
        IReadOnlyDictionary<SummaryRow,int>? slots=null;
        if(_summaryMode=="kp" && _summarySort=="kp" && ScopedSummaryUnfiltered &&
            _summaryAggregateBaseline is {} baseline && ReferenceEquals(baseline.AmountSnapshot.Data,_costSummaryData) &&
            _addressedSummaryHeaders.TryGetValue(baseline,out var headers) &&
            ReferenceEquals(headers.Items,grid.ItemsSource) && headers.Generation==_summaryViewRestoreGeneration &&
            headers.Visit==_summaryFeedVisit && headers.Load==_summaryLoadVersion &&
            ReferenceEquals(headers.Owner,_scopedCursor) && headers.Nonce==_scopedReadNonce &&
            headers.Rows.Count==grid.Items.Count)
            slots=headers.Rows.AggregateSlots;
        if(!PublishSummaryAggregateLabels(SummaryAggregateLabels,_summaryPaintedGroups,labels,owner,
            row=>ReferenceEquals(grid,SummaryGrid) && MountedSummaryAggregate(grid,row,slots?.GetValueOrDefault(row,-1)??-1,measure:true)))return false;
        _summaryDisplayMissing=missing;
        if(!PaintSummaryTileValues(projection,missing,publicationCurrent:owner,provisionalContract:contract))return false;
        if(owner())ShowSummaryMissingCaption();
        return owner();
    }

    private CrossSummaryHeader? CaptureCrossSummaryHeader(SummaryRow row,SummaryProjectionOptions options,bool completeCollapsedSystem=false)
    {
        if(SummaryGrid is not {} grid || _summaryAggregateBaseline is not {} baseline ||
            _summaryPublishedKpGroups is not {} groups ||
            MountedSummaryHeaders(baseline,grid,groups,_summaryViewRestoreGeneration,allowBuild:!completeCollapsedSystem) is not {} headers ||
            headers.Systems.GetValueOrDefault(row.SystemId) is not {SupplierGroupKey:null,MemberIds:{Length:>0}} header)return null;
        var slots=headers.Rows.AggregateSlots;
        var headerSlot=slots?.GetValueOrDefault(header,-1)??-1;
        var totalSlot=slots?.GetValueOrDefault(headers.Total,-1)??-1;
        if(!MountedSummaryAggregate(grid,header,headerSlot) || !MountedSummaryAggregate(grid,headers.Total,totalSlot))return null;
        // Aggregate baseline intentionally drops templates/membership. The
        // separate mounted publication owns both, tied to the same data/amounts
        // and exact accepted view predicate (as addressed Summary purchases).
        var member=_summaryPublishedKpMembership;
        var delta=_costSummaryData is {} data && ReferenceEquals(data,baseline.AmountSnapshot.Data) &&
            ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot) && member is not null &&
            ReferenceEquals(groups,member.Groups) &&
            member.Matches(MakeSummaryProjectionInput(data,_summarySearchIndex,_summaryLabels,options))
            ? groups.GetValueOrDefault(row.SystemId)?.CaptureMountedDelta(header):null;
        // The large membership is admissible only with the exact native
        // indexed group captured by the mounted projection, never a raised cap.
        // The group editor already proves the complete native selector. A
        // collapsed system needs its actual mounted header and exact delta,
        // never a fabricated physical member or an unindexed header scan.
        if(completeCollapsedSystem ? !ReferenceEquals(row,header) || !row.IsSystemHeader ||
                row.CollapseMark!="▸" || !options.CollapsedSystems.Contains(row.SystemId) || delta is null ||
                header.MemberIds.Length!=delta.Count :
            delta is not null ? !delta.Contains(row.PositionId) :
                header.MemberIds.Length>256 || !header.MemberIds.Contains(row.PositionId))return null;
        return new(header,headers.Total,header.SystemId,header.Name,
            header.MemberIds.Length<=256?header.MemberIds.ToArray():[],options.CollapsedSystems.Contains(header.SystemId),
            header.MemberIds,header with {},delta,groups,member){HeaderSlot=headerSlot,TotalSlot=totalSlot};
    }

    // The slot is only a hint from emission of this exact view. Recheck the
    // live WPF item across every synchronous callback; if moved, use the
    // original exact lookup. A value-equal replacement cannot inherit a paint.
    private static bool MountedSummaryAggregate(System.Windows.Controls.DataGrid grid,SummaryRow row,int slot,bool measure=false)
    {
        bool exact=(uint)slot < (uint)grid.Items.Count && ReferenceEquals(grid.Items[slot],row);
        using var sample=measure?GridEditInteraction.MeasureInputPhase(grid,exact?"summary_money_mounted_slot":"summary_money_indexof"):null;
        return exact || GridSelectionScope.IsCurrentRow(grid,row);
    }

    private bool CrossSummaryHeaderCurrent(CrossSummaryHeader scope,System.Windows.Controls.DataGrid grid)=>
        ReferenceEquals(scope.MountedGroups,_summaryPublishedKpGroups) &&
        ReferenceEquals(scope.MountedMembership,_summaryPublishedKpMembership) &&
        ReferenceEquals(scope.MountedMembers,scope.Header.MemberIds) &&
        MountedSummaryAggregate(grid,scope.Header,scope.HeaderSlot) && MountedSummaryAggregate(grid,scope.Total,scope.TotalSlot);

    // One exact affected system, with the same header formatter and exact
    // document amount snapshot. Advance only the native changed row and the
    // missing-price histogram, keeping the prior accepted system witness.
    internal static CrossSummarySparse? PrepareCrossSummarySparse(SummaryProjection previous,CostSummaryData next,
        CrossSummaryHeader scope,IReadOnlyDictionary<SummaryRow,SummaryRow>? priorLabels,
        CostMissingPriceIndex missing,IReadOnlyDictionary<long,CostSummaryGroupDelta>? priorDeltas,CancellationToken token,
        long? filteredWorkSystem=null)
    {
        if(previous.Filtered!=filteredWorkSystem.HasValue || !previous.AmountSnapshot.Exact ||
            CostRowPreview.TryGetChangedIndices(previous.AmountSnapshot.Data.Rows,next.Rows) is not {} changed ||
            CostSummaryAmounts.TryUpdateSnapshot(previous.AmountSnapshot,next,token) is not {Exact:true} amounts)return null;
        var labels=priorLabels is null?new Dictionary<SummaryRow,SummaryRow>(ReferenceEqualityComparer.Instance):
            new Dictionary<SummaryRow,SummaryRow>(priorLabels,ReferenceEqualityComparer.Instance);
        var deltas=priorDeltas is null?new Dictionary<long,CostSummaryGroupDelta>():new(priorDeltas);
        var delta=priorDeltas?.GetValueOrDefault(scope.SystemId)??scope.Delta;
        // Only the proved complete single-system work view may use a filtered
        // sparse prefix. Its visible amounts belong to the same group delta;
        // never substitute the whole document, the filtered caption or a scan.
        if(filteredWorkSystem is {} system && (system!=scope.SystemId || delta is null ||
            scope.Header.SystemId!=system || scope.Header.SupplierGroupKey is not null ||
            scope.MountedMembers.Length!=delta.Count || scope.MountedGroups.Count!=1 ||
            scope.MountedMembership?.Shown!=previous.Shown || !ReferenceEquals(scope.MountedMembership?.Groups,scope.MountedGroups) ||
            scope.MountedGroups.GetValueOrDefault(system)?.Delta is not {} mountedDelta || !ReferenceEquals(mountedDelta,scope.Delta) ||
            previous.Shown>=previous.AmountSnapshot.Data.Rows.Count || !ExactFilteredWorkAmounts(previous,delta) ||
            priorDeltas is {Count:>0} && (priorDeltas.Count!=1 || !priorDeltas.ContainsKey(system))))return null;
        if(delta is not null)
        {
            foreach(var i in changed)
            {
                token.ThrowIfCancellationRequested();
                var before=previous.AmountSnapshot.Data.Rows[i];var after=next.Rows[i];
                if(before.SystemId!=scope.SystemId || delta.TryAdvance(before,after) is not {} advanced ||
                    missing.TryAdvance(delta,before,after) is not {} updated)return null;
                delta=advanced;missing=updated;
            }
            deltas[scope.SystemId]=delta;
            labels[scope.Header]=SummaryRowWithGroupAmounts(scope.DetachedHeader with {},delta.Amounts,delta.Count);
        }
        else
        {
            // Retain the old bounded path when no exact removable proof
            // exists. No larger group or missing-flag change enters it.
            if(scope.Members.Length==0)return null;
            foreach(var i in changed)
                if(CostMissingPriceIndex.FlagsOf(previous.AmountSnapshot.Data.Rows[i])!=CostMissingPriceIndex.FlagsOf(next.Rows[i]))return null;
            var members=new List<SummaryRec>(scope.Members.Length);
            foreach(var id in scope.Members)
            {
                token.ThrowIfCancellationRequested();
                if(!CostRowPreview.TryGetUniqueById(next.Rows,id,SqlServerCostSummary.PreviewRowId,out var member) ||
                    member.SystemId!=scope.SystemId)return null;
                members.Add(ToRec(member));
            }
            labels[scope.Header]=SummaryRowFromGroup(scope.SystemId,null,scope.Title,members,AccumulateSummaryGroup(members),scope.Collapsed);
        }
        var a=amounts.Amounts;
        var visible=filteredWorkSystem.HasValue?delta!.Amounts:(SummaryGroupAccumulator?)null;
        var mc=visible?.MaterialCost??a.MaterialCost;var ms=visible?.MaterialSell??a.MaterialSell;
        var wc=visible?.WorkCost??a.WorkCost;var ws=visible?.WorkSell??a.WorkSell;
        var totalLabel=SetSummaryAmounts(new(),mc,ms,wc,ws);
        totalLabel.TotalCostText=SumText(visible.HasValue?mc+wc:a.TotalCost);
        totalLabel.TotalSellText=SumText(visible.HasValue?ms+ws:a.PositionSell);
        labels[scope.Total]=totalLabel;
        var projection=previous with {AmountSnapshot=amounts,MCost=mc,MSell=ms,WCost=wc,WSell=ws};
        return new(projection,labels,missing,deltas);
    }

    private static bool ExactFilteredWorkAmounts(SummaryProjection projection,CostSummaryGroupDelta delta) =>
        projection.Filtered && projection.Shown==delta.Count &&
        projection.MCost==delta.Amounts.MaterialCost && projection.MSell==delta.Amounts.MaterialSell &&
        projection.WCost==delta.Amounts.WorkCost && projection.WSell==delta.Amounts.WorkSell;

    // Both admission and paint use a single existing published native group.
    // The full indexed amount snapshot remains the actual document owner;
    // this is a read-only proof of a stable one-system display, not a writer.
    private CostSummaryGroupDelta? CurrentCompanyWorkFilteredGroup(long system,SummaryProjectionOptions? captured=null)
    {
        if(system<=0 || _doc.CompanyId is not >0 || !OrdinaryEstimateMoneyOwner ||
            _summaryMode!="kp" || _summarySort!="kp" || _summaryMissingOn ||
            !string.IsNullOrWhiteSpace(SummarySearch.Text) || _summarySelectedSystems.Count!=1 ||
            !_summarySelectedSystems.Contains(system) || !SummaryDisplayOwnerCurrent || _summaryReadOnlyShape ||
            _summaryProjection.IsPending || _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            _costSummaryData is not {} data || _summaryAggregateBaseline is not {Filtered:true} baseline ||
            !ReferenceEquals(baseline.AmountSnapshot.Data,data) || !ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot) ||
            baseline.Shown>=data.Rows.Count || SummaryFinancialIndex(baseline,data) is not {Exact:true} ||
            _summaryPublishedKpGroups is not {Count:1} groups || _summaryPublishedKpMembership is not {} member ||
            !ReferenceEquals(member.Groups,groups) || member.Shown!=baseline.Shown ||
            groups.GetValueOrDefault(system)?.Delta is not {} delta || !ExactFilteredWorkAmounts(baseline,delta))return null;
        var options=captured??CaptureSummaryProjectionOptions();
        if(!SummaryOptionsStillCurrent(options) || options.CollapsedSystems.Contains(system))return null;
        var input=MakeSummaryProjectionInput(data,_summarySearchIndex,_summaryLabels,options);
        return input.SystemIds is {Count:1} systems && systems.Contains(system) && member.Matches(input)?delta:null;
    }

    // Search matches name/system/supplier, not a numeric operand; name
    // order and a system selection are also stable for this physical input.
    // Missing-price membership and money order have their own view semantics.
    private static bool StableSummaryNumberView(string mode,string sort,bool missingOnly) =>
        mode=="kp" && sort is ("kp" or "name") && !missingOnly;

    // The AmountSnapshot is the full native data even in a filtered view.
    // Borrow only its completed index, not the filtered displayed aggregates.
    // Never use an equal-looking index from another visit or create one on Enter.
    internal static CostSummaryAmounts.Snapshot? SummaryFinancialIndex(SummaryProjection? projection,CostSummaryData data) =>
        projection is {IndexedAmounts:{} seed} && (!projection.Filtered || projection.Shown<data.Rows.Count) &&
        ReferenceEquals(projection.AmountSnapshot.Data,data) &&
        ReferenceEquals(CostSummaryAmounts.PreparedIndex(projection.AmountSnapshot),seed) ? seed : null;

    // Display-only lookup: the immutable index contains the original row objects.
    // Publication, cursor, journal and draft ownership checks still use the real data.
    private CostSummaryData SummaryDisplayLookup(CostSummaryData data) =>
        SummaryFinancialIndex(_summaryAggregateBaseline,data)?.Data ?? data;

    private CrossFinancialRootPaint? PrepareSummaryCrossFinancialRootPaint(CrossFinancialCostSource source)
    {
        if(_crossSummaryFinancialFrame is not null || _visibleEstimateMode!="summary" || !SummaryPanel.IsVisible ||
            _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered ||
            _costSummaryData is not {} data || _summaryAggregateBaseline is not {} baseline || baseline.Filtered ||
            !ReferenceEquals(data,baseline.AmountSnapshot.Data) || !ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot) ||
            SummaryGrid is not {ItemsSource:{} items} grid || _summaryPublishedKpGroups is not {} groups ||
            MountedSummaryHeaders(baseline,grid,groups,_summaryViewRestoreGeneration) is not {} mounted)return null;
        var seed=SummaryFinancialIndex(baseline,data);
        var display=seed?.Data??data;
        if(!CostRowPreview.TryGetUniqueById(display.Rows,source.Ticket.Position,SqlServerCostSummary.PreviewRowId,out var native) ||
            native is not {ProcurementIdentityKnown:true,Fact:false,FactPrice:null,Kids:false,Work:false} ||
            native.NativeProcurementId!=source.Ticket.Before.ProcurementId ||
            !CrossFinancialAmountMatches(source.Ticket.Before.Quantity,native.Qty,true) ||
            !CrossFinancialAmountMatches(source.Ticket.Before.Sale.Price,native.UPrice,true) ||
            !CrossFinancialAmountMatches(source.Ticket.Before.Plan.Price,native.Plan,false) ||
            mounted.Positions.GetValueOrDefault(native.Id) is not
                {MemberIds:[var id],Kind:"pos",IsWork:false,IsFact:false,HasKids:false} row || id!=native.Id ||
            !GridSelectionScope.IsCurrentRow(grid,row) ||
            row.SystemId!=native.SystemId || row.Name!=native.Name || row.Unit!=native.Unit ||
            row.QtyRaw!=NumberText.QtyText(native.Qty) || row.PriceUnitRaw!=SummaryMoneyDisplay.Unit(native.UPrice,false,true).Raw ||
            row.CostUnitRaw!=SummaryMoneyDisplay.Unit(native.UCost,false,false,forceMissing:native.NoCost).Raw)return null;
        var money=SqlServerCostSummary.PreparedMoneyRows(data with {Rows=[native]},[id],[source.Ticket.Change]);
        if(!money.TryGetValue(id,out var post))return null;
        var visit=_summaryFeedVisit;var load=_summaryLoadVersion;var filter=_summaryTransportFilterVersion;
        var generation=_summaryViewRestoreGeneration;var options=CaptureSummaryProjectionOptions();
        var cursor=_scopedSummaryCursor;var seen=_summaryFeedObserved;var kinds=_summaryFeedKinds;
        var cache=CaptureSummaryPreparationCache();var plans=_scopedSummaryPlans;var missing=_summaryMissingIndex;
        var scope=CaptureCrossSummaryHeader(row,options);
        var sparsePaint=SummaryRowFromRec(ToRec(post),options.MarkKinds,row.IsOdd,row.IsIndented);
        SummaryRow? paint=null;CrossSummaryFinancialFrame? frame=null;
        bool linked=false,retired=false;
        bool Owner()=>!retired && CrossFinancialSourceCurrent(source) && !_detached &&
            _visibleEstimateMode=="summary" && SummaryPanel.IsVisible && _summaryMode=="kp" &&
            visit==_summaryFeedVisit && load==_summaryLoadVersion && generation==_summaryViewRestoreGeneration &&
            filter==_summaryTransportFilterVersion && SummaryOptionsStillCurrent(options) && SummaryDisplayOwnerCurrent &&
            !_summaryReadOnlyShape && !_summarySupplierDialogOpen && !_summaryProjection.IsPending &&
            !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
            ReferenceEquals(source.Tab,_scopedSummaryFinancial) && ReferenceEquals(cursor,_scopedSummaryCursor) &&
            ReferenceEquals(cursor,_summaryFeedBasis) && ReferenceEquals(seen,_summaryFeedObserved) &&
            ReferenceEquals(kinds,_summaryFeedKinds) && ReferenceEquals(plans,_scopedSummaryPlans) &&
            ReferenceEquals(missing,_summaryMissingIndex) && ReferenceEquals(data,_costSummaryData) && ReferenceEquals(baseline,_summaryAggregateBaseline) &&
            ReferenceEquals(grid,SummaryGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            GridSelectionScope.IsCurrentRow(grid,row) && (scope is null || CrossSummaryHeaderCurrent(scope,grid)) &&
            (!linked || row.OwnsCrossFinancialMoney(paint!));
        bool Current()=>frame is not null && ReferenceEquals(frame,_crossSummaryFinancialFrame) && Owner() &&
            ReferenceEquals(_summaryDisplayMissing,frame.Prefix.View.Missing) &&
            frame.Prefix.View.Labels.All(p=>SummaryAggregateLabels.TryGetValue(p.Key,out var value) && ReferenceEquals(value,p.Value));
        void Complete(PendingCellOutcome outcome)
        {
            retired=true;
            if(ReferenceEquals(_crossSummaryFinancialFrame,frame))_crossSummaryFinancialFrame=null;
            if(paint is not null && row.OwnsCrossFinancialMoney(paint))row.LinkMoney(null);
            if(ReferenceEquals(data,_costSummaryData) && ReferenceEquals(baseline,_summaryAggregateBaseline) && visit==_summaryFeedVisit)
            {
                _summaryMoneyRequest.Cancel();
                ClearSummaryAggregateLabels();
                PaintSummaryTileValues(baseline,_summaryMissingIndex);
                ShowSummaryMissingCaption();
            }
        }
        var result=new CrossFinancialRootPaint(Current,Complete,Owner);
        if(!Owner())return null;
        _=Build();
        return result;

        async Task Build()
        {
            using var request=_summaryMoneyRequest.Begin();
            try
            {
                var parentTask=PrepareCrossFinancialParent(source,request.Token);
                var costTask=Task.Run(()=>
                {
                    var token=request.Token;
                    if(SqlServerCostSummary.OverlaySummaryMoney(display,[money],CostMissingPrice.None,out var same,token) is not {} next ||
                        !same)return (Data:(CostSummaryData?)null,Sparse:(CrossSummarySparse?)null);
                    // The existing amount snapshot and group use exact native
                    // row deltas. Only document scalars await the shared KP
                    // task; they do not require a second row calculation.
                    var basis=seed is null?baseline:baseline with {AmountSnapshot=seed};
                    return (Data:next,Sparse:scope is null?null:PrepareCrossSummarySparse(basis,next,scope,null,missing,null,token));
                },request.Token);
                await Task.WhenAll(parentTask,costTask);
                var computed=await costTask;
                if(await parentTask is not {} parent || computed.Data is not {} next ||
                    !request.IsCurrent || !Owner())return;
                next=next with {DocumentTotals=parent.Document.Totals,SmrContract=parent.Document.Totals.Smr,Origin=null};
                CrossSummaryPainted projection;
                IReadOnlyDictionary<SummaryRow,SummaryRow> labels;
                if(computed.Sparse is {} sparse &&
                    CostSummaryAmounts.TryUpdateSnapshot(sparse.Projection.AmountSnapshot,next,request.Token) is {Exact:true} amounts)
                {
                    projection=new(sparse.Projection with {AmountSnapshot=amounts},sparse.Missing,options,sparse.Deltas);
                    labels=sparse.Labels;
                    paint=sparsePaint;
                    StartupTrace.Mark("cross_financial_summary_sparse_source");
                }
                else
                {
                    // A missing-price flag or unsupported affected group
                    // still uses the established full background projection.
                    var full=await Task.Run(()=>PrepareSummaryProjection(next,options,request.Token,cache),request.Token);
                    if(!request.IsCurrent || !Owner() || !full.Result.AmountSnapshot.Exact)return;
                    var byIdentity=full.Result.Rows.ToDictionary(SummaryRowSequence.Identity,StringComparer.Ordinal);
                    if(!byIdentity.TryGetValue(SummaryRowSequence.Identity(row),out paint))return;
                    var live=grid.Items.OfType<SummaryRow>().Where(r=>r.IsTotalRow ||
                        r.IsSystemHeader && r.MemberIds.Contains(id)).ToArray();
                    if(live.Length!=2 || live.Any(r=>!byIdentity.ContainsKey(SummaryRowSequence.Identity(r))))return;
                    var fullLabels=new Dictionary<SummaryRow,SummaryRow>(ReferenceEqualityComparer.Instance);
                    foreach(var header in live)fullLabels.Add(header,byIdentity[SummaryRowSequence.Identity(header)]);
                    labels=fullLabels;projection=new(full.Result,full.Missing,full.Options,
                        full.Result.KpGroups?.GetValueOrDefault(row.SystemId)?.Delta is {} exactGroup ?
                            new Dictionary<long,CostSummaryGroupDelta>{{row.SystemId,exactGroup}} : new Dictionary<long,CostSummaryGroupDelta>());
                }
                row.LinkMoney(paint);linked=true;
                if(!Owner() || !PublishCrossSummaryMoney(projection.Result,projection.Missing,labels,parent.Document.Totals,Owner))return;
                frame=new(source,data,baseline,row,paint,projection,labels,parent,Owner);
                _crossSummaryFinancialFrame=frame;
                if(Current())
                {
                    StartupTrace.Mark("cross_financial_summary_source_exact");
                    CrossFinancialRootPaintReady(source.Burst,result);
                }
            }
            catch(OperationCanceledException) when(request.Token.IsCancellationRequested){}
            catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
        }
    }

    // A distinct next edit advances the existing exact system/total witness,
    // retaining every preceding system label and missing-price delta.
    private CrossSummaryJoint? PrepareCrossSummaryJoint(CrossSummaryFinancialFrame frame,SummaryRow row,CostSummaryRow native,
        IReadOnlyDictionary<long,CostSummaryRow> images,SqlFinancialGraphCommand.FinancialRootSeries.Reservation ticket)
    {
        if(!ReferenceEquals(frame,_crossSummaryFinancialFrame) || !frame.Owner() || native.Id!=ticket.Position ||
            row.PositionId!=native.Id || !GridSelectionScope.IsCurrentRow(SummaryGrid,row) ||
            !images.ContainsKey(native.Id) || CaptureCrossSummaryHeader(row,frame.Options) is not {} scope)return null;
        var prior=frame.Prefix;
        // A projected label with no exact removable delta may have used the
        // bounded full fallback. Never take that system's older native delta
        // for its next distinct member, regardless of which input touched it.
        if(prior.View.Labels.ContainsKey(scope.Header) && !prior.View.Deltas.ContainsKey(scope.SystemId))
            scope=scope with {Delta=null};
        var advanced=prior.Prepare(frame.Source,ticket,(view,parent)=>
        {
            if(SqlServerCostSummary.OverlaySummaryMoney(view.Projection.AmountSnapshot.Data,[images],CostMissingPrice.None,
                out var same,default) is not {} next || !same)return null;
            next=next with {DocumentTotals=parent.Document.Totals,SmrContract=parent.Document.Totals.Smr,Origin=null};
            return PrepareCrossSummarySparse(view.Projection,next,scope,view.Labels,view.Missing,view.Deltas,default);
        });
        return advanced is not null ? new(frame,prior,advanced,scope):null;
    }

    private sealed record SummaryFinancialRootOffer(ScopedFinancialBasis Basis,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> Plans,SqlMaterialMarkupOriginal Operand,
        CostSummaryData Data,CostSummaryRow Native,SqlFinancialGraphCommand.FinancialRootSeries.Reservation? Previous,
        CostGroupLane? GroupLane=null,string? GroupLiteral=null,SummaryGroupNativeSource? SameQuantitySource=null);

    private sealed record CostCurrentSummaryQuantityRole(ScopedFinancialBasis Financial,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> Plans,SqlMaterialMarkupOriginal Operand,
        CostSummaryData Data,CostSummaryRow Native)
    {
        internal bool Matches(CostCurrentSummaryQuantityRole? other) => other is not null &&
            ReferenceEquals(Financial,other.Financial) && ReferenceEquals(Plans,other.Plans) &&
            ReferenceEquals(Operand,other.Operand) && ReferenceEquals(Data,other.Data) && ReferenceEquals(Native,other.Native);
    }

    // Same exact current-cost admission as the selected sale/plan writer,
    // but no parent FIFO lease and no generic formula/area quantity fallback.
    private CostCurrentSummaryQuantityRole? CostCurrentSummaryQuantity(SummaryRow row,string column,EstimateDocument estimate)
    {
        if(column!="qty" || estimate.Locked || !ScopedSummaryInputReady(estimate) ||
            _scopedWritePending || _scopedConfirmedReadback is not null || _inputReadback is not null ||
            _financialRootPassive is not null || _scopedReadNonce is not {} nonce ||
            _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered || !SummaryDisplayOwnerCurrent ||
            _summarySalePreviewOwner is not null || _summaryMoneyDrafts.Count!=0 || _summaryPaintedGroups.Count!=0 ||
            row is not {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,
                SupplierGroupKey:null,SupplierMixed:false,MemberIds:[var id]} || id<=0 || id!=row.PositionId ||
            !SummaryRowMounted(row) || _scopedEstimateIdentity is not {} identity ||
            !identity.Rows.TryGetValue(id,out var parentRow) || SqlEstimateIdentityOriginal.Summary(parentRow) ||
            identity.HasChildren(id) || _scopedSummaryNumbers?.Numbers.ContainsKey((id,"qty"))==true ||
            _scopedSummaryCursor is not {IsPartial:false} cursor || _scopedSummaryFinancial is not {} cost ||
            !CostCurrentPriceOwner(cost,cursor,_scopedCursor,_summaryFeedObserved,_summaryFeedBasis,_summaryFeedObserved,
                _summaryFeedKinds,nonce,_sqlConnectionString,_scopedSession) ||
            _costSummaryData is not {} data ||
            !CostRowPreview.TryGetUniqueById(SummaryDisplayLookup(data).Rows,id,SqlServerCostSummary.PreviewRowId,out var native) ||
            native is not {ProcurementIdentityKnown:true,NativeProcurementId:>0,Fact:false,FactPrice:null,Kids:false,Work:false,
                NativeComponents:{Complete:true,Count:0}} ||
            native.SystemId!=row.SystemId || native.Name!=row.Name || native.Unit!=row.Unit || native.Supplier!=row.SupplierRaw ||
            NumberText.QtyText(native.Qty)!=row.QtyRaw || SummaryMoneyDisplay.Unit(native.UPrice,false,true).Raw!=row.PriceUnitRaw ||
            SummaryMoneyDisplay.Unit(native.UCost,false,false,forceMissing:native.NoCost).Raw!=row.CostUnitRaw ||
            native.Plan!=native.UCost || _scopedSummaryPlans is not {} plans || !plans.TryGetValue(id,out var operand) ||
            cost.FinancialRoots is not {} series || !series.Operands.TryGetValue(id,out var proved) ||
            !ReferenceEquals(operand,proved) || !series.CanReserve(cost.Original,id,"qty") ||
            operand.ProcurementId!=native.NativeProcurementId || operand.Fact.Value is not null ||
            operand.Plan.Identity.SystemId!=native.SystemId || (operand.Plan.Identity.Name.Value as string??"")!=native.Name ||
            (operand.Plan.Identity.Unit.Value as string??"")!=native.Unit || SummaryPlanDisplay(operand.Plan.Price)!=native.Plan ||
            native.NativeReadValues?.SalePair is not {} raw || !operand.Sale.Price.MatchesNative(raw.Price) ||
            operand.Quantity?.MatchesNative(raw.Qty)!=true ||
            native.NativeCostValues is not {SupplierKnown:true} costs || !costs.MatchesBefore("purchase_price",operand.Plan.Price) ||
            !costs.MatchesBefore("cost_price",operand.Fact) ||
            SqlFormulaKeyEvidence.Read(operand.Plan.Formulas,"qty").Value is not null)return null;
        return new(cost,plans,operand,data,native);
    }

    // Same quantity remains a physical native row, never a one-member group
    // writer. The two already published native roles and complete normalized
    // selector independently prove that this owner is vacant and unrelated.
    private SummaryGroupNativeSource? SummarySameVacantNumericSource(SummaryRow row,bool singleton,string field)
    {
        // File-backed startup diagnostics are intentionally not used on the
        // Dispatcher; the opt-in live trace is buffered and records fixed names.
        SqlEstimateIdentityOriginal identity;CostSummaryData data;SummaryGroupNativeSource source;
        using(StartupTrace.LiveMeasure("ui_input_SummaryGrid_same_vacant_capture_source"))
        {
            if(_summarySort!="kp" || _financialRootPassive is not null || row.SupplierMixed || row.SupplierRaw.Length!=0 ||
                (singleton?field!="qty":!CostGroupMaterialField(field)) ||
                _scopedEstimateIdentity is not {} nativeIdentity || _costSummaryData is not {} nativeData ||
                CaptureSummaryGroupNativeSource(nativeIdentity,row,nativeData,singleton) is not {} captured ||
                captured.Parent.Original.Graph.HasOtherContract || captured.Writer.Original.Graph.HasOtherContract)return null;
            identity=nativeIdentity;data=nativeData;source=captured;
        }
        CostSummaryRow[] members;
        using(StartupTrace.LiveMeasure("ui_input_SummaryGrid_same_vacant_members_total"))
        {
            if(SqlSummarySameNumericSelection.CompleteVacantMembers(identity,data,row.MemberIds,row.Name,row.Unit) is not {} verified)return null;
            members=verified;
        }
        using var typed=StartupTrace.LiveMeasure("ui_input_SummaryGrid_same_vacant_typed_operands");
        foreach(var native in members)
        {
            var id=native.Id;var raw=identity.Rows[id];
            if(!source.Writer.FinancialRoots!.CanReserve(source.Writer.Original,id,field) ||
                !source.Parent.FinancialRoots!.CanReserve(source.Parent.Original,id,field) ||
                !source.Writer.FinancialRoots.Operands.TryGetValue(id,out var operand) ||
                !source.Parent.FinancialRoots.Operands.TryGetValue(id,out var parent) ||
                !SqlFinancialGraphCommand.SameFinancialRootOperands(parent,operand,requireWorkPrice:false) ||
                !SameFinancialRootNativeParent(source.Writer,id,exactAbsentProcurement:true) ||
                operand.ProcurementId is not null || operand.Fact.Value is not null ||
                operand.Plan.Identity.SystemId!=raw.System || !operand.Plan.Identity.Name.Equals(raw.Name) ||
                !operand.Plan.Identity.Unit.Equals(raw.Unit) || !operand.Plan.Identity.CatalogId.Equals(raw.Catalog) ||
                !operand.Plan.Formulas.Equals(raw.Formulas) || operand.Quantity?.Equals(raw.Quantity)!=true ||
                native.NativeSaleValues is not {} sale || !sale.MatchesSaleBefore("qty",raw.Quantity) ||
                !sale.MatchesSaleBefore("price",operand.Sale.Price) || native.NativeCostValues is not {SupplierKnown:true,SupplierId:null} costs ||
                !costs.MatchesBefore("purchase_price",operand.Plan.Price) || !costs.MatchesBefore("cost_price",operand.Fact))return null;
        }
        return source with {VacantMembers=members};
    }

    // The existing scalar series/writer already owns a retained positive
    // procurement and SQL NULL fact. Admit only the separately captured
    // complete positive Same role, never infer it from supplier text.
    private SummaryGroupNativeSource? SummarySameRetainedNumericSource(SummaryRow row,bool singleton,string field,
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation? retainedTicket=null)
    {
        // Each independent Same quantity proves its own metadata. Reverse
        // promotion must reprove the single prior issued quantity token.
        bool sourceOnlyQuantity=singleton && field=="qty" &&
            (retainedTicket is null ?
                SummarySameQuantityPrefix(row.PositionId) ||
                _scopedCellBurst is {SummaryGroupLane:{RetainedSameSuppliers:not null} lane} &&
                lane.Reservations.FirstOrDefault() is {Key.Mode:SqlCostGroupMode.Same,Field:"price",
                    SameNumericSource:{RetainedSuppliers:not null}} && lane.Owner() :
                retainedTicket is {SameSourceQuantity:not null,Field:"qty",Previous:null} &&
                retainedTicket.Position==row.PositionId &&
                _scopedCellBurst is {GroupLane:null,Arrival:null,FinancialRootBasis:{} reverseBasis,
                    FinancialReservations:{Count:1} prior,FinancialTextReservations:{Count:0}} &&
                ReferenceEquals(reverseBasis,_scopedSummaryFinancial) && ReferenceEquals(prior[0],retainedTicket));
        if(_summarySort!="kp" || _financialRootPassive is not null || row.SupplierMixed || row.SupplierRaw.Length==0 ||
            (singleton?field!="qty":field!="price") ||
            _scopedEstimateIdentity is not {} identity || _costSummaryData is not {} data ||
            _scopedSummarySuppliers is not {} suppliers ||
            CaptureSummaryGroupNativeSource(identity,row,data,singleton) is not {} source ||
            source.Parent.Original.Graph.HasOtherContract || source.Writer.Original.Graph.HasOtherContract ||
            SqlSummarySameNumericSelection.CompleteRetainedMembers(identity,data,row.MemberIds,row.Name,row.Unit,row.SupplierRaw,suppliers,
                sourceOnlyQuantity:sourceOnlyQuantity) is not {} members)
            return null;
        using var typed=StartupTrace.LiveMeasure("ui_input_SummaryGrid_same_retained_typed_operands");
        foreach(var native in members)
        {
            var id=native.Id;var raw=identity.Rows[id];
            if(native.NativeProcurementId is not >0 ||
                !source.Writer.FinancialRoots!.CanReserve(source.Writer.Original,id,field) ||
                !source.Parent.FinancialRoots!.CanReserve(source.Parent.Original,id,field) ||
                !source.Writer.FinancialRoots.Operands.TryGetValue(id,out var operand) ||
                !source.Parent.FinancialRoots.Operands.TryGetValue(id,out var parent) ||
                !SqlFinancialGraphCommand.SameFinancialRootOperands(parent,operand,requireWorkPrice:false) ||
                !SameFinancialRootNativeParent(source.Writer,id) ||
                source.Writer.Original.IndependentCompanyQuantities?.Contains(id)!=false ||
                source.Parent.Original.IndependentCompanyQuantities?.Contains(id)!=false ||
                operand.ProcurementId!=native.NativeProcurementId || parent.ProcurementId!=native.NativeProcurementId ||
                operand.Fact.Value is not null || parent.Fact.Value is not null ||
                operand.Plan.Identity.SystemId!=raw.System || !operand.Plan.Identity.Name.Equals(raw.Name) ||
                !operand.Plan.Identity.Unit.Equals(raw.Unit) || !operand.Plan.Identity.CatalogId.Equals(raw.Catalog) ||
                !operand.Plan.Formulas.Equals(raw.Formulas) || operand.Quantity?.Equals(raw.Quantity)!=true ||
                native.NativeSaleValues is not {} sale || !sale.MatchesSaleBefore("qty",raw.Quantity) ||
                !sale.MatchesSaleBefore("price",operand.Sale.Price) || native.NativeCostValues is not {SupplierKnown:true,SupplierId:>0} costs ||
                !costs.MatchesBefore("purchase_price",operand.Plan.Price) || !costs.MatchesBefore("cost_price",operand.Fact) ||
                operand.WorkCost is not {} wc || operand.WorkSell is not {} ws ||
                !costs.MatchesBefore("work_cost",wc) || !costs.MatchesBefore("work_sell",ws))return null;
            // The scalar writer retains the exact qty formula map. Price
            // selectors still require their own separate literal proof.
            try {if(SqlFormulaKeyEvidence.Read(raw.Formulas,field).Value is not null && !singleton)return null;}
            catch(System.IO.InvalidDataException){return null;}
        }
        var metadataIdentity=sourceOnlyQuantity && members is [var physical] &&
            !Area.EmptyExtra(identity.Rows[physical.Id].Extra.Value as string)?identity:null;
        return ReferenceEquals(suppliers,_scopedSummarySuppliers)?source with {RetainedSuppliers=suppliers,RetainedMembers=members,
            SourceOnlyQuantityIdentity=metadataIdentity}:null;
    }

    private bool SummarySameQuantityPrefix(long id)
    {
        if(_scopedCellBurst is not {} burst)return !_scopedWritePending && _scopedConfirmedReadback is null;
        // Independent same-mode quantities use the existing typed scalar FIFO.
        // No labels, same-root repeat, cross-tab or group-to-scalar fallback.
        return burst is {FinancialRootBasis:not null,GroupLane:null,Arrival:null,FinancialTextReservations:{Count:0},
                FinancialReservations:{Count:>0} slots,CompanyRows:{} touched} && !touched.Contains(id) &&
            touched.Count==slots.Count && touched.SetEquals(slots.Select(s=>s.Position)) &&
            slots.All(s=>s.Field=="qty" && s.Previous is null && s.Before.ProcurementId==s.After.ProcurementId &&
                s.Before.Fact.Value is null && s.After.Fact.Value is null);
    }

    // These are retained objects from the actual independent source proof,
    // not newly constructed rows. The positive group anchors the supplier
    // publication without lending its procurement role to a vacant scalar.
    private CostSummaryRow[]? ForwardSameMoneyRows(SummaryGroupNativeSource source,
        ScopedFinancialBasis basis,IReadOnlyList<long> ids)
    {
        if(!ReferenceEquals(source.Writer,basis) || !ReferenceEquals(source.Parent,_scopedEstimateFinancial) ||
            !ReferenceEquals(source.Display,_summaryPublishedAmounts) || source.Generation!=_summaryViewRestoreGeneration ||
            !ReferenceEquals(basis,_scopedSummaryFinancial) || !ReferenceEquals(source.Display,_summaryAggregateBaseline?.AmountSnapshot) ||
            source.SourceOnlyQuantityIdentity is {} metadata &&
                (source.RetainedSuppliers is null || ids.Count!=1 || !ReferenceEquals(metadata,_scopedEstimateIdentity)))
            return null;
        bool retained=source.RetainedSuppliers is not null;
        var rows=retained?source.RetainedMembers:source.VacantMembers;
        if(rows is null || rows.Length!=ids.Count || !rows.Select(r=>r.Id).SequenceEqual(ids.Order()) ||
            (retained ? source.VacantMembers is not null || !ReferenceEquals(source.RetainedSuppliers,_scopedSummarySuppliers) :
                source.RetainedMembers is not null) ||
            rows.Any(r=>retained ? r.NativeProcurementId is not >0 ||
                basis.Original.IndependentCompanyQuantities?.Contains(r.Id)!=false ||
                source.Parent.Original.IndependentCompanyQuantities?.Contains(r.Id)!=false :
                r.NativeProcurementId is not null ||
                basis.Original.IndependentCompanyQuantities?.Contains(r.Id)!=true ||
                source.Parent.Original.IndependentCompanyQuantities?.Contains(r.Id)!=true))return null;
        return rows;
    }

    private bool TryProjectSameQuantity(SummaryGroupNativeSource source,ScopedFinancialBasis basis,CostSummaryRow native,
        string input,out SqlFinancialGraphCommand.FinancialRootSeries.Reservation? ticket)
    {
        ticket=null;
        return basis.FinancialRoots is {} roots && (source.SourceOnlyQuantityIdentity is null
            ? roots.TryProjectSummaryQuantity(basis.Original,native.Id,input,out ticket)
            : TryProjectSummarySourceQuantity(source,basis,native,input,out ticket)) && ticket is not null &&
            SameQuantityChange(source,basis,ticket,native) is not null;
    }

    private bool TryProjectSummarySourceQuantity(SummaryGroupNativeSource source,ScopedFinancialBasis basis,
        CostSummaryRow native,string input,out SqlFinancialGraphCommand.FinancialRootSeries.Reservation? ticket)
    {
        ticket=null;
        return basis.FinancialRoots is {} roots && source.SourceOnlyQuantityIdentity is {} metadata &&
            ReferenceEquals(metadata,_scopedEstimateIdentity) && ReferenceEquals(source.Writer,basis) &&
            source.RetainedMembers is [var member] && ReferenceEquals(member,native) &&
            source.RetainedSuppliers is {} retained && ReferenceEquals(retained,_scopedSummarySuppliers) &&
            retained.TryGetValue(native.Id,out var witness) &&
            roots.TryProjectSummarySourceQuantity(basis.Original,metadata,native.Id,input,native,witness,out ticket);
    }

    private SqlWriteChange? SameQuantityChange(SummaryGroupNativeSource source,ScopedFinancialBasis basis,
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation token,CostSummaryRow native)
    {
        if(basis.FinancialRoots is not {} roots || ForwardSameMoneyRows(source,basis,[token.Position]) is not [var member] ||
            !ReferenceEquals(member,native) ||
            (source.SourceOnlyQuantityIdentity is {} metadata ?
                !roots.OwnsSummarySourceQuantityMetadata(basis.Original,token,metadata) : token.SameSourceQuantity is not null))return null;
        return source.RetainedSuppliers is {} suppliers
            ? suppliers.TryGetValue(token.Position,out var witness)
                ? SqlSummarySamePendingMoney.RetainedQuantityLiteral(basis.Original,roots,token,native,witness,allowFormula:true):null
            : SqlSummarySamePendingMoney.QuantityLiteral(basis.Original,roots,token,allowFormula:true);
    }

    // Positive group FIRST only. The reverse lane has a scalar at slot zero
    // and cannot enter this forward path. Require each previously issued
    // qty's actual sealed literal role before lending another editor.
    private bool ForwardRetainedSameQuantityAvailable(CostGroupLane lane,ScopedFinancialBasis basis,
        SummaryGroupNativeSource next,long id)
    {
        if(lane.RetainedSameSuppliers is not {} suppliers || !ReferenceEquals(suppliers,_scopedSummarySuppliers) ||
            lane.Reservations.Count==0 || lane.Reservations[0] is not
                {Key.Mode:SqlCostGroupMode.Same,Field:"price",FinancialReservation:null,SummaryMarkup:false,
                    OrderedMaterialRate:true,SummaryMissingMayChange:false,Row:SummaryRow merged,
                    SameNumericSource:{RetainedSuppliers:{} firstSuppliers} anchor} first ||
            !ReferenceEquals(firstSuppliers,suppliers) || !SummaryMountedAt(merged,first.SummarySlot) ||
            !first.MemberIds.SequenceEqual(merged.MemberIds) || ForwardSameMoneyRows(anchor,basis,first.MemberIds) is not {} group ||
            ForwardSameMoneyRows(next,basis,[id]) is not [var candidate] ||
            basis.FinancialRoots?.Operands.TryGetValue(id,out var operand)!=true)return false;
        var tail=new List<CostSummaryRow>(lane.Reservations.Count);
        foreach(var slot in lane.Reservations.Skip(1))
        {
            if(slot is not {Key:null,Field:"qty",FinancialReservation:{} token,SameNumericSource:{} own,
                    MemberIds:[var position],RefusedBeforeTicket:false,Row:SummaryRow physical} ||
                !SummaryMountedAt(physical,slot.SummarySlot) || !slot.MemberIds.SequenceEqual(physical.MemberIds) ||
                !ReferenceEquals(slot.FinancialBasis,basis) || token.Position!=position || token.Input!=slot.Input ||
                ForwardSameMoneyRows(own,basis,slot.MemberIds) is not [var old] ||
                SameQuantityChange(own,basis,token,old) is null)return false;
            tail.Add(old);
        }
        tail.Add(candidate);
        return SqlSummarySameNumericSelection.DisjointForwardSameProcurements(suppliers,group,tail);
    }

    // Existing material System A -> independent physical B, or a complete
    // ordinary company Same material selector -> a truly vacant singleton qty.
    private CostGroupLane? SummaryCompanyMaterialGroupRoot(SummaryRow row,string? field,bool readingOwn,SummaryGroupNativeSource? sameQuantity)
    {
        bool same=sameQuantity is not null && field=="qty" && _summaryMode=="same";
        if(field is null || _doc.CompanyId is not >0 || !OrdinaryEstimateMoneyOwner || _financialRootPassive is not null ||
            (!same && _summaryMode!="kp") || _summarySort!="kp" || !ScopedSummaryUnfiltered ||
            row is not {Kind:"pos",IsTransport:false,HasKids:false,MemberIds:[var id]} || id!=row.PositionId ||
            _scopedCellBurst is not {SummaryGroupLane:{CompanyBasis:{} basis} lane} burst ||
            !ReferenceEquals(basis,_scopedSummaryFinancial) || same && (!ReferenceEquals(sameQuantity!.Writer,basis) ||
                (lane.RetainedSameSuppliers is not null ? !ForwardRetainedSameQuantityAvailable(lane,basis,sameQuantity,id) :
                    sameQuantity.RetainedSuppliers is not null)) || !lane.Owner() ||
            lane.Reservations.Any(r=>r.Key is {} key &&
                ((same ? key.Mode!=SqlCostGroupMode.Same || key.Matches(row.SystemId,row.Name,row.Unit) :
                    key.Mode!=SqlCostGroupMode.System || key.System==row.SystemId) || r.SummaryMissingMayChange)) ||
            !CompanyCostGroupScalarLaneAvailable(burst,"summary",basis,id,field,readingOwn))return null;
        return FinancialRootScalarNativeReady(id,basis,field)?lane:null;
    }

    // In Same mode only independent singleton labels may borrow this typed
    // financial FIFO. Group rates, numeric reservations, repeated physical
    // IDs and accepted groups have different display/dependency proofs.
    private bool SameCostSingletonLabelPrefix(long id)
    {
        if(_scopedCellBurst is not {} burst)return !_scopedWritePending && _scopedConfirmedReadback is null;
        return burst is {FinancialRootBasis:not null,FinancialReservations:{Count:0},GroupLane:null,
                CompanyRows:{} rows,FinancialTextReservations:{Count:>0} text} &&
            !rows.Contains(id) && rows.SetEquals(text.Keys.Select(k=>k.Id)) && text.All(p=>
                p.Key.Field is ("name" or "unit") && p.Value.Original is null &&
                p.Value.Command.Adapter is SqlEstimateIdentityCommand label &&
                ReferenceEquals(p.Value.Command.Intent,label.Intent) && label.Intent.Changes is [var change] &&
                change.Target==new SqlWriteTarget(SqlWriteEntity.Position,p.Key.Id,p.Key.Field));
    }
    // One ordinary physical row with an exact procurement witness and SQL NULL fact.
    // The financial graph, typed plan operand and displayed cost row must all
    // belong to the same current publication. Group selectors are not roots.
    private SummaryFinancialRootOffer? SummaryFinancialRoot(SummaryRow row,string column,EstimateDocument estimate,bool readingOwnGroup=false)
    {
        if(_scopedCellBurst?.PromotingScalarPreparation is not null)return null;
        bool label=column is "name" or "unit";
        bool workRate=column is "w_ucost" or "w_usell" or "markup";
        var documentOrder=_summarySort=="kp" && ScopedSummaryUnfiltered;
        var sameLabel=label && _summaryMode=="same" && documentOrder && SameCostSingletonLabelPrefix(row.PositionId);
        var field=label?column:ScopedSummaryNumericField(column);
        var sameQuantitySource=column=="qty" && _summaryMode=="same" && documentOrder
            ? (row.SupplierRaw.Length==0?SummarySameVacantNumericSource(row,singleton:true,"qty"):
                SummarySameRetainedNumericSource(row,singleton:true,"qty")):null;
        var groupLane=!label && column!="markup"?SummaryCompanyMaterialGroupRoot(row,field,readingOwnGroup,sameQuantitySource):null;
        var sameQuantity=sameQuantitySource is not null && (groupLane is not null ||
            SummarySameQuantityPrefix(row.PositionId) && (_scopedCellBurst?.FinancialReservations is not {} prior ||
                prior.All(t=>t.Before.ProcurementId is null || t.Before.ProcurementId!=sameQuantitySource.RetainedMembers?[0].NativeProcurementId)));
        if(!workRate && !label && column is not ("m_ucost" or "m_uprice" or "qty") || estimate.Locked ||
            !_isKp || _doc.IsStage || _inlineStagesOn || _visibleEstimateMode!="summary" || !SummaryPanel.IsVisible ||
            (!sameLabel && !sameQuantity && !StableSummaryNumberView(_summaryMode,_summarySort,_summaryMissingOn)) || label && !documentOrder ||
            _summaryReadOnlyShape || !SummaryDisplayOwnerCurrent || _summarySupplierDialogOpen ||
            _summaryProjection.IsPending || _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            row is not {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,
                SupplierMixed:false,SupplierGroupKey:null,MemberIds:[var id]} || id<=0 || id!=row.PositionId ||
            !SummaryCommandPolicy.CanEdit(row.Kind,column,false,false,1,id,false) ||
            _scopedSummaryCursor is not {IsPartial:false} cursor ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            _scopedSummaryFinancial is not {} basis || !FinancialBasisCurrent(basis,cursor) ||
            field is null || (label?SummaryCostTabIdentity(row,field) is not {} identity ||
                !FinancialRootIdentityAvailable(id,"summary",basis,identity,field):
                groupLane is null && (_scopedCellBurst?.CompanyFirstMaterial is null &&
                    _scopedSummaryNumbers?.Numbers.GetValueOrDefault((id,field)) is {} held && !held.GroupMaterialPriceOnly &&
                    (!workRate || held.Identity.NumericOwner is null) ||
                !FinancialRootAvailable(id,"summary",basis,field))) ||
            _scopedSummaryPlans is not {} plans || !plans.TryGetValue(id,out var operand) ||
            basis.FinancialRoots?.Operands.TryGetValue(id,out var proved)!=true || !ReferenceEquals(operand,proved) ||
            _costSummaryData is not {} data || !documentOrder && SummaryFinancialIndex(_summaryAggregateBaseline,data) is null ||
            !CostRowPreview.TryGetUniqueById(
                SummaryDisplayLookup(data).Rows,
                id,SqlServerCostSummary.PreviewRowId,out var native) ||
            native is not {ProcurementIdentityKnown:true,FactPrice:null,Fact:false,Kids:false,Work:false} ||
            native.NativeProcurementId!=operand.ProcurementId || operand.Fact.Value is not null ||
            native.SystemId!=row.SystemId || native.Name!=row.Name || native.Unit!=row.Unit || row.SupplierRaw!=native.Supplier ||
            row.QtyRaw!=NumberText.QtyText(native.Qty) ||
            row.PriceUnitRaw!=SummaryMoneyDisplay.Unit(native.UPrice,false,true).Raw ||
            row.CostUnitRaw!=SummaryMoneyDisplay.Unit(native.UCost,false,false,forceMissing:native.NoCost).Raw ||
            native.Plan!=native.UCost || SummaryPlanDisplay(operand.Plan.Price)!=native.Plan ||
            SummaryGrid is not {} grid || !GridSelectionScope.IsCurrentRow(grid,row))return null;

        var cells=basis.Original.Graph.Cells;
        bool Match(string name,object? value)=>cells.TryGetValue(new(SqlWriteEntity.Position,id,name),out var raw) && raw.MatchesNative(value);
        bool Number(string name,decimal value)=>cells.TryGetValue(new(SqlWriteEntity.Position,id,name),out var raw) &&
            (raw.Value switch {null=>value==0m,double x when double.IsFinite(x)=>Money.FromDouble(x)==value,_=>false});
        if(!Match("system_id",native.SystemId) || !Match("name",operand.Plan.Identity.Name.Value) ||
            !Match("unit",operand.Plan.Identity.Unit.Value) || !Number("qty",native.Qty) || !Number("price",native.UPrice))
            return null;
        // These planning rates do not own contractual SMR. Require native
        // absence and *both* raw planning operands from the same publication,
        // never infer NULL, work price, supplier or membership from the label.
        if(workRate && (operand.ProcurementId is not null || native.Supplier.Length!=0 ||
            native.NativeCostValues is not {SupplierKnown:true,SupplierId:null} costs ||
            operand.WorkCost is not {} workCost || operand.WorkSell is not {} workSell ||
            !costs.MatchesBefore("work_cost",workCost) || !costs.MatchesBefore("work_sell",workSell) ||
            !cells.TryGetValue(new(SqlWriteEntity.Position,id,"work_cost"),out var graphCost) || !graphCost.Equals(workCost) ||
            !cells.TryGetValue(new(SqlWriteEntity.Position,id,"work_sell"),out var graphSell) || !graphSell.Equals(workSell) ||
            !CrossFinancialAmountMatches(workCost,native.UWcost,false) || !CrossFinancialAmountMatches(workSell,native.UWsell,false) ||
            row.WorkCostRaw!=SummaryMoneyDisplay.Unit(native.UWcost,false,false).Raw ||
            row.WorkSellRaw!=SummaryMoneyDisplay.Unit(native.UWsell,false,false).Raw ||
            SummaryFinancialIndex(_summaryAggregateBaseline,data) is null ||
            documentOrder && CaptureCrossSummaryHeader(row,CaptureSummaryProjectionOptions())?.Delta?.Contains(native)!=true))return null;
        // The mounted native scalar is independent of name order/search.
        // Preserve the existing strict sparse aggregate proof for document
        // order. Other exact views reuse the ordinary background projection
        // (its filtered totals cannot be substituted for contract amounts).
        if(label)return new(basis,plans,operand,data,native,null);
        // A pending label lends only a literal native Work rate. Markup has
        // its own cost-derived semantics and cannot use this local slot.
        if(column=="markup" && _scopedCellBurst is {} pendingLabel &&
            PendingSummaryLabelWorkTicket(pendingLabel,basis,id,field) is not null)return null;
        if(groupLane is not null)
        {
            if(!SummaryFinancialRootPaintCurrent(row,null) || FinancialRootOperand(operand,field) is not {} raw)return null;
            try
            {
                var literal=SqlScopedNumericCell.DisplayEvidence(raw,SqlFormulaKeyEvidence.Read(operand.Plan.Formulas,field));
                return new(basis,plans,operand,data,native,null,groupLane,literal,SameQuantitySource:sameQuantity?sameQuantitySource:null);
            }
            catch(System.IO.InvalidDataException){return null;}
        }
        if(CrossFinancialRootOffer("summary",basis) is {} cross &&
            (_crossSummaryFinancialFrame is not {} borrowed || !ReferenceEquals(borrowed.Source.Burst,cross) ||
             !borrowed.Owner() || CaptureCrossSummaryHeader(row,borrowed.Options) is null))return null;
        if(!TryFinancialRootProjection(basis,id,field,out _,out _,out var latest) ||
            FinancialRootDisplayChain(latest) is null ||
            !SummaryFinancialRootPaintCurrent(row,latest))return null;
        var qtyLiteral=sameQuantity && operand.Quantity is {} qty
            ? SqlScopedNumericCell.DisplayEvidence(qty,SqlFormulaKeyEvidence.Read(operand.Plan.Formulas,"qty")):null;
        return new(basis,plans,operand,data,native,latest,GroupLiteral:qtyLiteral,SameQuantitySource:sameQuantity?sameQuantitySource:null);
    }

    private bool SummaryFinancialRootPaintCurrent(SummaryRow row,SqlFinancialGraphCommand.FinancialRootSeries.Reservation? latest)
    {
        var drafts=_summaryMoneyDrafts.Values.Where(d=>ReferenceEquals(d.PriceOwner,row) && d.RootReservation is not null).ToArray();
        if(latest is null)return drafts.Length==0;
        return FinancialRootSummaryDraft(drafts) is {} prior && ReferenceEquals(prior.RootReservation,latest) &&
            ReferenceEquals(row.ShownMoney.Value,prior.RootDisplay);
    }

    private bool? TryQueueSummaryFinancialRoot(ScopedSummaryInlineEdit edit,string input)
    {
        if(edit.FinancialRoot is not {} offer) return _scopedCellBurst?.FinancialRootBasis is not null?false:null;
        var row=edit.Row;
        bool label=edit.Field is "name" or "unit";
        var field=label?edit.Field:ScopedSummaryNumericField(edit.Field);
        if(_estimate is not {} document || SummaryFinancialRoot(row,edit.Field,document) is not {} current ||
            !ReferenceEquals(offer.Basis,current.Basis) || !ReferenceEquals(offer.Plans,current.Plans) ||
            !ReferenceEquals(offer.Operand,current.Operand) || !ReferenceEquals(offer.Data,current.Data) ||
            !ReferenceEquals(offer.Native,current.Native) || !ReferenceEquals(offer.Previous,current.Previous) ||
            !ReferenceEquals(offer.GroupLane,current.GroupLane) ||
            (offer.SameQuantitySource is {} heldQuantity ? current.SameQuantitySource is not {} liveQuantity ||
                heldQuantity.Generation!=liveQuantity.Generation || !ReferenceEquals(heldQuantity.Parent,liveQuantity.Parent) ||
                !ReferenceEquals(heldQuantity.Writer,liveQuantity.Writer) || !ReferenceEquals(heldQuantity.Display,liveQuantity.Display) ||
                !ReferenceEquals(heldQuantity.RetainedSuppliers,liveQuantity.RetainedSuppliers) ||
                !ReferenceEquals(heldQuantity.SourceOnlyQuantityIdentity,liveQuantity.SourceOnlyQuantityIdentity) :
                current.SameQuantitySource is not null) ||
            field is null || !ScopedSummaryInlineAdmissionCurrent(edit))return false;

        var basis=offer.Basis;var native=offer.Native;var data=offer.Data;var grid=SummaryGrid;
        var items=grid.ItemsSource;var seen=_summaryFeedObserved;var kinds=_summaryFeedKinds;
        var supplier=_scopedSummarySuppliers;var session=_scopedSession;var options=CaptureSummaryProjectionOptions();
        var generation=_summaryViewRestoreGeneration;var filter=_summaryTransportFilterVersion;
        var id=native.Id;
        // Unlike editor availability, the saved owner must remain valid after
        // its own physical ID is reserved. The raw group and display sources
        // never change until authoritative readback retires this FIFO.
        var same=label && edit.Mode=="same" && edit.CostTabIdentity is {} source
            ? SummarySingletonSource(source,row,field):offer.SameQuantitySource;
        if(edit.Mode=="same" && same is null)return false;
        if(offer.SameQuantitySource is not null && field=="qty" && offer.Operand.Quantity is {} qty &&
            SqlPositionNumericPolicy.Unchanged(SqlPositionNumericField.Quantity,qty,
                SqlFormulaKeyEvidence.Read(offer.Operand.Plan.Formulas,"qty"),input))return true;
        var qtyRaw=row.QtyRaw;var saleRaw=row.PriceUnitRaw;var costRaw=row.CostUnitRaw;
        var workCostRaw=row.WorkCostRaw;var workSellRaw=row.WorkSellRaw;
        // This continuation belongs to the immutable native owner and the
        // mounted collection, not the editor in focus. Other own row paints
        // may coexist; a replaced view/native proof cannot inherit this lease.
        bool Owns()=>!_detached && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
            _visibleEstimateMode=="summary" && SummaryPanel.IsVisible &&
            (same is null?_summaryMode=="kp":_summaryMode=="same" && _summarySort=="kp" && ScopedSummaryUnfiltered &&
                same.Generation==_summaryViewRestoreGeneration && ReferenceEquals(same.Parent,_scopedEstimateFinancial) &&
                ReferenceEquals(same.Writer,basis) && ReferenceEquals(same.Display,_summaryPublishedAmounts) &&
                (same.RetainedSuppliers is null || ReferenceEquals(same.RetainedSuppliers,supplier)) &&
                (same.SourceOnlyQuantityIdentity is null || ReferenceEquals(same.SourceOnlyQuantityIdentity,_scopedEstimateIdentity)) &&
                ReferenceEquals(same.Display,_summaryAggregateBaseline?.AmountSnapshot)) &&
            edit.Nonce==_scopedReadNonce && edit.Connection==_sqlConnectionString && edit.Contract==_contractId &&
            session==_scopedSession && edit.Visit==_summaryFeedVisit && edit.LoadVersion==_summaryLoadVersion &&
            generation==_summaryViewRestoreGeneration && filter==_summaryTransportFilterVersion && SummaryOptionsStillCurrent(options) &&
            !_summaryReadOnlyShape && SummaryDisplayOwnerCurrent && !_summarySupplierDialogOpen &&
            !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
            ReferenceEquals(edit.Owner,_scopedCursor) && ReferenceEquals(edit.Owner,_scopedSummaryOwner) &&
            ReferenceEquals(edit.Cursor,_scopedSummaryCursor) && ReferenceEquals(edit.Cursor,_summaryFeedBasis) &&
            ReferenceEquals(seen,_summaryFeedObserved) && ReferenceEquals(kinds,_summaryFeedKinds) &&
            ReferenceEquals(basis,_scopedSummaryFinancial) && ReferenceEquals(offer.Plans,_scopedSummaryPlans) &&
            offer.Plans.TryGetValue(id,out var original) && ReferenceEquals(offer.Operand,original) &&
            ReferenceEquals(supplier,_scopedSummarySuppliers) && ReferenceEquals(edit.NumericOriginals,_scopedSummaryNumbers) &&
            ReferenceEquals(edit.Articles,_scopedSummaryArticles) && ReferenceEquals(data,_costSummaryData) &&
            ReferenceEquals(grid,SummaryGrid) && ReferenceEquals(items,grid.ItemsSource) && GridSelectionScope.IsCurrentRow(grid,row) &&
            row.MemberIds is [var member] && member==id && row.PositionId==id && row.SystemId==native.SystemId &&
            row.Name==native.Name && row.Unit==native.Unit && row.SupplierRaw==native.Supplier &&
            row.QtyRaw==qtyRaw && row.PriceUnitRaw==saleRaw && row.CostUnitRaw==costRaw &&
            (field is not ("work_cost" or "work_sell") || row.WorkCostRaw==workCostRaw && row.WorkSellRaw==workSellRaw) &&
            !row.IsFact && !row.SupplierMixed && row.SupplierGroupKey is null && !row.HasKids;
        if(label)
        {
            if(edit.CostTabIdentity is not {} identity || !ReferenceEquals(identity,SummaryCostTabIdentity(row,field)))return false;
            // The exact same-kind/area label has no financial effect in
            // this unfiltered, system-ordered root view. Leave the existing
            // native money draft alone (including a confirmed same-row number)
            // and paint only the isolated label until canonical full readback.
            return TryQueueFinancialRootIdentityText(row,id,"Сводная: "+row.Name,field,input,basis,identity,Owns,
                prepared=>Owns()?BeginCostTabIdentityPreview(row,field,(string?)prepared.Intent.Changes[0].Desired.Value??""):null);
        }
        // The group lane already owns this native Summary writer basis and
        // the actual common FIFO. Keep the physical typed slot separate from
        // the group's logical formula keys; no scalar-first promotion here.
        if(offer.GroupLane is {} group && _scopedCellBurst is {SummaryGroupLane:{} held} burst &&
            ReferenceEquals(group,held))
        {
            if(!ReferenceEquals(group.CompanyBasis,basis) || basis.FinancialRoots is not {} roots ||
                edit.NumericOriginals is not {} originals)return false;
            SqlFinancialGraphCommand.FinancialRootSeries.Reservation? ticket=null;
            bool projected=same is not null ?
                field=="qty" && TryProjectSameQuantity(same,basis,native,input,out ticket) :
                roots.TryProject(basis.Original,id,field,input,null,out ticket);
            if(!projected || ticket is null || !FinancialRootRateModeCurrent(basis,ticket))return false;
            // The positive anchor permits only exact independent literal
            // qty slots (both retained and vacant). Before issuing a UI
            // slot, compare its actual reserved scope with every older
            // typed scope or already prepared group; never fabricate the
            // still-unprepared group's command.
            bool forwardRetained=group.RetainedSameSuppliers is not null;
            if(forwardRetained && (same is null || SameQuantityChange(same,basis,ticket,native) is null ||
                roots.ReservationScope(basis.Original,ticket) is not {} scope || group.Reservations.Any(prior=>
                    prior.FinancialReservation is {} previous ?
                        roots.ReservationScope(basis.Original,previous) is not {} previousScope || previousScope.ConflictsWith(scope) :
                        prior.Prepared is {} prepared && prepared.DomainScope.ConflictsWith(scope))))return false;
            bool GroupOwner()=>Owns() && ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(group,burst.SummaryGroupLane) && group.Owner();
            if(!GroupOwner() || ProjectSummaryRootMoney(row,native,data,ticket.Change,GroupOwner,
                graph=>roots.OwnsCommand(graph,basis.Original,id,field,ticket),ticket,mountedSlot:edit.MountedSlot) is not {} groupPaint)return false;
            var slot=new CostGroupReservation(null,[id],originals,field,input,row,_cellRecovery.Begin([id],field,input,row.Name))
                {FinancialBasis=basis,FinancialReservation=ticket,SummarySlot=edit.MountedSlot,
                    SameNumericSource=forwardRetained?same:null};
            return QueueCostGroup(burst,slot,row.Name,GroupOwner,GroupOwner,groupPaint.Begin,prepare:null,
                companyNumberPaint:(prepared,check)=>check()?groupPaint.Prepared?.Invoke(prepared):null,retainCompanyEntered:true);
        }
        if(offer.GroupLane is not null)return false;
        // Each Same singleton carries its own immutable writer, native
        // supplier/absence and optional source metadata through the FIFO.
        var writerBasis=FinancialRootCommandBasis(basis);
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation? reservation;
        if(same is not null)
        {
            if(field!="qty" || offer.Previous is not null || !SummarySameQuantityPrefix(id) ||
                !ReferenceEquals(writerBasis,basis) || !FinancialRootAvailable(id,"summary",basis,field) ||
                !TryFinancialRootLatest(basis,id,field,out var previous) || previous is not null ||
                basis.FinancialRoots is not {} roots ||
                !TryProjectSameQuantity(same,basis,native,input,out reservation) || reservation is null ||
                !FinancialRootRateModeCurrent(basis,reservation) || !ReturnedFinancialRootScopeCurrent(basis,reservation) ||
                roots.ReservationScope(basis.Original,reservation) is not {} scope ||
                _scopedCellBurst?.FinancialReservations?.Any(prior=>
                    roots.ReservationScope(basis.Original,prior) is not {} heldScope || heldScope.ConflictsWith(scope))==true)return false;
        }
        // Preserve the established idle-only formula/graph fallback.
        else if(edit.Field=="markup")
        {
            if(SummaryMarkupInput.Parse(input) is not {} percent)return _scopedCellBurst is null?null:false;
            if(!writerBasis.FinancialRoots!.TryProjectMarkup(writerBasis.Original,id,percent,offer.Previous,out reservation,out var unchanged))
            {
                // A repeated percentage needs neither a graph write nor a readback.
                if(unchanged)return Owns();
                return _scopedCellBurst is null?null:false;
            }
            input=reservation.Input;
        }
        else if(!TryFinancialRootReservation(offer.Basis,row.PositionId,field,input,out reservation) || reservation is null)
            return _scopedCellBurst?.FinancialRootBasis is not null || field=="qty"?false:null;
        if(!ReferenceEquals(offer.Previous,reservation.Previous))return false;
        var change=reservation.Change;
        var cross=CrossFinancialRootOffer("summary",basis);
        CrossSummaryFinancialFrame? borrowed=null;
        if(cross is not null)
        {
            if(_crossSummaryFinancialFrame is not {} frame || !ReferenceEquals(frame.Source.Burst,cross) ||
                !ReferenceEquals(frame.Source.Tab,basis) || !ReferenceEquals(frame.Source.Parent,writerBasis) || !frame.Owner())return false;
            borrowed=frame;
        }
        bool PaintOwner()=>Owns() && (borrowed is null || ReferenceEquals(borrowed,_crossSummaryFinancialFrame) && borrowed.Owner());
        if(!PaintOwner() || ProjectSummaryRootMoney(row,native,data,change,PaintOwner,
                graph=>reservation.PendingLabel is not null ?
                    writerBasis.FinancialRoots!.OwnsBoundPendingLabelWorkDisplay(writerBasis.Original,reservation,graph) :
                    writerBasis.FinancialRoots!.OwnsCommand(graph,writerBasis.Original,id,field,reservation),reservation,borrowed,mountedSlot:edit.MountedSlot) is not {} paint)return false;
        var accepted=QueueFinancialRoot(row,id,"summary",field,input,row.Name,basis,PaintOwner,paint.Begin,paint.Prepared,reservation:reservation);
        if(accepted && (borrowed is null || ReferenceEquals(borrowed,_crossSummaryFinancialFrame)))paint.Accepted?.Invoke();
        return accepted;
    }
}
