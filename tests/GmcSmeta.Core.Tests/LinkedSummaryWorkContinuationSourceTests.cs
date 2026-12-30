namespace GmcSmeta.Core.Tests;

public sealed class LinkedSummaryWorkContinuationSourceTests
{
    [Fact]
    public void LiteralContinuationRequiresNativeIndependentRootAndDoesNotDispatchBeforeReceipt()
    {
        var source=AppResourceSource.ReadSource("EstimateView.CostSummary.LinkedWorkContinuation.cs");
        Assert.Contains("series.HasRestCopy(id)",source);
        Assert.Contains("series.CanReserve(identity,parent.Original,document,parent.Cursor,root)",source);
        Assert.Contains("NativeProcurementId:null",source);
        Assert.Contains("raw.MatchesBefore(field,before)",source);
        Assert.Contains("a.Root!=b.Root && a.Root!=b.Copy && a.Copy!=b.Root && a.Copy!=b.Copy",source);
        Assert.Contains("lane.Following.All(p=>DisjointLinkedSummaryWork(p.Role,role))",source);
        Assert.Contains("lane.Following.Count<LinkedSummaryWorkMaxEntries-1",source);
        Assert.Contains("LinkedSummaryWorkMaxEntries=30",source);
        Assert.Contains("ReferenceEquals(lane.PaintOwner,_summarySalePreviewOwner)",source);
        var reserve=source.Split("private bool ReserveLinkedSummaryWork",2)[1].Split("private bool LinkedSummaryWorkLaneCurrent",2)[0];
        Assert.Contains("BeginSalePricePreview",reserve);
        Assert.Contains("lane.Following.Add(new",reserve);
        Assert.Contains("value is not decimal rate",reserve);
        Assert.DoesNotContain("SubmitScoped",reserve);
        Assert.DoesNotContain("CreateSummaryWork",reserve);
        var checkpoint=source.Split("private bool LinkedSummaryWorkCheckpoint",2)[1].Split("private bool LinkedSummaryWorkPublishedCurrent",2)[0];
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession,prior.Intent",checkpoint);
        Assert.Contains("SqlLinkedFinancialGraph.Same(graph.ExpectedGraph,parent.Original.Graph)",checkpoint);
        Assert.Contains("SqlLinkedFinancialGraph.Same(graph.ExpectedGraph,tab.Original.Graph)",checkpoint);
        var repaint=source.Split("private SummaryRow[]? RepaintLinkedSummaryWorkSuffix",2)[1].Split("private async Task FinishLinkedSummaryWorkAsync",2)[0];
        Assert.Contains("CaptureLinkedSummaryWorkRole(row,tail.Edit.Field,parent,tab)!=tail.Role",repaint);
        Assert.Contains("tail.Paint?.Invoke(PendingCellOutcome.Rejected)",repaint);
        Assert.Contains("tail.Paint=row.BeginSalePricePreview(tail.Display,tail.Edit.Field)",repaint);
        var finish=source.Split("private async Task FinishLinkedSummaryWorkAsync",2)[1];
        Assert.Contains("LinkedSummaryWorkCheckpoint(lane,prior,floor",finish);
        Assert.Contains("SubmitScopedSummarySinglePriceAsync(edit,tail.Input,linkedWorkDispatch:dispatch)",finish);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession,command.Intent",finish);
        Assert.Contains("prior=command;lane.Completed++;lane.Active=null;",finish);
        Assert.Contains("_cellRecovery.RecordFailure(tail.Recovery,unknown",finish);
    }

    [Fact]
    public void OnlyCurrentTypedHeadMayBorrowItsOwnMutationGate()
    {
        var discount=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("linkedWorkDispatch is null ? !LinkedSummaryWorkPending : deferredOwner is null && deferredQuantityOwner is null && OwnsLinkedSummaryWorkDispatch(linkedWorkDispatch)",discount);
        Assert.Contains("linkedWorkDispatch is not null && (historyDirection!=0 || !LinkedSummaryWorkPreparedCurrent(linkedWorkDispatch,prepared))",discount);
        Assert.Contains("DeferredFinancialPending || LinkedSummaryWorkPending",AppResourceSource.ReadSource("EstimateView.QueueSave.cs"));
        Assert.Contains("DeferredFinancialPending || LinkedSummaryWorkPending",AppResourceSource.ReadSource("EstimateView.xaml.cs"));
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("linkedWork=AnchorLinkedSummaryWork(edit,prepared)",summary);
        Assert.Contains("command.Intent.Changes.SequenceEqual([reserved])",summary);
        Assert.Contains("SqlLinkedFinancialGraph.Same(basis.Original.Graph.ProjectCell(reserved),exactWork.ExpectedGraph)",summary);
        Assert.Contains("dispatch.Prepared=prepared",summary);
        Assert.Contains("linkedWorkDispatch?.Tail.Recovery",summary);
        Assert.Contains("if(linkedWork is not null) await FinishLinkedSummaryWorkAsync(linkedWork)",summary);
        var source=AppResourceSource.ReadSource("EstimateView.CostSummary.LinkedWorkContinuation.cs");
        Assert.Contains("ReferenceEquals(exact.Lane.Active,exact)",source);
        Assert.Contains("ReferenceEquals(exact.Lane.Following[exact.Lane.Completed],exact.Tail)",source);
        Assert.Contains("ReferenceEquals(exact.Prepared,prepared)",source);
        Assert.Contains("prepared.Intent.Changes.SequenceEqual([exact.Tail.Change])",source);
    }

    [Fact]
    public void PendingLiteralSuffixCannotExportIntermediateConfirmedTotals()
    {
        var excel=AppResourceSource.ReadSource("EstimateView.SummaryExcel.cs");
        Assert.Contains("if (!SummarySnapshotReady || LinkedSummaryWorkPending",excel);
        Assert.Contains("!LinkedSummaryWorkPending && SummarySnapshotReady && !_summaryCellWorkerActive",excel);
        Assert.Contains("current.IsEnabled = !LinkedSummaryWorkPending && SummarySnapshotReady",excel);
        var trip=AppResourceSource.ReadSource("EstimateView.SummaryRoundTrip.cs");
        Assert.Contains("|| LinkedSummaryWorkPending || !SummarySnapshotReady",trip);
        Assert.Contains("bool Current() => !LinkedSummaryWorkPending && nonce == _scopedReadNonce",trip);
        Assert.Contains("current.IsEnabled = !LinkedSummaryWorkPending && SummarySnapshotReady",trip);
        var feed=AppResourceSource.ReadSource("EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("SummaryExcelButton.IsEnabled = !LinkedSummaryWorkPending && _summaryExcelCancellation is null",feed);
        var lane=AppResourceSource.ReadSource("EstimateView.CostSummary.LinkedWorkContinuation.cs");
        Assert.Contains("if(lane.Following.Count==1)UpdateLinkedSummaryWorkPresentation()",lane);
        Assert.Contains("SummaryView?.SetLinkedWorkPendingStatus(pending)",lane);
        Assert.Contains("button.IsEnabled=!pending && !_detached && _summaryExcelCancellation is null && SummarySnapshotReady",lane);
        Assert.Contains("_linkedSummaryWorkLane=null;",lane);
        var panel=AppResourceSource.ReadSource("EstimateSummaryPanel.xaml.cs");
        Assert.Contains("SummaryTitle.Text=",panel);
        Assert.Contains("_idleSummaryTitle=SummaryTitle.Text",panel);
        Assert.DoesNotContain("SummaryTileWorkValue.Text=",panel);
    }
}
