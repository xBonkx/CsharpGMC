using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Capture only the display owner of ONE confirmed literal sale inverse,
    // never a new write admission, reservation or generic group history proof.
    // The existing selected-history worker will reread its full native operand,
    // exact journal window, ranges and parent/tab graph postimage.
    private Func<bool>? CaptureSameSingletonSaleHistoryOwner(ScopedFinancialBasis parent,ScopedFinancialBasis tab,
        SqlWriteFeedCursor floor,SqlWritePreparedCommand command,SqlWriteReceipt receipt)
    {
        Func<bool>? Refused(string reason)
        {
            StartupTrace.Mark("p0_native_materials_same_sale_history_capture_"+reason+"_refused");
            return null;
        }
        bool ExactHistory(IReadOnlyList<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> stack)=>
            stack.Count!=0 && ReferenceEquals(stack[^1].Command,command) &&
            ReferenceEquals(stack[^1].Result.Receipt,receipt) && SqlWriteReceipt.IsConfirmed(_scopedSession,command.Intent,stack[^1].Result);
        bool AcknowledgementCurrent()=>_scopedConfirmedReadback is {HistoryOwnerCurrent:true} current &&
            ReferenceEquals(current.Command,command) && ReferenceEquals(current.Receipt,receipt) &&
            (ExactHistory(_scopedUndo) || ExactHistory(_scopedRedo)) &&
            _saveAwaitingReadback && !_scopedWritePending && _scopedCellBurst is null &&
            _scopedCellReadbacks.Count==0 && _scopedStageReadbacks.Count==0 && !_stageReadbackRequired &&
            _scopedUnresolved is null && !_serverConflict && _saveError is null &&
            ScopedQueuePending==0 && !ScopedQueueBlocked;
        if(command.Adapter is not SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} writer ||
            !ReferenceEquals(command.Intent,writer.Intent) ||
            writer.OwnFinancialSaleHistoryValue(receipt,_scopedSession) is not {} change ||
            change.Target is not {Entity:SqlWriteEntity.Position,Field:"price",Id:>0} ||
            !AcknowledgementCurrent() || _doc.CompanyId is not >0 || _inlineStagesOn ||
            _visibleEstimateMode!="materials" || _materialsMode!="same" || _materialsSort!="kp" ||
            ExportFilter() is not {Query:"",NoCost:false,NoPrice:false,SystemId:null} ||
            _materialsFilterDeferred || _materialsLoading || _materialsBusy || _materialsSearchDirty ||
            _materialsProjection.IsPending || _materialsViewProjection.IsPending || _materialsSearchProjection.IsPending ||
            _materialsSalePreviews.Count!=0 || _costTabPreviews.Count!=0 ||
            _materialsData is not {Locked:false} data || !MaterialsRowsPublished(data) ||
            MaterialsGrid is not {ItemsSource:{}} grid || HasGridEdit(grid) ||
            !ReferenceEquals(floor,_scopedIdentityCursor) || _scopedEstimateIdentity is not {EstimateCells:true} identity ||
            identity.Owner!=parent.Original.Identity || identity.Owner!=_scopedStructureIdentity || identity.Nonce!=_scopedReadNonce ||
            !ReferenceEquals(tab,_scopedMaterialsFinancial) || !ReferenceEquals(parent,_scopedEstimateFinancial) ||
            tab.Original.Identity!=parent.Original.Identity || !ReferenceEquals(parent.Cursor,floor) ||
            !tab.Cursor.IsSameCompletedCheckpoint(floor))
            return Refused("owner");
        var id=change.Target.Id;
        if(!_materialsById.TryGetValue(id,out var source) ||
            source is not {ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:>0} ||
            !identity.Rows.TryGetValue(id,out var native) ||
            native is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false} ||
            identity.HasChildren(id) || SqlEstimateIdentityOriginal.Summary(native) ||
            _scopedMaterialsMarkup is not {} markup || !ReferenceEquals(markup.Cursor,tab.Cursor) ||
            tab.FinancialRoots?.Operands.TryGetValue(id,out var operand)!=true ||
            parent.FinancialRoots?.Operands.TryGetValue(id,out var parentOperand)!=true ||
            !ReferenceEquals(markup.Originals.GetValueOrDefault(id),operand) ||
            operand is not {ProcurementId:>0,Fact.Value:null,Quantity:not null} ||
            operand.ProcurementId!=source.NativeProcurementId || parentOperand.ProcurementId!=operand.ProcurementId ||
            parentOperand.Fact.Value is not null || parentOperand.Quantity is null || !parentOperand.Quantity.Equals(operand.Quantity) ||
            !MatchesScopedMaterialsMarkup(id,markup) || !SameFinancialRootNativeParent(tab,id) ||
            !writer.MatchesAddressedFinancialRootHistoryPreview(tab.Original,operand) ||
            !writer.MatchesAddressedFinancialRootHistoryPreview(parent.Original,parentOperand) ||
            !operand.Sale.Price.Equals(change.Before) ||
            source.NativeSaleValues?.MatchesSaleBefore("price",change.Before)!=true ||
            source.NativeCostValues is not {SupplierKnown:true} costs ||
            !costs.MatchesBefore("price",change.Before) || !costs.MatchesBefore("cost_price",operand.Fact) ||
            !native.Catalog.Equals(operand.Sale.Identity.CatalogId) || !native.Formulas.Equals(operand.Plan.Formulas) ||
            !native.Quantity.Equals(operand.Quantity) || native.System!=source.SystemId)
            return Refused("operand");
        // Native root catalog and result are identity witnesses. The actual
        // full Same selector is normalized name/unit over ALL top roots,
        // never the visible/filtered mini-cohort or the selected row alone.
        var key=MaterialsMerge.IdentityKey(source.Name,source.Unit);
        var displayedMembers=data.Positions.Where(p=>p.ParentId is null && MaterialsMerge.IdentityKey(p.Name,p.Unit)==key)
            .Take(2).ToArray();
        if(MaterialsMerge.IdentityKey(native.Name.Value as string,native.Unit.Value as string)!=key ||
            displayedMembers.Length!=1 || !ReferenceEquals(displayedMembers[0],source))
            return Refused("key");
        var members=identity.Rows.Values.Where(r=>r.Parent is null && r.Outside!=true &&
            MaterialsMerge.IdentityKey(r.Name.Value as string,r.Unit.Value as string)==key).Take(2).ToArray();
        if(members.Length!=1 || members[0].Id!=id)return Refused("native_key");
        var rows=_materialsBuilt.Where(r=>r.PositionId==id && !r.IsGroup && !r.IsSub && !r.IsSystemHeader).Take(2).ToArray();
        if(rows is not [var row] || row is not {Parent:null,HasChildren:false,HasFact:false} ||
            !ReferenceEquals(row.Source,source) || !MaterialsSameSingletonCurrent(row,data) ||
            !GridSelectionScope.IsCurrentRow(grid,row))return Refused("mounted_row");
        var ordered=_materialsOrderedPublished;var items=grid.ItemsSource;
        // The parent is expected to advance before final cost publication.
        // Recheck the old TAB owner and actual receipt, not the old parent
        // cursor after the native reader has installed its verified successor.
        bool Current()=>AcknowledgementCurrent() && !_detached && _visibleEstimateMode=="materials" &&
            _materialsMode=="same" && _materialsSort=="kp" &&
            ReferenceEquals(data,_materialsData) && ReferenceEquals(tab,_scopedMaterialsFinancial) &&
            ReferenceEquals(markup,_scopedMaterialsMarkup) && ReferenceEquals(ordered,_materialsOrderedPublished) &&
            ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            ReferenceEquals(row.Source,source) && MaterialsSameSingletonCurrent(row,data) &&
            GridSelectionScope.IsCurrentRow(grid,row) && !HasGridEdit(grid) &&
            ExportFilter() is {Query:"",NoCost:false,NoPrice:false,SystemId:null};
        if(!Current())return Refused("visit");
        StartupTrace.Mark("p0_native_materials_same_sale_history_capture_exact");
        return Current;
    }
}
