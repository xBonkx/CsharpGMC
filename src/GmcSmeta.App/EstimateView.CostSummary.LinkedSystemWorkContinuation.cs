using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One terminal complete group behind the existing genuine scalar anchor.
    // The opening ticket is display/recovery evidence only until A's own
    // immutable receipt and the fresh full parent/summary Snapshot arrive.
    private sealed record LinkedSummarySystemTail(ScopedSummaryInlineEdit Edit,LinkedSummarySystemWorkOffer Offer,
        string Input,SqlWriteChange[] Changes,CellEditRecoveryLedger.Attempt Recovery,string Display)
    {
        internal Action<PendingCellOutcome>? Paint {get;set;}
    }

    private static bool DisjointLinkedSystemTail(LinkedSummaryWorkRole anchor,LinkedSummarySystemWorkOffer group)=>
        group.Native.Pairs.All(p=>p.Root!=anchor.Root&&p.Root!=anchor.Copy&&p.Copy!=anchor.Root&&p.Copy!=anchor.Copy);

    // Rebinding consumes the new native witness, but every unaffected raw
    // operand and copy role must still equal the reserved opening. No raw
    // quantity omission, no price-only comparison and no borrowed old seal.
    private static bool SameLinkedSystemTailRole(LinkedSummarySystemWorkOffer opening,LinkedSummarySystemWorkOffer candidate)=>
        opening.Native.System==candidate.Native.System&&opening.Native.Field==candidate.Native.Field&&
        opening.Native.Members.SequenceEqual(candidate.Native.Members)&&
        opening.Native.Parent.Identity==candidate.Native.Parent.Identity&&opening.Native.Parent.FixtureNonce==candidate.Native.Parent.FixtureNonce&&
        candidate.Native.Cursor.IsCompletedContinuationOf(opening.Native.Cursor)&&
        opening.Native.Pairs.Zip(candidate.Native.Pairs).All(pair=>
            pair.First.Root==pair.Second.Root&&pair.First.Copy==pair.Second.Copy&&pair.First.RestStage==pair.Second.RestStage&&
            pair.First.FixedStage==pair.Second.FixedStage&&pair.First.FixedSum==pair.Second.FixedSum&&
            pair.First.NativeValues.Count==pair.Second.NativeValues.Count&&
            pair.First.NativeValues.All(p=>pair.Second.NativeValues.TryGetValue(p.Key,out var value)&&value.Equals(p.Value)));

    private LinkedSummarySystemWorkOffer? CaptureLinkedSystemTailOpening(LinkedSummaryWorkLane lane,SummaryRow row,string column)
    {
        bool Current()=>LinkedSummaryWorkOpeningCurrent(lane)&&lane.Following.Count==0&&lane.SystemFollowing is null;
        if(!Current()||_estimate is not {} document||
            CaptureLinkedSummarySystemWork(row,column,document,lane) is not {} offer||
            !ReferenceEquals(offer.Parent,lane.Parent)||!ReferenceEquals(offer.Tab,lane.Opening.SingleSaleBasis)||
            !DisjointLinkedSystemTail(lane.Role,offer))return null;
        return offer;
    }

    private ScopedSummaryInlineEdit? BeginLinkedSystemTail(LinkedSummaryWorkLane lane,DataGridBeginningEditEventArgs e,string column,SummaryRow row)
    {
        if(CaptureLinkedSystemTailOpening(lane,row,column) is not {} offer||
            !SummaryCommandPolicy.CanEdit(row.Kind,column,false,false,row.MemberIds.Length,row.PositionId,false)||
            CaptureSummaryEdit(row,e.Column,lane.Opening.Nonce,lane.Opening.Cursor,lane.Opening.Owner,lane.Opening.Observed) is not {} captured||
            !captured.IsComplexGroup||captured.FinancialRoot is not null||captured.LinkedQuantity is not null||
            captured.SinglePlanOriginal is not null||captured.LinkedWorkRole is not null)return null;
        return captured with {SingleSaleBasis=offer.Tab,LinkedSystemWorkGroup=offer,DeferredLinkedSystemGroup=true};
    }

    private bool ReserveLinkedSystemTail(ScopedSummaryInlineEdit edit,string input)
    {
        if(_linkedSummaryWorkLane is not {} lane||!edit.DeferredLinkedSystemGroup||edit.LinkedSystemWorkGroup is not {} opening||
            !ScopedSummaryInlineAdmissionCurrent(edit)||CaptureLinkedSystemTailOpening(lane,edit.Row,edit.Field) is not {} offer||
            !SameLinkedSystemTailRole(opening,offer)||!ReferenceEquals(opening.Tab,offer.Tab)||
            NumberText.FormulaText(input) is not null||SqlServerCostSummary.ValidatePlanningInput(input,out _,out var value) is not null||
            value is not decimal rate||rate<0m)return false;
        var desired=SqlWriteValue.From((double)rate);
        var changes=opening.Native.Pairs.Select(p=>
        {
            var target=new SqlWriteTarget(SqlWriteEntity.Position,p.Root,opening.Native.Field);
            return new SqlWriteChange(target,opening.Native.Summary.Graph.Cells[target],desired);
        }).ToArray();
        if(changes.All(c=>c.Expected.Equals(c.Desired)))return true;
        var display=SummaryGroupRateText(rate);
        var recovery=_cellRecovery.Begin(edit.MemberIds,opening.Native.Field,input,edit.Row.Name);
        var paint=edit.Row.BeginSalePricePreview(display,edit.Field);
        if(!ScopedSummaryInlineAdmissionCurrent(edit)||!LinkedSummaryWorkOpeningCurrent(lane)||lane.SystemFollowing is not null||
            lane.Following.Count!=0||!DisjointLinkedSystemTail(lane.Role,opening))
        {paint(PendingCellOutcome.Rejected);return false;}
        lane.SystemFollowing=new(edit,opening,input,changes,recovery,display){Paint=paint};
        UpdateLinkedSummaryWorkPresentation();
        return true;
    }

    private bool OwnsLinkedSystemTail(LinkedSummaryWorkLane lane,LinkedSummarySystemTail tail,ScopedFinancialBasis parent,ScopedFinancialBasis tab)=>
        ReferenceEquals(lane.SystemFollowing,tail)&&lane.Following.Count==0&&lane.Completed==0&&
        LinkedSummaryWorkPublishedCurrent(lane,parent,tab)&&_scopedUndo.Count==lane.HistoryCount+1&&
        ReferenceEquals(_scopedUndo[^1].Command,lane.Command)&&
        SqlWriteReceipt.IsConfirmed(_scopedSession,lane.Command.Intent,_scopedUndo[^1].Result)&&
        DisjointLinkedSystemTail(lane.Role,tail.Offer);

    private async Task FinishLinkedSystemTailAsync(LinkedSummaryWorkLane lane,LinkedSummarySystemTail tail,ScopedFinancialBasis parent,ScopedFinancialBasis tab)
    {
        bool Current()=>OwnsLinkedSystemTail(lane,tail,parent,tab);
        if(!Current()||_estimate is not {} document||_scopedSummaryCursor is not {} cursor||
            _scopedCursor is not {} owner||_summaryFeedObserved is not {} observed||!observed.IsSameCompletedCheckpoint(cursor))
            throw new SqlWriteDependencyException("Linked System deferred owner changed.");
        var headers=SummaryGrid.Items.OfType<SummaryRow>().Where(r=>r.Kind=="system"&&r.SystemId==tail.Offer.Native.System).ToArray();
        if(headers is not [var row]||!row.MemberIds.AsSpan().SequenceEqual(tail.Edit.MemberIds)||
            SummaryEditSelector.Capture(row)!=tail.Edit.Selector||
            CaptureLinkedSummarySystemWork(row,tail.Edit.Field,document,lane,tail) is not {} offer||
            !SameLinkedSystemTailRole(tail.Offer,offer)||!ReferenceEquals(offer.Parent,parent)||!ReferenceEquals(offer.Tab,tab)||
            !DisjointLinkedSystemTail(lane.Role,offer)||
            CaptureSummaryEdit(row,tail.Edit.Column,lane.Opening.Nonce,cursor,owner,observed) is not {} captured||
            !captured.IsComplexGroup||captured.FinancialRoot is not null||captured.LinkedQuantity is not null||
            captured.SinglePlanOriginal is not null||captured.LinkedWorkRole is not null)
            throw new SqlWriteDependencyException("Linked System deferred complete member cohort changed.");
        var edit=captured with {SingleSaleBasis=tab,LinkedSystemWorkGroup=offer,DeferredLinkedSystemGroup=true};
        // Retire only old visual token; the new ordinary typed group
        // preparation carries the exact selected rate, not aggregate forecasts.
        tail.Paint?.Invoke(PendingCellOutcome.Rejected);tail.Paint=null;
        if(!Current()||!ScopedSummaryInlineAdmissionCurrent(edit))throw new SqlWriteDependencyException("Linked System deferred row retired.");
        var dispatch=new LinkedSummaryWorkDispatch(lane,tail,parent,tab,edit);
        lane.Active=dispatch;
        if(!ScopedEstimateReadyForDeferred(document,null,linkedWorkDispatch:dispatch)||!OwnsLinkedSummaryWorkDispatch(dispatch))
            throw new SqlWriteDependencyException("Linked System deferred native admission changed.");
        await SubmitScopedSummarySinglePriceAsync(edit,tail.Input,linkedWorkDispatch:dispatch);
        if(dispatch.Prepared is not {} command||_scopedUndo.Count!=lane.HistoryCount+2||
            !ReferenceEquals(_scopedUndo[^1].Command,command)||!SqlWriteReceipt.IsConfirmed(_scopedSession,command.Intent,_scopedUndo[^1].Result))
            throw new SqlWriteDependencyException("Linked System deferred write not confirmed.");
        lane.Completed=1;lane.Active=null;
        await WaitLinkedSummaryWorkRefreshAsync(lane);
        if(!LinkedSummaryWorkCheckpoint(lane,command,parent.Cursor,out _,out _))
            throw new SqlWriteDependencyException("Linked System deferred terminal readback changed.");
    }
}
