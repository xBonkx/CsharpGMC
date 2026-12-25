using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Same standalone admitted-display lease as the sale group. A fact is
    // never a writable position price or a new queue; its receipt still goes
    // through the existing procurement adapter and terminal readback.
    private void CaptureAdmittedMaterialFacts(SqlWritePreparedCommand writer, Task<ContractCellSaveQueue.Receipt> completion,
        CellEditRecoveryLedger.Attempt recovery, Action<PendingCellOutcome> settled)
    {
        if (completion.IsCompleted || _scopedCellBurst is not null || _acceptedCellTab is not null || !OrdinaryEstimateMoneyOwner ||
            _visibleEstimateMode != "materials" || !MaterialsPanel.IsVisible || _estimate is not { } doc ||
            _scopedCursor is not { IsPartial:false } owner || _scopedReadNonce is not { } nonce ||
            writer.FixtureNonce != nonce || writer.Intent.ProtocolEpoch != owner.ProtocolEpoch || writer.Intent.ClientSessionId != _scopedSession ||
            _materialsData is not { } snapshot || _scopedMaterialsInvoiceFact is not { } original ||
            !ReferenceEquals(original.Cursor,_scopedMaterialsCursor)) return;
        var retained = _materialsSalePreviews.ToArray();
        if (retained.Length == 0 || retained.Any(p => p.Value is not { Financial: true, Uncertain: false, SupersededFinancial: false, Batch: not null } ||
            !ReferenceEquals(p.Value.Snapshot,snapshot) || !ReferenceEquals(p.Value.Batch!.Inputs,writer.Intent.Changes))) return;
        var batches = retained.Select(p => p.Value.Batch!).Distinct().ToArray();
        if (batches is not [var batch] || !recovery.PositionIds.ToHashSet().SetEquals(batch.Before.Keys) ||
            !batch.Before.Keys.All(id => MatchesScopedMaterialsInvoiceFact(original,id)) ||
            AcceptedMoneyImage.FromMaterialFacts(doc,snapshot,writer,original.Originals,batch.Before,batch.After,default) is not { } delta) return;
        var rows=MaterialsGrid.ItemsSource; var built=_materialsBuilt; var mode=_materialsMode;
        var order=_materialsOrderVersion; var sort=_materialsSort; var filter=ExportFilter();
        var cursor=_scopedMaterialsCursor; var observed=_materialsFeedObserved;
        var admittedKinds=_scopedFeedKinds;
        var visits = new AcceptedCostVisits(()=>(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit),
            page=>page switch { "estimate"=>EstimateTablePanel.IsVisible,"materials"=>MaterialsPanel.IsVisible,
                "summary"=>SummaryPanel.IsVisible,_=>TotalsPanel.IsVisible }, ()=>_totalsFeedVisit);
        bool Same(SqlWriteFeedCursor? c) => c?.IsSameCompletedCheckpoint(owner)==true;
        bool Basis() => !completion.IsCompleted && !_detached && OrdinaryEstimateMoneyOwner && nonce==_scopedReadNonce &&
            ReferenceEquals(doc,_estimate) && ReferenceEquals(owner,_scopedCursor) && _materialsRevision==_serverRevision &&
            _publishedEstimateRevision==_serverRevision && ReferenceEquals(snapshot,_materialsData) &&
            ReferenceEquals(original,_scopedMaterialsInvoiceFact) && ReferenceEquals(built,_materialsBuilt) && mode==_materialsMode &&
            order==_materialsOrderVersion && sort==_materialsSort && filter==ExportFilter() &&
            ReferenceEquals(rows,MaterialsGrid.ItemsSource) && ReferenceEquals(cursor,_scopedMaterialsCursor) &&
            ReferenceEquals(cursor,_materialsFeedBasis) && Same(cursor) && ReferenceEquals(observed,_materialsFeedObserved) && Same(observed) &&
            Same(_scopedFeedCursor ?? owner) && _materialsSalePreviews.Count==retained.Length &&
            retained.All(p=>ReferenceEquals(p.Value,_materialsSalePreviews.GetValueOrDefault(p.Key)) && !p.Value.Uncertain &&
                !p.Value.SupersededFinancial && p.Value.SettledAfter==long.MaxValue);
        bool Owns()=>Basis() && visits.Current;
        var Summary=CaptureAcceptedFactSummary(doc,owner,admittedKinds);
        var Totals=CaptureAcceptedWarmTotals(doc,owner,nonce,Summary);
        var cold=admittedKinds?.Contains(writer.Intent.Kind)==true;
        var coldSummary=cold && ColdAcceptedAvailable("summary");
        var coldTotals=cold && ColdAcceptedAvailable("totals");
        if ((!Summary() && !Totals() && !coldSummary && !coldTotals) ||
            StartStandaloneMoney(doc,owner,nonce,batch.Before.Keys.First(),writer,completion,
            recovery,settled,Owns,"cost_price") is not { } tab) return;
        bool Target(string page)=>Owns() && (page switch { "materials" or "estimate"=>true,
            "summary"=>Summary() || coldSummary && ReferenceEquals(admittedKinds,_scopedFeedKinds) && ColdAcceptedAvailable(page,tab),
            "totals"=>Totals() || coldTotals && ReferenceEquals(admittedKinds,_scopedFeedKinds) && ColdAcceptedAvailable(page,tab),_=>false });
        tab.Delta=Task.FromResult<AcceptedMoneyImage?>(delta);
        tab.Image=doc;
        tab.ImageCurrent=Owns;
        tab.MaterialsOriginReturn=Owns;
        tab.WarmDiscountTarget=Target;
        tab.BeginOwnMove=(from,to)=>Target(to) ? visits.Begin(from,to,Basis) : null;
    }

    // The displayed grouping is independent of the native source. Both an
    // invoice alone and the admitted discount/invoice pair can borrow the
    // same complete warm projection, including supplier or identical groups.
    private Func<bool> CaptureAcceptedFactSummary(EstimateDocument doc,SqlWriteFeedCursor owner,IReadOnlySet<string>? admittedKinds)
    {
        var summary=_summaryPublishedAmounts; var sumView=_summaryAggregateBaseline; var sumRows=SummaryGrid?.ItemsSource;
        var sumOptions=sumRows is not null ? CaptureSummaryProjectionOptions() : null;
        var sumCursor=_scopedSummaryCursor; var sumSeen=_summaryFeedObserved;
        bool Same(SqlWriteFeedCursor? c) => c?.IsSameCompletedCheckpoint(owner)==true;
        return ()=>summary is not null && sumRows is not null && sumOptions is { Mode: "kp" or "sup" or "same" } &&
            SummaryOptionsStillCurrent(sumOptions) && !_summaryLoading && !_summaryBusy && !_summaryProjection.IsPending &&
            !_summarySearchProjection.IsPending && !_summarySearchDirty && _summaryDeferredRows is null &&
            _summaryMoneyDrafts.Count==0 && !HasGridEdit(SummaryGrid) &&
            _summaryRevision==_serverRevision && ReferenceEquals(summary,_summaryPublishedAmounts) &&
            ReferenceEquals(sumView,_summaryAggregateBaseline) && ReferenceEquals(summary,sumView?.AmountSnapshot) &&
            ReferenceEquals(summary.Data,_costSummaryData) && summary.Data.Origin?.ContractId==doc.ContractId &&
            ReferenceEquals(sumRows,SummaryGrid?.ItemsSource) && ReferenceEquals(owner,_scopedSummaryOwner) &&
            ReferenceEquals(sumCursor,_scopedSummaryCursor) && ReferenceEquals(sumCursor,_summaryFeedBasis) && Same(sumCursor) &&
            ReferenceEquals(sumSeen,_summaryFeedObserved) && Same(sumSeen) && admittedKinds is not null &&
            _summaryFeedKinds?.SetEquals(admittedKinds)==true;
    }

    // A second real FIFO ticket may complete the frozen discount display.
    // The acquired invoice token remains owned by its own receipt, even when
    // the borrowed sale rows are withdrawn on a sibling visit.
    private void CaptureAdmittedDiscountFact(DiscountNoteOffer offer,ScopedCellInput entry,MaterialsRow row,
        MaterialMoneyBatch factBatch,AcceptedMoneyImage combined)
    {
        var tab=offer.Tab;
        var native=_scopedMaterialsInvoiceFact;
        var source=row.Source;
        if (native is null || !ReferenceEquals(native.Cursor,_scopedMaterialsCursor) ||
            !MatchesScopedMaterialsInvoiceFact(native,entry.Id) || !ReferenceEquals(source,factBatch.Before.GetValueOrDefault(entry.Id)) ||
            !combined.HasDiscountFacts || !ReferenceEquals(tab,NavigableCellTab) || !offer.Owner() ||
            entry.PricePreview is null || entry.Completion.IsCompleted || tab.ImageCurrent is not {} imageOwner ||
            tab.WarmDiscountTarget is not {} target || tab.BeginOwnMove is not {} move ||
            _materialsSalePreviews.Count!=1 || !_materialsSalePreviews.TryGetValue((row,null),out var preview) ||
            !ReferenceEquals(preview.Batch,factBatch) || !ReferenceEquals(preview.Snapshot,_materialsData) ||
            !ReferenceEquals(factBatch.Inputs,entry.Command.Intent.Changes) ||
            !ReferenceEquals(combined.Document,tab.Image)) return;
        bool Owns()=>imageOwner() && offer.Owner() && ReferenceEquals(offer,_submittedDiscountNote) &&
            offer.Tail?.Accepted is [var own] && ReferenceEquals(own,entry) && !entry.Completion.IsCompleted &&
            ReferenceEquals(native,_scopedMaterialsInvoiceFact) && ReferenceEquals(native.Cursor,_scopedMaterialsCursor) &&
            ReferenceEquals(source,row.Source) && _materialsSalePreviews.Count==1 && ReferenceEquals(preview,_materialsSalePreviews.GetValueOrDefault((row,null))) &&
            !preview.Uncertain && !preview.SupersededFinancial && preview.SettledAfter==long.MaxValue &&
            _scopedFeedKinds?.Contains(entry.Command.Intent.Kind)==true && _materialsFeedKinds?.Contains(entry.Command.Intent.Kind)==true;
        if (!Owns()) return;
        // The fixed-discount-only navigation was intentionally limited to a
        // warm KP layout. The complete mixed fact image supports the ordinary
        // read-only regroup/viewport path without changing discount admission.
        var Summary=CaptureAcceptedFactSummary(tab.Burst.Document,tab.Burst.Cursor,tab.DisplayKinds);
        var Totals=CaptureAcceptedWarmTotals(tab.Burst.Document,tab.Burst.Cursor,tab.Burst.Nonce,Summary);
        tab.Delta=Task.FromResult<AcceptedMoneyImage?>(combined);
        tab.DiscountMaterials=null; // that immutable image contained only the first ticket
        tab.SummaryAmounts=null;
        tab.AcceptedSummarySource=null;
        tab.ImageCurrent=Owns;
        bool Target(string mode)=>Owns() && (mode is "materials" or "estimate" ||
            mode=="summary" && Summary() || mode=="totals" && Totals() || target(mode));
        tab.WarmDiscountTarget=Target;
        tab.BeginOwnMove=(from,to)=>
        {
            if (!Target(to) || move(from,to) is not {} finish) return null;
            return () =>
            {
                finish();
                // Only this observed move of the original live invoice token.
                if (Owns()) preview.Visit=_materialsFeedVisit;
            };
        };
        if (factBatch.DiscountPrefix is {} prefix)
            factBatch.DiscountPrefix=(prefix.Sales,prefix.Totals,()=>Owns() && _visibleEstimateMode=="materials");
    }

    private bool MixedDiscountFacts(AcceptedCellTab tab) =>
        tab.Delta is {IsCompletedSuccessfully:true} task && task.Result?.HasDiscountFacts==true &&
        tab.ImageCurrent?.Invoke()==true;

    // A changed invoice may change the missing-price cohort and its cost sort.
    // Reuse the Summary's existing read-only shape/viewport publisher instead
    // of painting detached labels onto the old filter order.
    private bool PaintAcceptedFactSummary(AcceptedMoneyImage delta, SummaryProjection baseline,
        PreparedSummaryProjection projection, SummaryProjectionOptions options, Func<bool> current, Stack<Action> undo)
    {
        var grid=SummaryGrid; var source=grid.ItemsSource;
        bool SameBasis()=>ReferenceEquals(grid,SummaryGrid) && ReferenceEquals(source,grid.ItemsSource) &&
            ReferenceEquals(baseline,_summaryAggregateBaseline) && ReferenceEquals(baseline.AmountSnapshot,_summaryPublishedAmounts) &&
            !HasGridEdit(grid) && GridEditInteraction.EditingCellContent(grid) is null && _summaryMoneyDrafts.Count==0;
        bool Owns()=>current() && SameBasis() && SummaryOptionsStillCurrent(options);
        if(!Owns() || _summaryConfirmedOrder is not null || _summaryReadOnlyShape || _summaryDisplayMissing is not null) return false;
        var touched=delta.AffectedSummaryIds.ToHashSet();
        var labels=projection.Result.Rows.ToDictionary(SummaryRowSequence.Identity,StringComparer.Ordinal);
        undo.Push(() =>
        {
            if(!SameBasis()) return;
            RestoreSummaryMoneyShape(SameBasis);
            if(!SameBasis()) return;
            _summaryDraftShown=null;
            if(ReferenceEquals(_summaryDisplayMissing,projection.Missing)) _summaryDisplayMissing=null;
            PaintSummaryTileValues(baseline,_summaryMissingIndex,publicationCurrent:SameBasis);
            if(SameBasis()) ShowSummaryMissingCaption();
        });
        if(!TryShowSummaryMoneyShape(projection.Result,fixedDocument:true,outsideFolded:null,current:Owns,shown:out var shown)) return false;
        _summaryDraftShown=shown;
        foreach(var row in grid.Items.OfType<SummaryRow>())
        {
            if(!Owns()) return false;
            if(!row.IsTotalRow && !row.MemberIds.Any(touched.Contains)) continue;
            if(!labels.TryGetValue(SummaryRowSequence.Identity(row),out var next)) return false;
            if(ReferenceEquals(row,next)) continue; // a new filter member is already a read-only projected row
            undo.Push(() => { if(row.OwnsCrossFinancialMoney(next)) row.LinkMoney(null); });
            row.LinkMoney(next);
        }
        if(!Owns()) return false;
        _summaryDisplayMissing=projection.Missing;
        if(!PaintSummaryTileValues(projection.Result,projection.Missing,projection.Result.Shown,publicationCurrent:Owns) || !Owns()) return false;
        ShowSummaryMissingCaption();
        return Owns();
    }

}
