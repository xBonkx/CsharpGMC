namespace GmcSmeta.Core.Tests;

public sealed class ScopedKsQuantityBackgroundSourceTests
{
    [Fact]
    public void FormulaInputPreparesFrozenModelOffDispatcherBeforeSameOwnerEntersFifo()
    {
        var source = AppResourceSource.ReadSource("ActsEditorView.ScopedWrites.cs");
        Assert.Contains("ScopedWriteCompletion=CommitScopedFormulaQuantityAsync", source);
        Assert.Contains("_scopedInputs is {HasStoredFormula:true} inputs &&", source);
        Assert.Contains("ids.Any(id=>inputs.Quantities.GetValueOrDefault(id)?.AllowUnrelatedFormulas!=true)", source);
        Assert.Contains("ids.Count>SqlActQuantityCommand.MaxSelectionRows || newFormula ||", source);
        Assert.Contains("if(inputs.HasStoredFormula && originals.Any(b=>!b.AllowUnrelatedFormulas))", source);
        Assert.Contains("throw new SqlWriteDependencyException(\"Изменяемые объёмы требуют полного проверенного графа КС-2.\");", source);
        var worker = source.Split("private async Task CommitScopedFormulaQuantityAsync(", StringSplitOptions.None)[1]
            .Split("private static SqlActQuantityCommand.Original CaptureFormulaPreparationInput", StringSplitOptions.None)[0];
        var freeze = worker.IndexOf("var frozen=CaptureFormulaPreparationInput(graph)", StringComparison.Ordinal);
        var prepare = worker.IndexOf("await Task.Run(() => PrepareScopedFormulaQuantity(nonce,session,frozen,[edit]))", StringComparison.Ordinal);
        var recheck = worker.IndexOf("if(!OwnView() || !NoOtherInput())", StringComparison.Ordinal);
        var release = worker.IndexOf("_scopedFormulaQuantityPreparation=null;", StringComparison.Ordinal);
        var fifo = worker.IndexOf("BeginScopedActWrite(prepared,", StringComparison.Ordinal);
        Assert.True(freeze >= 0 && freeze < prepare && prepare < recheck && recheck < release && release < fifo);
        Assert.Contains("if(!edit.Formula.Contains('@'))", worker);
        Assert.Contains("PreparedQuantityText(prepared,basis.Rows.Single().Target,row.Now)", worker);
        Assert.Contains("AttachScopedWriteCloseGuards(owner)", worker);
        Assert.Contains("ReferenceEquals(ScopedReadCursor,cursor)", worker);
        Assert.Contains("session==_scopedSession", worker);
    }

    [Fact]
    public void FormulaPreparationBlocksCompetingWriteReadAndNavigation()
    {
        var source = AppResourceSource.ReadSource("ActsEditorView.ScopedWrites.cs");
        var workspace = AppResourceSource.ReadSource("ActsEditorView.xaml.cs");
        Assert.Contains("ScopedCommandReady => IsVisible && ScopedCommandContextReady", source);
        Assert.Contains("ScopedCommandContextReady => _scopedFormulaQuantityPreparation is null", source);
        foreach (var gate in new[] { "private bool HasWorkspaceActivity", "private bool ScopedActReadBlocked", "internal bool HasActTabWriteBarrier" })
        {
            var start = workspace.IndexOf(gate, StringComparison.Ordinal);
            Assert.True(start >= 0);
            var end = workspace.IndexOf(';', start);
            Assert.Contains("_scopedExtraQuantityPreparing || _scopedFormulaQuantityPreparation is not null", workspace[start..end]);
        }
    }

    [Fact]
    public void OrdinaryBatchPreparesFrozenInputOffDispatcherWithExactOwnerAndOneFifoSubmit()
    {
        var source = AppResourceSource.ReadSource("ActsEditorView.ScopedWrites.cs");
        var ordinary = source.Split("private async Task SaveScopedBatchAsync(", StringSplitOptions.None)[1]
            .Split("private async Task RunScopedQuantityBatchAsync", StringSplitOptions.None)[0];
        Assert.Contains("var requests = edits.ToArray()", ordinary);
        Assert.Contains("Task.Run(() =>", ordinary);
        Assert.Contains("PrepareScopedQuantityEdits(", ordinary);
        var gate = source.Split("private async Task RunScopedQuantityBatchAsync(", StringSplitOptions.None)[1]
            .Split("private bool _issuedPreparing", StringSplitOptions.None)[0];
        Assert.Contains("ReferenceEquals(ScopedReadCursor, target.ScopedCursor)", gate);
        Assert.Contains("ReferenceEquals(_scopedActFeedCursor, observed)", gate);
        Assert.Contains("ReferenceEquals(ActGrid.ItemsSource, source)", gate);
        Assert.Contains("GridSelectionScope.MatchesRows(ActGrid, selection)", gate);
        var start = gate.IndexOf("_scopedFormulaQuantityPreparation = preparation;", StringComparison.Ordinal);
        var produce = gate.IndexOf("await build(OwnView)", StringComparison.Ordinal);
        var recheck = gate.IndexOf("!OwnView()", produce, StringComparison.Ordinal);
        var release = gate.IndexOf("_scopedFormulaQuantityPreparation = null;", recheck, StringComparison.Ordinal);
        var submit = gate.IndexOf("await BeginScopedActWrite(", release, StringComparison.Ordinal);
        Assert.True(start >= 0 && start < produce && produce < recheck && recheck < release && release < submit);
    }

    [Fact]
    public void MixedClearConfirmsBeforeOneGuardedSnapshotAndBuildsTheSameAtomicGraphOffDispatcher()
    {
        var source = AppResourceSource.ReadSource("ActsEditorView.ScopedWrites.cs");
        var mixed = source.Split("private async Task ClearScopedMixedAsync(", StringSplitOptions.None)[1]
            .Split("private async Task SaveScopedBatchAsync(", StringSplitOptions.None)[0];
        var confirm = mixed.IndexOf("Confirm(\"Удаление строк из КС-2\"", StringComparison.Ordinal);
        var capture = mixed.IndexOf("await SqlActQuantityCommand.CaptureForExtraSheetAsync(", StringComparison.Ordinal);
        var build = mixed.IndexOf("await Task.Run(", StringComparison.Ordinal);
        Assert.True(confirm >= 0 && confirm < capture && capture < build);
        Assert.Contains("PrepareScopedFormulaQuantity(", mixed);
        Assert.DoesNotContain("BeginScopedActWrite(", mixed);
    }

    [Fact]
    public void FullRestUsesSameFrozenBackgroundBatchAndDoesNotWriteDuringConfirmation()
    {
        var source = AppResourceSource.ReadSource("ActsEditorView.ScopedWrites.cs");
        var rest = source.Split("private async Task FillScopedAllRestAsync()")[1].Split("private void ResetScopedActHistory()")[0];
        var confirm = rest.IndexOf("if(!Confirm(", StringComparison.Ordinal);
        var owner = rest.IndexOf("CaptureScopedReadTarget()", StringComparison.Ordinal);
        var batch = rest.IndexOf("await RunScopedQuantityBatchAsync(", StringComparison.Ordinal);
        var freeze = rest.IndexOf("CaptureFormulaPreparationInput(graph)", StringComparison.Ordinal);
        var worker = rest.IndexOf("await Task.Run(", StringComparison.Ordinal);
        var prepare = rest.IndexOf("CreateFullRestOwnedSchema32(", StringComparison.Ordinal);
        Assert.True(confirm >= 0 && confirm < owner && owner < batch && batch < freeze && freeze < worker && worker < prepare);
        Assert.DoesNotContain("BeginScopedActWrite(", rest);
    }

    [Fact]
    public void BatchPaintUsesTheSinglePreparedIntentAndExistingTokenWithoutMutatingConfirmedTotals()
    {
        var source = AppResourceSource.ReadSource("ActsEditorView.ScopedWrites.cs");
        var entry = source.Split("private Task BeginScopedActWrite(")[1].Split("private void AttachScopedWriteCloseGuards(")[0];
        Assert.Contains("GridViewportOffsets.RealizedRows(ActGrid)", entry);
        Assert.Contains("PreparedQuantityText(command,inputs.Quantities[row.PositionId].Rows[0].Target,row.Now)", entry);
        Assert.Contains("ShowScopedQuantityInputAsync(p.Row,p.Value,completion)", entry);
        Assert.Contains("SqlWriteReceipt.FindTarget(command.Intent,SqlActChargeCommand.Target(basis))", entry);
        Assert.DoesNotContain("TotalValue.Text", entry);
        Assert.DoesNotContain("row.Now=", entry);
        Assert.Equal(1, entry.Split("RunScopedActWriteAsync(").Length - 1);
    }
}
