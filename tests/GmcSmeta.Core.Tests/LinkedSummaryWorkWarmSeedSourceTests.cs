namespace GmcSmeta.Core.Tests;

public sealed class LinkedSummaryWorkWarmSeedSourceTests
{
    [Fact]
    public void WarmSeedRequiresNativeCurrentReceiptAndCompleteOwnOnlyWindow()
    {
        var seed=AppResourceSource.ReadSource("EstimateView.LinkedSummaryWorkWarmSeed.cs");
        Assert.Contains("IsAddressedRestCopyPlanningWork:true",seed);
        Assert.Contains("ReferenceEquals(acknowledged.Command,own.Command)",seed);
        Assert.Contains("ReferenceEquals(acknowledged.Receipt,own.Receipt)",seed);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession,own.Command.Intent",seed);
        Assert.Contains("ReferenceEquals(active.Prepared,own.Command)",seed);
        Assert.Contains("ReferenceEquals(lane.Parent,before)",seed);
        Assert.Contains("ReferenceEquals(active.Tab,tab)",seed);
        Assert.Contains("ReferenceEquals(tab,_scopedSummaryFinancial)",seed);
        Assert.Contains("ReferenceEquals(tab.Original,writer.Original)",seed);
        Assert.Contains("ReferenceEquals(edit.Cursor,_summaryFeedBasis)",seed);
        Assert.Contains("ReferenceEquals(edit.Owner,floor)",seed);
        Assert.Contains("ReferenceEquals(edit.Observed,_summaryFeedObserved)",seed);
        Assert.Contains("edit.Visit!=_summaryFeedVisit",seed);
        Assert.Contains("edit.LoadVersion!=_summaryLoadVersion",seed);
        Assert.Contains("ReferenceEquals(edit.Data,_costSummaryData)",seed);
        Assert.Contains("SummaryRowMounted(edit.Row)",seed);
        Assert.Contains("_summaryFeedVisit==o.Visit && _summaryLoadVersion>o.OldLoadVersion",seed);
        Assert.Contains("shell.IsCurrentEstimatePage(_contractId,_objectId,this)",seed);
        Assert.Contains("checkpoint.HistoryLost",seed);
        Assert.Contains("checkpoint.EnabledKinds.SetEquals(own.Kinds)",seed);
        Assert.Contains("checkpoint.IsLinkedReadIn(tx)",seed);
        Assert.Contains("parent.Original.IsLinkedReadIn(tx)",seed);
        Assert.Contains("SqlFinancialGraphOriginal.SupportsWarmNativeSummary(parent.Original)",seed);
        Assert.Contains("writer.MatchesReadback(parent.Original)",seed);
        Assert.Contains("SqlLinkedFinancialGraph.Same(writer.ExpectedGraph,parent.Original.Graph)",seed);
        Assert.Contains("page.Cursor.IsSameCompletedCheckpoint(checkpoint.Cursor)",seed);
        Assert.Contains("page.ProvesCellWrites(own.Floor,[own.Receipt],exactFifo:true)",seed);
        Assert.DoesNotContain("ScopedEstimateReady",seed);
        Assert.DoesNotContain("ProjectCell(",seed);
        Assert.DoesNotContain("SubmitScoped",seed);
    }

    [Fact]
    public void SeedIsOneReadCandidateNotGenericReadyOrHistoryBypass()
    {
        var source=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        var load=source.Split("private async Task LoadCostSummaryAsync(",2)[1];
        Assert.Contains("var retainedFinancial = !force ? CaptureWarmSummarySource(document, displayed) : null;",load);
        Assert.Contains("LinkedSummaryWorkWarmSeedCurrent(seed,document,displayed)",load);
        Assert.Contains("retainedFinancial=linkedWarmRetained.Source",load);
        Assert.Contains("ReadScopedSummarySnapshot(conn, tx, nonce, contract, locked, checkpoint, ct",load);
        Assert.Contains("ReferenceEquals(owned.Financial?.Original.Graph,linkedWarmRetained.Source.Original.Graph)",load);
        Assert.Contains("!LinkedSummaryWorkWarmSeedCurrent(linkedWarmRetained,document,displayed)",load);
        Assert.Contains("_scopedConfirmedReadback is not null || _saveAwaitingReadback",load);
        Assert.Contains("linked_summary_work_warm_native_roles_fallback",load);

        var owner=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        Assert.Contains("if(scopedInsert?.LinkedSummaryWorkWarmSeed is {} warmSeed)",owner);
        Assert.Contains("LoadCostSummaryAsync(linkedWorkWarmSeed:warmSeed)",owner);
        Assert.Contains("else if(!PassiveFinancialCovered(\"summary\")) _ = LoadCostSummaryAsync();",owner);
        var generic=AppResourceSource.ReadSource("EstimateView.FinancialGraph.cs");
        Assert.Contains("!HasUnsettledCacheWrites && !HasActiveCostGridEdit()",generic);

        var lane=AppResourceSource.ReadSource("EstimateView.CostSummary.LinkedWorkContinuation.cs");
        Assert.Contains("SqlLinkedFinancialGraph.Same(graph.ExpectedGraph,parent.Original.Graph)",lane);
        Assert.Contains("SqlLinkedFinancialGraph.Same(graph.ExpectedGraph,tab.Original.Graph)",lane);
        Assert.Contains("CaptureLinkedSummaryWorkRole(row,tail.Edit.Field,parent,tab)!=tail.Role",lane);
    }
}
