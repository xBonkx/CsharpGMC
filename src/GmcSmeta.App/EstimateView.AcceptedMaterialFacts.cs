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
        var summary=_summaryPublishedAmounts; var sumView=_summaryAggregateBaseline; var sumRows=SummaryGrid?.ItemsSource;
        var visits = new AcceptedCostVisits(()=>(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit),
            page=>page switch { "estimate"=>EstimateTablePanel.IsVisible,"materials"=>MaterialsPanel.IsVisible,
                "summary"=>SummaryPanel.IsVisible,_=>TotalsPanel.IsVisible }, ()=>_totalsFeedVisit);
        bool Same(SqlWriteFeedCursor? c) => c is not null && c.Version==owner.Version && c.IsCompletedContinuationOf(owner);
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
        bool Summary()=>summary is not null && sumRows is not null && _summaryMode=="kp" && ScopedSummaryUnfiltered &&
            !_summaryLoading && !_summaryBusy && _summaryMoneyDrafts.Count==0 && !HasGridEdit(SummaryGrid) &&
            _summaryRevision==_serverRevision && ReferenceEquals(summary,_summaryPublishedAmounts) &&
            ReferenceEquals(sumView,_summaryAggregateBaseline) && ReferenceEquals(summary,sumView?.AmountSnapshot) &&
            ReferenceEquals(summary.Data,_costSummaryData) && summary.Data.Origin?.ContractId==doc.ContractId &&
            ReferenceEquals(sumRows,SummaryGrid?.ItemsSource) && ReferenceEquals(owner,_scopedSummaryOwner) &&
            Same(_scopedSummaryCursor) && Same(_summaryFeedObserved);
        var Totals=CaptureAcceptedWarmTotals(doc,owner,nonce,Summary);
        var admittedKinds=_scopedFeedKinds;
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
}
