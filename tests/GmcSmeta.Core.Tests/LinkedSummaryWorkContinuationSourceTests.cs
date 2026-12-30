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
        var reserve=source.Split("private bool ReserveLinkedSummaryWork",2)[1].Split("private async Task FinishLinkedSummaryWorkAsync",2)[0];
        Assert.Contains("BeginSalePricePreview",reserve);
        Assert.Contains("lane.Tail=new",reserve);
        Assert.Contains("value is not decimal rate",reserve);
        Assert.DoesNotContain("SubmitScoped",reserve);
        Assert.DoesNotContain("CreateSummaryWork",reserve);
        var finish=source.Split("private async Task FinishLinkedSummaryWorkAsync",2)[1];
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession,lane.Command.Intent",finish);
        Assert.Contains("SqlLinkedFinancialGraph.Same(graph.ExpectedGraph,parent.Original.Graph)",finish);
        Assert.Contains("SqlLinkedFinancialGraph.Same(graph.ExpectedGraph,tab.Original.Graph)",finish);
        Assert.Contains("CaptureLinkedSummaryWorkRole(row,tail.Edit.Field,parent,tab)!=tail.Role",finish);
        Assert.Contains("linkedWorkRecovery:tail.Recovery,linkedWorkChange:tail.Change",finish);
        Assert.Contains("_cellRecovery.RecordFailure(tail.Recovery,false",finish);
    }

    [Fact]
    public void ReservationKeepsOrdinaryMutationAndCloseBarriers()
    {
        Assert.Contains("!LinkedSummaryWorkPending",AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs"));
        Assert.Contains("DeferredFinancialPending || LinkedSummaryWorkPending",AppResourceSource.ReadSource("EstimateView.QueueSave.cs"));
        Assert.Contains("DeferredFinancialPending || LinkedSummaryWorkPending",AppResourceSource.ReadSource("EstimateView.xaml.cs"));
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("linkedWork=AnchorLinkedSummaryWork(edit,prepared)",summary);
        Assert.Contains("command.Intent.Changes.SequenceEqual([reserved])",summary);
        Assert.Contains("SqlLinkedFinancialGraph.Same(basis.Original.Graph.ProjectCell(reserved),exactWork.ExpectedGraph)",summary);
        Assert.Contains("if(linkedWork is not null) await FinishLinkedSummaryWorkAsync(linkedWork)",summary);
    }
}
