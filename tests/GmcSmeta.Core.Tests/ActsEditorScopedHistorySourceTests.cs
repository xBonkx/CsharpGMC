namespace GmcSmeta.Core.Tests;

public sealed class ActsEditorScopedHistorySourceTests
{
    [Fact]
    public void ChargeNoOpAndRejectedInputRestoreTheSameTextAsSnapshot()
    {
        var scoped = ReadSource();
        var gate = scoped[scoped.IndexOf("private bool ScopedChargeHasPendingInput()", StringComparison.Ordinal)..
            scoped.IndexOf("private void CommitScopedQuantity(", StringComparison.Ordinal)];
        Assert.Contains("return box.Text!=FormatChargeInput(old);", gate);
        Assert.Contains("box.Text=FormatChargeInput(old); return;", gate);
        Assert.Contains("box.Text=FormatChargeInput(ChargeValue(_details,kind));", gate);
        Assert.Contains("ShowActRecoveryText(ChargeLabel(kind)+\": \"+raw", gate);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/ActsEditorView.xaml.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        var editor = File.ReadAllText(Path.Combine(root!.FullName, relative));
        foreach (var (box, field) in new[] { ("TrInput", "Transport"), ("SmrInput", "Smr"), ("PnrInput", "Pnr") })
            Assert.Contains($"{box}.Text = FormatChargeInput(current.{field});", editor);
        Assert.Contains("if (ScopedChargeHasPendingInput()) return;", editor);
    }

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

    [Fact]
    public void FailedConfirmedQuantityReadbackStillProvesTheOwnStepOnRefreshAndPoll()
    {
        var writes = ReadSource();
        var loader = ReadSource("Loading");
        var feed = ReadSource("ScopedFeed");
        var save = writes[writes.IndexOf("var confirmed=confirmedReceipt is null", StringComparison.Ordinal)..];
        Assert.Contains("_scopedHistoryReadback=confirmed;", save[..save.IndexOf("await ReloadAsync", StringComparison.Ordinal)]);
        Assert.Contains("historyAdded && pending.OrdinaryHistoryReadback", save);
        // Reconciliation can finish after ShowActUnavailable has cleared the displayed sheet.
        var capture = writes[writes.IndexOf("var pending=new ScopedPending(", StringComparison.Ordinal)..];
        Assert.Contains("_ownedLinkedAct is null && _sheet is { Form:\"\""+" }", capture[..capture.IndexOf("_scopedPending=pending;", StringComparison.Ordinal)]);
        Assert.DoesNotContain("_sheet is", save[..save.IndexOf("await ReloadAsync", StringComparison.Ordinal)]);
        Assert.Contains("_scopedHistoryReadback is null &&", writes);
        Assert.Contains("own.Pending.ActId==requested", writes);
        Assert.Contains("var historyReadback = ScopedHistoryReadbackFor(requested);", loader);
        Assert.Contains("confirmedReadback:confirmedReadback ?? historyReadback", loader);
        Assert.Contains("var historyReadback = ScopedHistoryReadbackFor(id);", feed);
        Assert.Contains("historyReadback is null && !_loadFailed", feed);
        Assert.Contains("confirmedReadback: historyReadback", feed);
        Assert.Contains("ReferenceEquals(historyReadback, ScopedHistoryReadbackFor(id))", feed);
        var settled = loader.IndexOf("if (historyReadback is not null && ReferenceEquals(_scopedHistoryReadback, historyReadback))", StringComparison.Ordinal);
        Assert.True(settled > loader.IndexOf("publishedTargetsMatch = loaded.ConfirmedTargetsMatch;", StringComparison.Ordinal));
        var apply = loader[loader.IndexOf("if((confirmedReadback ?? historyReadback)", StringComparison.Ordinal)..settled];
        Assert.Contains("loaded.ConfirmedTargetsMatch!=true", apply);
        Assert.Contains("_scopedUndo.Clear(); _scopedRedo.Clear();", apply[..apply.IndexOf("ApplyScopedInputAccess();", StringComparison.Ordinal)]);
        Assert.DoesNotContain("EnqueueScoped", loader + feed);
    }

    private static string ReadSource(string part = "ScopedWrites")
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var relative = $"src/GmcSmeta.App/ActsEditorView.{part}.cs";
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
