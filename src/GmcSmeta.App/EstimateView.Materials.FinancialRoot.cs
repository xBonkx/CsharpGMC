using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One ordinary physical root with the SAME existing procurement row and
    // an actual SQL NULL invoice cost. Other purchases (including actual zero,
    // component/group, signed and linked stage rows) keep their old admission.
    private (ScopedFinancialBasis Financial, ScopedMaterialsMarkupBasis Snapshot, SqlMaterialMarkupOriginal Original)?
        MaterialsFinancialRootPlan(MaterialsRow row,string field,SqlWriteFeedCursor cursor)
    {
        if(field!="purchase_price" || _materialsMode!="kp" || _visibleEstimateMode!="materials" ||
            _materialsFilterDeferred || _materialsLoading || _materialsBusy || _inlineStagesOn ||
            _estimate is not {Locked:false} || !_isKp || _doc.IsStage ||
            row is not { IsGroup:false,IsSub:false,IsSystemHeader:false,HasChildren:false,HasFact:false,
                Source:{ParentId:null,NativeProcurementId:>0,Fact:null,Work:false,IsAreaSummary:false} source } ||
            source.Id!=row.PositionId || _scopedMaterialsFinancial is not {} basis ||
            !FinancialBasisCurrent(basis,cursor) || !FinancialRootAvailable(row.PositionId,"materials",basis,field) ||
            ScopedMaterialsFinancialPlan(row,field,cursor) is not {} plan ||
            !ReferenceEquals(basis,plan.Financial) || plan.Original.ProcurementId!=source.NativeProcurementId ||
            plan.Original.Fact.Value is not null) return null;
        return plan;
    }

    // A null offer means the original (idle) formula/graph editor may handle
    // the input. Never fall into it while a prior independent series owns FIFO.
    private bool? TryQueueMaterialsFinancialPlan(ScopedMaterialsEditor editor,string input)
    {
        var row=editor.Row;var field=editor.Field;
        // The common financial FIFO currently reserves non-empty literal inputs.
        // Clear/formula keep their original idle route; never force a new writer.
        if(string.IsNullOrWhiteSpace(input) || editor.FinancialPlan is not {} plan || MaterialsFinancialRootPlan(row,field,editor.Cursor) is not {} current ||
            !ReferenceEquals(plan.Financial,current.Financial) || !ReferenceEquals(plan.Snapshot,current.Snapshot) ||
            !ReferenceEquals(plan.Original,current.Original) ||
            !TryFinancialRootLiteral(plan.Financial,row.PositionId,field,input,out var price) || price is null)
            return _scopedCellBurst?.FinancialRootBasis is not null ? false : null;
        if(row.Source is not {} source || MaterialsGrid is not {} grid)return false;
        // Exact same native price change drives the canonical existing Material
        // display math before the command preparation/SQL. No optimistic receipt.
        var painted=ProjectMaterialsMoney([price],field,new Dictionary<long,CostMaterialsPosition>{{source.Id,source}},[row])
            .GetValueOrDefault(row);
        if(painted?.PreparedMoneyBatch is null)
            return _scopedCellBurst?.FinancialRootBasis is not null ? false : null;

        var owner=_scopedCursor;var observed=_materialsFeedObserved;var kinds=_materialsFeedKinds;
        var session=_scopedSession;var connection=_sqlConnectionString;var items=grid.ItemsSource;
        var load=_materialsLoadVersion;var order=_materialsOrderVersion;var filter=ExportFilter();var built=_materialsBuilt;
        bool Owns()=>!_detached && _visibleEstimateMode=="materials" && MaterialsPanel.IsVisible &&
            _materialsMode=="kp" && editor.Nonce==_scopedReadNonce && session==_scopedSession &&
            editor.Contract==_contractId && connection==_sqlConnectionString && _materialsRevision==_serverRevision &&
            editor.Visit==_materialsFeedVisit && load==_materialsLoadVersion && order==_materialsOrderVersion &&
            filter==ExportFilter() && ReferenceEquals(built,_materialsBuilt) &&
            ReferenceEquals(owner,_scopedCursor) && ReferenceEquals(editor.Cursor,_scopedMaterialsCursor) &&
            ReferenceEquals(editor.Cursor,_materialsFeedBasis) && ReferenceEquals(observed,_materialsFeedObserved) &&
            ReferenceEquals(kinds,_materialsFeedKinds) && ReferenceEquals(plan.Financial,_scopedMaterialsFinancial) &&
            ReferenceEquals(plan.Snapshot,_scopedMaterialsMarkup) &&
            plan.Snapshot.Originals.TryGetValue(source.Id,out var same) && ReferenceEquals(plan.Original,same) &&
            ReferenceEquals(editor.Originals,_scopedMaterialsCells) && ReferenceEquals(editor.Snapshot,_materialsData) &&
            ReferenceEquals(editor.InvoiceFactBasis,_scopedMaterialsInvoiceFact) &&
            ReferenceEquals(editor.SupplierBasis,_scopedMaterialsSupplier) && ReferenceEquals(source,row.Source) &&
            _materialsById.TryGetValue(source.Id,out var shown) && ReferenceEquals(source,shown) &&
            ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            GridSelectionScope.IsCurrentRow(grid,row) && editor.Ids is [var id] && id==source.Id && row.PositionId==id &&
            source.NativeProcurementId==plan.Original.ProcurementId && source.Fact is null &&
            !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
            !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending;
        // Admission alone binds the visible editor. Once accepted, the FIFO's
        // persistent owner is the immutable source/typed snapshot above plus
        // exact live collection membership (not keyboard focus or selection).
        // A later own pending display does not become a new native original.
        bool Admitting()=>Owns() &&
            row.Name==source.Name && row.Unit==source.Unit && row.Plan==source.Plan &&
            row.UnitCost==source.Plan && row.Price==source.Price && row.CostRaw==MaterialsPlanInput(source) && !row.HasFact;
        if(!Admitting())return false;
        return QueueFinancialRoot(row,source.Id,"materials",field,input,"Материалы: "+row.Name,plan.Financial,Owns,
            ()=>Admitting()?BeginMaterialsCellDisplay(editor,painted.CostText,MaterialDisplayCell.Cost,painted):null);
    }
}
