using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using FinancialReservation = GmcSmeta.Core.Db.SqlFinancialGraphCommand.FinancialRootSeries.Reservation;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Distinct ordinary physical KP roots with already owned native operands.
    // The destination is only a display loan; it never becomes a writer.
    private static bool CompanyEstimateTotalsLiteral(FinancialReservation ticket) =>
        ticket is {Previous:null,Label:null,Field:"qty" or "price",Position:>0 and <=int.MaxValue} &&
        ticket.Before.ProcurementId is >0 && ticket.Before.Fact.Value is null &&
        ticket.Before.Plan.Formulas.Equals(ticket.After.Plan.Formulas) &&
        ticket.Change.Target==new SqlWriteTarget(SqlWriteEntity.Position,ticket.Position,ticket.Field) &&
        ticket.Change.Desired.Value is double && SqlFormulaKeyEvidence.Read(ticket.Before.Plan.Formulas,ticket.Field).Value is null;

    private bool CompanyEstimateTotalsCandidate(ScopedCellBurst burst)
    {
        if(_visibleEstimateMode!="estimate" || _financialRootPassive is not null || !OrdinaryEstimateMoneyOwner ||
            !PhysicalRootMoneyView || burst is not {FinancialRootBasis:{} basis,CostTabOwner:null,LinkedPriceSeries:null,
                Arrival:null,AddressedPurchaseLane:false,GroupLane:null,MixedArticleRead:null,
                FinancialReservations:{} tickets,CompanyRows:{} roots} ||
            tickets.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || tickets.Count!=burst.Accepted.Count ||
            roots.Count!=tickets.Count || HasFinancialRootNotes(burst) || !SqlNoteWriteBaseline.IsIndependentNumericOwner(basis.Original.Identity) ||
            TryFinancialRootParentProjection(burst,tickets[0]) is null ||
            !(_totalsPublishedRead is {HistoryLost:false,HeaderBasis:{Amounts:{Exact:true}}} held &&
                held.Original?.LegalOwner==basis.Original.Identity && held.HasOwnHeaderBasis(burst.Nonce) &&
                held.Cursor.IsSameCompletedCheckpoint(burst.Cursor) ||
             ColdAcceptedAvailable("totals") && _costOpeningPrewarm is {} warm &&
                warm.CompanyOwner==basis.Original.Identity && MatchCostOpeningPrewarm(warm) is not null))return false;
        var ids=new HashSet<long>();
        for(int i=0;i<tickets.Count;i++)
        {
            var ticket=tickets[i];var accepted=burst.Accepted[i];
            if(!CompanyEstimateTotalsLiteral(ticket) || !ids.Add(ticket.Position) || !roots.Contains(ticket.Position) ||
                accepted.Id!=ticket.Position || accepted.Field!=ticket.Field || !PendingOrConfirmedPrice(accepted) ||
                accepted.Command.Adapter is not SqlFinancialGraphCommand command ||
                basis.FinancialRoots?.OwnsCommand(command,basis.Original,accepted.Id,accepted.Field,ticket)!=true ||
                RowViewIndex.MountedPosition((int)ticket.Position) is not
                    {IsGroup:false,IsVirtual:false,IsSub:false,IsAreaSummary:false,OutOfKp:false})return false;
        }
        return true;
    }

    // No second estimate calculation. The existing immutable parent projection
    // and indexed native Summary in the completed Totals packet supply the
    // only amounts. Header terms, raw client and procurement proof agree.
    private static CostTotalsData? ProjectCompanyEstimateTotals(SqlServerCostTotals.OwnedTotals read,
        SqlFinancialGraphOriginal graph,EstimateDocument source,EstimateDeletePreview.RootSaleProjection parent,
        IReadOnlyList<FinancialReservation> tickets,IReadOnlyList<SqlWriteChange>[] folded,CancellationToken token)
    {
        if(read.HeaderBasis is not {} header || !ReferenceEquals(parent.Source,source) || parent.Applied!=tickets.Count ||
            tickets.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || folded.Length!=tickets.Count)return null;
        var ids=new HashSet<long>();
        for(int i=0;i<tickets.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            var ticket=tickets[i];
            if(!CompanyEstimateTotalsLiteral(ticket) || !ids.Add(ticket.Position) ||
                folded[i] is not [var change] || change!=ticket.Change ||
                !CostRowPreview.TryGetUniqueById(header.Summary.Rows,ticket.Position,SqlServerCostSummary.PreviewRowId,out var row,token) ||
                row is not {ProcurementIdentityKnown:true,NativeProcurementId:>0,Fact:false,FactPrice:null,Kids:false,Work:false,
                    NativeReadValues:{} sale,NativeCostValues:{SupplierKnown:true} costs} ||
                row.NativeProcurementId!=ticket.Before.ProcurementId ||
                ticket.Before.Quantity is not {} qty || !sale.MatchesSaleBefore("qty",qty) ||
                !sale.MatchesSaleBefore("price",ticket.Before.Sale.Price) ||
                !costs.MatchesBefore("purchase_price",ticket.Before.Plan.Price) ||
                !costs.MatchesBefore("cost_price",ticket.Before.Fact))return null;
        }
        if(AcceptedMoneyImage.Create(source,parent.Document,folded,token) is not {} image ||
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
            burst is not {FinancialRootBasis:{} basis,FinancialReservations:{} reservations,CompanyRows:{} roots} ||
            TryFinancialRootParentProjection(burst,reservations[0]) is not {} projection ||
            FinancialRootLiteralContractInputs(burst) is not {} folded)return;
        var tickets=reservations.ToArray();var accepted=burst.Accepted.ToArray();
        var rows=tickets.Select(t=>RowViewIndex.MountedPosition((int)t.Position)!).ToArray();
        var sources=rows.Select(r=>r.Source).ToArray();var prep=burst.Preparation;
        var edits=tickets.Select(t=>new EstimateEditPreview.Edit((int)t.Position,t.Field,t.Input){FinancialReservation=t}).ToArray();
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
            tickets.Select((t,i)=>ReferenceEquals(rows[i],RowViewIndex.MountedPosition((int)t.Position)) &&
                ReferenceEquals(sources[i],rows[i].Source)).All(x=>x) &&
            ReferenceEquals(reservations,burst.FinancialReservations) && reservations.SequenceEqual(tickets,ReferenceEqualityComparer.Instance) &&
            ReferenceEquals(roots,burst.CompanyRows) && roots.SetEquals(tickets.Select(t=>t.Position)) && !HasFinancialRootNotes(burst) &&
            burst.Accepted.SequenceEqual(accepted,ReferenceEqualityComparer.Instance) && accepted.All(PendingOrConfirmedPrice) &&
            ReferenceEquals(basis,burst.FinancialRootBasis) && FinancialRootBasisCurrent(basis,"estimate") &&
            ReferenceEquals(projection,TryFinancialRootParentProjection(burst,tickets[0])) &&
            ReferenceEquals(kinds,_scopedFeedKinds) && Same(_scopedFeedCursor??burst.Cursor) && TargetStable();
        try
        {
            await prep;
            if(!Stable() || !visits.Current || _visibleEstimateMode!="estimate" || tab.CompanySummaryTotals is not null)return;
            var parent=await projection;
            if(parent is null || !Stable() || !visits.Current)return;
            // The source may already have published some or all of these
            // exact tokens. Reuse that frame, or append only the remaining
            // selected edits to the shared first projection. Never recapture
            // the entire KP to prepare the sibling's display.
            if(tickets.Length>1 && _rootSaleMoney is {} held && ReferenceEquals(held.Source,burst.Document) &&
                held.Applied>=1 && held.Applied<=tickets.Length && _rootSaleMode && RootSaleOwner(burst.Document) &&
                ReferenceEquals(_rootSaleBurst,burst) && _cellMoneyEdits.Count==tickets.Length &&
                _cellMoneyEdits.Select((e,i)=>ReferenceEquals(e.FinancialReservation,tickets[i])).All(x=>x))parent=held;
            var paint=await Task.Run(()=>ExtendRootSales(parent,edits,default) is {} all
                ? ProjectCompanyEstimateTotals(read,basis.Original,burst.Document,all,tickets,folded,default):null);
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
