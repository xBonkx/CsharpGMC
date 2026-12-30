namespace GmcSmeta.Core.Tests;

public sealed class LinkedSystemWorkContinuationSourceTests
{
    [Fact]
    public void ScalarAnchorMayReserveOneDisjointTerminalCompleteGroupWithoutNativeDispatch()
    {
        var lane=AppResourceSource.ReadSource("EstimateView.CostSummary.LinkedWorkContinuation.cs");
        Assert.Contains("lane.SystemFollowing is null && DisjointLinkedSummaryWork",lane);
        Assert.Contains("lane.SystemFollowing is not null ||",lane);
        Assert.Contains("if(row.Kind==\"system\")return BeginLinkedSystemTail",lane);
        Assert.Contains("LinkedSummaryWorkPending=>_linkedSummaryWorkLane is {Following.Count:>0} or {SystemFollowing:not null}",lane);
        var group=AppResourceSource.ReadSource("EstimateView.CostSummary.LinkedSystemWorkContinuation.cs");
        Assert.Contains("p.Root!=anchor.Root&&p.Root!=anchor.Copy&&p.Copy!=anchor.Root&&p.Copy!=anchor.Copy",group);
        Assert.Contains("LinkedSummaryWorkOpeningCurrent(lane)&&lane.Following.Count==0&&lane.SystemFollowing is null",group);
        Assert.Contains("CaptureLinkedSummarySystemWork(row,column,document,lane)",group);
        var reserve=group.Split("private bool ReserveLinkedSystemTail",2)[1].Split("private bool OwnsLinkedSystemTail",2)[0];
        foreach(var fence in new[]{"SameLinkedSystemTailRole(opening,offer)","NumberText.FormulaText(input) is not null",
            "value is not decimal rate||rate<0m","opening.Native.Pairs.Select",
            "_cellRecovery.Begin(edit.MemberIds,opening.Native.Field,input,edit.Row.Name)",
            "edit.Row.BeginSalePricePreview(display,edit.Field)","lane.SystemFollowing=new", "UpdateLinkedSummaryWorkPresentation()"})
            Assert.Contains(fence,reserve);
        Assert.DoesNotContain("SubmitScoped",reserve);
        Assert.DoesNotContain("CreateLinkedSystemWork",reserve);
        Assert.DoesNotContain("WithSummary",reserve);
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("if(originalEdit is {DeferredLinkedSystemGroup:true} systemTail)",summary);
        Assert.Contains("ReserveLinkedSystemTail(systemTail,editor.Text)",summary);
        Assert.Contains("linkedWorkDispatch?.Recovery",summary);
    }

    [Fact]
    public void FreshExactGroupRoleAndOwnScalarReceiptAreRequiredBeforeOneNormalNativeDispatch()
    {
        var group=AppResourceSource.ReadSource("EstimateView.CostSummary.LinkedSystemWorkContinuation.cs");
        foreach(var fence in new[]{"opening.Native.Members.SequenceEqual(candidate.Native.Members)",
            "candidate.Native.Cursor.IsCompletedContinuationOf(opening.Native.Cursor)",
            "pair.First.Root==pair.Second.Root&&pair.First.Copy==pair.Second.Copy",
            "pair.First.FixedStage==pair.Second.FixedStage&&pair.First.FixedSum==pair.Second.FixedSum",
            "pair.First.NativeValues.All(p=>pair.Second.NativeValues.TryGetValue(p.Key,out var value)&&value.Equals(p.Value))",
            "ReferenceEquals(_scopedUndo[^1].Command,lane.Command)", "SqlWriteReceipt.IsConfirmed(_scopedSession,lane.Command.Intent",
            "headers is not [var row]", "row.MemberIds.AsSpan().SequenceEqual(tail.Edit.MemberIds)",
            "SummaryEditSelector.Capture(row)!=tail.Edit.Selector",
            "CaptureLinkedSummarySystemWork(row,tail.Edit.Field,document,lane,tail)",
            "tail.Paint?.Invoke(PendingCellOutcome.Rejected);tail.Paint=null",
            "lane.Active=dispatch", "ScopedEstimateReadyForDeferred(document,null,linkedWorkDispatch:dispatch)",
            "SubmitScopedSummarySinglePriceAsync(edit,tail.Input,linkedWorkDispatch:dispatch)",
            "SqlWriteReceipt.IsConfirmed(_scopedSession,command.Intent","LinkedSummaryWorkCheckpoint(lane,command,parent.Cursor"})
            Assert.Contains(fence,group);
        var lane=AppResourceSource.ReadSource("EstimateView.CostSummary.LinkedWorkContinuation.cs");
        Assert.Contains("exact.SystemTail is {} system ? exact.Tail is null && OwnsLinkedSystemTail",lane);
        Assert.Contains("graph.IsLinkedSystemWorkGroup",lane);
        Assert.Contains("prepared.Intent.Changes.OrderBy(c=>c.Target.Id).SequenceEqual(system.Changes)",lane);
        Assert.Contains("ProjectLinkedSystemWorkCells(system.Offer.Native.System",lane);
        Assert.Contains("lane.SystemFollowing is {} systemTail",lane);
        Assert.Contains("_cellRecovery.RecordFailure(systemTail.Recovery,unknown,ex.Message)",lane);
        Assert.Contains("ReferenceEquals(unresolved.Command,pending)",lane);
        var capture=AppResourceSource.ReadSource("EstimateView.CostSummary.LinkedSystemWork.cs");
        Assert.Contains("LinkedSummaryWorkLane? continuation=null,LinkedSummarySystemTail? rebasing=null",capture);
        Assert.Contains("LinkedSummaryWorkOpeningCurrent(lane)&&lane.Following.Count==0&&lane.SystemFollowing is null",capture);
        Assert.Contains("OwnsLinkedSystemTail(lane,rebasing,parentNow,tabNow)",capture);
        Assert.Contains("continuation is null ? rebasing is not null||!ScopedSummaryInputReady(document)||_linkedSummaryWorkLane is not null : !ContinuationCurrent()",capture);
    }
}
