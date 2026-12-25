using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record CompanySummaryTotalsPreview(SqlServerCostTotals.OwnedTotals? Read,CostTotalsData Before,
        CostTotalsData Paint,Func<bool> Current);

    private static bool StandaloneSummaryGroupWriter(SqlWritePreparedCommand writer) =>
        writer.Adapter is SqlPurchasePriceKeyCommand command && command.HasDisplayedGroup &&
        (command.RequiresOwnedSummarySaleJournalProof || command.IsOwnedSummarySupplierWorkCost) &&
        ReferenceEquals(command.Intent,writer.Intent) && command.ComponentPositionIds.Length==0;

    // No synthetic writable burst: exactly one actual admitted command, its
    // existing detached SummaryMoneyDraft, and one observed display visit lease.
    private void CaptureAdmittedSummaryGroup(SqlWritePreparedCommand writer,Task<ContractCellSaveQueue.Receipt> completion,
        CellEditRecoveryLedger.Attempt recovery,Action<PendingCellOutcome> settled)
    {
        if(_summaryAggregateBaseline is not {} baseline || !_summaryMoneyDrafts.TryGetValue(writer.Intent.OperationId,out var draft) ||
            !draft.AwaitStandaloneGroup)return;
        try
        {
            if(completion.IsCompleted || !draft.Complete || draft.Text || _summaryMoneyDrafts.Count!=1 ||
                !ReferenceEquals(draft.Inputs,writer.Intent.Changes) || !StandaloneSummaryGroupWriter(writer) ||
                writer.Adapter is not SqlPurchasePriceKeyCommand command || !SqlServerCostSummary.UnsignedMaterialOwner(writer,_contractId) ||
                !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null || _visibleEstimateMode!="summary" ||
                _scopedEstimatePollTimer is null || _estimate is not {} doc || _scopedCursor is not {IsPartial:false} owner ||
                _scopedReadNonce is not {} nonce || SummaryGrid is not {} grid || grid.ItemsSource is not {} rows ||
                _summarySalePreviewOwner is not {} paint || _costSummaryData is not {} data ||
                !ReferenceEquals(data,baseline.AmountSnapshot.Data) || !baseline.AmountSnapshot.Exact ||
                !draft.Rows.Keys.ToHashSet().SetEquals(command.PositionIds) || !draft.Rows.Keys.ToHashSet().SetEquals(recovery.PositionIds) ||
                !command.MatchesOwnedGroupComposition(recovery.PositionIds))return;
            var session=_scopedSession;var connection=_sqlConnectionString;var cursor=_scopedSummaryCursor;var observed=_summaryFeedObserved;
            var options=CaptureSummaryProjectionOptions();var filter=_summaryTransportFilterVersion;var kinds=_scopedFeedKinds;
            var native=_scopedSummaryNumbers;var suppliers=_scopedSummarySuppliers;var financial=_scopedSummaryFinancial;
            bool Mounted()=>!_detached && session==_scopedSession && nonce==_scopedReadNonce && connection==_sqlConnectionString &&
                ReferenceEquals(owner,_scopedCursor) && ReferenceEquals(doc,_estimate) && ReferenceEquals(cursor,_scopedSummaryCursor) &&
                ReferenceEquals(data,_costSummaryData) && ReferenceEquals(baseline,_summaryAggregateBaseline) &&
                ReferenceEquals(grid,SummaryGrid) && ReferenceEquals(rows,grid.ItemsSource) &&
                _summaryMoneyDrafts.Count==1 && ReferenceEquals(draft,_summaryMoneyDrafts.GetValueOrDefault(writer.Intent.OperationId));
            bool Same(SqlWriteFeedCursor? c)=>c?.IsSameCompletedCheckpoint(owner)==true;
            bool Stable()=>Mounted() && OrdinaryEstimateMoneyOwner && SummaryDisplayOwnerCurrent && !_summaryReadOnlyShape &&
                !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
                _scopedUnresolved is null && _saveError is null && _publishedEstimateRevision==_serverRevision &&
                ReferenceEquals(paint,_summarySalePreviewOwner) && ReferenceEquals(owner,_scopedSummaryOwner) &&
                ReferenceEquals(cursor,_summaryFeedBasis) && Same(cursor) && ReferenceEquals(observed,_summaryFeedObserved) && Same(observed) &&
                Same(_scopedFeedCursor??owner) && ReferenceEquals(kinds,_scopedFeedKinds) && kinds is not null && _summaryFeedKinds?.SetEquals(kinds)==true &&
                kinds.Contains(writer.Intent.Kind) && ReferenceEquals(native,_scopedSummaryNumbers) && ReferenceEquals(suppliers,_scopedSummarySuppliers) &&
                ReferenceEquals(financial,_scopedSummaryFinancial) && filter==_summaryTransportFilterVersion && SummaryOptionsStillCurrent(options);
            var visits=new AcceptedCostVisits(()=>(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit),
                page=>page switch {"estimate"=>EstimateTablePanel.IsVisible,"materials"=>MaterialsPanel.IsVisible,"summary"=>SummaryPanel.IsVisible,_=>TotalsPanel.IsVisible},()=>_totalsFeedVisit);
            bool Owns()=>!completion.IsCompleted && visits.Current && Stable();
            if(StartStandaloneMoney(doc,owner,nonce,recovery.PositionIds[0],writer,completion,recovery,settled,Owns,
                SqlPositionNumericPolicy.Column(command.Field)) is not {} tab)return;
            tab.BeginOwnMove=(from,to)=>from is ("summary" or "totals") && to is ("summary" or "totals") &&
                (to=="summary" || tab.CompanySummaryTotals?.Current()==true) ? visits.Begin(from,to,Stable):null;
            tab.WithdrawSummaryGroup=()=>
            {
                // No writer-visit rebase: only the same captured source may
                // lose this provisional image, including while Totals is visible.
                bool OwnedSource()=>ReferenceEquals(tab,_acceptedCellTab) && Mounted();
                if(!OwnedSource())return;
                ++_summaryDraftGeneration;_summaryMoneyRequest.Cancel();_summaryRetryFrame=null;
                RestoreSummaryMoneyShape(OwnedSource);
                if(!OwnedSource())return;
                ClearSummarySalePreview(paint);
                if(!OwnedSource())return;
                ClearSummaryAggregateLabels();
                if(OwnedSource())PaintSummaryTileValues(baseline,_summaryMissingIndex,publicationCurrent:OwnedSource);
                if(OwnedSource())ShowSummaryMissingCaption();
            };
        }
        finally
        {
            if(ReferenceEquals(baseline,_summaryAggregateBaseline) && ReferenceEquals(draft,_summaryMoneyDrafts.GetValueOrDefault(writer.Intent.OperationId)))
                RefreshSummaryMoneyDrafts(baseline);
        }
    }

    // Reuse the already computed global amounts from the actual group draft.
    // Cold and warm destinations share the existing immutable Totals binder.
    private async void CaptureStandaloneSummaryTotals(AcceptedCellTab tab,SummaryProjection baseline,
        CostSummaryAmounts.Snapshot after,ContractTotals contract)
    {
        var burst=tab.Burst;var data=baseline.AmountSnapshot.Data;
        if(tab.CompanySummaryTotals is not null || tab.WithdrawSummaryGroup is null || tab.Mode!="summary" ||
            !ReferenceEquals(tab,NavigableCellTab) || _visibleEstimateMode!="summary" || _summaryReadOnlyShape ||
            !ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot) || !after.Exact || after.Data.DocumentTotals!=contract ||
            after.Amounts.DocumentMaterialSell!=contract.Materials || after.Amounts.DocumentWorkSell!=contract.Smr ||
            _scopedSummaryArticles is not {Schema32Fixture:true,LegalOwner:null,StageGroup:false,Locked.Value:false} articles ||
            articles.ContractId!=_contractId || articles.ObjectId!=_objectId || articles.ProtocolEpoch!=burst.Cursor.ProtocolEpoch)return;
        var cold=ColdAcceptedAvailable("totals",tab);var read=_totalsPublishedRead;var targetRows=TotalsGrid?.ItemsSource;
        var header=_summaryClientHeader;var rules=_scopedSummaryTotalsRules;var generation=_summaryDraftGeneration;
        var kinds=_scopedFeedKinds;var options=CaptureSummaryProjectionOptions();var targetSeen=_totalsFeedObserved;
        bool Same(SqlWriteFeedCursor? c)=>c?.IsSameCompletedCheckpoint(burst.Cursor)==true;
        bool ColdSource()=>header is {} held && rules is not null && _summaryClientHeader is {} now &&
            ReferenceEquals(held.Data,data) && ReferenceEquals(now.Data,data) && ReferenceEquals(held.Cursor,_scopedSummaryCursor) &&
            ReferenceEquals(now.Cursor,held.Cursor) && Same(held.Cursor) && held.Nonce==burst.Nonce && now.Nonce==held.Nonce &&
            ReferenceEquals(held.Basis,now.Basis) && ReferenceEquals(held.Basis.Document,data.DocumentTotals) &&
            held.Basis.Document==burst.Document.Totals && ReferenceEquals(rules,_scopedSummaryTotalsRules) &&
            rules.Has(held.Basis.Document.Form,"vat_top")==burst.Document.VatTop && ColdAcceptedAvailable("totals",tab);
        bool TargetStable()=>cold ? ColdSource() : read is {HistoryLost:false} && targetRows is not null &&
            read.Original is {} original && articles.SameMixedHeader(original) && read.HasOwnHeaderBasis(burst.Nonce) &&
            read.Document==burst.Document.Totals && ReferenceEquals(read,_totalsPublishedRead) && ReferenceEquals(original,_scopedTotalsGridOriginal) &&
            ReferenceEquals(read.Totals,_costTotalsData) && ReferenceEquals(read.Cursor,_totalsPublishedCursor) && Same(read.Cursor) &&
            ReferenceEquals(targetSeen,_totalsFeedObserved) && Same(targetSeen) && ReferenceEquals(burst.Cursor,_totalsFeedOwner) &&
            ReferenceEquals(targetRows,TotalsGrid?.ItemsSource) && _totalsRevision==_serverRevision && !_totalsLoading && !_totalsBindingIncomplete &&
            !_totalsProjection.IsPending && _totalsPendingDisplay is null && !HasGridEdit(TotalsGrid) && kinds is not null &&
            read.EnabledKinds.SetEquals(kinds) && _totalsFeedKinds?.SetEquals(kinds)==true;
        bool Stable()=>ReferenceEquals(tab,NavigableCellTab) && generation==_summaryDraftGeneration && SummaryOptionsStillCurrent(options) &&
            ReferenceEquals(baseline,_summaryAggregateBaseline) && ReferenceEquals(baseline.AmountSnapshot,_summaryPublishedAmounts) &&
            ReferenceEquals(articles,_scopedSummaryArticles) && ReferenceEquals(kinds,_scopedFeedKinds) && TargetStable();
        try
        {
            if(!Stable())return;
            var before=await Task.Run(()=>cold ? SqlFinancialArticleSnapshot.OrdinarySummaryColdBaseline(articles,header!.Value.Basis,rules!,baseline.AmountSnapshot) :
                read!.HeaderBasis?.MatchesOrdinarySummarySource(articles,baseline.AmountSnapshot,default)==true ? read.Totals : null);
            if(before is null || !Stable() || _visibleEstimateMode!="summary" || tab.CompanySummaryTotals is not null)return;
            var projected=SqlServerCostTotals.ApplyFinancialAmounts(before,after.Amounts,contract,after.NoCost);
            tab.CompanySummaryTotals=new(cold?null:read,before,projected,Stable);
        }
        catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
    }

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
