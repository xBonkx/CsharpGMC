using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Bounded disjoint literal FIFO, not parallel full-graph writers. It owns no SQL
    // command until the preceding exact receipt and full readback are current.
    private sealed record LinkedSummaryWorkRole(long Root,long Copy,string Field,SqlWriteValue Before,
        SummaryEditSelector Selector,SqlWriteValue WorkCost,SqlWriteValue WorkSell);
    private sealed record LinkedSummaryWorkTail(ScopedSummaryInlineEdit Edit,LinkedSummaryWorkRole Role,string Input,
        SqlWriteChange Change,CellEditRecoveryLedger.Attempt Recovery,string Display)
    {
        internal Action<PendingCellOutcome>? Paint { get; set; }
    }
    private const int LinkedSummaryWorkMaxEntries=30;
    private sealed class LinkedSummaryWorkLane(ScopedSummaryInlineEdit opening,ScopedFinancialBasis parent,
        LinkedSummaryWorkRole role,SqlWritePreparedCommand command,int historyCount,SummarySalePreviewOwner paint)
    {
        internal readonly ScopedSummaryInlineEdit Opening=opening;
        internal readonly ScopedFinancialBasis Parent=parent;
        internal readonly LinkedSummaryWorkRole Role=role;
        internal readonly SqlWritePreparedCommand Command=command;
        internal readonly int HistoryCount=historyCount;
        internal readonly SummarySalePreviewOwner PaintOwner=paint;
        internal readonly List<LinkedSummaryWorkTail> Following=new(LinkedSummaryWorkMaxEntries-1);
        // Only one terminal System cohort, never mixed with scalar suffixes.
        internal LinkedSummarySystemTail? SystemFollowing;
        internal int Completed;
        internal bool Draining;
        internal LinkedSummaryWorkDispatch? Active;
    }
    // Only the current head of this exact lane may borrow its readiness barrier.
    // Prepared identity is installed once, after normal background preparation
    // and exact scalar/graph validation, before any native FIFO admission.
    private sealed class LinkedSummaryWorkDispatch
    {
        internal readonly LinkedSummaryWorkLane Lane;
        internal readonly LinkedSummaryWorkTail? Tail;
        internal readonly LinkedSummarySystemTail? SystemTail;
        internal readonly ScopedFinancialBasis Parent;
        internal readonly ScopedFinancialBasis Tab;
        internal readonly ScopedSummaryInlineEdit Edit;
        internal CellEditRecoveryLedger.Attempt Recovery=>Tail?.Recovery??SystemTail!.Recovery;
        internal SqlWritePreparedCommand? Prepared;
        internal LinkedSummaryWorkDispatch(LinkedSummaryWorkLane lane,LinkedSummaryWorkTail tail,
            ScopedFinancialBasis parent,ScopedFinancialBasis tab,ScopedSummaryInlineEdit edit)
        {Lane=lane;Tail=tail;Parent=parent;Tab=tab;Edit=edit;}
        internal LinkedSummaryWorkDispatch(LinkedSummaryWorkLane lane,LinkedSummarySystemTail tail,
            ScopedFinancialBasis parent,ScopedFinancialBasis tab,ScopedSummaryInlineEdit edit)
        {Lane=lane;SystemTail=tail;Parent=parent;Tab=tab;Edit=edit;}
    }
    private LinkedSummaryWorkLane? _linkedSummaryWorkLane;
    private bool LinkedSummaryWorkPending=>_linkedSummaryWorkLane is {Following.Count:>0} or {SystemFollowing:not null};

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

    private static bool LinkedSummaryWorkDisjoint(LinkedSummaryWorkLane lane,LinkedSummaryWorkRole role)=>
        lane.SystemFollowing is null && DisjointLinkedSummaryWork(lane.Role,role) && lane.Following.All(p=>DisjointLinkedSummaryWork(p.Role,role));

    private LinkedSummaryWorkLane? AnchorLinkedSummaryWork(ScopedSummaryInlineEdit edit,SqlWritePreparedCommand prepared)
    {
        if(_linkedSummaryWorkLane is not null || _summarySalePreviewOwner is not {} paint || !ScopedSummaryInlineAdmissionCurrent(edit) ||
            edit.SingleSaleBasis is not {} tab || _scopedEstimateFinancial is not {} parent ||
            prepared.Adapter is not SqlFinancialGraphCommand graph || !ReferenceEquals(graph.Original,tab.Original) ||
            CaptureLinkedSummaryWorkRole(edit.Row,edit.Field,parent,tab) is not {} role ||
            prepared.Intent.Changes is not [var change] || change.Target!=new SqlWriteTarget(SqlWriteEntity.Position,role.Root,role.Field) ||
            !change.Expected.Equals(role.Before) || change.Expected.Equals(change.Desired))return null;
        return _linkedSummaryWorkLane=new(edit,parent,role,prepared,_scopedUndo.Count,paint);
    }
    private bool LinkedSummaryWorkOpeningCurrent(LinkedSummaryWorkLane lane)=>
        ReferenceEquals(lane,_linkedSummaryWorkLane) && !lane.Draining && lane.Following.Count<LinkedSummaryWorkMaxEntries-1 &&
        ReferenceEquals(lane.PaintOwner,_summarySalePreviewOwner) && LinkedSummaryWorkSurface() &&
        _scopedWritePending && ScopedQueuePending>0 && _scopedUndo.Count==lane.HistoryCount && _scopedSession==lane.Opening.Session &&
        lane.Opening.Nonce==_scopedReadNonce && lane.Opening.Connection==_sqlConnectionString && lane.Opening.Contract==_contractId &&
        lane.Opening.Visit==_summaryFeedVisit && lane.Opening.LoadVersion==_summaryLoadVersion &&
        ReferenceEquals(lane.Parent,_scopedEstimateFinancial) && ReferenceEquals(lane.Opening.SingleSaleBasis,_scopedSummaryFinancial) &&
        ReferenceEquals(lane.Opening.Cursor,_scopedSummaryCursor) && ReferenceEquals(lane.Opening.Owner,_scopedCursor) &&
        ReferenceEquals(lane.Opening.Data,_costSummaryData);

    private ScopedSummaryInlineEdit? BeginLinkedSummaryWork(DataGridBeginningEditEventArgs e,string column)
    {
        if(_linkedSummaryWorkLane is not {} lane || !LinkedSummaryWorkOpeningCurrent(lane) || lane.SystemFollowing is not null ||
            e.Row.Item is not SummaryRow row || !ReferenceEquals(SummaryGrid.ItemContainerGenerator.ItemFromContainer(e.Row),row))return null;
        if(row.Kind=="system")return BeginLinkedSystemTail(lane,e,column,row);
        if(lane.Opening.SingleSaleBasis is not {} tab || CaptureLinkedSummaryWorkRole(row,column,lane.Parent,tab) is not {} role ||
            !LinkedSummaryWorkDisjoint(lane,role) || !SummaryCommandPolicy.CanEdit(row.Kind,column,false,false,1,role.Root,false))return null;
        var captured=CaptureSummaryEdit(row,e.Column,lane.Opening.Nonce,lane.Opening.Cursor,lane.Opening.Owner,lane.Opening.Observed);
        return captured is null?null:captured with {SingleSaleBasis=tab,LinkedWorkRole=role};
    }
    private bool ReserveLinkedSummaryWork(ScopedSummaryInlineEdit edit,string input)
    {
        if(_linkedSummaryWorkLane is not {} lane || !LinkedSummaryWorkOpeningCurrent(lane) ||
            edit.LinkedWorkRole is not {} role || !ScopedSummaryInlineAdmissionCurrent(edit) ||
            lane.Opening.SingleSaleBasis is not {} tab || CaptureLinkedSummaryWorkRole(edit.Row,edit.Field,lane.Parent,tab)!=role ||
            !LinkedSummaryWorkDisjoint(lane,role) ||
            SqlServerCostSummary.ValidatePlanningInput(input,out _,out var value) is not null || value is not decimal rate)return false;
        var desired=SqlWriteValue.From((double)rate);
        if(desired.Equals(role.Before))return true;
        var recovery=_cellRecovery.Begin([role.Root],role.Field,input,edit.Row.Name);
        var change=new SqlWriteChange(new(SqlWriteEntity.Position,role.Root,role.Field),role.Before,desired);
        var paint=edit.Row.BeginSalePricePreview(Money.Format(rate),edit.Field);
        if(!LinkedSummaryWorkOpeningCurrent(lane) || !LinkedSummaryWorkDisjoint(lane,role))
        {paint(PendingCellOutcome.Rejected);return false;}
        lane.Following.Add(new(edit,role,input,change,recovery,Money.Format(rate)){Paint=paint});
        if(lane.Following.Count==1)UpdateLinkedSummaryWorkPresentation();
        return true;
    }

    private void UpdateLinkedSummaryWorkPresentation()
    {
        var pending=LinkedSummaryWorkPending;
        SummaryView?.SetLinkedWorkPendingStatus(pending);
        if(SummaryExcelButton is {} button)
        {
            button.IsEnabled=!pending && !_detached && _summaryExcelCancellation is null && SummarySnapshotReady;
        }
    }

    private bool LinkedSummaryWorkLaneCurrent(LinkedSummaryWorkLane lane)=>
        ReferenceEquals(_linkedSummaryWorkLane,lane) && lane.Draining && LinkedSummaryWorkSurface() &&
        lane.Opening.Session==_scopedSession && lane.Opening.Nonce==_scopedReadNonce && lane.Opening.Connection==_sqlConnectionString &&
        lane.Opening.Contract==_contractId;

    private bool OwnsLinkedSummaryWorkDispatch(LinkedSummaryWorkDispatch? dispatch)=>
        dispatch is {} exact && LinkedSummaryWorkLaneCurrent(exact.Lane) && ReferenceEquals(exact.Lane.Active,exact) &&
        (exact.SystemTail is {} system ? exact.Tail is null && OwnsLinkedSystemTail(exact.Lane,system,exact.Parent,exact.Tab) :
            exact.Lane.SystemFollowing is null && exact.Tail is not null && exact.Lane.Completed<exact.Lane.Following.Count &&
            ReferenceEquals(exact.Lane.Following[exact.Lane.Completed],exact.Tail)) &&
        _scopedUndo.Count==exact.Lane.HistoryCount+1+exact.Lane.Completed &&
        ReferenceEquals(_scopedEstimateFinancial,exact.Parent) && ReferenceEquals(_scopedSummaryFinancial,exact.Tab) &&
        ReferenceEquals(_scopedCursor,exact.Parent.Cursor) && ReferenceEquals(_scopedSummaryCursor,exact.Tab.Cursor) &&
        exact.Parent.Cursor.IsSameCompletedCheckpoint(exact.Tab.Cursor) && SummaryDisplayOwnerCurrent &&
        ScopedSummaryInlineAdmissionCurrent(exact.Edit);

    private bool LinkedSummaryWorkPreparedCurrent(LinkedSummaryWorkDispatch? dispatch,SqlWritePreparedCommand prepared)=>
        OwnsLinkedSummaryWorkDispatch(dispatch) && dispatch is {} exact && ReferenceEquals(exact.Prepared,prepared) &&
        prepared.Adapter is SqlFinancialGraphCommand graph && ReferenceEquals(graph.Original,exact.Tab.Original) &&
        prepared.Intent.ClientSessionId==_scopedSession &&
        (exact.SystemTail is {} system ? graph.IsLinkedSystemWorkGroup &&
            prepared.Intent.Changes.OrderBy(c=>c.Target.Id).SequenceEqual(system.Changes) &&
            SqlLinkedFinancialGraph.Same(exact.Tab.Original.Graph.ProjectLinkedSystemWorkCells(system.Offer.Native.System,
                system.Offer.Native.Field,system.Changes),graph.ExpectedGraph) :
            exact.Tail is not null&&prepared.Intent.Changes.SequenceEqual([exact.Tail.Change]));

    private async Task WaitLinkedSummaryWorkRefreshAsync(LinkedSummaryWorkLane lane)
    {
        // Observe only the real owner refresh already initiated by the normal
        // writer. No new SQL read or automatic recovery/replay from this wait.
        var deadline=System.Diagnostics.Stopwatch.StartNew();
        while(LinkedSummaryWorkLaneCurrent(lane) &&
            (_summaryLoading || _refreshing || _reloadCancellation is not null) && deadline.ElapsedMilliseconds<15000)
            await Task.Delay(20);
    }

    private bool LinkedSummaryWorkCheckpoint(LinkedSummaryWorkLane lane,SqlWritePreparedCommand prior,SqlWriteFeedCursor floor,
        out ScopedFinancialBasis? parent,out ScopedFinancialBasis? tab)
    {
        parent=_scopedEstimateFinancial;tab=_scopedSummaryFinancial;
        return LinkedSummaryWorkLaneCurrent(lane) && SummaryDisplayOwnerCurrent && !_summaryLoading && !_refreshing &&
            _reloadCancellation is null && _scopedConfirmedReadback is null && !_saveAwaitingReadback &&
            _scopedUndo.Count==lane.HistoryCount+1+lane.Completed && ReferenceEquals(_scopedUndo[^1].Command,prior) &&
            SqlWriteReceipt.IsConfirmed(_scopedSession,prior.Intent,_scopedUndo[^1].Result) && prior.Adapter is SqlFinancialGraphCommand graph &&
            parent is not null && tab is not null && parent.Cursor.IsCompletedContinuationOf(floor) && parent.Cursor.Version>floor.Version &&
            parent.Cursor.IsSameCompletedCheckpoint(tab.Cursor) && ReferenceEquals(parent.Cursor,_scopedCursor) && ReferenceEquals(tab.Cursor,_scopedSummaryCursor) &&
            SqlLinkedFinancialGraph.Same(graph.ExpectedGraph,parent.Original.Graph) && SqlLinkedFinancialGraph.Same(graph.ExpectedGraph,tab.Original.Graph) &&
            !GridEditInteraction.HasLayoutBlockingEdit(SummaryGrid);
    }

    private bool LinkedSummaryWorkPublishedCurrent(LinkedSummaryWorkLane lane,ScopedFinancialBasis parent,ScopedFinancialBasis tab)=>
        LinkedSummaryWorkLaneCurrent(lane) && SummaryDisplayOwnerCurrent && ReferenceEquals(parent,_scopedEstimateFinancial) &&
        ReferenceEquals(tab,_scopedSummaryFinancial) && ReferenceEquals(parent.Cursor,_scopedCursor) && ReferenceEquals(tab.Cursor,_scopedSummaryCursor) &&
        parent.Cursor.IsSameCompletedCheckpoint(tab.Cursor) && !GridEditInteraction.HasLayoutBlockingEdit(SummaryGrid);

    private SummaryRow[]? RepaintLinkedSummaryWorkSuffix(LinkedSummaryWorkLane lane,ScopedFinancialBasis parent,ScopedFinancialBasis tab)
    {
        // Validate every pending row against the fresh parent+Summary role
        // before any rebinding. Duplicate/retired rows fail closed.
        var suffix=lane.Following.Skip(lane.Completed).ToArray();
        var wanted=suffix.Select(x=>x.Role.Root).ToHashSet();
        var map=new Dictionary<long,SummaryRow>();
        foreach(var row in SummaryGrid.Items.OfType<SummaryRow>())
            if(row.Kind=="pos" && wanted.Contains(row.PositionId) && !map.TryAdd(row.PositionId,row))return null;
        if(map.Count!=suffix.Length || !LinkedSummaryWorkPublishedCurrent(lane,parent,tab))return null;
        var rows=new SummaryRow[suffix.Length];
        for(int i=0;i<suffix.Length;i++)
        {
            var tail=suffix[i];var row=map[tail.Role.Root];
            if(CaptureLinkedSummaryWorkRole(row,tail.Edit.Field,parent,tab)!=tail.Role)return null;
            rows[i]=row;
        }
        // Readback may replace the actual WPF row. Retire only the exact old
        // visual token; never carry its value over an unproved owner.
        for(int i=0;i<suffix.Length;i++)
        {
            var tail=suffix[i];var row=rows[i];
            tail.Paint?.Invoke(PendingCellOutcome.Rejected);tail.Paint=null;
            if(!LinkedSummaryWorkPublishedCurrent(lane,parent,tab) || !SummaryRowMounted(row))return null;
            tail.Paint=row.BeginSalePricePreview(tail.Display,tail.Edit.Field);
            if(!LinkedSummaryWorkPublishedCurrent(lane,parent,tab) || !SummaryRowMounted(row))return null;
        }
        return rows;
    }

    private async Task FinishLinkedSummaryWorkAsync(LinkedSummaryWorkLane lane)
    {
        if(!ReferenceEquals(_linkedSummaryWorkLane,lane))return;
        if(lane.Following.Count==0&&lane.SystemFollowing is null){_linkedSummaryWorkLane=null;return;}
        lane.Draining=true;
        SqlWritePreparedCommand prior=lane.Command;var floor=lane.Parent.Cursor;
        try
        {
            while(true)
            {
                await WaitLinkedSummaryWorkRefreshAsync(lane);
                if(!LinkedSummaryWorkCheckpoint(lane,prior,floor,out var parent,out var tab) || parent is null || tab is null)
                    throw new SqlWriteDependencyException("Linked Summary work receipt/readback changed.");
                // Last terminal command still owes its exact fresh full graph.
                if(lane.SystemFollowing is {} systemTail)
                {
                    await FinishLinkedSystemTailAsync(lane,systemTail,parent,tab);
                    break;
                }
                if(lane.Completed==lane.Following.Count)break;
                if(RepaintLinkedSummaryWorkSuffix(lane,parent,tab) is not [var row,..] ||
                    _scopedSummaryCursor is not {} cursor || _scopedCursor is not {} owner || _summaryFeedObserved is not {} observed ||
                    !observed.IsSameCompletedCheckpoint(cursor))throw new SqlWriteDependencyException("Linked Summary deferred row changed.");
                var tail=lane.Following[lane.Completed];
                if(CaptureSummaryEdit(row,tail.Edit.Column,lane.Opening.Nonce,cursor,owner,observed) is not {} captured)
                    throw new SqlWriteDependencyException("Linked Summary deferred admission changed.");
                // The ordinary capture cannot use its generic idle basis while
                // this lane's own pending barrier is active. Only this verified
                // typed head receives the exact fresh native tab basis.
                var edit=captured with {SingleSaleBasis=tab};
                var dispatch=new LinkedSummaryWorkDispatch(lane,tail,parent,tab,edit);
                lane.Active=dispatch;
                tail.Paint?.Invoke(PendingCellOutcome.Rejected);tail.Paint=null;
                if(_estimate is not {} document || !ScopedEstimateReadyForDeferred(document,null,linkedWorkDispatch:dispatch) ||
                    !OwnsLinkedSummaryWorkDispatch(dispatch))throw new SqlWriteDependencyException("Linked Summary deferred admission changed.");
                floor=parent.Cursor;
                await SubmitScopedSummarySinglePriceAsync(edit,tail.Input,linkedWorkDispatch:dispatch);
                // This ordinary writer owns its own receipt or recovery. Never
                // retry a dispatched/unknown command, and never advance suffix
                // without the exact confirmed history entry from this ticket.
                if(dispatch.Prepared is not {} command || _scopedUndo.Count!=lane.HistoryCount+2+lane.Completed ||
                    !ReferenceEquals(_scopedUndo[^1].Command,command) || !SqlWriteReceipt.IsConfirmed(_scopedSession,command.Intent,_scopedUndo[^1].Result))
                    throw new SqlWriteDependencyException("Linked Summary deferred write not confirmed.");
                prior=command;lane.Completed++;lane.Active=null;
            }
        }
        catch(Exception ex)
        {
            // Every untouched suffix input stays recoverable. The exact active
            // ticket's ordinary writer retains its own unknown/failed status;
            // it is never re-enqueued. Ledger deduplicates an already recorded
            // failure by the original attempt sequence.
            if(lane.Completed==0&&lane.SystemFollowing is {} systemTail)
            {
                systemTail.Paint?.Invoke(PendingCellOutcome.Rejected);systemTail.Paint=null;
                bool unknown=lane.Active is {} active&&ReferenceEquals(active.SystemTail,systemTail)&&active.Prepared is {} pending&&
                    _scopedUnresolved is {} unresolved&&ReferenceEquals(unresolved.Command,pending);
                _cellRecovery.RecordFailure(systemTail.Recovery,unknown,ex.Message);
            }
            for(int i=lane.Completed;i<lane.Following.Count;i++)
            {
                var tail=lane.Following[i];tail.Paint?.Invoke(PendingCellOutcome.Rejected);tail.Paint=null;
                bool unknown=i==lane.Completed && lane.Active?.Prepared is {} pending && _scopedUnresolved is {} unresolved && ReferenceEquals(unresolved.Command,pending);
                _cellRecovery.RecordFailure(tail.Recovery,unknown,ex.Message);
            }
            SetStatus(ex.Message,true);ScheduleCellRecoveryReport();
        }
        finally
        {
            if(ReferenceEquals(_linkedSummaryWorkLane,lane))
            {
                _linkedSummaryWorkLane=null;
                UpdateLinkedSummaryWorkPresentation();
            }
            if(!HasUnsettledCacheWrites)DetachSaveCloseGuard();
            UpdateUndoButtons();
        }
    }
}
