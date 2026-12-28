using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One ordinary physical KP root with an already owned native operand.
    // The destination is only a display loan; it never becomes a writer.
    private bool CompanyEstimateTotalsCandidate(ScopedCellBurst burst) =>
        _visibleEstimateMode=="estimate" && _financialRootPassive is null && OrdinaryEstimateMoneyOwner &&
        PhysicalRootMoneyView &&
        burst is {FinancialRootBasis:{} basis,CostTabOwner:null,LinkedPriceSeries:null,Arrival:null,AddressedPurchaseLane:false,
            GroupLane:null,MixedArticleRead:null,FinancialReservations:[var ticket],CompanyRows:{Count:1},Accepted:[var first]} &&
        !HasFinancialRootNotes(burst) && SqlNoteWriteBaseline.IsIndependentNumericOwner(basis.Original.Identity) &&
        ticket is {Previous:null,Label:null,Field:"qty" or "price",Position:>0 and <=int.MaxValue} &&
        ticket.Before.ProcurementId is >0 && ticket.Before.Fact.Value is null &&
        ticket.Before.Plan.Formulas.Equals(ticket.After.Plan.Formulas) &&
        ticket.Change.Desired.Value is double && SqlFormulaKeyEvidence.Read(ticket.Before.Plan.Formulas,ticket.Field).Value is null &&
        first.Id==ticket.Position && first.Field==ticket.Field && first.Command.Adapter is SqlFinancialGraphCommand number &&
        basis.FinancialRoots?.OwnsCommand(number,basis.Original,first.Id,first.Field,ticket)==true &&
        PendingOrConfirmedPrice(first) && burst.CompanyRows.Contains(ticket.Position) &&
        TryFinancialRootParentProjection(burst,ticket) is not null &&
        (_totalsPublishedRead is {HistoryLost:false,HeaderBasis:{Amounts:{Exact:true}}} held &&
            held.Original?.LegalOwner==basis.Original.Identity && held.HasOwnHeaderBasis(burst.Nonce) &&
            held.Cursor.IsSameCompletedCheckpoint(burst.Cursor) ||
         ColdAcceptedAvailable("totals") && _costOpeningPrewarm is {} warm &&
            warm.CompanyOwner==basis.Original.Identity && MatchCostOpeningPrewarm(warm) is not null) &&
        RowViewIndex.MountedPosition((int)ticket.Position) is
            {IsGroup:false,IsVirtual:false,IsSub:false,IsAreaSummary:false,OutOfKp:false};

    // No second estimate calculation. The first existing parent projection and
    // the same indexed native Summary in the completed Totals packet supply
    // the only amounts. Header terms, raw client and procurement proof agree.
    private static CostTotalsData? ProjectCompanyEstimateTotals(SqlServerCostTotals.OwnedTotals read,
        SqlFinancialGraphOriginal graph,EstimateDocument source,EstimateDeletePreview.RootSaleProjection parent,
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation ticket,IReadOnlyList<SqlWriteChange>[] folded,
        CancellationToken token)
    {
        if(read.HeaderBasis is not {} header || !ReferenceEquals(parent.Source,source) || parent.Applied!=1 ||
            folded is not [[var change]] || change!=ticket.Change ||
            !CostRowPreview.TryGetUniqueById(header.Summary.Rows,ticket.Position,SqlServerCostSummary.PreviewRowId,out var row) ||
            row is not {ProcurementIdentityKnown:true,NativeProcurementId:>0,Fact:false,FactPrice:null,Kids:false,Work:false,
                NativeReadValues:{} sale,NativeCostValues:{SupplierKnown:true} costs} ||
            row.NativeProcurementId!=ticket.Before.ProcurementId ||
            ticket.Before.Quantity is not {} qty || !sale.MatchesSaleBefore("qty",qty) ||
            !sale.MatchesSaleBefore("price",ticket.Before.Sale.Price) ||
            !costs.MatchesBefore("purchase_price",ticket.Before.Plan.Price) ||
            !costs.MatchesBefore("cost_price",ticket.Before.Fact) ||
            AcceptedMoneyImage.Create(source,parent.Document,folded,token) is not {} image ||
            !header.MatchesCompanySummaryRootMoney(graph,header.Amounts,folded,image.Document.Totals,token) ||
            image.ProjectSummary(header.Summary,header.Amounts,token) is not {Exact:true} after ||
            after.Data.DocumentTotals!=image.Document.Totals ||
            after.Amounts.DocumentMaterialSell!=image.Document.Totals.Materials ||
            after.Amounts.DocumentWorkSell!=image.Document.Totals.Smr)return null;
        return SqlServerCostTotals.ApplyFinancialAmounts(read.Totals,after.Amounts,image.Document.Totals,after.NoCost);
    }

    private async void CaptureCompanyEstimateTotals(AcceptedCellTab tab)
    {
        var burst=tab.Burst;
        if(!CompanyEstimateTotalsCandidate(burst) ||
            burst is not {FinancialRootBasis:{} basis,FinancialReservations:[var ticket],Accepted:[var first]} ||
            TryFinancialRootParentProjection(burst,ticket) is not {} projection ||
            FinancialRootLiteralContractInputs(burst) is not {} folded ||
            RowViewIndex.MountedPosition((int)ticket.Position) is not {} row)return;
        var source=row.Source;var prep=burst.Preparation;
        var cold=ColdAcceptedAvailable("totals",tab);
        var prewarm=cold?_costOpeningPrewarm:null;
        var read=cold?prewarm is null?null:MatchCostOpeningPrewarm(prewarm):_totalsPublishedRead;
        var totalsRows=TotalsGrid?.ItemsSource;var targetSeen=_totalsFeedObserved;var kinds=_scopedFeedKinds;
        if(read is not {HistoryLost:false,Original:{} original,HeaderBasis:{Amounts:{Exact:true}} header} ||
            read.MinimumValidVersion>burst.Cursor.Version || !read.Cursor.IsSameCompletedCheckpoint(burst.Cursor) ||
            original.LegalOwner!=basis.Original.Identity || !read.HasOwnHeaderBasis(burst.Nonce) ||
            !SqlTotalsArticleCommand.CompanyClientReadback(original) || read.Totals.Locked ||
            read.Document!=burst.Document.Totals || header.Summary.Origin?.ContractId!=burst.Document.ContractId ||
            kinds is null || !read.EnabledKinds.SetEquals(kinds) ||
            (cold?prewarm?.CompanyOwner!=basis.Original.Identity:totalsRows is null))return;
        var visits=new AcceptedCostVisits(()=>(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit),
            page=>FinancialRootPanel(page)?.IsVisible==true,()=>_totalsFeedVisit);
        bool Same(SqlWriteFeedCursor? c)=>c?.IsSameCompletedCheckpoint(burst.Cursor)==true;
        bool TargetStable()=>cold
            ? prewarm is not null && ReferenceEquals(read,MatchCostOpeningPrewarm(prewarm)) && ColdAcceptedAvailable("totals",tab)
            : ReferenceEquals(read,_totalsPublishedRead) && ReferenceEquals(original,_scopedTotalsGridOriginal) &&
                ReferenceEquals(read.Totals,_costTotalsData) && ReferenceEquals(read.Cursor,_totalsPublishedCursor) &&
                Same(read.Cursor) && ReferenceEquals(targetSeen,_totalsFeedObserved) && Same(targetSeen) &&
                ReferenceEquals(burst.Cursor,_totalsFeedOwner) && ReferenceEquals(totalsRows,TotalsGrid?.ItemsSource) &&
                _totalsRevision==_serverRevision && !_totalsLoading && !_totalsBindingIncomplete &&
                !_totalsProjection.IsPending && _totalsPendingDisplay is null && !HasGridEdit(TotalsGrid) &&
                _totalsFeedKinds?.SetEquals(kinds)==true;
        bool Stable()=>ReferenceEquals(tab,CurrentAcceptedCellTab) && ReferenceEquals(prep,burst.Preparation) &&
            prep.IsCompletedSuccessfully && OrdinaryEstimateMoneyOwner && _financialRootPassive is null &&
            ReferenceEquals(tab.Grid,EstimateGrid) && ReferenceEquals(tab.Rows,EstimateGrid.ItemsSource) &&
            ReferenceEquals(row,RowViewIndex.MountedPosition((int)ticket.Position)) && ReferenceEquals(source,row.Source) &&
            burst.FinancialReservations is [var current] && ReferenceEquals(current,ticket) && !HasFinancialRootNotes(burst) &&
            burst.Accepted is [var input] && ReferenceEquals(input,first) && PendingOrConfirmedPrice(first) &&
            ReferenceEquals(basis,burst.FinancialRootBasis) && FinancialRootBasisCurrent(basis,"estimate") &&
            ReferenceEquals(projection,TryFinancialRootParentProjection(burst,ticket)) &&
            ReferenceEquals(kinds,_scopedFeedKinds) && Same(_scopedFeedCursor??burst.Cursor) && TargetStable();
        try
        {
            await prep;
            if(!Stable() || !visits.Current || _visibleEstimateMode!="estimate" || tab.CompanySummaryTotals is not null)return;
            var parent=await projection;
            if(parent is null || !Stable() || !visits.Current)return;
            var paint=await Task.Run(()=>ProjectCompanyEstimateTotals(read,basis.Original,burst.Document,parent,ticket,folded,default));
            if(paint is null || !Stable() || !visits.Current || _visibleEstimateMode!="estimate" || tab.BeginOwnMove is not null)return;
            bool Owns()=>visits.Current && Stable();
            tab.BeginOwnMove=(from,to)=>from is ("estimate" or "totals") && to is ("estimate" or "totals")
                ? visits.Begin(from,to,Stable):null;
            tab.CompanySummaryTotals=new(cold?null:read,read.Totals,paint,Owns);
            StartupTrace.Mark("company_estimate_totals_display_ready");
        }
        catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
    }
}
