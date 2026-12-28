using System.Collections.ObjectModel;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Capture only the settled Same publication of one real positive retained
    // literal qty history receipt. This is NOT a new editor, group lane or
    // history admission. The existing native selected reader still owns the
    // complete feed, operand, ranges, exact row and canonical contract totals.
    private AddressedCostRead? CaptureConfirmedSummarySameQuantityHistory(ScopedFinancialBasis parent,SqlWriteFeedCursor floor,
        SqlWritePreparedCommand prepared,SqlWriteReceipt receipt,EstimateDocument document,ScopedCells cells)
    {
        AddressedCostRead? Refused(string stage)
        {
            StartupTrace.Mark("p1_summary_same_qty_history_capture_"+stage+"_refused");return null;
        }
        bool OwnHistory(IReadOnlyList<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> stack)=>
            stack.Count!=0 && ReferenceEquals(stack[^1].Command,prepared) && ReferenceEquals(stack[^1].Result.Receipt,receipt) &&
            SqlWriteReceipt.IsConfirmed(_scopedSession,prepared.Intent,stack[^1].Result);
        bool AcknowledgementCurrent()=>_scopedConfirmedReadback is {HistoryOwnerCurrent:true} pending &&
            ReferenceEquals(pending.Command,prepared) && ReferenceEquals(pending.Receipt,receipt) &&
            (OwnHistory(_scopedRedo) || OwnHistory(_scopedUndo)) && _saveAwaitingReadback && !_scopedWritePending &&
            _scopedCellBurst is null && _scopedCellReadbacks.Count==0 && _scopedStageReadbacks.Count==0 && !_stageReadbackRequired &&
            !_serverConflict && _scopedUnresolved is null && _saveError is null && ScopedQueuePending==0 && !ScopedQueueBlocked;
        bool IdleMoney()=>_summarySalePreviewOwner is null && _summaryMoneyDrafts.Count==0 && _summaryPaintedGroups.Count==0 &&
            _costTabPreviews.Count==0 && !_summaryMoneyRequest.IsPending && _summaryRetryFrame is null && _summaryConfirmedOrder is null;
        if(prepared.Adapter is not SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} writer ||
            !ReferenceEquals(prepared.Intent,writer.Intent) || writer.OwnFinancialSummarySameQuantityHistoryValue(receipt,_scopedSession) is not {} change ||
            change.Target is not {Entity:SqlWriteEntity.Position,Field:"qty",Id:>0} || !AcknowledgementCurrent() || !IdleMoney() ||
            _visibleEstimateMode!="summary" || _summaryMode!="same" || _summarySort!="kp" || !ScopedSummaryUnfiltered ||
            !SummaryDisplayOwnerCurrent || _summaryReadOnlyShape || _summarySupplierDialogOpen || _financialRootPassive is not null ||
            !SummaryPanel.IsVisible || _scopedEstimateIdentity is not {EstimateCells:true} identity ||
            !ReferenceEquals(floor,_scopedIdentityCursor) || identity.Owner!=_scopedStructureIdentity || identity.Nonce!=_scopedReadNonce ||
            _costSummaryData is not {} data || _summaryAggregateBaseline is not {} baseline ||
            _scopedSummarySuppliers is not {} suppliers || _scopedSummaryPlans is not {} plans ||
            _scopedSummaryFinancial is not {FinancialRoots:not null} tab || parent.Original.Identity!=identity.Owner ||
            tab.Original.Identity!=identity.Owner || _scopedSummaryCursor is not {} cursor || !ReferenceEquals(cursor,tab.Cursor) ||
            _scopedFeedKinds is not {} kinds || _summaryFeedKinds?.SetEquals(kinds)!=true || !kinds.Contains(writer.Kind) ||
            SummaryGrid is not {ItemsSource:ObservableCollection<SummaryRow> items} grid || HasGridEdit(grid))return Refused("owner");
        var id=change.Target.Id;
        // Undo is a global history action, not the current selection. Locate
        // exactly one actual mounted, unfiltered physical Same member. Other
        // summary/footer row kinds never participate in this selector.
        var matches=items.Select((row,slot)=>(Row:row,Slot:slot)).Where(x=>x.Row.Kind=="pos" && x.Row.MemberIds.Contains(id)).Take(2).ToArray();
        if(matches is not [var mounted] || mounted.Row is not {PositionId:>0,MemberIds:[var member],IsMerged:false,SupplierMixed:false} ||
            member!=id || mounted.Row.PositionId!=id || !SummaryMountedAt(mounted.Row,mounted.Slot) ||
            CaptureSummaryGroupNativeSource(identity,mounted.Row,data,singleton:true) is not {} source ||
            !ReferenceEquals(source.Parent,parent) || !ReferenceEquals(source.Writer,tab) ||
            !ReferenceEquals(source.Display,baseline.AmountSnapshot) || !identity.Rows.TryGetValue(id,out var raw) ||
            !writer.MatchesSummarySameQuantityHistoryIdentity(receipt,_scopedSession,identity,raw))return Refused("singleton");
        var row=mounted.Row;
        // Nonempty source metadata is legal ONLY after the real inverse's
        // own retained sealed raw witness passed above. Empty stays separate.
        var sourceOnly=!Area.EmptyExtra(raw.Extra.Value as string);
        if(SqlSummarySameNumericSelection.CompleteRetainedMembers(identity,data,[id],row.Name,row.Unit,row.SupplierRaw,suppliers,
                sourceOnlyQuantity:sourceOnly) is not [var native] ||
            !tab.FinancialRoots.CanReserve(tab.Original,id,"qty") || parent.FinancialRoots?.CanReserve(parent.Original,id,"qty")!=true ||
            !tab.FinancialRoots.Operands.TryGetValue(id,out var operand) || parent.FinancialRoots?.Operands.TryGetValue(id,out var parentOperand)!=true ||
            !ReferenceEquals(plans.GetValueOrDefault(id),operand) || !SameFinancialRootNativeParent(tab,id) ||
            !SqlFinancialGraphCommand.SameFinancialRootOperands(parentOperand,operand) ||
            !writer.MatchesSummarySameQuantityHistoryOperand(receipt,_scopedSession,tab.Original,operand) ||
            !writer.MatchesSummarySameQuantityHistoryOperand(receipt,_scopedSession,parent.Original,parentOperand) ||
            native.NativeProcurementId!=operand.ProcurementId || native.NativeSaleValues is not {} sale ||
            !sale.MatchesSaleBefore("qty",change.Before) || !sale.MatchesSaleBefore("price",operand.Sale.Price) ||
            native.NativeCostValues is not {SupplierKnown:true,SupplierId:>0} costs ||
            !costs.MatchesBefore("purchase_price",operand.Plan.Price) || !costs.MatchesBefore("cost_price",operand.Fact) ||
            operand.WorkCost is not {} wc || operand.WorkSell is not {} ws ||
            !costs.MatchesBefore("work_cost",wc) || !costs.MatchesBefore("work_sell",ws))return Refused("operand");
        var generation=_summaryViewRestoreGeneration;var draftGeneration=_summaryDraftGeneration;
        // The parent advances BEFORE the old tab is published. Pin only the
        // old TAB owner here; the common publication edge checks the actual
        // authoritative parent successor. The one deliberate Reset below is
        // separately authorized, never an arbitrary missing aggregate frame.
        bool retiring=false;
        bool FrameCurrent()=>retiring ? _summaryAggregateBaseline is null && _summaryDraftGeneration==draftGeneration+1 :
            ReferenceEquals(baseline,_summaryAggregateBaseline) && _summaryDraftGeneration==draftGeneration;
        bool Current()=>AcknowledgementCurrent() && IdleMoney() && !_detached && _visibleEstimateMode=="summary" &&
            _summaryMode=="same" && _summarySort=="kp" && ScopedSummaryUnfiltered && !_summarySupplierDialogOpen &&
            generation==_summaryViewRestoreGeneration && ReferenceEquals(source.Display,_summaryPublishedAmounts) && FrameCurrent() &&
            ReferenceEquals(data,_costSummaryData) && ReferenceEquals(tab,_scopedSummaryFinancial) &&
            ReferenceEquals(plans,_scopedSummaryPlans) && ReferenceEquals(suppliers,_scopedSummarySuppliers) &&
            ReferenceEquals(grid,SummaryGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            row.MemberIds is [var actual] && actual==id && SummaryMountedAt(row,mounted.Slot) && !HasGridEdit(grid);
        bool BeginPublication()
        {
            if(retiring || !Current())return false;
            retiring=true;return true;
        }
        if(!Current())return Refused("visit");
        var read=new CellReadback(document,cells,[(writer,receipt)],FinancialRootOriginal:tab.Original,FinancialIdentitySource:identity);
        var captured=CaptureAddressedSummaryRead(parent,read,floor,_scopedSession,Current,sameQuantityHistory:true,
            beginSameQuantityPublication:BeginPublication);
        if(captured is null)return Refused("summary");
        StartupTrace.Mark("p1_summary_same_qty_history_capture_exact");return captured;
    }
}
