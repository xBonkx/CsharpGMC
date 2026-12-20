namespace GmcSmeta.Core.Tests;

public sealed class ScopedKsQuantityBackgroundSourceTests
{
    [Fact]
    public void FormulaInputPreparesFrozenModelOffDispatcherBeforeSameOwnerEntersFifo()
    {
        var source = AppResourceSource.ReadSource("ActsEditorView.ScopedWrites.cs");
        Assert.Contains("ScopedWriteCompletion=CommitScopedFormulaQuantityAsync", source);
        Assert.Contains("_scopedInputs?.HasStoredFormula==true", source);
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
        Assert.Contains("ScopedCommandReady => _scopedFormulaQuantityPreparation is null", source);
        Assert.Equal(2, workspace.Split("_scopedExtraQuantityPreparing || _scopedFormulaQuantityPreparation is not null",
            StringSplitOptions.None).Length - 1);
    }
}
