using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool FinalDiscountSummarySource(EstimateDocument source,SqlContractDiscountCommand.Original original) =>
        _scopedReadNonce is not null && OrdinaryEstimateMoneyOwner && ReferenceEquals(source,_estimate) &&
        source is {VatTop:false,SupportsFinalDiscount:true} && original.ContractId==_contractId &&
        original.ObjectId==_objectId && original.Epoch==_scopedCursor?.ProtocolEpoch &&
        original.Standalone is {} basis && basis.Totals==source.Totals &&
        basis.Owner.CompanyId==_doc.CompanyId && basis.Owner.Form==source.Form &&
        original.Rate==(double)source.Totals.DiscountPercent;

    private ContractTotals? ConfirmedSummaryFinalDiscount(CostSummaryData data,bool filtered) =>
        !filtered && ReferenceEquals(data,_costSummaryData) && data.Origin?.ContractId==_contractId &&
        data.DocumentTotals is {DiscountPercent:>0m} total && _estimate is {} source &&
        _scopedDiscountOriginal is {} original && FinalDiscountSummarySource(source,original) &&
        total==source.Totals ? total : null;

    // The existing discount FIFO owns the one contract scalar. A warm
    // unfiltered Summary can show its exact payable without changing rows,
    // gross sale, filter, native inputs or the writer's readback/Undo fence.
    private (Action Begin,Action<PendingCellOutcome> Complete)? CaptureFinalDiscountSummary(
        EstimateDocument source,SqlContractDiscountCommand command)
    {
        if (_visibleEstimateMode!="summary" || !SummaryPanel.IsVisible ||
            _scopedDiscountOriginal is not {} original || !FinalDiscountSummarySource(source,original) ||
            command.PreviewStandaloneTotals(source.Totals) is not {} forecast ||
            _scopedCursor is not {} cursor || _scopedFeedKinds is not {} kinds ||
            !kinds.Contains(SqlContractDiscountCommand.FixtureKind) ||
            _summaryAggregateBaseline is not {Filtered:false} projection || _summaryPublishedAmounts is not {} amounts ||
            !ReferenceEquals(projection.AmountSnapshot,amounts) || !ReferenceEquals(amounts.Data,_costSummaryData) ||
            amounts.Data.Origin?.ContractId!=_contractId || amounts.Data.DocumentTotals!=source.Totals ||
            SummaryView is not {} view || view.SummaryGrid.ItemsSource is not {} rows) return null;
        var options=CaptureSummaryProjectionOptions();
        var visit=_summaryFeedVisit;var load=_summaryLoadVersion;
        var nonce=_scopedReadNonce;var session=_scopedSession;var connection=_sqlConnectionString;
        var summaryCursor=_scopedSummaryCursor;var observed=_summaryFeedObserved;
        bool SameDisplay() => !_detached && IsLoaded && SummaryPanel.IsVisible && _visibleEstimateMode=="summary" &&
            visit==_summaryFeedVisit && load==_summaryLoadVersion && nonce==_scopedReadNonce &&
            session==_scopedSession && connection==_sqlConnectionString && ReferenceEquals(cursor,_scopedCursor) &&
            ReferenceEquals(source,_estimate) && ReferenceEquals(original,_scopedDiscountOriginal) &&
            ReferenceEquals(projection,_summaryAggregateBaseline) && ReferenceEquals(amounts,_summaryPublishedAmounts) &&
            ReferenceEquals(amounts.Data,_costSummaryData) && ReferenceEquals(view,SummaryView) &&
            ReferenceEquals(rows,view.SummaryGrid.ItemsSource) && SummaryOptionsStillCurrent(options);
        bool CanPaint() => SameDisplay() && IsVisible && IsEnabled && !_serverConflict && _scopedUnresolved is null &&
            ReferenceEquals(cursor,_scopedSummaryOwner) && (_scopedFeedCursor??cursor).IsSameCompletedCheckpoint(cursor) &&
            ReferenceEquals(summaryCursor,_scopedSummaryCursor) && ReferenceEquals(summaryCursor,_summaryFeedBasis) &&
            ReferenceEquals(observed,_summaryFeedObserved) && summaryCursor?.IsSameCompletedCheckpoint(cursor)==true &&
            observed?.IsSameCompletedCheckpoint(cursor)==true && _summaryFeedKinds?.SetEquals(kinds)==true &&
            _scopedFeedKinds?.SetEquals(kinds)==true && _summaryRevision==_serverRevision &&
            !_summaryLoading && !_summaryBusy && !_summaryProjection.IsPending && !_summarySearchProjection.IsPending &&
            !_summarySearchDirty && _summaryDeferredRows is null && _summaryMoneyDrafts.Count==0 && !HasGridEdit(view.SummaryGrid);
        if (!CanPaint()) return null;

        var detail=view.SummaryTileSellDetail;var tile=view.SummaryTileSell;
        string? beforeText=null,paintedText=null;
        object? beforeTip=null,paintedTip=null;
        bool painted=false;
        void Begin()
        {
            if (painted || !CanPaint()) return;
            beforeText=detail.Text;beforeTip=tile.ToolTip;painted=true;
            PaintSummaryContractPreview(forecast,CanPaint);
            if (!SameDisplay()) return;
            paintedText=detail.Text;paintedTip=tile.ToolTip;
        }
        void Complete(PendingCellOutcome outcome)
        {
            // Confirmed paint remains provisional until authoritative Summary
            // publication. Unknown/rejected outcomes retire it before waiting
            // for SQL reconciliation; the owner fence intentionally allows conflict.
            if (outcome==PendingCellOutcome.Confirmed || !painted) return;
            painted=false;
            if (!SameDisplay()) return;
            if (detail.Text==paintedText) detail.Text=beforeText!;
            if (SameDisplay() && Equals(tile.ToolTip,paintedTip)) tile.ToolTip=beforeTip;
        }
        return (Begin,Complete);
    }
}
