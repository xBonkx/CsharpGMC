namespace GmcSmeta.Core.Tests;

public sealed class ActsEditorScopedHistorySourceTests
{
    [Fact]
    public void ActLoadRechecksOwnerAfterSynchronousBindingBeforePublishingCursor()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/ActsEditorView.Loading.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        const string check = "if (!LoadOwnerCurrent()) return null;";
        var bind = source.IndexOf("ApplyActSnapshot(loaded, LoadOwnerCurrent);", StringComparison.Ordinal);
        var publish = source.IndexOf("ScopedReadCursor = loaded.ScopedCursor;", bind, StringComparison.Ordinal);
        var access = source.IndexOf("ApplyScopedInputAccess();", publish, StringComparison.Ordinal);
        var remember = source.IndexOf("RememberReadContext(loaded);", access, StringComparison.Ordinal);
        Assert.Contains("if (!LoadOwnerCurrent() || !applied) return null;", source[bind..publish]);
        Assert.Contains(check, source[access..remember]);
    }

    [Theory]
    [InlineData(true, "ScopedPendingOwnerCurrent(pending)")]
    [InlineData(true, "ScopedHistorySourceCurrent(pending.Direction,pending.HistorySource)")]
    [InlineData(true, "_scopedHistoryActId==pending.ActId")]
    [InlineData(true, "ReferenceEquals(ScopedReadCursor,pending.Cursor)")]
    [InlineData(true, "observed.IsCompletedContinuationOf(pending.Cursor)")]
    [InlineData(true, "ReferenceEquals(previousHistory,_scopedHistoryCursor)")]
    [InlineData(true, "pending.Cursor.IsCompletedContinuationOf(previousHistory)")]
    [InlineData(false, "pending.Direction!=0")]
    [InlineData(false, "!unknown && !receipt.Saved")]
    [InlineData(false, "unknown=receipt.RequiresScopedReconciliation(_scopedSession,pending.Command.Intent)")]
    [InlineData(false, "SqlWriteExecutionState.Rejected")]
    [InlineData(false, "Conflict:not null")]
    public void OnlyExactDirectConflictRetiresTheCurrentInverseChain(bool publication, string gate)
    {
        var source = ReadSource();
        var confirmation = source.IndexOf("directInverseConflict=pending.Direction", StringComparison.Ordinal);
        var journal = source.IndexOf("if(reconcileOnly || unknown)", StringComparison.Ordinal);
        var pendingGate = source.IndexOf("if(!ReferenceEquals(_scopedPending,pending)) return;", journal, StringComparison.Ordinal);
        var retirement = source.IndexOf("if(directInverseConflict", pendingGate, StringComparison.Ordinal);
        Assert.True(confirmation >= 0 && confirmation < journal && journal < pendingGate && pendingGate < retirement);
        var clearing = source.IndexOf("_scopedUndo.Clear(); _scopedRedo.Clear();", retirement, StringComparison.Ordinal);
        Assert.True(clearing > retirement);
        Assert.Contains(gate, publication ? source[retirement..clearing] : source[source.LastIndexOf("var receipt=await completion!;", confirmation, StringComparison.Ordinal)..journal]);
        Assert.True(source.LastIndexOf("if(!unknown)", retirement, StringComparison.Ordinal) > pendingGate);
    }

    [Fact]
    public void HeldHistoryShortcutIsConsumedBeforeDispatchWithoutStealingTextUndo()
    {
        var source = ReadSource();
        var start = source.IndexOf("private void ScopedActHistoryKeyDown(", StringComparison.Ordinal);
        var end = source.IndexOf("internal Task ApplyScopedHistoryAsync(", start, StringComparison.Ordinal);
        var handler = source[start..end];
        var text = handler.IndexOf("e.OriginalSource is TextBox) return;", StringComparison.Ordinal);
        var consume = handler.IndexOf("e.Handled=true;", StringComparison.Ordinal);
        var repeat = handler.IndexOf("if(e.IsRepeat) return;", StringComparison.Ordinal);
        var submit = handler.IndexOf("ApplyScopedHistoryAsync(e.Key==Key.Y)", StringComparison.Ordinal);
        Assert.True(text >= 0 && text < consume && consume < repeat && repeat < submit);
    }

    private static string ReadSource()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/ActsEditorView.ScopedWrites.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relative));
    }

    [Fact]
    public void ConfirmedNoOpNeverBecomesAnUndoStepThatRedoCouldReplay()
    {
        var source = ReadSource();

        ConfirmedHistoryChecksOriginalOwner(source);

        // The ordinary award of history eligibility must use the receipt's own
        // before/after evidence: a confirmed no-op (all targets equal) is not a
        // new step and must not repopulate the opposite stack.
        var applied = source.IndexOf("applied=true;", StringComparison.Ordinal);
        var ordinary = source.IndexOf("else if(pending.Direction!=0 || result.Receipt!.Changes.Any(change=>!change.Before.Equals(change.After)))",
            applied, StringComparison.Ordinal);
        Assert.True(applied >= 0 && ordinary > applied);
        var block = source[ordinary..];
        var noOpGate = block.IndexOf("if(!result.Receipt!.Changes.Any(change=>!change.Before.Equals(change.After)) ||",
            StringComparison.Ordinal);
        var clearBoth = block.IndexOf("_scopedUndo.Clear(); _scopedRedo.Clear();", StringComparison.Ordinal);
        Assert.True(noOpGate >= 0 && clearBoth > noOpGate);
        // Directional stacks are only touched after the no-op/source-stack gate.
        var pop = block.IndexOf("if(pending.Direction<0) _scopedUndo.RemoveAt(_scopedUndo.Count-1);",
            StringComparison.Ordinal);
        Assert.True(pop > clearBoth);
        Assert.Contains("// A confirmed no-op inverse or a lost source stack cannot become a new history step.", block);
        // Neither reason clears history silently: a lost stack is reported as
        // unusable history instead of letting redo resurrect the removed step.
        var unavailable = block.IndexOf("historyUnavailable=true;", clearBoth, StringComparison.Ordinal);
        Assert.True(unavailable > clearBoth && unavailable < pop);
    }

    private static void ConfirmedHistoryChecksOriginalOwner(string source)
    {
        var core = source[source.IndexOf("private async Task RunScopedActWriteCoreAsync(", StringComparison.Ordinal)..];
        var reconcile = core.IndexOf("result=await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32", StringComparison.Ordinal);
        var pendingGate = core.IndexOf("if(!ReferenceEquals(_scopedPending,pending)) return;", reconcile, StringComparison.Ordinal);
        var retire = core.IndexOf("_scopedPending=null;", reconcile, StringComparison.Ordinal);
        var ownerGate = core.IndexOf("if(!ScopedPendingDocumentCurrent(pending)) return;", retire, StringComparison.Ordinal);
        var firstHistoryMutation = core.IndexOf("_scopedUndo.Clear(); _scopedRedo.Clear();", retire, StringComparison.Ordinal);
        Assert.True(pendingGate > reconcile && retire > pendingGate);
        Assert.True(ownerGate > retire && ownerGate < firstHistoryMutation);
    }
}
