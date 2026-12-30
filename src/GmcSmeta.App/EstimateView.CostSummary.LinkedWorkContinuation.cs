using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One deferred literal, not a second full-graph writer. It owns no SQL
    // command until the preceding exact receipt and full readback are current.
    private sealed record LinkedSummaryWorkRole(long Root,long Copy,string Field,SqlWriteValue Before,
        SummaryEditSelector Selector,SqlWriteValue WorkCost,SqlWriteValue WorkSell);
    private sealed record LinkedSummaryWorkTail(ScopedSummaryInlineEdit Edit,LinkedSummaryWorkRole Role,string Input,
        SqlWriteChange Change,CellEditRecoveryLedger.Attempt Recovery,Action<PendingCellOutcome> Paint);
    private sealed class LinkedSummaryWorkLane(ScopedSummaryInlineEdit opening,ScopedFinancialBasis parent,
        LinkedSummaryWorkRole role,SqlWritePreparedCommand command,int historyCount)
    {
        internal readonly ScopedSummaryInlineEdit Opening=opening;
        internal readonly ScopedFinancialBasis Parent=parent;
        internal readonly LinkedSummaryWorkRole Role=role;
        internal readonly SqlWritePreparedCommand Command=command;
        internal readonly int HistoryCount=historyCount;
        internal LinkedSummaryWorkTail? Tail;
    }
    private LinkedSummaryWorkLane? _linkedSummaryWorkLane;
    private bool LinkedSummaryWorkPending=>_linkedSummaryWorkLane?.Tail is not null;

    private bool LinkedSummaryWorkSurface()=> !_detached && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
        !HasCellRecovery && _scopedCellBurst is null && _visibleEstimateMode=="summary" && SummaryPanel.IsVisible &&
        _summaryMode=="kp" && _summarySort=="kp" && ScopedSummaryUnfiltered && !_summaryReadOnlyShape &&
        !_summarySupplierDialogOpen && !_summarySearchDirty && !_summaryProjection.IsPending && !_summarySearchProjection.IsPending &&
        _summaryDeferredRows is null && _estimate is {Locked:false,MoneyFromStages:true} && _scopedQueue is not {Blocked:true};

    private LinkedSummaryWorkRole? CaptureLinkedSummaryWorkRole(SummaryRow row,string column,ScopedFinancialBasis parent,ScopedFinancialBasis tab)
    {
        if(!LinkedSummaryWorkSurface() || column is not ("w_ucost" or "w_usell") ||
            !ReferenceEquals(parent,_scopedEstimateFinancial) || !ReferenceEquals(tab,_scopedSummaryFinancial) ||
            !FinancialBasisCurrent(parent,_scopedCursor) || !FinancialBasisCurrent(tab,_scopedSummaryCursor) ||
            !parent.Cursor.IsSameCompletedCheckpoint(tab.Cursor) || parent.Original.Identity!=tab.Original.Identity ||
            parent.Original.Identity is not {Kind:"kp",CompanyId:>0,Schema32Fixture:true,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null} ||
            !parent.Original.Graph.HasOtherContract || !parent.Original.Graph.HasCompleteNativeSnapshot || !tab.Original.Graph.HasCompleteNativeSnapshot ||
            parent.Original.FixtureNonce!=_scopedReadNonce || tab.Original.FixtureNonce!=_scopedReadNonce ||
            parent.LinkedQuantities is not {} series || _scopedEstimateIdentity is not {} identity ||
            !ReferenceEquals(_scopedIdentityCursor,parent.Cursor) ||
            row is not {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,SupplierMixed:false,SupplierGroupKey:null,MemberIds:[var id]} ||
            id<=0 || id!=row.PositionId || !SummaryRowMounted(row) || SummaryKnownDerivedArea(row,column) ||
            !series.HasRestCopy(id) || _estimate is not {} document ||
            document.PositionsInOrder.FirstOrDefault(x=>x.Id==id) is not {} root ||
            !series.CanReserve(identity,parent.Original,document,parent.Cursor,root) || root.SystemId!=row.SystemId || root.Name!=row.Name || root.Unit!=row.Unit ||
            parent.Original.Graph.LinkedTopology(default).Incoming(id) is not [var copy] || copy<=0 || copy==id ||
            _costSummaryData is not {} data || !CostRowPreview.TryGetUniqueById(data.Rows,id,SqlServerCostSummary.PreviewRowId,out var source) ||
            source is not {ProcurementIdentityKnown:true,NativeProcurementId:null,Fact:false,FactPrice:null,Kids:false,Work:false,NativeCostValues:{} raw} ||
            source.SystemId!=row.SystemId || source.Name!=row.Name || source.Unit!=row.Unit || source.Supplier.Length!=0 || raw is not {SupplierKnown:true,SupplierId:null} ||
            row.WorkCostRaw!=SummaryMoneyDisplay.Unit(source.UWcost,false,false).Raw || row.WorkSellRaw!=SummaryMoneyDisplay.Unit(source.UWsell,false,false).Raw)return null;
        var field=ScopedSummaryNumericField(column)!;
        var key=new SqlWriteTarget(SqlWriteEntity.Position,id,field);
        if(!SqlFinancialGraphCommand.SupportsSummaryWork(tab.Original,id,field) ||
            !parent.Original.Graph.Cells.TryGetValue(key,out var before) ||
            !tab.Original.Graph.Cells.TryGetValue(key,out var other) || !before.Equals(other) || !raw.MatchesBefore(field,before))return null;
        var costKey=new SqlWriteTarget(SqlWriteEntity.Position,id,"work_cost");
        var sellKey=new SqlWriteTarget(SqlWriteEntity.Position,id,"work_sell");
        if(!parent.Original.Graph.Cells.TryGetValue(costKey,out var workCost) || !parent.Original.Graph.Cells.TryGetValue(sellKey,out var workSell) ||
            !tab.Original.Graph.Cells.TryGetValue(costKey,out var tabCost) || !tab.Original.Graph.Cells.TryGetValue(sellKey,out var tabSell) ||
            !workCost.Equals(tabCost) || !workSell.Equals(tabSell) || !raw.MatchesBefore("work_cost",workCost) || !raw.MatchesBefore("work_sell",workSell))return null;
        return new(id,copy,field,before,SummaryEditSelector.Capture(row),workCost,workSell);
    }
    private static bool DisjointLinkedSummaryWork(LinkedSummaryWorkRole a,LinkedSummaryWorkRole b)=>
        a.Root!=b.Root && a.Root!=b.Copy && a.Copy!=b.Root && a.Copy!=b.Copy;

    private LinkedSummaryWorkLane? AnchorLinkedSummaryWork(ScopedSummaryInlineEdit edit,SqlWritePreparedCommand prepared)
    {
        if(_linkedSummaryWorkLane is not null || !ScopedSummaryInlineAdmissionCurrent(edit) ||
            edit.SingleSaleBasis is not {} tab || _scopedEstimateFinancial is not {} parent ||
            prepared.Adapter is not SqlFinancialGraphCommand graph || !ReferenceEquals(graph.Original,tab.Original) ||
            CaptureLinkedSummaryWorkRole(edit.Row,edit.Field,parent,tab) is not {} role ||
            prepared.Intent.Changes is not [var change] || change.Target!=new SqlWriteTarget(SqlWriteEntity.Position,role.Root,role.Field) ||
            !change.Expected.Equals(role.Before) || change.Expected.Equals(change.Desired))return null;
        return _linkedSummaryWorkLane=new(edit,parent,role,prepared,_scopedUndo.Count);
    }
    private bool LinkedSummaryWorkOpeningCurrent(LinkedSummaryWorkLane lane)=>
        ReferenceEquals(lane,_linkedSummaryWorkLane) && lane.Tail is null && LinkedSummaryWorkSurface() &&
        _scopedWritePending && ScopedQueuePending>0 && _scopedUndo.Count==lane.HistoryCount && _scopedSession==lane.Opening.Session &&
        lane.Opening.Nonce==_scopedReadNonce && lane.Opening.Connection==_sqlConnectionString && lane.Opening.Contract==_contractId &&
        lane.Opening.Visit==_summaryFeedVisit && lane.Opening.LoadVersion==_summaryLoadVersion &&
        ReferenceEquals(lane.Parent,_scopedEstimateFinancial) && ReferenceEquals(lane.Opening.SingleSaleBasis,_scopedSummaryFinancial) &&
        ReferenceEquals(lane.Opening.Cursor,_scopedSummaryCursor) && ReferenceEquals(lane.Opening.Owner,_scopedCursor) &&
        ReferenceEquals(lane.Opening.Data,_costSummaryData);

    private ScopedSummaryInlineEdit? BeginLinkedSummaryWork(DataGridBeginningEditEventArgs e,string column)
    {
        if(_linkedSummaryWorkLane is not {} lane || !LinkedSummaryWorkOpeningCurrent(lane) || e.Row.Item is not SummaryRow row ||
            !ReferenceEquals(SummaryGrid.ItemContainerGenerator.ItemFromContainer(e.Row),row) ||
            lane.Opening.SingleSaleBasis is not {} tab || CaptureLinkedSummaryWorkRole(row,column,lane.Parent,tab) is not {} role ||
            !DisjointLinkedSummaryWork(lane.Role,role) || !SummaryCommandPolicy.CanEdit(row.Kind,column,false,false,1,role.Root,false))return null;
        var captured=CaptureSummaryEdit(row,e.Column,lane.Opening.Nonce,lane.Opening.Cursor,lane.Opening.Owner,lane.Opening.Observed);
        return captured is null?null:captured with {SingleSaleBasis=tab,LinkedWorkRole=role};
    }
    private bool ReserveLinkedSummaryWork(ScopedSummaryInlineEdit edit,string input)
    {
        if(_linkedSummaryWorkLane is not {} lane || !LinkedSummaryWorkOpeningCurrent(lane) ||
            edit.LinkedWorkRole is not {} role || !ScopedSummaryInlineAdmissionCurrent(edit) ||
            lane.Opening.SingleSaleBasis is not {} tab || CaptureLinkedSummaryWorkRole(edit.Row,edit.Field,lane.Parent,tab)!=role ||
            !DisjointLinkedSummaryWork(lane.Role,role) ||
            SqlServerCostSummary.ValidatePlanningInput(input,out _,out var value) is not null || value is not decimal rate)return false;
        var desired=SqlWriteValue.From((double)rate);
        if(desired.Equals(role.Before))return true;
        var recovery=_cellRecovery.Begin([role.Root],role.Field,input,edit.Row.Name);
        var change=new SqlWriteChange(new(SqlWriteEntity.Position,role.Root,role.Field),role.Before,desired);
        var paint=edit.Row.BeginSalePricePreview(Money.Format(rate),edit.Field);
        if(!LinkedSummaryWorkOpeningCurrent(lane))
        {paint(PendingCellOutcome.Rejected);return false;}
        lane.Tail=new(edit,role,input,change,recovery,paint);
        return true;
    }

    private async Task FinishLinkedSummaryWorkAsync(LinkedSummaryWorkLane lane)
    {
        if(!ReferenceEquals(_linkedSummaryWorkLane,lane))return;
        var tail=lane.Tail;
        if(tail is null){_linkedSummaryWorkLane=null;return;}
        try
        {
            // The parent reload may asynchronously mount the visible Summary.
            // Wait only on that real owner refresh, never start a second read.
            var deadline=System.Diagnostics.Stopwatch.StartNew();
            while(ReferenceEquals(_linkedSummaryWorkLane,lane) && !_detached && !_serverConflict && _scopedUnresolved is null &&
                _saveError is null && !HasCellRecovery && _scopedReadNonce==lane.Opening.Nonce && _scopedSession==lane.Opening.Session &&
                _contractId==lane.Opening.Contract && _visibleEstimateMode=="summary" &&
                (_summaryLoading || _refreshing || _reloadCancellation is not null) && deadline.ElapsedMilliseconds<15000)
                await Task.Delay(20);
            // No second writer before the native first command's normal full
            // receipt/readback. A different or partial owner cannot borrow it.
            if(!LinkedSummaryWorkSurface() || !SummaryDisplayOwnerCurrent || _summaryLoading || _refreshing || _reloadCancellation is not null || _scopedUndo.Count!=lane.HistoryCount+1 ||
                !ReferenceEquals(_scopedUndo[^1].Command,lane.Command) ||
                !SqlWriteReceipt.IsConfirmed(_scopedSession,lane.Command.Intent,_scopedUndo[^1].Result) ||
                lane.Command.Adapter is not SqlFinancialGraphCommand graph ||
                _scopedSession!=lane.Opening.Session || lane.Opening.Nonce!=_scopedReadNonce || lane.Opening.Connection!=_sqlConnectionString ||
                lane.Opening.Contract!=_contractId || _scopedConfirmedReadback is not null || _saveAwaitingReadback ||
                _scopedEstimateFinancial is not {} parent || _scopedSummaryFinancial is not {} tab ||
                !parent.Cursor.IsCompletedContinuationOf(lane.Parent.Cursor) || parent.Cursor.Version<=lane.Parent.Cursor.Version ||
                !parent.Cursor.IsSameCompletedCheckpoint(tab.Cursor) ||
                !SqlLinkedFinancialGraph.Same(graph.ExpectedGraph,parent.Original.Graph) || !SqlLinkedFinancialGraph.Same(graph.ExpectedGraph,tab.Original.Graph) ||
                GridEditInteraction.HasLayoutBlockingEdit(SummaryGrid))throw new SqlWriteDependencyException("Linked Summary work receipt/readback changed.");
            var rows=SummaryGrid.Items.OfType<SummaryRow>().Where(r=>r.PositionId==tail.Role.Root && r.Kind=="pos").Take(2).ToArray();
            if(rows is not [var row] || CaptureLinkedSummaryWorkRole(row,tail.Edit.Field,parent,tab)!=tail.Role ||
                _scopedSummaryCursor is not {} cursor || _scopedCursor is not {} owner || _summaryFeedObserved is not {} observed ||
                !observed.IsSameCompletedCheckpoint(cursor))throw new SqlWriteDependencyException("Linked Summary deferred row changed.");
            tail.Paint(PendingCellOutcome.Rejected);
            _linkedSummaryWorkLane=null; // synchronous handoff to the ordinary admission below
            if(_estimate is not {} document || !ScopedSummaryInputReady(document) ||
                CaptureSummaryEdit(row,tail.Edit.Column,lane.Opening.Nonce,cursor,owner,observed) is not {} edit ||
                !ReferenceEquals(edit.SingleSaleBasis,tab) || !ScopedSummaryInlineAdmissionCurrent(edit))
                throw new SqlWriteDependencyException("Linked Summary deferred admission changed.");
            await SubmitScopedSummarySinglePriceAsync(edit,tail.Input,linkedWorkFollowing:true,linkedWorkRecovery:tail.Recovery,linkedWorkChange:tail.Change);
        }
        catch(Exception ex)
        {
            tail.Paint(PendingCellOutcome.Rejected);
            _cellRecovery.RecordFailure(tail.Recovery,false,ex.Message);SetStatus(ex.Message,true);ScheduleCellRecoveryReport();
        }
        finally
        {
            if(ReferenceEquals(_linkedSummaryWorkLane,lane))_linkedSummaryWorkLane=null;
            if(!HasUnsettledCacheWrites)DetachSaveCloseGuard();
        }
    }
}
