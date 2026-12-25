using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record CompanySummaryTotalsPreview(SqlServerCostTotals.OwnedTotals? Read,CostTotalsData Before,
        CostTotalsData Paint,Func<bool> Current);

    private bool CompanySummaryDisplayCandidate(ScopedCellBurst burst) => _visibleEstimateMode=="summary" &&
        _doc.CompanyId is >0 && _financialRootPassive is null && OrdinaryEstimateMoneyOwner &&
        burst is {FinancialRootBasis:not null,CostTabOwner:not null,LinkedPriceSeries:null,Arrival:null,AddressedPurchaseLane:false,MixedArticleRead:null} &&
        !HasFinancialRootNotes(burst);

    // A cold Summary may borrow the native header already held by the actual
    // direct company article FIFO, even after a header-only ACK retired Opening.
    // This is the same complete owner/checkpoint as the visible Totals, not a
    // new read or a destination edit original.
    private SqlFinancialArticleSnapshot? CompanyTotalsColdHeader(AcceptedCellTab tab)
    {
        var burst=tab.Burst;
        if(tab.Mode!="totals" || !ReferenceEquals(tab,NavigableCellTab) || TotalsGrid is not {} grid ||
            !ReferenceEquals(tab.Grid,grid) || !ReferenceEquals(tab.Rows,grid.ItemsSource) ||
            _totalsLoading || _totalsBindingIncomplete || _scopedTotalsGridOriginal is not {LegalOwner:not null} original ||
            original.ObjectId!=_objectId || !SqlTotalsArticleCommand.CompanyClientReadback(original) ||
            ExactTotalsArticleHeader(original) is not {HeaderBasis:{Amounts:{Exact:true}} header} read ||
            !ReferenceEquals(read,burst.TotalsBasis) || _scopedFeedKinds is not {} kinds || !read.EnabledKinds.SetEquals(kinds) ||
            _totalsPendingDisplay is not {Batch:{} batch} pending || !ReferenceEquals(pending.Writer,burst) ||
            burst.Accepted.Count==0 || batch.Count!=burst.Accepted.Count)return null;
        return batch.Zip(burst.Accepted).All(pair=>pair.Second is {PricePreview:not null} entry &&
            PendingOrConfirmedPrice(entry) && entry.Id==original.ContractId && entry.Command.Adapter is SqlTotalsArticleCommand writer &&
            ReferenceEquals(writer.Intent,entry.Command.Intent) && writer.CanReadOwnArticle(entry.Field) &&
            entry.Command.Intent.Changes is [var change] && TotalsField(pair.First.Row.Key,pair.First.Column)==entry.Field &&
            SqlTotalsArticlePolicy.Prepare(pair.First.Input).Equals(change.Desired) &&
            GridSelectionScope.IsCurrentRow(grid,pair.First.Row)) ? header : null;
    }

    // The opposite company source is an already admitted direct PNR/transport
    // FIFO. Do not expose a stale/cold Summary as if that loan were complete.
    private bool CompanyTotalsSummaryBlocked(string? mode) => mode=="summary" && _visibleEstimateMode=="totals" &&
        CurrentAcceptedCellTab is {Mode:"totals",Burst:{TotalsBasis:{Original:{LegalOwner:not null}} read} burst} tab &&
        !(ColdAcceptedAvailable("summary",tab) && CompanyTotalsColdHeader(tab) is not null) &&
        (!read.HasOwnHeaderBasis(burst.Nonce) || !ReferenceEquals(read,_totalsPublishedRead) ||
            !ReferenceEquals(read.Original,_scopedTotalsGridOriginal) || _costSummaryData is not {} data ||
            !ReferenceEquals(data,read.HeaderBasis?.Summary) && !ReferenceEquals(data,read.Opening?.Data) ||
            !SummaryDisplayOwnerCurrent || _summaryReadOnlyShape || _summaryDeferredRows is not null ||
            _summaryMoneyDrafts.Count!=0 || _summarySalePreviewOwner is not null || HasGridEdit(SummaryGrid) ||
            _summaryPublishedAmounts is not {} sums || !ReferenceEquals(sums.Data,data) ||
            !ReferenceEquals(_scopedSummaryOwner,burst.Cursor) || !ReferenceEquals(_scopedSummaryCursor,_summaryFeedBasis) ||
            _scopedSummaryCursor?.IsSameCompletedCheckpoint(burst.Cursor)!=true || _summaryFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)!=true ||
            !ReferenceEquals(read.Cursor,_totalsPublishedCursor) || !read.Cursor.IsSameCompletedCheckpoint(burst.Cursor) ||
            _totalsFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)!=true || _scopedFeedKinds is not {} kinds ||
            !read.EnabledKinds.SetEquals(kinds) || _summaryFeedKinds?.SetEquals(kinds)!=true || _totalsFeedKinds?.SetEquals(kinds)!=true);

    // Called only after the actual source frame has been painted by the
    // existing Summary calculator (including its immediate purchase delta).
    // The target loans labels only, not a financial graph or a writer visit.
    private async void CaptureCompanySummaryTotals(SummaryProjection baseline,CostSummaryAmounts amounts,int noCost,ContractTotals contract)
    {
        if(CurrentAcceptedCellTab is not {Mode:"summary",CompanySummaryTotals:null} tab || !CompanySummaryDisplayCandidate(tab.Burst) ||
            !ReferenceEquals(tab.Grid,SummaryGrid) || !ReferenceEquals(tab.Rows,SummaryGrid.ItemsSource) ||
            tab.Burst is not {FinancialRootBasis:{} basis,FinancialReservations:{} reservations,CompanyRows:{} roots} burst ||
            burst.Accepted.Count!=reservations.Count || FinancialRootLiteralContractInputs(burst) is not {} folded ||
            _costSummaryData is not {} data || !ReferenceEquals(data,baseline.AmountSnapshot.Data) ||
            !ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot) ||
            !baseline.AmountSnapshot.Exact || baseline.Filtered || _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered ||
            amounts.DocumentMaterialSell!=contract.Materials || amounts.DocumentWorkSell!=contract.Smr ||
            _summaryMoneyDrafts.Count!=burst.Accepted.Count)return;
        var cold=ColdAcceptedAvailable("totals",tab);
        var read=_totalsPublishedRead;var target=read?.Original;var financial=read?.HeaderBasis;
        var totals=TotalsGrid;var totalsRows=totals?.ItemsSource;
        var client=_summaryClientHeader;var articles=_scopedSummaryArticles;var rules=_scopedSummaryTotalsRules;
        bool ColdSource()=>client is {} held && articles is not null && rules is not null &&
            _summaryClientHeader is {} current && ReferenceEquals(held.Data,data) && ReferenceEquals(current.Data,held.Data) &&
            ReferenceEquals(held.Cursor,_scopedSummaryCursor) && ReferenceEquals(current.Cursor,held.Cursor) &&
            held.Cursor.IsSameCompletedCheckpoint(burst.Cursor) && held.Nonce==burst.Nonce && current.Nonce==held.Nonce &&
            ReferenceEquals(current.Basis,held.Basis) && ReferenceEquals(held.Basis.Document,data.DocumentTotals) &&
            held.Basis.Document==burst.Document.Totals && ReferenceEquals(articles,_scopedSummaryArticles) &&
            ReferenceEquals(rules,_scopedSummaryTotalsRules) && rules.Has(held.Basis.Document.Form,"vat_top")==burst.Document.VatTop &&
            articles.ProtocolEpoch==burst.Cursor.ProtocolEpoch && articles.LegalOwner==basis.Original.Identity &&
            SqlTotalsArticleCommand.CompanyClientReadback(articles) && ColdAcceptedAvailable("totals",tab);
        if(cold ? !ColdSource() : read is not {HistoryLost:false} || target is null || financial is null ||
            !SqlTotalsArticleCommand.CompanyClientReadback(target) || !read.HasOwnHeaderBasis(burst.Nonce) ||
            totalsRows is null || target.LegalOwner!=basis.Original.Identity || read.Document!=burst.Document.Totals)return;
        var generation=_summaryDraftGeneration;var filter=_summaryTransportFilterVersion;var options=CaptureSummaryProjectionOptions();
        var session=_scopedSession;var sourceCursor=_scopedSummaryCursor;var sourceSeen=_summaryFeedObserved;
        var targetSeen=_totalsFeedObserved;var kinds=_scopedFeedKinds;var supplier=_scopedSummarySuppliers;var plans=_scopedSummaryPlans;
        var sourceNumbers=_scopedSummaryNumbers;var preparation=burst.Preparation;
        var tickets=burst.Accepted.ToArray();var heldReservations=reservations.ToArray();
        var drafts=tickets.Select(a=>_summaryMoneyDrafts.GetValueOrDefault(a.Command.Intent.OperationId)).ToArray();
        if(drafts.Any(d=>d is not {Complete:true,RootReservation:not null,PriceOwner:not null}) ||
            drafts.Where(d=>d is not null).Select(d=>d!.RootReservation).SequenceEqual(heldReservations)==false)return;
        bool Same(SqlWriteFeedCursor? c)=>c?.IsSameCompletedCheckpoint(burst.Cursor)==true;
        bool TargetStable()=>cold ? ColdSource() : read is not null && totals is not null && kinds is not null &&
            read.EnabledKinds.SetEquals(kinds) && _summaryFeedKinds?.SetEquals(kinds)==true && _totalsFeedKinds?.SetEquals(kinds)==true &&
            ReferenceEquals(read,_totalsPublishedRead) && ReferenceEquals(target,_scopedTotalsGridOriginal) &&
            ReferenceEquals(read.Cursor,_totalsPublishedCursor) && Same(read.Cursor) &&
            ReferenceEquals(targetSeen,_totalsFeedObserved) && Same(targetSeen) && ReferenceEquals(burst.Cursor,_totalsFeedOwner) &&
            ReferenceEquals(read.Totals,_costTotalsData) && ReferenceEquals(totals,TotalsGrid) && ReferenceEquals(totalsRows,totals.ItemsSource) &&
            _totalsRevision==_serverRevision && !_totalsLoading && !_totalsBindingIncomplete && !_totalsProjection.IsPending &&
            _totalsPendingDisplay is null && !HasGridEdit(totals);
        bool Stable()=>ReferenceEquals(tab,CurrentAcceptedCellTab) && ReferenceEquals(burst.Preparation,preparation) && preparation.IsCompletedSuccessfully &&
            OrdinaryEstimateMoneyOwner && _publishedEstimateRevision==_serverRevision && session==_scopedSession && FinancialRootBasisCurrent(basis,"summary") &&
            ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) && ReferenceEquals(burst.Cursor,_scopedSummaryOwner) &&
            ReferenceEquals(sourceCursor,_scopedSummaryCursor) && ReferenceEquals(sourceCursor,_summaryFeedBasis) && Same(sourceCursor) &&
            ReferenceEquals(sourceSeen,_summaryFeedObserved) && Same(sourceSeen) && Same(_scopedFeedCursor??burst.Cursor) &&
            ReferenceEquals(kinds,_scopedFeedKinds) && kinds is not null && _summaryFeedKinds?.SetEquals(kinds)==true &&
            ReferenceEquals(supplier,_scopedSummarySuppliers) && ReferenceEquals(plans,_scopedSummaryPlans) && ReferenceEquals(sourceNumbers,_scopedSummaryNumbers) &&
            generation==_summaryDraftGeneration && filter==_summaryTransportFilterVersion && SummaryOptionsStillCurrent(options) &&
            SummaryDisplayOwnerCurrent && !_summaryReadOnlyShape && _summaryDeferredRows is null && !_summarySupplierDialogOpen &&
            !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && ReferenceEquals(tab.Grid,SummaryGrid) &&
            ReferenceEquals(tab.Rows,SummaryGrid.ItemsSource) && ReferenceEquals(data,_costSummaryData) &&
            ReferenceEquals(baseline,_summaryAggregateBaseline) && ReferenceEquals(baseline.AmountSnapshot,_summaryPublishedAmounts) &&
            burst.Accepted.SequenceEqual(tickets,ReferenceEqualityComparer.Instance) && reservations.SequenceEqual(heldReservations,ReferenceEqualityComparer.Instance) &&
            roots.SetEquals(tickets.Select(a=>a.Id)) && _summaryMoneyDrafts.Count==drafts.Length && tickets.Select((a,i)=>PendingOrConfirmedPrice(a) &&
                ReferenceEquals(drafts[i],_summaryMoneyDrafts.GetValueOrDefault(a.Command.Intent.OperationId)) &&
                ReferenceEquals(drafts[i]!.Inputs,a.Command.Intent.Changes)).All(x=>x) &&
            roots.All(id=>burst.LastFinancialReservation?.GetValueOrDefault(id) is {} latest &&
                drafts.LastOrDefault(d=>d!.RootReservation!.Position==id)?.PriceOwner is {} row &&
                GridSelectionScope.IsCurrentRow(SummaryGrid,row) && SummaryFinancialRootPaintCurrent(row,latest)) &&
            SummaryTileSellValue.Text==Money.Format(amounts.DocumentSell) && SummaryTileCostValue.Text==Money.Format(amounts.TotalCost) &&
            TargetStable();
        try
        {
            // Prepare invokes the actual paint callback before its own task
            // returns. No SQL ACK is awaited; the original FIFO is unchanged.
            await preparation;
            if(!Stable() || _visibleEstimateMode!="summary" || tab.CompanySummaryTotals is not null)return;
            using var timing=StartupTrace.Measure("company_summary_totals_display_proof");
            var before=await Task.Run(()=>cold
                ? SqlFinancialArticleSnapshot.CompanySummaryColdBaseline(articles!,client!.Value.Basis,burst.Nonce,rules!,
                    basis.Original,baseline.AmountSnapshot,folded,contract,default)
                : financial!.MatchesCompanySummaryRootMoney(basis.Original,baseline.AmountSnapshot,folded,contract,default) ? read!.Totals : null);
            if(before is null || !Stable() || _visibleEstimateMode!="summary" || tab.BeginOwnMove is not null)return;
            var paint=SqlServerCostTotals.ApplyFinancialAmounts(before,amounts,contract,noCost);
            var visits=new AcceptedCostVisits(()=>(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit),
                page=>page switch {"estimate"=>EstimateTablePanel.IsVisible,"materials"=>MaterialsPanel.IsVisible,"summary"=>SummaryPanel.IsVisible,_=>TotalsPanel.IsVisible},()=>_totalsFeedVisit);
            bool Owns()=>visits.Current && Stable();
            tab.BeginOwnMove=(from,to)=>from is ("summary" or "totals") && to is ("summary" or "totals")
                ? visits.Begin(from,to,Stable):null;
            tab.CompanySummaryTotals=new(cold?null:read,before,paint,Owns);
        }
        catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);} // incomplete proof leaves the protected original route
    }
}
