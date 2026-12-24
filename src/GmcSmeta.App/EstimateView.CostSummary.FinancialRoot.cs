using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record SummaryFinancialRootOffer(ScopedFinancialBasis Basis,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> Plans,SqlMaterialMarkupOriginal Operand,
        CostSummaryData Data,CostSummaryRow Native,SqlFinancialGraphCommand.FinancialRootSeries.Reservation? Previous);

    // One ordinary physical row, an existing procurement ID and SQL NULL fact.
    // The financial graph, typed plan operand and displayed cost row must all
    // belong to the same current publication. Group selectors are not roots.
    private SummaryFinancialRootOffer? SummaryFinancialRoot(SummaryRow row,string column,EstimateDocument estimate)
    {
        if(column is not ("m_ucost" or "m_uprice" or "qty") || estimate.Locked ||
            !_isKp || _doc.IsStage || _inlineStagesOn || _visibleEstimateMode!="summary" || !SummaryPanel.IsVisible ||
            _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered ||
            _summaryReadOnlyShape || !SummaryDisplayOwnerCurrent || _summarySupplierDialogOpen ||
            _summaryProjection.IsPending || _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            row is not {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,
                SupplierMixed:false,SupplierGroupKey:null,MemberIds:[var id]} || id<=0 || id!=row.PositionId ||
            !SummaryCommandPolicy.CanEdit(row.Kind,column,false,false,1,id,false) ||
            _scopedSummaryCursor is not {IsPartial:false} cursor ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            _scopedSummaryFinancial is not {} basis || !FinancialBasisCurrent(basis,cursor) ||
            ScopedSummaryNumericField(column) is not {} field ||
            _scopedSummaryNumbers?.Numbers.ContainsKey((id,field))==true ||
            !FinancialRootAvailable(id,"summary",basis,field) ||
            _scopedSummaryPlans is not {} plans || !plans.TryGetValue(id,out var operand) ||
            basis.FinancialRoots?.Operands.TryGetValue(id,out var proved)!=true || !ReferenceEquals(operand,proved) ||
            _costSummaryData is not {} data || !CostRowPreview.TryGetUniqueById(data.Rows,id,SqlServerCostSummary.PreviewRowId,out var native) ||
            native is not {ProcurementIdentityKnown:true,NativeProcurementId:>0,FactPrice:null,Fact:false,Kids:false,Work:false} ||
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
        if(!TryFinancialRootProjection(basis,id,field,out _,out _,out var latest) ||
            FinancialRootDisplayChain(latest) is null ||
            !SummaryFinancialRootPaintCurrent(row,latest))return null;
        return new(basis,plans,operand,data,native,latest);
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
        if(_estimate is not {} document || SummaryFinancialRoot(row,edit.Field,document) is not {} current ||
            !ReferenceEquals(offer.Basis,current.Basis) || !ReferenceEquals(offer.Plans,current.Plans) ||
            !ReferenceEquals(offer.Operand,current.Operand) || !ReferenceEquals(offer.Data,current.Data) ||
            !ReferenceEquals(offer.Native,current.Native) || !ReferenceEquals(offer.Previous,current.Previous) ||
            ScopedSummaryNumericField(edit.Field) is not {} field ||
            !ScopedSummaryInlineAdmissionCurrent(edit))return false;
        // An unsupported literal may still go through the established single
        // price route while idle, never while an independent series owns FIFO.
        if(!TryFinancialRootReservation(offer.Basis,row.PositionId,field,input,out var reservation) || reservation is null)
            return _scopedCellBurst?.FinancialRootBasis is not null || field=="qty"?false:null;
        if(!ReferenceEquals(offer.Previous,reservation.Previous))return false;
        var change=reservation.Change;

        var basis=offer.Basis;var native=offer.Native;var data=offer.Data;var grid=SummaryGrid;
        var items=grid.ItemsSource;var seen=_summaryFeedObserved;var kinds=_summaryFeedKinds;
        var supplier=_scopedSummarySuppliers;var session=_scopedSession;var options=CaptureSummaryProjectionOptions();
        var generation=_summaryViewRestoreGeneration;var filter=_summaryTransportFilterVersion;
        var id=native.Id;
        var qtyRaw=row.QtyRaw;var saleRaw=row.PriceUnitRaw;var costRaw=row.CostUnitRaw;
        // This continuation belongs to the immutable native owner and the
        // mounted collection, not the editor in focus. Other own row paints
        // may coexist; a replaced view/native proof cannot inherit this lease.
        bool Owns()=>!_detached && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
            _visibleEstimateMode=="summary" && SummaryPanel.IsVisible && _summaryMode=="kp" &&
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
            !row.IsFact && !row.SupplierMixed && row.SupplierGroupKey is null && !row.HasKids;
        if(!Owns() || ProjectSummaryRootMoney(row,native,data,change,Owns,
                graph=>basis.FinancialRoots!.OwnsCommand(graph,basis.Original,id,field),reservation) is not {} paint)return false;
        return QueueFinancialRoot(row,id,"summary",field,input,row.Name,basis,Owns,paint.Begin,paint.Prepared,reservation:reservation);
    }
}
