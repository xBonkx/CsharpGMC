using GmcSmeta.App;

namespace GmcSmeta.Core.Tests;

public sealed class ComplexCostRecoverySourceTests
{
    [Fact]
    public void UnknownForecastRetainsRawInputAndDoesNotMaskANewerOrConfirmedToken()
    {
        var display = new PendingCellDisplay();
        var first = display.Begin("0", 0m);
        Assert.True(display.HasForecast);
        Assert.Equal("0", display.ForecastText);
        Assert.True(display.Complete(first, PendingCellOutcome.Uncertain));
        Assert.Same(first, display.Current);
        Assert.Equal("0", display.Text);
        Assert.Null(display.ForecastText);
        Assert.False(display.HasForecast);
        var next = display.Begin("17,125", 17.125m);
        Assert.False(display.Complete(first, PendingCellOutcome.Rejected));
        Assert.False(display.Complete(first, PendingCellOutcome.Uncertain));
        Assert.True(display.Complete(next, PendingCellOutcome.Confirmed));
        Assert.True(display.HasForecast);
        Assert.Equal("17,125", display.ForecastText);
    }

    [Fact]
    public void FailedStandaloneAndRetiredEditorsRecoverFrozenGroupBeforeCancellation()
    {
        var material = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var summary = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        var estimate = AppResourceSource.ReadSource("EstimateView.Cells.cs");
        var common = AppResourceSource.ReadSource("EstimateView.ComplexCostRecovery.cs");
        var cells = AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        Assert.Contains("ids.ToArray(), ScopedMaterialsInput(scopedRow, field)", material);
        Assert.Contains("PreserveComplexCostDraft(editor.Ids, editor.Field, input, editor.RecoveryLabel",material);
        Assert.Contains("PreserveComplexCostDraft(edit.MemberIds, edit.Field, input, edit.RecoveryLabel",summary);
        Assert.Contains("GroupIds = row.IsGroup ? row.GroupMemberIds.ToArray() : null",estimate);
        Assert.Contains("PreserveComplexCostDraft(ids, field, input, draft.GroupLabel", estimate);
        Assert.Contains("if(TryFinishFailedComplexCostEditorForReadback() is bool finished)return finished;",cells);
        Assert.Contains("failed || !MaterialsGroupEditorCurrent(material)",common);
        Assert.Contains("failed || !SummaryGroupEditorCurrent(summary)",common);
        Assert.True(common.IndexOf("PreserveRetiredSummaryGroupDraft(summary",StringComparison.Ordinal) <
            common.IndexOf("grid.CancelEdit(DataGridEditingUnit.Cell)",StringComparison.Ordinal));
        Assert.True(common.IndexOf("_cellRecovery.RecordFailure(attempt, false, reason)",StringComparison.Ordinal) <
            common.IndexOf("grid.CancelEdit(DataGridEditingUnit.Cell)",StringComparison.Ordinal));
        Assert.DoesNotContain("Enqueue",common);
    }

    [Fact]
    public void GroupForecastWithdrawsBeforeQueueDrainOrJournalAndDoesNotReplay()
    {
        var materials=AppResourceSource.ReadSource("EstimateView.Materials.PricePreview.cs");
        var summary=AppResourceSource.ReadSource("EstimateView.CostSummary.SalePreview.cs");
        var estimate=AppResourceSource.ReadSource("EstimateView.PricePreview.cs");
        var dispatch=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("_salePreview?.HasForecast == true ? _markupDisplay : null",materials);
        Assert.Contains("ResetMaterialsAggregate(restoreTiles: true)",materials);
        Assert.Contains("UnknownPrice ? this : Prices?.Burst",summary);
        Assert.Contains("Display.ForecastText ?? fallback",summary);
        Assert.Contains("(row.IsGroup || retained) && outcome == PendingCellOutcome.Uncertain ? PendingCellOutcome.Rejected",estimate);
        var route=dispatch[dispatch.IndexOf("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync",StringComparison.Ordinal)..];
        var unknown=route.IndexOf("awaitingReconciliation?.Invoke()",StringComparison.Ordinal);
        var rejected=route.IndexOf("rejectedBeforeDrain?.Invoke()",StringComparison.Ordinal);
        var drain=route.IndexOf("await queue.SealScopedAndDrainAsync()",StringComparison.Ordinal);
        var journal=route.IndexOf("SqlWriteExecutor.ReconcileOwnedSchema32",StringComparison.Ordinal);
        Assert.True(unknown>=0 && rejected>unknown && drain>rejected && journal>drain);
        Assert.DoesNotContain("EnqueueScoped",route[journal..]);
    }
}
