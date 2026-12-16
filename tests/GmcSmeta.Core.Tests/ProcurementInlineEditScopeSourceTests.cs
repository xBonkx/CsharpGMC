namespace GmcSmeta.Core.Tests;

public sealed class ProcurementInlineEditScopeSourceTests
{
    private static string Source()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ProcurementPane.xaml.cs"));
    }

    [Fact]
    public void InlineEditMustRetainExactOriginalRowColumnAndRevision()
    {
        var source = Source();
        Assert.Contains("new BuyEditSnapshot(row, e.Column, field, _revision", source);
        Assert.Contains("!ReferenceEquals(original.Row, row) || !ReferenceEquals(original.Column, e.Column)", source);
        Assert.Contains("original.Revision != _revision", source);
        Assert.Contains("original.Attachment != _attachmentGeneration || original.Generation != _reloadGeneration", source);
        Assert.Contains("_buyEditSnapshot is not { } original", source);
    }

    [Fact]
    public void DeferredEditorCannotCommitAfterTargetChanges()
    {
        var source = Source();
        var start = source.IndexOf("private void BuyGrid_CellEditEnding", StringComparison.Ordinal);
        Assert.True(start >= 0);
        Assert.Contains("TryEnqueueBuyCell(row, change)", source);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.CellQueue.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var queue = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ProcurementPane.CellQueue.cs"));
        Assert.Contains("session.Attachment == _attachmentGeneration", queue);
        Assert.Contains("session.Generation == _reloadGeneration", queue);
        Assert.Contains("session.Edits[session.Processed]", queue);
        Assert.Contains("session.WriteRevision = saved.Revision;", queue);
        Assert.Contains("await RefreshCommittedBuyRowsAsync(ids, session.WriteRevision, forceFull: true)", queue);
        Assert.Contains("ShowBuyQueueRecovery(session, failure, unknown)", queue);
        Assert.DoesNotContain("\n            IsEnabled = false;", queue);
        Assert.Contains("await TryPatchCommittedBuyRowsAsync(ids, checkpointRevision, PermitPublication,", queue);
        Assert.Contains("session.WriteBaseline = saved.CellBaseline;", queue);
        Assert.Contains("session.CommittedBaseline = saved.CommittedDocumentBaseline;", queue);
        Assert.Contains("BuyBaselineAt(_revision)", queue);
        Assert.Contains("edit.Change, revision, baseline", queue);
        Assert.Contains("session.Processed == checkpoint && session.Edits.Count == checkpoint", queue);
        Assert.Contains("if (!CheckpointCurrent())", queue);
        Assert.Contains("if (published) break;", queue);
        Assert.Contains("session.IsolatedFailure is not null", queue);
        Assert.Contains("CellWriteBaseline.SupportsProcurementInline(edit.Change.Field)", queue);
        Assert.Contains("session.Rejected.Add(session.Processed++, error);", queue);
        Assert.Contains("session.ConflictedRows.Contains(edit.Change.PositionId)", queue);
        Assert.Contains("if (!session.ForceFullReadback)", queue);
        Assert.Contains("session.ForceFullReadback |= saved.MergedConcurrentChanges;", queue);
        Assert.Contains("undo.RecordChange(_contractId, before, after);", queue);
        Assert.Contains("ContractSqlWriteLock.For(_connectionString, _contractId)", queue);
        Assert.Contains("session.Rejected.ContainsKey(x.index)", queue);
        var incremental = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ProcurementPane.Incremental.cs"));
        var gate = incremental.IndexOf("if (permitPublication is not null && !permitPublication()) return false;", StringComparison.Ordinal);
        var replace = incremental.IndexOf("foreach (var (i, row) in replacements) _allRows[i] = row;", gate, StringComparison.Ordinal);
        Assert.True(gate >= 0 && replace > gate);
        Assert.Contains("if (!forceFull && await TryPatchCommittedBuyRowsAsync", incremental);
        Assert.Contains("_buyWriteBaseline = committedBaseline?.ContractId == _contractId", incremental);
    }

    [Fact]
    public void OwnedInlineUsesDisplayedInputAndNativeOriginalBeforeLegacyComparison()
    {
        var source = Source();
        Assert.Contains("scopedOriginal is null ? original.Trim() : original", source);
        Assert.Contains("\"cost_price\" => row.CostPrice", source);
        Assert.Contains("\"due_date\" => row.DueDate", source);
        Assert.Contains("TextBox box => box.Text,", source);
        var start = source.IndexOf("private void BuyGrid_CellEditEnding", StringComparison.Ordinal);
        var scoped = source.IndexOf("if (_scopedBuyNonce is not null)", start, StringComparison.Ordinal);
        var legacy = source.IndexOf("var unchanged = field switch", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && scoped > start && legacy > scoped);
        var owned = source[scoped..legacy];
        Assert.Contains("!ReferenceEquals(exact, current)", owned);
        Assert.Contains("HasChangedScreenInput(exact.Field, exact.Value,", owned);
        Assert.Contains("original.Text, rawInput, _snapshotDay", owned);
        Assert.Contains("original.Text.ReplaceLineEndings", owned);
        Assert.Contains("TrySubmitScopedBuyCell(exact, rawInput)", owned);
        Assert.DoesNotContain("original.Cost", owned);
        Assert.DoesNotContain("TryEnqueueBuyCell", owned);
    }

    [Fact]
    public void AutomaticStageChangeUsesOriginalStageNotMutableBinding()
    {
        Assert.Contains("cost, due, original.Stage", Source());
    }

    [Fact]
    public void IndependentInlineInputUsesExactWitnessAfterFirstReconciliation()
    {
        var grid = Source();
        Assert.Contains("allowDeferredInline: true", grid);
        Assert.Contains("TryDeferScopedBuyInline(exact, rawInput", grid);
        Assert.Contains("WakeScopedBuyAfterEditor()", grid);
        var scoped = ScopedCells();
        Assert.Contains("pending.Command.Adapter is SqlProcurementFieldCommand scalar", scoped);
        Assert.Contains("positionId != scalar.PositionIds.Single()", scoped);
        Assert.Contains("pending.Result is not null", scoped);
        Assert.Contains("if (_pendingScopedBuy is not null) return;", scoped);
        Assert.Contains("deferred.Original.SameEvidence(current)", scoped);
        Assert.Contains("deferred.PredecessorVerified && deferred.Attachment == _attachmentGeneration", scoped);
        Assert.Contains("SubmitScopedBuyPrepared(deferred.Command, basis", scoped);
        Assert.Contains("prepared.DomainScope.ConflictsWith(predecessor.DomainScope)", scoped);
        Assert.Contains("QueueScopedBuyRecovery", scoped);
        Assert.Contains("deferred.Input", scoped);
    }


    [Fact]
    public void OpenInlineEditorCanExitAfterUnknownOrRejectedPredecessorWithoutSendingSql()
    {
        var scoped = ScopedCells();
        var capture = scoped.IndexOf("private bool CanCaptureDeferredScopedBuyInline", StringComparison.Ordinal);
        var original = scoped.IndexOf("private bool TryGetScopedBuyOriginal", capture, StringComparison.Ordinal);
        Assert.True(original > capture);
        Assert.Contains("ReferenceEquals(_scopedBuyInlineEditorAfter, pending.Command)", scoped[capture..original]);
        Assert.DoesNotContain("pending.Result is not null", scoped[capture..original]);

        var defer = scoped.IndexOf("private bool TryDeferScopedBuyInline", StringComparison.Ordinal);
        var prepare = scoped.IndexOf("private bool TryPrepareScopedBuyCell", defer, StringComparison.Ordinal);
        Assert.True(prepare > defer);
        var segment = scoped[defer..prepare];
        Assert.Contains("ReferenceEquals(predecessor, _scopedBuyInlineEditorAfter)", segment);
        Assert.Contains("if (_pendingScopedBuy is not null)", segment);
        Assert.Contains("RecoverUnsentScopedBuyInline(original, input", segment);
        Assert.DoesNotContain("SubmitScopedBuy", segment);
        Assert.Contains("CanOpenDeferredScopedBuyInline => _awaitingScopedBuyInlineAck", scoped);
        Assert.Contains("GridEditInteraction.FinishIdleRowEdit(BuyGrid)", scoped);
    }

    private static string ScopedCells()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.ScopedCells.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ProcurementPane.ScopedCells.cs"));
    }
}
