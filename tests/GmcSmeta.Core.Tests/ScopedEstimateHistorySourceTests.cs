namespace GmcSmeta.Core.Tests;

public sealed class ScopedEstimateHistorySourceTests
{
    [Fact]
    public void FinancialRecoveryChecksVisitAndDetachBeforeHistoryOrPendingRelease()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/EstimateView.ScopedDiscount.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative))
            .ReplaceLineEndings("\n");
        var start = source.IndexOf("private async Task<bool> ReconcileScopedFinancialAsync(string nonce, long visit)", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("private void ResetScopedQueue()", start, StringComparison.Ordinal);
        var route = source[start..end];
        var awaitReconcile = route.IndexOf("ReconcileOwnedSchema32(connectionString, nonce, pending.Command)", StringComparison.Ordinal);
        var owner = route.IndexOf("if (_detached || visit != _scopedEstimateVisit || !ReferenceEquals(_scopedUnresolved,pending)", StringComparison.Ordinal);
        var history = route.IndexOf("RecordScopedFinancialHistory(pending.Command, result", StringComparison.Ordinal);
        var release = route.IndexOf("_scopedUnresolved = null;", StringComparison.Ordinal);
        Assert.True(awaitReconcile >= 0 && owner > awaitReconcile && history > owner && release > history);
        Assert.Contains("!ReferenceEquals(cursor,_scopedCursor)",route[owner..history]);
        Assert.Contains("ScopedQueueIntentCurrent(pending.Command,connectionString,nonce,cursor.ProtocolEpoch)",route[owner..history]);
        var reload = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.xaml.cs"));
        Assert.Contains("await ReconcileScopedFinancialAsync(scopedNonce, visit)", reload);
    }

    [Fact]
    public void UnknownReceiptRevokesCalculatedPaintBeforeJournalAndNeverReplaysTheCommand()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        const string relative="src/GmcSmeta.App/EstimateView.ScopedCells.cs";
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative)))root=root.Parent;
        var cells=File.ReadAllText(Path.Combine(root!.FullName,relative));
        var begin=cells.IndexOf("private async Task CollectScopedCellReceiptsAsync",StringComparison.Ordinal);
        var end=cells.IndexOf("private bool ScopedEstimateEditorReadbackPending",begin,StringComparison.Ordinal);
        var fifo=cells[begin..end];
        var uncertain=fifo.IndexOf("NotifyPendingCellOutcome(item.PricePreview,PendingCellOutcome.Uncertain)",StringComparison.Ordinal);
        var invalidate=fifo.IndexOf("InvalidateScopedBurstMoney(burst)",uncertain,StringComparison.Ordinal);
        var journal=fifo.IndexOf("SqlWriteExecutor.ReconcileOwnedSchema32(",StringComparison.Ordinal);
        var history=fifo.IndexOf("RecordScopedFinancialHistory(item.Command, confirmed",StringComparison.Ordinal);
        Assert.True(uncertain>=0 && invalidate>uncertain && journal>invalidate && history>journal);
        Assert.Contains("if(!uncertainPaint || outcome==PendingCellOutcome.Rejected)",fifo[history..]);
        Assert.DoesNotContain("queue.EnqueueScoped",fifo);
        var recovery=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","EstimateView.ScopedDiscount.cs"));
        var dispatch=recovery[recovery.IndexOf("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync",StringComparison.Ordinal)..
            recovery.IndexOf("private bool VerifyScopedFinancialReadback",StringComparison.Ordinal)];
        Assert.True(dispatch.IndexOf("awaitingReconciliation?.Invoke()",StringComparison.Ordinal)<dispatch.IndexOf("SqlWriteExecutor.ReconcileOwnedSchema32",StringComparison.Ordinal));
        Assert.Contains("if(!uncertainPaint || !unknown && confirmed is null)",recovery);
    }

    [Fact]
    public void DirectNumericInverseRechecksTheClickedHistoryStepBeforeFifoReservation()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/EstimateView.ScopedDiscount.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var entry = source.IndexOf("private async Task ScopedUndoRedoAsync", StringComparison.Ordinal);
        var end = source.IndexOf("static SqlWritePreparedCommand PrepareInverse", entry, StringComparison.Ordinal);
        var route = source[entry..end];
        Assert.Contains("SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice", route);
        Assert.Contains("!historyNumber.PositionIds.Skip(1).Any()", route);
        Assert.Contains("_estimate is { Locked: false } && !_inlineStagesOn &&", route);
        Assert.Contains("historyNumber.Field == SqlPositionNumericField.PurchasePrice && historyNumber.ComponentPositionIds.Length == 1", route);
        Assert.Contains("previous.Command.Intent.AtomicGroupId is null", route);
        Assert.Contains("!_inlineStagesOn && stageVisit == _inlineStagesVersion", route);
        Assert.Contains("ReferenceEquals(steps[^1].Command, previous.Command)", route);
        Assert.Contains("ReferenceEquals(steps[^1].Result, previous.Result)", route);
        Assert.Contains("visit == _scopedEstimateVisit", route);
        Assert.Contains("ReferenceEquals(snapshot, _estimate)", route);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)", route);
        Assert.Contains("ownerBeforeAdmission: numericOwner", route);
        var dispatch = source.IndexOf("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync", end, StringComparison.Ordinal);
        var check = source.IndexOf("ownerBeforeAdmission?.Invoke()", dispatch, StringComparison.Ordinal);
        var reserve = source.IndexOf("_scopedOrder.Reserve()", dispatch, StringComparison.Ordinal);
        Assert.True(check > dispatch && reserve > check);
    }

    [Fact]
    public void OrdinaryNameAndUnitInverseRechecksTheConfirmedStepAndDisplayedOwnerBeforeFifo()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/EstimateView.ScopedDiscount.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var entry = source.IndexOf("private async Task ScopedUndoRedoAsync", StringComparison.Ordinal);
        var end = source.IndexOf("static SqlWritePreparedCommand PrepareInverse", entry, StringComparison.Ordinal);
        var route = source[entry..end];
        var textTarget = route.IndexOf("Func<bool>? identityOwner = null;", StringComparison.Ordinal);
        var guard = route.IndexOf("identityOwner = () =>", StringComparison.Ordinal);
        var inverse = route.IndexOf("SqlEstimateIdentityCommand identity => PrepareInverse(identity.CreateInverse", StringComparison.Ordinal);
        var handoff = route.IndexOf("ownerBeforeAdmission: numericOwner ?? identityOwner", StringComparison.Ordinal);
        Assert.True(textTarget >= 0 && textTarget < guard && guard < inverse && inverse < handoff);
        Assert.Contains("previous.Command.Adapter is SqlEstimateIdentityCommand", route[textTarget..guard]);
        Assert.Contains("previous.Command.Intent.AtomicGroupId is null", route[textTarget..guard]);
        Assert.Contains("Field: \"name\" or \"unit\"", route[textTarget..guard]);
        Assert.Contains("ReferenceEquals(steps[^1].Command, previous.Command)", route[guard..inverse]);
        Assert.Contains("ReferenceEquals(steps[^1].Result, previous.Result)", route[guard..inverse]);
        Assert.Contains("visit == _scopedEstimateVisit", route[guard..inverse]);
        Assert.Contains("stageVisit == _inlineStagesVersion", route[guard..inverse]);
        Assert.Contains("ReferenceEquals(textCells, _scopedCells)", route[guard..inverse]);
        Assert.Contains("textCells?.AdditionalText.ContainsKey((textHistoryTarget.Id, textHistoryTarget.Field)) == true", route[guard..inverse]);
        Assert.Contains("ScopedIdentityHandoffReady()", route[guard..inverse]);
    }

    [Fact]
    public void DelayedInverseKeepsOriginalStackOwnerAndCannotConsumeAReplacement()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedDiscount.cs"));

        Assert.Contains("new(prepared, recovery, historyDirection, HistorySource: historySource)", source);
        Assert.Contains("RecordScopedFinancialHistory(pending.Command, result, pending.Direction, pending.StageBurst, pending.CellBurst,", source);
        Assert.Contains("historySource: pending.HistorySource", source);
        Assert.Contains("RecordScopedFinancialHistory(prepared, confirmed, historyDirection, historySource: historySource, totalsInput: totalsInput,recovered:uncertainPaint)", source);
        var readback = source.IndexOf("_scopedConfirmedReadback = (prepared, receipt, historyOwnerCurrent,", StringComparison.Ordinal);
        var owner = source.IndexOf("source.Count != 0 && ReferenceEquals(source[^1].Command, historySource)", StringComparison.Ordinal);
        var guard = source.IndexOf("if (!historyOwnerCurrent) return;", StringComparison.Ordinal);
        var barrier = source.IndexOf("if (!(prepared.Adapter is", readback, StringComparison.Ordinal);
        Assert.Contains("if (direction < 0 && prepared.Adapter is SqlStageRestoreCommand { IsOwnEmptyRestUndo: true })", source[guard..barrier]);
        Assert.Contains("source.RemoveAt(source.Count - 1);", source[guard..barrier]);
        Assert.Contains("_scopedRedo.Clear();", source[guard..barrier]);
        var pop = source.IndexOf("source.RemoveAt(source.Count - 1)", barrier, StringComparison.Ordinal);
        Assert.True(owner >= 0 && readback > owner && guard > readback && barrier > guard && pop > barrier);
        Assert.Contains("return;", source[guard..barrier]);
        // The early history clear is only for a permanent section deletion.
        Assert.Contains("if(prepared.Adapter is SqlEstimateIdentityCommand { IsPermanentSectionDelete:true })", source[guard..barrier]);
    }

    [Fact]
    public void ToolbarAndShortcutsRequireOwnCurrentEpochAndRespectSignedNumericPolicy()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");

        var history = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedDiscount.cs"));
        var start = history.IndexOf("private bool ScopedHistoryReady(bool undo, bool areaMenuNavigation = false)", StringComparison.Ordinal);
        var end = history.IndexOf("private async Task ScopedUndoRedoAsync(bool undo)", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var guard = history[start..end];
        Assert.Contains("estimate.Locked &&", guard);
        Assert.Contains("SqlPositionNumericPolicy.RequiresUnsigned(number.Field)", guard);
        Assert.Contains("SqlSchema32NoteCommand => steps[^1].Command.Intent.Changes.Any", guard);
        Assert.Contains("change.Target.Entity != SqlWriteEntity.Position", guard);
        Assert.Contains("change.Target.Field is not (\"cost_note\" or \"cost_color\")", guard);
        Assert.Contains("SqlTotalsArticleCommand =>", guard);
        Assert.Contains("SqlTotalsArticlePolicy.IsClient(article)", guard);
        Assert.Contains("!ScopedEstimateReady(estimate)", guard);
        Assert.Contains("_scopedCursor is not { IsPartial: false } cursor", guard);
        Assert.Contains("_scopedFeedCursor?.IsCompletedContinuationOf(cursor) != true", guard);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession, source, steps[^1].Result)", guard);
        Assert.Contains("var steps = undo ? _scopedUndo : _scopedRedo;", guard);
        Assert.Contains("steps.Count == 0", guard);
        Assert.Contains("var adapter = steps[^1].Command.Adapter;", guard);
        Assert.Contains("IsScopedStageCommand(adapter)", guard);
        Assert.Contains("!CanTransferDocument || _inlineStageCommandBusy || _stageEditSession is not null", guard);
        Assert.Contains("_scopedFeedKinds?.Contains(adapter.Kind) != true", guard);
        var stages = File.ReadAllText(Path.Combine(app, "EstimateView.InlineStages.cs"));
        Assert.Contains("_inlineStagesLoading = true;", stages);
        Assert.Contains("if (_scopedReadNonce is not null) UpdateUndoButtons();", stages);
        var stageHistory = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedStages.cs"));
        Assert.Contains("allocation.CreateInverse(_scopedSession, result, Guid.NewGuid())", stageHistory);
        Assert.Contains("money.CreateInverse(_scopedSession, result, Guid.NewGuid())", stageHistory);
        foreach (var (adapterType, local) in new[] { ("SqlStageRenameCommand", "stageName"),
            ("SqlStageAllocationCommand", "allocation"), ("SqlStageTargetCommand", "money") })
        {
            Assert.Contains(adapterType + " " + local + " => PrepareInverse(" + local +
                ".CreateInverse(_scopedSession, previous.Result, operation))", history[end..]);
        }
        Assert.Contains("steps[^1].Command.Intent", guard);
        Assert.Contains("source.ClientSessionId == _scopedSession && source.ProtocolEpoch == cursor.ProtocolEpoch", guard);
        Assert.Contains("if (!ScopedHistoryReady(undo)) return;", history[end..]);
        var editor = history.IndexOf("HasActiveEstimateEdit() || HasNestedCacheActivity", end, StringComparison.Ordinal);
        var sourceStep = history.IndexOf("var previous = (undo ? _scopedUndo : _scopedRedo)[^1];", end, StringComparison.Ordinal);
        var dispatch = history.IndexOf("await SubmitScopedEstimateAsync(prepared", end, StringComparison.Ordinal);
        Assert.True(editor > end && sourceStep > editor && dispatch > sourceStep);

        var recordStart = history.IndexOf("private void RecordScopedFinancialHistory", StringComparison.Ordinal);
        var recordEnd = history.IndexOf("private bool IsScopedHistoryNeutral", recordStart, StringComparison.Ordinal);
        Assert.True(recordStart > end && recordEnd > recordStart);
        var record = history[recordStart..recordEnd];
        var confirmed = record.IndexOf("SqlWriteReceipt.RequireConfirmed(", StringComparison.Ordinal);
        var neutral = record.IndexOf("IsScopedHistoryNeutral(prepared.Adapter)", StringComparison.Ordinal);
        var inverse = record.IndexOf("CanReverseScopedConditionalHistory(prepared, confirmed)", StringComparison.Ordinal);
        Assert.True(inverse > neutral);
        var barrier = record.IndexOf("ClearScopedEstimateHistory();", inverse, StringComparison.Ordinal);
        var direction = record.IndexOf("if (direction != 0)", StringComparison.Ordinal);
        Assert.True(confirmed >= 0 && neutral > confirmed && inverse > neutral && barrier > inverse && direction > barrier);
        Assert.Contains("!((prepared.Adapter as SqlPurchasePriceKeyCommand)?.PreparedBulkChanged ?? receipt.Changes.Any(c => !c.Before.Equals(c.After)))", record);
        Assert.Contains("source.Count != 0 && ReferenceEquals(source[^1].Command, historySource)", record);
        Assert.Contains("return;", record[barrier..direction]);
        var conditionalSource=File.ReadAllText(Path.Combine(app, "EstimateView.ScopedStages.cs"));
        var conditional=conditionalSource[conditionalSource.IndexOf("private bool CanReverseScopedConditionalHistory", StringComparison.Ordinal)..
            conditionalSource.IndexOf("private async Task UndoOwnEmptyRestAsync", StringComparison.Ordinal)];
        Assert.Contains("allocation.CreateInverse(_scopedSession, result, Guid.NewGuid())",conditional);
        Assert.Contains("money.CreateInverse(_scopedSession, result, Guid.NewGuid())",conditional);
        Assert.Contains("SqlStageDeleteCommand { IsEmptyRest: true }",conditional);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession, prepared.Intent, result)",conditional);
        Assert.Contains("rates.CreateInverse(Guid.NewGuid(), _scopedSession, result)",conditional);
        Assert.Contains("else return false;",conditional);
        Assert.Contains("catch (InvalidOperationException) { return false; }",conditional);
        Assert.Contains("catch (ArgumentException) { return false; }",conditional);
        Assert.Contains("catch (OverflowException) { return false; }",conditional);
        var readback = history[history.IndexOf("private bool VerifyScopedFinancialReadback", StringComparison.Ordinal)..];
        Assert.Contains("clearHistory: !IsScopedHistoryNeutral(pending.Command.Adapter) &&", readback);
        Assert.Contains("pending.HistoryOwnerCurrent || !scopedContinuation ||", readback);
        Assert.Contains("loaded.ScopedCursor?.ProtocolEpoch != pending.Command.Intent.ProtocolEpoch", readback);
        Assert.Contains("if (clearHistory) ClearScopedEstimateHistory();", readback);
        Assert.Contains("_serverConflict = true;", readback);
        Assert.Contains("UpdateUndoButtons();", readback);

        var ui = File.ReadAllText(Path.Combine(app, "EstimateView.Undo.cs"));
        Assert.Contains("UndoButton.IsEnabled = ScopedHistoryReady(true);", ui);
        Assert.Contains("RedoButton.IsEnabled = ScopedHistoryReady(false);", ui);
        Assert.Contains("await ScopedUndoRedoAsync(undo);", ui);
    }
}
