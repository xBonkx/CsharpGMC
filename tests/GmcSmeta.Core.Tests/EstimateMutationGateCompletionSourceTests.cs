namespace GmcSmeta.Core.Tests;

public sealed class EstimateMutationGateCompletionSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    private static void AssertOrdered(string source, params string[] fragments)
    {
        foreach (var fragment in fragments)
        {
            var index = source.IndexOf(fragment, StringComparison.Ordinal);
            Assert.True(index >= 0, $"Expected source fragment in order: {fragment}");
            source = source[(index + fragment.Length)..];
        }
    }

    [Fact]
    public void CrossTabPricesKeepBothReceiptsAndInvalidateHiddenSaleProjectionOnRefusal()
    {
        var cells = Source("EstimateView.ScopedCells.cs");
        AssertOrdered(cells, "var latest = _scopedCellReadbacks.Values.ToArray();",
            "if (latest.Length == burst.Accepted.Count && !burst.Accepted.Any(a=>a.NumericSuccessor is not null))",
            "CurrentAcceptedRootProof(burst,source,confirmed:true) is not null",
            "return new(document,cells,burst.Accepted.Select(item=>(item.Command.Adapter,item.ConfirmedReceipt!)).ToArray());",
            "return new(document, cells, latest);",
            "if (burst.CostTabOwner is not null");
        AssertOrdered(cells, "burst.HasCrossTabSale |= afterMaterialPurchase || handoff is not null || totalsHandoff is not null;",
            "TrackCellMoneyEdit(estimateRow!.Id, field, composedInput ?? input,directEdit,ordinarySale);",
            "else accepted.PricePreview = beginPreview();",
            "private void InvalidateScopedBurstMoney", "(burst.CostTabOwner is null || burst.HasCrossTabSale || burst.FooterMixed is not null)",
            "(_visibleEstimateMode == \"estimate\" || burst.HasCrossTabSale)", "InvalidateCellMoneyPreview();",
            "if (unknown)", "InvalidateScopedBurstMoney(burst);", "await queue.SealScopedAndDrainAsync();",
            "SqlWriteExecutor.ReconcileOwnedSchema32(", "RecordScopedFinancialHistory(item.Command, confirmed",
            "if (_serverConflict) InvalidateScopedBurstMoney(burst);");
    }

    [Fact]
    public void SummaryParallelScalarsShareFifoOnlyForIndependentPublishedRootRows()
    {
        var summary = Source("EstimateView.CostSummary.cs");
        var gate = summary[summary.IndexOf("private bool SummaryBurstScalarReady", StringComparison.Ordinal)..
            summary.IndexOf("private bool ScopedSummaryNumericReady", StringComparison.Ordinal)];
        AssertOrdered(gate, "column is not (\"qty\" or \"m_uprice\" or \"m_ucost\" or \"w_ucost\" or \"w_usell\")", "_summaryMode != \"kp\"", "row.HasKids", "row.MemberIds is not [var id]",
            "SqlPlainPositionRead.SameIdentity(source.Identity, basis.Identity)", "source.FormulaEvidence.Equals(basis.FormulaEvidence)",
            "ScopedCellBurstCurrent(burst, \"summary\")", "CostRowPriceInputReady(burst,source)",
            "HasDisplayedGroup: false", "prepared.Intent.AtomicGroupId is null", "!ScopedSummaryInlineAdmissionCurrent(edit)",
            "IsDirectCostBurstScalarCommand(prepared, id, field)", "!ScopedQueueIntentCurrent", "ReferenceEquals(source, SummaryGrid.ItemsSource)", "composed=PrepareSummaryBurstPrice(edit,prepared)", "return EnqueueScopedBurstInput");
        Assert.Contains("number.IsDirectMaterialsSalePrice && !number.HasMaterialFactMarkupDependency", gate);
        // The post-return preview is a named callback, not an earlier eager paint.
        AssertOrdered(gate, "Action<PendingCellOutcome>? BeginPrice()", "BeginSummaryBurstPrice(burst,edit,prepared,composed)",
            "return complete;", "return EnqueueScopedBurstInput(burst, id, field, input, edit.Row.Name, prepared,",
            "field == \"qty\" ? BeginPreparedCostTabQuantityPreview(edit.Row, edit.MemberIds, prepared) : BeginPrice()",
            "CaptureScopedSummaryAckIdleRow(document, edit.Owner, edit.MemberIds)",
            "burst.SummaryPrices = first", "ReferenceEquals(token, _summarySalePreviewOwner)", "token.Cells.Add(complete)");
        var queue = Source("EstimateView.ScopedCells.cs");
        AssertOrdered(gate, "SingleSummaryWorkSupplier(row, column) is not null", "IsProcurementAbsent: false", "number.RequiresOwnedSummaryWorkJournalProof");
        AssertOrdered(queue, "var directWork = adapter is", "if (directWork) confirmedWorkKeys.Add", "fresh.MatchesReceipt",
            "Overlay(basis.Cells.Numbers, fresh.Numbers, confirmedWorkKeys)", "addVerifiedKeys?.Contains(key) == true");
        var reload = Source("EstimateView.ScopedDiscount.cs");
        AssertOrdered(reload, "var capturedSummaryPlanning=CaptureConfirmedSummaryPlanningRead(displayedFinancial,requiredDisplayed,pendingReadback)",
            "var planningReceipts = (pendingReadback is null && capturedSummaryPlanning is {} planningSeries",
            "? planningSeries.Readback.Writes.AsEnumerable() : _scopedCellReadbacks.Values)",
            "RequiresOwnedSummaryWorkJournalProof: true", "if (sparseCells is null && cells is not null && planningReceipts.Length != 0)",
            "ReadSummaryWorkCells(conn,tx,nonce,new(document,cells,planningReceipts),",
            "cursor.ProtocolEpoch,literalSession,ct,out _,out _) ?? cells;", "_scopedCellReadbacks.Values.All(cell =>");
        var planning = Source("EstimateView.ScopedSummaryAckReadback.cs");
        var work=planning[planning.IndexOf("private ScopedCells? ReadSummaryWorkCells(",StringComparison.Ordinal)..
            planning.IndexOf("private (ScopedCells Cells,SummaryGroupReceiptProof Proof)? ReadSummaryGroupReceipts(",StringComparison.Ordinal)];
        AssertOrdered(work,"!basis.Writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IndependentGroupOwner:not null})",
            "HasPlainSummaryWorkParents(basis.Cells,basis.Writes)", "ReadCellOriginals(conn,tx,nonce,basis,epoch,token,out ids,out _) is {} plain)return plain;",
            "adapter is not SqlPurchasePriceKeyCommand writer", "!(writer.IsIndependentSummaryWork || writer.IsOwnedSummarySupplierWorkCost)",
            "writer.FixtureNonce!=nonce || writer.Intent.ProtocolEpoch!=epoch || writer.Intent.ClientSessionId!=session",
            "receipt.GeneratedIdentity is not null", "receipt.Changes.SequenceEqual(writer.Intent.Changes.Select",
            "writer.MatchesSummaryWorkReadback(conn,tx,receipt,token,out var native) || native is null)return null;",
            "target.Entity!=SqlWriteEntity.Position || target.Field!=SqlPositionNumericPolicy.Column(writer.Field)",
            "native.TryGetValue((target.Id,target.Field),out var cell)", "cell.ContractId!=basis.Document.ContractId",
            "cell.Identity.ProtocolEpoch!=epoch || !updates.TryAdd((target.Id,target.Field),cell)",
            "writer.HasMarkupCostDependency", "!native.TryGetValue((target.Id,\"work_cost\"),out var cost)",
            "!updates.TryAdd((target.Id,\"work_cost\"),cost)", "independentlyVerified=true;", "return basis.Cells with {Numbers=numbers};");
        // Both admitted work variants must still use the same typed terminal
        // proof, not relax the independent scalar readback to a generic adapter.
        var workWriter=Source("../GmcSmeta.Core/Db/SqlPurchasePriceKeyCommand.cs");
        AssertOrdered(workWriter,"internal bool MatchesSummaryWorkReadback(",
            "if (!IsOwnedSummarySupplierWorkCost && !IsIndependentSummaryWork) return false;",
            "displayGroup?.RequireCurrent(conn, tx);", "ReadCurrentSummaryWork(conn, tx, token, readback: true)",
            "if(!MatchesOwnedReadback(receipt,cells))return false;", "native=cells;");
        AssertOrdered(workWriter,"internal bool MatchesOwnedReadback(", "receipt.OperationId != Intent.OperationId",
            "receipt.ClientSessionId != Intent.ClientSessionId", "receipt.RequestFingerprint != Intent.RequestFingerprint",
            "receipt.Changes.Count != Intent.Changes.Count", "!SqlPlainPositionRead.SameIdentity(original.Identity, actual.Identity)",
            "!price.After.Equals(actual.Value)","!receipt.Changes[i * 2].After.Equals(actual.FormulaEvidence)");
        AssertOrdered(planning, "private AddressedCostRead? CaptureConfirmedSummaryPlanningRead(",
            "ReferenceEquals(burst.Document,document) && ReferenceEquals(burst.Cursor,floor) && burst.Nonce==nonce",
            "burst.Next==burst.Accepted.Count && _scopedCellReadbacks.Count==burst.Accepted.Count",
            "_scopedCellReadbackEpoch==floor.ProtocolEpoch", "for(int i=0;i<writes.Length;i++)", "var item=burst.Accepted[i];",
            "!targets.Add(delta.Target)", "!OwnCellReceipt(burst,item) || item.ConfirmedReceipt is not {} receipt", "writes[i]=(writer,receipt);");
        Assert.Contains("loaded.Cells is { } burstCells && burstCells.MatchesReceipt(cell.Adapter, cell.Receipt)", reload);
        AssertOrdered(queue, "private bool EnqueueScopedBurstInput(", "_scopedOrder.Reserve()", "queue.EnqueueScoped(prepared, reservation)",
            "burst.Accepted.Add(accepted)", "accepted.PricePreview = beginPreview()", "var receipt = await item.Completion",
            "await queue.SealScopedAndDrainAsync()", "SqlWriteExecutor.ReconcileOwnedSchema32",
            "var saved = !unknown && confirmed is not null &&", "SqlWriteReceipt.IsConfirmed(_scopedSession, item.Command.Intent, confirmed);",
            "RecordScopedFinancialHistory(item.Command, confirmed, 0, cellBurst: true,recovered:uncertainPaint,historyBurst:burst,historyItem:item)",
            "item.ConfirmedReceipt = confirmed.Receipt;");
    }

    [Fact]
    public void MaterialsBurstKeepsTargetPlannerNativeWitnessAndRowOwner()
    {
        var file = Source("EstimateView.Materials.cs");
        AssertOrdered(file, "inline && (MaterialNoteAfterDiscount", "_scopedCellBurst is {} active && (active.CostTabOwner is not null", "MaterialsBurstScalarReady(row, field)",
            "bool Eligible(long id)", "private bool MaterialsBurstScalarReady", "NativeProcurementId: null",
            "SqlPlainPositionRead.SameIdentity(cell.Identity, reference.Identity)", "cell.FormulaEvidence.Equals(reference.FormulaEvidence)",
            """ScopedCellBurstCurrent(burst, "materials")""", "CostRowPriceInputReady(burst,cell)",
            "ReferenceEquals(editor, _scopedMaterialsEditor)", "ScopedQueueIntentCurrent(prepared,", "ReferenceEquals(editor.Snapshot, _materialsData)",
            "GridSelectionScope.IsCurrentRow(grid, row)", "CostTabOwner = Owns", "pairPaint = PrepareMaterialsPricePair(editor, prepared, burst, Owns)", "Action<PendingCellOutcome>? BeginScalar()",
            "BeginPreparedCostTabQuantityPreview(", "BeginMaterialsPreparedPreview(", "return initial?RetainReturnedMaterialsScalarReader", "return EnqueueScopedBurstInput(burst, id, editor.Field, input", "BeginScalar, CaptureCostGridIdleRow(grid, row", "ScopedQueueIntentCurrent(prepared, burst.Connection, burst.Nonce, owner.ProtocolEpoch)",
            "private bool TrySubmitScopedMaterialsCell(", "!ReferenceEquals(editor.Row, row) || !ReferenceEquals(editor.Column, column)",
            "!ReferenceEquals(editor.Originals, _scopedMaterialsCells)", "editor.Visit != _materialsFeedVisit || !ReferenceEquals(editor.Snapshot, _materialsData)",
            "editor.Cursor != _scopedMaterialsCursor || editor.Nonce != _scopedReadNonce", "editor.Contract != _contractId",
            "ScopedMaterialsTargets(row, editor.Field, inline: true,groupPrice:groupPrice) is not { } ids || !ids.SequenceEqual(editor.Ids)",
            "IsDirectCostBurstScalarCommand(prepared, row.PositionId, field)", "(!row.IsSub || MaterialsComponentIntentReady(row, prepared))",
            "return AcceptMaterialsScalar(editor, prepared, input,onGroupReserved)",
            "if (_scopedCellBurst?.CostTabOwner is not null) return false", "SubmitScalarCostTabQuantityAsync(prepared, ids");
    }

    [Fact]
    public void SameRowPricesPublishTheirPreparedImageOnlyForThoseAcceptedImmutableCommands()
    {
        var guard = Source("EstimateView.ScopedCells.cs");
        AssertOrdered(guard, "bool CostPricePaintCurrent(", "ScopedCellBurstCurrent(burst, mode)",
            "ReferenceEquals(item.Command, commands[index++])", "!PendingOrConfirmedPrice(item)", "return index == commands.Count;",
            "bool PendingOrConfirmedPrice(", "item.Completion.IsCompleted", "ack.RequiresScopedReconciliation(");
        var summary = Source("EstimateView.CostSummary.Aggregates.cs");
        AssertOrdered(summary, "PrepareSummaryBurstPrice(", "ReferenceEquals(draft.Inputs, command.Intent.Changes)",
            "ComposeSummaryPriceInputs(SummaryDisplayLookup(data), id, commands.Select", "ReferenceEquals(baseline, _summaryAggregateBaseline)",
            "CostPricePaintCurrent(burst,", "commands.All(HasDraft)", "preparedPaint is null ?", ": preparedPaint())",
            "uncertain with { Complete = false }", "UpdateSummaryCombinedPrice(owner, baseline.AmountSnapshot.Data)");
        var materials = Source("EstimateView.Materials.PricePreview.cs");
        AssertOrdered(materials, "PrepareMaterialsPricePair(", "active.Batch.NativeWriter is not {} prior",
            "row.ComposeScalarPrice(active.Batch, incoming)", "commands = [prior, next]",
            "owns() && CostPricePaintCurrent(", "ReferenceEquals(active,", "cell, display, combined)");
        var paint = materials[materials.IndexOf("internal PendingCellDisplay.Edit BeginScalarPrice", StringComparison.Ordinal)..
            materials.IndexOf("public string PendingAmountText", StringComparison.Ordinal)];
        Assert.DoesNotContain("MaterialMoneyBatch.Join", paint);
        Assert.Contains("_scalarSlots.Count == 1 ? money : combined", paint);
    }

    [Fact]
    public void StageActionsRecheckActiveDocumentAndSelectionAtTheWriteGate()
    {
        var batch = Source("EstimateView.InlineStages.Batch.cs");
        Assert.Contains("ActiveEstimateWriter() && _visibleEstimateMode == \"estimate\"", batch);
        Assert.Contains("!InlineStageWriteContextCurrent(data)", batch);
        Assert.Contains("!SelectedStageSourceIds().SequenceEqual(selected)", batch);
        Assert.Contains("!selection.All(visible.Contains)", batch);
        Assert.Contains("!InlineStageWriteContextCurrent(snapshot)", Source("EstimateView.InlineStages.Commands.cs"));
        Assert.Contains("!StageCellContextCurrent(session)", Source("EstimateView.InlineStages.Queue.cs"));
        var inline=Source("EstimateView.InlineStages.cs");
        Assert.Contains("ReferenceEquals(RowViewIndex.ByPositionId.GetValueOrDefault(row.Id), row)",inline);
        var scoped=Source("EstimateView.ScopedStages.cs");
        var read=scoped[..scoped.IndexOf("private bool ScopedStageReady",StringComparison.Ordinal)];
        Assert.Contains("var observed = _scopedStageObservedCursor;",read);
        Assert.Contains("var feed = _scopedFeedCursor;",read);
        Assert.Contains("!previous.IsCompletedContinuationOf(floor)",read);
        Assert.Contains("connection, nonce, contract, floor, token",read);
        Assert.Contains("!data.Cursor.IsCompletedContinuationOf(floor)",read);
        Assert.Contains("ScopedCursor: data.Cursor, FeedHistoryLost: data.HistoryLost", read);
        Assert.Contains("ReferenceEquals(observed, _scopedStageObservedCursor)",read);
        Assert.Contains("ReferenceEquals(feed, _scopedFeedCursor)",read);
        var refresh=inline[inline.IndexOf("private async Task<bool> RefreshInlineStagesAsync()",StringComparison.Ordinal)..];
        var accept=refresh.IndexOf("_scopedStageObservedCursor = next;",StringComparison.Ordinal);
        var publish=refresh.IndexOf("_inlineStagesData = data;",StringComparison.Ordinal);
        Assert.True(accept>=0 && accept<publish);
        var historyFence=refresh.IndexOf("if (data.FeedHistoryLost) ClearScopedEstimateHistory();",StringComparison.Ordinal);
        Assert.True(historyFence>=0 && historyFence<accept);
        Assert.Contains("!next.IsCompletedContinuationOf(_scopedStageObservedCursor)",refresh);
        Assert.Contains("!next.IsCompletedContinuationOf(_scopedFeedCursor)",refresh);
        Assert.Contains("ReferenceEquals(data, _inlineStagesData)",refresh);
        Assert.Contains("if (!Current()) return false;",refresh);
        Assert.DoesNotContain("_scopedStageObservedCursor = null;",inline);
        var poll=Source("EstimateView.ScopedFeed.cs");
        Assert.Contains("ReferenceEquals(stageObserved, _scopedStageObservedCursor)",poll);
        Assert.Contains("!cursor.IsCompletedContinuationOf(stageObserved)",poll);
    }

    [Fact]
    public void StageMoneyDialogsCannotWriteAnOldStageAfterTheModal()
    {
        var code = Source("EstimateView.ScopedStages.cs");
        var action = code.IndexOf("if (action == \"money\")", StringComparison.Ordinal);
        Assert.True(action >= 0);
        var money = code[action..code.IndexOf("else if (action == \"delete\")", action, StringComparison.Ordinal)];
        AssertOrdered(money, "new StageMoneyDialog(data.Money)", "dialog.ShowDialog() != true", "if (!Current()) return;",
            "SqlStageTargetCommand.CreateMoneyOwnedSchema32", "new StageSystemsMoneyDialog(data.Money.Name, data.Systems)",
            "dialog.ShowDialog() != true", "if (!Current()) return;", "SqlStageTargetCommand.CreateSystemsOwnedSchema32",
            "await SubmitScopedStageAsync(snapshot", "current: Current");
        var owner = code[code.IndexOf("private Func<bool> CaptureScopedStageOwner", StringComparison.Ordinal)..];
        Assert.Contains("_scopedSession == session", owner);
        Assert.Contains("visits == (_materialsFeedVisit, _summaryFeedVisit, _totalsFeedVisit)", owner);
        Assert.Contains("_scopedReadNonce == nonce && _sqlConnectionString == connection && _contractId == contract", owner);
    }

    [Fact]
    public void CostTabsOnlyWriteTheirOwnCurrentPublishedRows()
    {
        var material = Source("EstimateView.Materials.cs");
        Assert.Contains("MaterialsWriteContextCurrent => ActiveEstimateWriter()", material);
        Assert.Contains("_visibleEstimateMode == \"materials\"", material);
        Assert.Contains("!MaterialsWriteContextCurrent || _materialsLoading", material);
        Assert.Contains("ids.Any(id => id <= 0 || !_materialsById.ContainsKey(id))", material);
        var totals = Source("EstimateView.CostTotals.cs");
        Assert.Contains("TotalsSnapshotReady => _visibleEstimateMode == \"totals\"", totals);
        Assert.Contains("ActiveEstimateWriter() && CostTabCanQueue(\"totals\")", totals);
        Assert.Contains("(ScopedEstimateReady(estimate) || TotalsArticleBurstOpen) && _scopedTotalsGridOriginal is not null", totals);
        Assert.Contains("TotalsGrid?.Items.Contains(row) != true", totals);
        Assert.Contains("ReferenceEquals(_totalsFeedOwner, _scopedCursor)", totals);
    }

    [Fact]
    public void QueuedCellPassesExactContractToSqlGuard()
    {
        var queue = Source("EstimateView.QueueSave.cs");
        var original=queue.IndexOf("var revision = _serverRevision;",StringComparison.Ordinal);
        var exact=queue.IndexOf("edit.Input, revision, _contractId",StringComparison.Ordinal);
        Assert.True(original>=0 && exact>original);
        Assert.Contains("currentDocumentRevision: revision",queue);
        var worker = queue.IndexOf("private ContractCellSaveQueue.Receipt WriteCellUnderLock(", StringComparison.Ordinal);
        var protocol = queue.IndexOf("if (_scopedReadNonce is not null)", worker, StringComparison.Ordinal);
        var save = queue.IndexOf("SqlServerDatabase.SaveCell(", worker, StringComparison.Ordinal);
        Assert.True(worker >= 0 && protocol > worker && save > protocol);
        var submission = queue.IndexOf("private async Task<bool> QueueSaveAsync", StringComparison.Ordinal);
        var guard = queue.IndexOf("if (!ActiveEstimateDeleteWriter() || _visibleEstimateMode != \"estimate\")", submission, StringComparison.Ordinal);
        var enqueue = queue.IndexOf("_cellSaveQueue.Enqueue(", submission, StringComparison.Ordinal);
        Assert.True(submission >= 0 && guard > submission && enqueue > guard);
        Assert.Contains("RejectUnsentLegacyInput(recovery);", queue[guard..enqueue]);
        Assert.Contains("_cellRecovery.RecordFailure(recovery, false, message);", queue);
        var group = Source("EstimateView.Groups.cs");
        Assert.Contains("!ActiveEstimateWriter() || _visibleEstimateMode != \"estimate\"", group);
        var groupGuard = group.IndexOf("!AcceptedCostWriteCurrent(_contractId, _sqlConnectionString, undo)", StringComparison.Ordinal);
        var groupWrite = group.IndexOf("SqlServerDatabase.SaveGroup(", StringComparison.Ordinal);
        Assert.True(groupGuard >= 0 && groupWrite > groupGuard);
        var cells = Source("EstimateView.Cells.cs");
        Assert.Contains("!ActiveEstimateWriter() || _visibleEstimateMode != \"estimate\"", cells);
    }

    [Fact]
    public void LegacyUndoCapturesHistoryAndChecksOwnerAgainBeforeWorker()
    {
        var source = Source("EstimateView.Undo.cs");
        var baseline = source.IndexOf("private async Task EnsureUndoBaselineAsync()", StringComparison.Ordinal);
        var protocol = source.IndexOf("if (_scopedReadNonce is not null || undo is null", baseline, StringComparison.Ordinal);
        var baselineRead = source.IndexOf("SqlServerUndo.ReadConsistent(", baseline, StringComparison.Ordinal);
        Assert.True(baseline >= 0 && protocol > baseline && baselineRead > protocol);
        var start = source.IndexOf("private async Task UndoRedoAsync", StringComparison.Ordinal);
        var owner = source.IndexOf("var history = MainWindow.Undo;", start, StringComparison.Ordinal);
        var wait = source.IndexOf("await _writeLock.WaitWithoutBaselineAsync();", start, StringComparison.Ordinal);
        var guard = source.IndexOf("!ActiveEstimateWriter() || !ReferenceEquals(history, MainWindow.Undo)", wait, StringComparison.Ordinal);
        var dispatch = source.IndexOf("history.DoUndo(", wait, StringComparison.Ordinal);
        Assert.True(start >= 0 && owner > start && wait > owner && guard > wait && dispatch > guard);
        Assert.Contains("UndoManager.ApplyStatus.Nothing", source[guard..dispatch]);
        Assert.DoesNotContain("Forget(", source[guard..dispatch]);
        Assert.Contains("history.DoRedo(", source[dispatch..]);
    }

    [Fact]
    public void FailedCellInputSurvivesReadbackAndCacheReplacementWithoutReplay()
    {
        var queue = Source("EstimateView.QueueSave.cs");
        var group = Source("EstimateView.Groups.cs");
        var report = Source("EstimateView.CellRecovery.cs");
        var reload = Source("EstimateView.xaml.cs");
        var main = Source("MainWindow.xaml.cs");
        Assert.Contains("_cellRecovery.Begin(new long[] { rowId }, field, input,", queue);
        Assert.Contains("_cellRecovery.RecordFailure(recovery, receipt.UnknownCommit, receipt.Error)", queue);
        Assert.Contains("_cellRecovery.RecordFailure(recovery, true, ex.Message)", queue);
        var detach = queue[queue.IndexOf("private void DetachSaveCloseGuard(", StringComparison.Ordinal)..
            queue.IndexOf("private void SaveHost_Closed(", StringComparison.Ordinal)];
        AssertOrdered(detach,
            "if (!force && (HasCellRecovery || HasScopedCloseBarrier)) return;",
            "_saveClosingHost.Closed -= SaveHost_Closed;",
            "_saveAncestorCloseGuard?.Dispose();");
        var barrier = queue[queue.IndexOf("private bool HasScopedCloseBarrier", StringComparison.Ordinal)..];
        Assert.Contains("_scopedReadNonce is not null &&", barrier[..barrier.IndexOf(';')]);
        Assert.Contains("(HasHistoryInput || _blankBurst is { Entries.Count: > 1 } || _scopedWritePending || ScopedQueuePending > 0 || _scopedUnresolved is not null ||", barrier[..barrier.IndexOf(';')]);
        Assert.Contains("_scopedConfirmedReadback is not null || _scopedCellReadbacks.Count != 0 ||", barrier[..barrier.IndexOf(';')]);
        Assert.Contains("_scopedStageReadbacks.Count != 0 || _saveAwaitingReadback || _stageReadbackRequired", barrier[..barrier.IndexOf(';')]);
        var closing = queue[queue.IndexOf("private void SaveHost_Closing(", StringComparison.Ordinal)..];
        AssertOrdered(closing, "if (HasScopedCloseBarrier)", "e.Cancel = true;", "return;",
            "EstimateEditorPolicy.CloseDisposition(", "CloseAction.ConfirmWithoutReplay");
        Assert.Contains("_cellRecovery.Begin(ids, field, input, group.Name)", group);
        Assert.Contains("_cellRecovery.RecordFailure(recovery, dispatched, ex.Message)", group);
        Assert.Contains("if (acquired) _writeLock.Release();", group);
        Assert.Contains("AttachSaveCloseGuard();", group);
        Assert.Contains("ScheduleCellRecoveryReport();", reload);
        Assert.Contains("!HasCellRecovery && !HasUnsettledCacheWrites", reload);
        Assert.Contains("cached.ShowCellRecoveryReport(this);", main);
        Assert.Contains("if (!IsCurrentEstimateOpen(request, contractId, cached)) return;", main);
        Assert.Contains("Clipboard.SetText(text)", report);
        Assert.Contains("_cellRecovery.Acknowledge(entries)", report);
        Assert.Contains("report.AppendLine(edit.Input)", report);
        Assert.DoesNotContain("QueueSave(", report);
        Assert.DoesNotContain("SqlServerDatabase.", report);
    }

    [Fact]
    public void BulkInsertPreviewPrecedesGateAndUsesFrozenTarget()
    {
        var preview = Source("EstimateView.BulkInsertPreview.cs");
        Assert.Contains("batch.SystemId != systemId || batch.AfterRootId != afterId", preview);
        Assert.Contains("revision != _publishedEstimateRevision || Volatile.Read(ref _pendingWrites) != (_draftDeleteRunning ? 2 : 1)", preview);
        Assert.Contains("index.ByPositionId.TryGetValue((int)afterId.Value", preview);
        Assert.Contains("anchor.Source.SystemId == systemId", preview);
        Assert.DoesNotContain("EstimateGrid.SelectedItem", preview[..preview.IndexOf("private void TryPublishBulkInsertPreview", StringComparison.Ordinal)]);
        foreach (var (name, count) in new[] {
            ("EstimateView.Clipboard.cs", 2), ("EstimateView.Import.cs", 1), ("EstimateView.Sections.cs", 2) })
        {
            var code = Source(name);
            var calls = code.Split("TryPublishBulkInsertPreview(");
            Assert.Equal(count + 1, calls.Length);
            foreach (var tail in calls.Skip(1))
            {
                var wait = tail.IndexOf("await _writeLock.WaitAsync();", StringComparison.Ordinal);
                var guard = tail.IndexOf("!BulkInsertWriteCurrent(snapshot, revision,", StringComparison.Ordinal);
                var send = tail.IndexOf("writeDispatched = true;", StringComparison.Ordinal);
                Assert.True(wait >= 0 && guard > wait && send > guard);
            }
        }
    }

    [Fact]
    public void BatchDraftEditsUseCommittedIdsAndNeverInvalidateTheirOwnInsert()
    {
        var draft = Source("EstimateView.BulkInsertPreview.cs");
        var single = Source("EstimateView.PendingInsert.cs");
        var cells = Source("EstimateView.Cells.cs");
        var reload = Source("EstimateView.xaml.cs");
        Assert.Contains("MapBulkInsertIds(batch.Rows, receipt.InsertedPositionIds)", draft);
        Assert.Contains("if (batch is not null && (map is null", draft);
        Assert.Contains("batch.ServerIds = map;", draft);
        Assert.Contains("await FlushDraftEditsUnderLockAsync(batch.Buffered, id => map[id]);", draft);
        Assert.Contains("CellEditRecoveryLedger.ResolveDraft(draftEdit", draft);
        Assert.Contains("WriteCellUnderLock(new ContractCellSaveQueue.Edit(", draft);
        Assert.Contains("RecordUnsentDraftEdits(batch.Buffered", draft);
        Assert.Contains("if (e.Row.Item is not EditableEstimateRow { IsPendingInsert: true } &&", cells);
        Assert.Contains("_scopedReadNonce is null)\n            _publishedEstimateRevision",cells.ReplaceLineEndings("\n"));
        Assert.Contains("pending.BufferedEdits.Enqueue(_cellRecovery.BeginDraft", single);
        Assert.Contains("ReconcileBulkInsert(est);", reload);
        foreach (var (name, count) in new[] {
            ("EstimateView.Clipboard.cs", 2), ("EstimateView.Import.cs", 1), ("EstimateView.Sections.cs", 2) })
        {
            var code = Source(name);
            var calls = code.Split("TryPublishBulkInsertPreview(");
            Assert.Equal(count + 1, calls.Length);
            foreach (var tail in calls.Skip(1))
            {
                var send = tail.IndexOf("writeDispatched = true;", StringComparison.Ordinal);
                var accept = tail.IndexOf("await AcceptBulkInsertReceiptAsync(", StringComparison.Ordinal);
                var release = tail.IndexOf("_writeLock.Release();", StringComparison.Ordinal);
                Assert.True(send >= 0 && accept > send && release > accept);
                Assert.Contains("RecordUnsentBulkEdits(ex.Message)", tail[..release]);
            }
        }
    }

    [Fact]
    public void SingleDraftInsertChainsOnlyConfirmedLocalBaselineBeforeFlushingEdits()
    {
        var sections = Source("EstimateView.Sections.cs");
        var start = sections.IndexOf("private async Task AddPositionAsync", StringComparison.Ordinal);
        var end = sections.IndexOf("private async void AddFromCatalog_Click", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var insert = sections[start..end];
        var reserve = insert.IndexOf("_writeLock.Reserve()", StringComparison.Ordinal);
        var wait = insert.IndexOf("await _writeLock.WaitReservedAsync(reservation)", StringComparison.Ordinal);
        var pinned = insert.IndexOf("!ReferenceEquals(snapshot, _estimate)", StringComparison.Ordinal);
        var baseline = insert.IndexOf("var baseline = MoveWriteBaseline(revision);", StringComparison.Ordinal);
        var send = insert.IndexOf("realAfterId, realParentId, revision, baseline", StringComparison.Ordinal);
        var receipt = insert.IndexOf("AcceptMoveReceipt(receipt);", StringComparison.Ordinal);
        var map = insert.IndexOf("preview.ServerId = id;", StringComparison.Ordinal);
        var flush = insert.IndexOf("await FlushDraftEditsUnderLockAsync", StringComparison.Ordinal);
        Assert.True(reserve >= 0 && wait > reserve && pinned > wait && baseline > pinned &&
            send > baseline && receipt > send && map > receipt && flush > map);
        Assert.Contains("_contractId != contractId", insert[wait..baseline]);
        Assert.Contains("baseline is null || baseline.ContractId != contractId", insert[baseline..send]);
        Assert.Contains("insertDispatched && !insertReceiptReceived", insert);
        var delete = Source("EstimateView.DraftDelete.cs");
        Assert.Contains("realIds, revision, baseline", delete);
        Assert.Contains("AcceptMoveReceipt(result)", delete);
    }

    [Fact]
    public void BulkInsertRejectsIncompleteIdentityBeforePublishingBaselineOrUndo()
    {
        var source = Source("EstimateView.BulkInsertPreview.cs");
        var start = source.IndexOf("private async Task AcceptBulkInsertReceiptAsync(", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task FlushDraftEditsUnderLockAsync(", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var body = source[start..end];
        var snapshot = body.IndexOf("receipt.CellBaseline?.ContractId != _contractId", StringComparison.Ordinal);
        var map = body.IndexOf("MapBulkInsertIds(batch.Rows, receipt.InsertedPositionIds)", StringComparison.Ordinal);
        var reject = body.IndexOf("map.Values.Any(RowViewIndex.ByPositionId.ContainsKey)", StringComparison.Ordinal);
        var publish = body.IndexOf("AcceptMoveReceipt(receipt);", StringComparison.Ordinal);
        var flush = body.IndexOf("await FlushDraftEditsUnderLockAsync(", StringComparison.Ordinal);
        Assert.True(snapshot >= 0 && map > snapshot && reject > map && publish > reject && flush > publish);
        Assert.Contains("ForgetAmbiguousDraftHistory();", body[reject..publish]);
        Assert.Contains("throw new InvalidOperationException", body[reject..publish]);
    }

    [Fact]
    public void BulkInsertUsesOriginalScopeAndAcceptsReceiptBeforeDraftCells()
    {
        foreach (var (name, count) in new[] {
            ("EstimateView.Clipboard.cs", 2), ("EstimateView.Import.cs", 1), ("EstimateView.Sections.cs", 2) })
        {
            var code = Source(name);
            var cursor = 0;
            for (var i = 0; i < count; i++)
            {
                var preview = code.IndexOf("TryPublishBulkInsertPreview(", cursor, StringComparison.Ordinal);
                Assert.True(preview >= 0);
                var start = code.LastIndexOf("var revision = _serverRevision;", preview, StringComparison.Ordinal);
                var end = code.IndexOf("RecordUnsentBulkEdits(ex.Message)", preview, StringComparison.Ordinal);
                Assert.True(start >= 0 && end > preview);
                var route = code[start..end];
                Assert.True(route.Contains("var baseline = MoveWriteBaseline(revision);",StringComparison.Ordinal) ||
                    route.Contains("var baseline = scoped ? null : MoveWriteBaseline(revision);",StringComparison.Ordinal));
                Assert.Contains(name == "EstimateView.Import.cs"
                    ? "baseline is null || baseline.ContractId != contract"
                    : "baseline is null || baseline.ContractId != _contractId", route);
                Assert.Contains("revision, baseline));", route);
                Assert.Contains("writeReceiptReceived = true;", route);
                Assert.Contains("writeDispatched && !writeReceiptReceived", route);
                cursor = end;
            }
        }
        var batch = Source("EstimateView.BulkInsertPreview.cs");
        var accept = batch.IndexOf("AcceptMoveReceipt(receipt);", StringComparison.Ordinal);
        var map = batch.IndexOf("batch.ServerIds = map;", StringComparison.Ordinal);
        var flush = batch.IndexOf("await FlushDraftEditsUnderLockAsync(batch.Buffered", StringComparison.Ordinal);
        Assert.True(accept >= 0 && map > accept && flush > map);
        Assert.Contains("while (_cellUndoReceipts.TryDequeue(out _))", batch);
    }

    [Fact]
    public void DraftMoneySharesOneGenerationAndDoesNotUseSqlIdentityForDisplay()
    {
        var money = Source("EstimateView.CellMoneyPreview.cs");
        var queue = Source("EstimateView.QueueSave.cs");
        var bulk = Source("EstimateView.BulkInsertPreview.cs");
        var single = Source("EstimateView.PendingInsert.cs");
        Assert.Contains("draftModels.Select(row => row.Source).ToArray()", money);
        Assert.Contains("Task.Run(() => EstimateEditPreview.TryCreate(snapshot, drafts, edits, deletedDraftIds, token), token)", money);
        Assert.Contains("if (generation != _cellMoneyGeneration || !request.IsCurrent) continue;", money);
        Assert.Contains("_cellMoneyProjection.Schedule(Dispatcher, () =>", money);
        Assert.Contains("_cellMoneyCalculation.Cancel();", money);
        Assert.Contains("catch (OperationCanceledException) when (token.IsCancellationRequested)", money);
        Assert.DoesNotContain("Task.Delay(", money);
        Assert.Contains("!ReferenceEquals(snapshot, _estimate)", money);
        Assert.Contains("draft.SetEditAmountPreview(false, row.Amount,", money);
        Assert.Contains("PhysicalRootMoneyView && draftModels.Length == 0 && deletedDraftIds.Count == 0", money);
        Assert.Contains("private bool PhysicalRootMoneyView => UngroupedEstimateLayout && _preparedGroups is null",money);
        Assert.Contains("_deletePreview is null && _movePreview is null && !_inlineStagesOn",money);
        Assert.Contains("ReferenceEquals(index.Rows, _rows) ? index : null",money);
        // The active exact root lane also admits only a proved singleton
        // group; cross-tab display still requires the separate shared layout.
        var rootOwner=money[money.IndexOf("private bool RootSaleOwner(",StringComparison.Ordinal)..
            money.IndexOf("private void AbandonRootSaleMoney(",StringComparison.Ordinal)];
        Assert.Contains("!(PhysicalRootMoneyView || SingletonGroupedRootSalePrefix(snapshot,burst))",rootOwner);
        Assert.Contains("!ReferenceEquals(burst.Document,snapshot)||!ReferenceEquals(burst.Cursor,_scopedCursor)",rootOwner);
        Assert.Contains("_bulkMoneyBasis is not null||_pendingEstimateInserts.Count!=0||_bulkInsertPreview is not null",rootOwner);
        var shared=Source("EstimateView.PricePreview.cs");
        Assert.Contains("private bool SharedSaleLayout => UngroupedEstimateLayout && !_flatTemporaryView &&",shared);
        Assert.Contains("if (sale ? !SharedSaleLayout || !PreparedGroupMoneyReady || _estimateProjectionPublishing",shared);
        Assert.Contains("CaptureMountedSectionAmounts(snapshot.Rows, result.Rows)", money);
        Assert.Contains("foreach (var section in result.Rows.Where(r => r.IsSystem))", money);
        Assert.Contains("_preparedGroups is null &&", money);
        Assert.Contains("!_searchPending && !_estimateProjectionPublishing && _initialEstimateOpening is null", money);
        Assert.Contains("if (draftModels.Length != 0)", money);
        Assert.Contains("TrackCellMoneyEdit(previewRowId ?? rowId, field, input)", queue);
        Assert.Contains("QueueSave(map[row.Id], field, input, row.Id)", bulk);
        Assert.Contains("QueueSave(pending.ServerId.Value, field, input, row.Id)", single);
        Assert.Contains("TrackCellMoneyEdit(row.Id, field, input)", single);
        Assert.Contains("TrackCellMoneyEdit(row.Id, field, input)", bulk);
        Assert.Contains("ResetCellMoneyPreview();", Source("EstimateView.xaml.cs"));
        Assert.Contains("RequestInsertMoneyPreview(preview is not null)", Source("EstimateView.Sections.cs"));
        foreach (var (name, count) in new[] {
            ("EstimateView.Clipboard.cs", 2), ("EstimateView.Import.cs", 1), ("EstimateView.Sections.cs", 2) })
        {
            var code = Source(name);
            var calls = code.Split("TryPublishBulkInsertPreview(");
            Assert.Equal(count + 1, calls.Length);
            foreach (var tail in calls.Skip(1))
            {
                var preview = tail.IndexOf("RequestInsertMoneyPreview(_bulkInsertPreview is not null);", StringComparison.Ordinal);
                var wait = tail.IndexOf("await _writeLock.WaitAsync();", StringComparison.Ordinal);
                Assert.True(preview >= 0 && wait > preview);
                Assert.Contains("InvalidateCellMoneyPreview();", tail);
            }
        }
    }

    [Fact]
    public void DependentDraftDeletionWaitsForReceiptsAndNeverSendsTemporaryIds()
    {
        var draft = Source("EstimateView.DraftDelete.cs");
        var reload = Source("EstimateView.xaml.cs");
        var sections = Source("EstimateView.Sections.cs");
        var bulk = Source("EstimateView.BulkInsertPreview.cs");
        Assert.Contains("using var reservation = _writeLock.Reserve();", draft);
        var hide = draft.IndexOf("_draftDeleteHiddenIds.UnionWith(closure);", StringComparison.Ordinal);
        var wait = draft.IndexOf("await _writeLock.WaitReservedAsync(reservation);", StringComparison.Ordinal);
        var map = draft.IndexOf("ResolveDraftDeleteIds(closure, ConfirmedDraftServerId)", StringComparison.Ordinal);
        var send = draft.IndexOf("SqlServerDatabase.DeletePositions(", StringComparison.Ordinal);
        Assert.True(hide >= 0 && wait > hide && map > wait && send > map);
        var owner = draft.IndexOf("bool OwnerCurrent() => ActiveEstimateDeleteWriter()", StringComparison.Ordinal);
        var guard = draft.IndexOf("if (!OwnerCurrent() || snapshot.Locked", wait, StringComparison.Ordinal);
        Assert.True(owner >= 0 && owner < hide && guard > wait && map > guard);
        Assert.Contains("connection == _sqlConnectionString && contract == _contractId", draft);
        Assert.Contains("connection, contract, realIds, revision, baseline", draft);
        Assert.Contains("if (!dispatched || receiptReceived)", draft);
        Assert.Contains("_draftDeleteConfirmedIds.UnionWith(closure)", draft);
        Assert.Contains("if (DraftDeleteConfirmationOpen || _stageCellConfirmation is not null)", reload);
        Assert.Contains("visible.RemoveAll(row => row.IsPendingInsert && _draftDeleteHiddenIds.Contains(row.Id))", reload);
        Assert.Contains("ConfirmedDraftWasDeleted(draft.Id, positions.ContainsKey(id))", bulk);
        Assert.Contains("await DeletePendingDraftsAsync(selected);", sections);
        Assert.Contains("CanDeletePendingDrafts(selection)", Source("EstimateView.Undo.cs"));
        Assert.Contains("CanDeletePendingDrafts(selection)", Source("EstimateView.TemporaryView.cs"));
        foreach (var (name, count) in new[] {
            ("EstimateView.Clipboard.cs", 2), ("EstimateView.Import.cs", 1), ("EstimateView.Sections.cs", 2) })
        {
            var code = Source(name);
            var calls = code.Split("TryPublishBulkInsertPreview(");
            Assert.Equal(count + 1, calls.Length);
            foreach (var tail in calls.Skip(1))
            {
                var confirm = tail.IndexOf("await WaitForDraftDeleteConfirmationAsync();", StringComparison.Ordinal);
                var dispatchGuard = tail.IndexOf("!BulkInsertWriteCurrent(snapshot, revision,", StringComparison.Ordinal);
                Assert.True(confirm >= 0 && dispatchGuard > confirm);
            }
        }
    }

    [Fact]
    public void StageCellBurstUsesProjectedPredecessorsAndStopsOnFirstFailure()
    {
        var queue = Source("EstimateView.InlineStages.Queue.cs");
        var inline = Source("EstimateView.InlineStages.cs");
        var formula = Source("EstimateView.Formulas.cs");
        var reload = Source("EstimateView.xaml.cs");
        var cards = Source("EstimateView.InlineStages.Visual.cs");
        Assert.Contains("session.Waiting.Enqueue(edit);", queue);
        Assert.Contains("session.Rows[row.Id] = next;", queue);
        Assert.Contains("row.PublishStagePresentation(_inlineStagesVersion,", queue);
        Assert.Contains("session.Revision == _serverRevision", queue);
        Assert.Contains("session.Running ? 1 : 0", queue);
        Assert.Contains("var reservation = start && session.Nonce is null ? _writeLock.Reserve() : null", queue);
        Assert.Contains("DrainScopedStageCellsAsync(session)", queue);
        Assert.Contains("SqlWriteQueueMode.MaxPendingCommands", queue);
        Assert.Contains("AcceptStageCell(snapshot, row, index, source, change, input, graph)", inline);
        var scoped = Source("EstimateView.ScopedStages.cs");
        Assert.Contains("MatchesScopedAllocation(session.Snapshot, original, [edit.Before.SrcId], edit.Before)", scoped);
        Assert.Contains("await DispatchScopedEstimateAsync", scoped);
        Assert.Contains("prior.Matches(original, requireNativeIdentity: true)", scoped);
        Assert.Contains("MatchesFrozenStageSource(edit, original)", scoped);
        Assert.Contains("ReferenceEquals(session.Document, _estimate)", queue);
        Assert.Contains("root != selected.Source", queue);
        Assert.DoesNotContain("FreezeStageSourceGraph(row)", queue);
        var freeze = inline.IndexOf("var graph = inputNonce is null ? null : FreezeStageSourceGraph(row);", StringComparison.Ordinal);
        var confirm = inline.IndexOf("response = MessageBox.Show(", freeze, StringComparison.Ordinal);
        var guard = inline.IndexOf("inputNonce != _scopedReadNonce", confirm, StringComparison.Ordinal);
        var enqueue = inline.IndexOf("return AcceptStageCell(snapshot, row, index, source, change, input, graph)", guard, StringComparison.Ordinal);
        Assert.True(freeze >= 0 && confirm > freeze && guard > confirm && enqueue > guard);
        Assert.Contains("!ReferenceEquals(inputDocument, _estimate)", inline[guard..enqueue]);
        Assert.Contains("new StageCellEdit(stage.Id, before, change, recovery, graph)", queue);
        Assert.Contains("return AcceptStageCell(snapshot, row, index, source, change, input, graph)", inline);
        Assert.Contains("RecordScopedFinancialHistory(prepared, outcome.Confirmed, 0, stageBurst: true)", scoped);
        Assert.Contains("StageBurst: true", scoped);
        Assert.Contains("session.Waiting.TryDequeue", scoped);
        var financial = Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("SqlStageAllocationCommand.VerifyReadbackCells", financial);
        Assert.Contains("loaded.StageBurstReadback == true", financial);
        Assert.Contains("pending.StageBurst", financial);
        Assert.Contains("await _writeLock.WaitReservedAsync(reservation);", queue);
        Assert.Contains("await WaitForStageCellConfirmationAsync();", queue);
        Assert.Contains("active = session.Waiting.Dequeue();", queue);
        Assert.Contains("command.Change.PreviousRest, command.Change.Formula", queue);
        Assert.Contains("session.Revision = _serverRevision = result.Revision", queue);
        Assert.Contains("_cellRecovery.RecordFailure(active.Recovery, dispatched, ex.Message)", queue);
        Assert.Contains("_cellRecovery.RecordFailure(skipped.Recovery, false", queue);
        Assert.Contains("if (acquired) _writeLock.Release();", queue);
        Assert.Contains("TryGetInlineStageDisplayRow(row.Id, out var source)", inline);
        Assert.Contains("source.Qty, source.PerStage, index, change.Row.PerStage[index]", inline);
        Assert.Contains("!ReferenceEquals(source, current)", inline);
        var resolve = formula[formula.IndexOf("private bool ResolveEstimateFormulaEdit(", StringComparison.Ordinal)..
            formula.IndexOf("private void EstimateFormula_Unloaded(", StringComparison.Ordinal)];
        AssertOrdered(resolve,
            "!ReferenceEquals(pinned.Cursor, _scopedCursor) || !CanEditScopedCell(pinned.Row, field,pinned.GroupFifo)",
            "pinned.GroupFifo is not null && !EstimateGroupFifoOriginalCurrent(pinned)",
            "pinned.Row.GroupMemberIds.SequenceEqual(pinned.Ids)", "pinned.Ids.Length == 1 && pinned.Ids[0] == pinned.Row.Id",
            "!ReferenceEquals(pinned.Financial, EstimateFormulaFinancialBasis(pinned.Ids,field))",
            "!(pinned.Row.IsGroup && pinned.Financial is not null && _scopedCellBurst is null &&",
            "pinned.Originals.All(original=>ReferenceEquals(original.Owner,pinned.Financial)))",
            "!TryGetFormulaEditorOriginal(pinned.Ids[i], field, pinned.Financial, out var current,pinned.GroupFifo)",
            "!original.SameOwner(current)).Any()",
            "var stageCurrent = stage && _formulaStageSnapshot is not null &&",
            "ReferenceEquals(_formulaStageSnapshot, _inlineStagesData) &&",
            "_formulaRow is { } row && CanEditInlineStage(row, e.Column, out _);",
            "var pending = System.Threading.Volatile.Read(ref _pendingWrites);",
            "var references = EstimateCellFormula.References(editor.Text);",
            "? _scopedCellBurst is not null || pending != 0",
            ": _scopedCellBurst is null && pending != 0",
            "return false;",
            "!ScopedEstimateFormulaPickCurrent(pick)",
            "return false;",
            "values.Add(index, pick.Value);",
            "EstimateCellFormula.ResolveInput(editor.Text, values, stage: false)",
            "EstimateCellFormula.ResolveCommit(editor.Text, values,",
            "_formulaRevision, stageCurrent ? _formulaStageSnapshot!.Revision : _serverRevision,",
            "_serverConflict || stage && !stageCurrent, stageCurrent ? 0 : pending, stage);",
            "if (resolved.Input is null)",
            "return false;",
            "if (scoped) scopedInput = resolved.Input;");
        // The extra FIFO argument cannot authorize a different projected
        // group, member, publication, editor context or native owner.
        var groupOwner=formula[formula.IndexOf("private bool EstimateGroupFifoOwnerCurrent(",StringComparison.Ordinal)..
            formula.IndexOf("private void BeginEstimateFormulaEdit(",StringComparison.Ordinal)];
        AssertOrdered(groupOwner,"ReferenceEquals(owner.Document,_estimate)", "ReferenceEquals(owner.Native,_scopedCells)",
            "ReferenceEquals(owner.Identity,_scopedEstimateIdentity)", "ReferenceEquals(owner.Source,EstimateGrid.ItemsSource)",
            "owner.Visit==_scopedEstimateVisit", "owner.Nonce==_scopedReadNonce && owner.Session==_scopedSession && owner.Connection==_sqlConnectionString",
            "ReferenceEquals(owner.Cursor,_scopedCursor)", "owner.ProjectionVersion==EstimateGridRowUpdates.PublicationVersionFor(EstimateGrid)",
            "owner.Row.GroupMemberIds.SequenceEqual(owner.Ids)", "GridSelectionScope.IsCurrentRow(EstimateGrid,owner.Row)",
            "edit.GroupFifo is {} owner && EstimateGroupFifoOwnerCurrent(owner)", "ReferenceEquals(owner.Row,edit.Row)",
            "ReferenceEquals(owner.Column,edit.Column)", "ReferenceEquals(owner.Ids,edit.Ids)",
            "ReferenceEquals(edit.Editor.DataContext,edit.Row)", "edit.Contract==_contractId");
        var pickGuard = formula[formula.IndexOf("private bool ScopedEstimateFormulaPickCurrent(", StringComparison.Ordinal)..
            formula.IndexOf("private decimal? ReadEstimateFormulaValue(", StringComparison.Ordinal)];
        AssertOrdered(pickGuard, "!ReferenceEquals(saved.Cursor, current.Cursor)",
            "!ReferenceEquals(saved.Number, current.Number)",
            "!ReferenceEquals(saved.StageSnapshot, current.StageSnapshot)",
            "!ReferenceEquals(saved.StageRow, current.StageRow)", "return false;",
            "ReadEstimateFormulaValue(pick.Row, pick.Column) == pick.Value");
        var scopedCells = Source("EstimateView.ScopedCells.cs");
        AssertOrdered(scopedCells,
            "private bool ScopedCellBurstCurrent(",
            "ReferenceEquals(burst, _scopedCellBurst) && ReferenceEquals(burst.Document, _estimate)",
            "ReferenceEquals(burst.Cursor, _scopedCursor) && burst.Nonce == _scopedReadNonce",
            "burst.Connection == _sqlConnectionString",
            "Volatile.Read(ref _pendingWrites) == (burst.Running ? 1 : 0)",
            "? CrossTabNoteEditor(burst,row,row.Id,field,\"estimate\") is not null || SameGroupQuantityEditorReady(burst,row,field) || (ScopedCellBurstCurrent(burst) || PendingMaterialPurchaseForEstimatePrice(burst, row, field) is not null || WarmEstimateTarget(burst,row,field) is not null)",
            "!row.IsGroup && IsScopedBurstField(field)",
            "!burst.Pending.Contains((row.Id, field))");
        var accept = scopedCells[scopedCells.IndexOf("private bool AcceptScopedCellBurst(", StringComparison.Ordinal)..
            scopedCells.IndexOf("private async Task CollectScopedCellReceiptsAsync(", StringComparison.Ordinal)];
        AssertOrdered(accept, "!ScopedCellInputReady(document, row, field)",
            "!ScopedQueueIntentCurrent(prepared, _sqlConnectionString, nonce, cursor.ProtocolEpoch)",
            "reservation = _scopedOrder.Reserve();", "queue.EnqueueScoped(prepared, reservation);",
            "burst.Accepted.Add(", "burst.Pending.Add((id, field));");
        Assert.Contains("TryGetInlineStageDisplayRow(row.Id, out var source)", formula);
        Assert.Contains("_stageReadbackRequired || Volatile.Read(ref _pendingWrites) > 0", reload);
        AssertOrdered(reload, "if (_stageReadbackRequired)", "var stageReadback = await RefreshInlineStagesAsync();",
            "if (!PublicationCurrent()) return;", "if (!stageReadback)", "_saveAwaitingReadback = true;",
            "return;", "_stageReadbackRequired = false;", "RefreshInlineStagesSelectionButtons();");
        Assert.Contains("card.Amount.Text = \"Итого: сверка…\"", cards);
        Assert.Contains("по ценам КП:", cards);
        Assert.DoesNotContain("ApplyFilter();", queue); // ordinary typing must not reset ItemsSource
    }

    [Fact]
    public void SuccessfulMoveRetainsReservationThroughInterruptibleReadback()
    {
        var move = Source("EstimateView.BatchMove.cs");
        var reload = Source("EstimateView.xaml.cs");
        Assert.Contains("(!_refreshing || _moveOwnedReadback)", move);
        Assert.Contains("await ReloadDocumentAsync(ownedMoveReadback: true);", move);
        Assert.Contains("if (_queuedMoveSteps.Count > 0) continue;", move);
        Assert.Contains("_reloadGate.NextRequest();", move);
        Assert.Contains("_reloadCancellation?.Cancel();", move);
        Assert.True(move.IndexOf("_queuedMoveSteps.Enqueue(new(step,", StringComparison.Ordinal) <
            move.IndexOf("_reloadCancellation?.Cancel();", StringComparison.Ordinal));
        Assert.Contains("if (_moveOwnedReadback && !ownedMoveReadback)", reload);
        Assert.Contains("_reloadTimer.Start(); // preserve a separately requested refresh", reload);
        Assert.Contains("if (ownedMoveReadback && !_moveOwnedReadback) return;", reload);
        Assert.Contains("Volatile.Read(ref _pendingWrites) != (ownedMoveReadback ? 1 : 0)", reload);
        Assert.Contains("await WaitForMoveReadbackInputAsync(token);", reload);
        Assert.Contains("await picker.Completion.Task.WaitAsync(token);", move);
        Assert.Contains("await gesture.Task.WaitAsync(token);", move);
        Assert.Contains("_reloadGate.CanApplyMoveReadback(request,", reload);
        Assert.Contains("_queuedMoveSteps.Count, _moveOwnedReadback && _moveReadbackPending", reload);
        Assert.Contains("readbackAccepted = !_moveReadbackPending && !_saveAwaitingReadback;", move);
        Assert.True(move.IndexOf("await ReloadDocumentAsync(ownedMoveReadback: true);", StringComparison.Ordinal) <
            move.IndexOf("if (acquired) _writeLock.Release();", StringComparison.Ordinal));
        Assert.Contains("if (!readbackAccepted)", move);
        Assert.Contains("DetachSaveCloseGuard();", move);
    }

    [Fact]
    public void QueuedMovePickersPinPreviewUntilMenuOrDialogFinishes()
    {
        var move = Source("EstimateView.BatchMove.cs");
        var menu = Source("EstimateView.TemporaryView.cs");
        var section = Source("EstimateView.SectionOrder.cs");
        var positions = Source("EstimateView.Sections.cs");
        Assert.Contains("TaskCreationOptions.RunContinuationsAsynchronously", move);
        Assert.Contains("ReferenceEquals(picker.Preview, _movePreview)", move);
        Assert.Contains("await picker.Completion.Task;", move);
        Assert.Contains("_movePickerLease?.Dispose();", move);
        Assert.Contains("IsMovePickerPinned || !CanQueueMovePlacement", move);
        Assert.Contains("OpenQueuedMoveContextMenu(e, selected);", menu);
        Assert.Contains("menu.Closed += (_, _) => Dispatcher.BeginInvoke", menu);
        Assert.Contains("lease.Dispose();", menu);
        Assert.Contains("run();", menu);
        Assert.Contains("!ReferenceEquals(preview, _movePreview)", menu);
        Assert.Contains("using var lease = PinMovePicker();", section);
        Assert.Contains("using var lease = PinMovePicker();", positions);
        Assert.Contains("!ReferenceEquals(preview, _movePreview)", section);
        Assert.Contains("!ReferenceEquals(preview, _movePreview)", positions);
        Assert.Contains("QueueMovePlacement(preview, step, revealSection: row.Source.SystemId)", section);
        Assert.Contains("QueueMovePlacement(preview, step)", positions);
        Assert.Contains("allowFollowupSteps: true", section);
        Assert.Contains("allowFollowupSteps: true", positions);
        Assert.Contains("!IsMovePickerPinned && DragSelectionCurrent(selection)", Source("EstimateView.Undo.cs"));
        Assert.Contains("private bool CanDragEstimate => !IsMovePickerPinned &&", Source("EstimateView.DragDrop.cs"));
    }

    [Fact]
    public void StructuralGateKeepsOriginalRevisionAndNeverRetargetsSelection()
    {
        var queue = Source("EstimateView.MutationQueue.cs");
        Assert.Equal(2, queue.Split("!CommandWriteCurrent(snapshot, revision) ||").Length - 1);
        Assert.Contains("var revision = _serverRevision;", queue);
        Assert.Contains("!targetCurrent()", queue);
        var drag = Source("EstimateView.DragDrop.cs");
        Assert.Contains("!CommandWriteCurrent(snapshot, source.Revision)", drag);
        Assert.Contains("await MoveSectionWithPreviewAsync(snapshot, source.Revision", drag);
        Assert.Contains("selected[0].Source.SystemId != source.Ids[0]", drag);
        var sections = Source("EstimateView.SectionOrder.cs");
        Assert.Contains("CommandSelectionCurrent(new[] { row })", sections);
        Assert.Contains("EstimateMovePreview.TryCreateSection(snapshot, sectionId, targetParent, after", sections);
        Assert.Contains("await RunMovePreviewAsync(snapshot, revision, preview, moneyPending,", sections);
        Assert.Contains("sectionId, parent, after, revision", sections);
        Assert.Contains("sectionId, after, revision", sections);
        Assert.Contains("EstimateDragPlan.SectionJumpChoices(sections, sectionId)", sections);
        Assert.Contains("if (picker.ShowDialog() != true || picker.SelectedSectionId is not long choice) return;", sections);
        Assert.Contains("!CommandWriteCurrent(snapshot, revision) || !CanAppendImport(revision)", sections);
        Assert.Contains("var after = choice == 0 ? (long?)null : choice;", sections);
        Assert.Contains("if (!choices.Any(c => c.AfterId == after)) return;", sections);
        Assert.Contains("revealSection: true", sections);
        Assert.Contains("Add(\"Переместить раздел…\"", Source("EstimateView.TemporaryView.cs"));
        var move = Source("EstimateView.BatchMove.cs");
        Assert.Contains("AttachSaveCloseGuard();", move);
        Assert.Contains("revision != _serverRevision || revision != _publishedEstimateRevision", move);
        Assert.Contains("failure = attempted ? \"Перенос не подтверждён: \"", move);
        Assert.Contains("if (!attempted)", move);
        Assert.Contains("await ReloadDocumentAsync();", move);
        Assert.Contains("await MoveSinglePositionWithPreviewAsync(row, direction);", Source("EstimateView.Sections.cs"));
        Assert.Contains("EstimateMovePreview.TryCreateComponentStep(snapshot, positionId, direction)", move);
        Assert.Contains("_sqlConnectionString, _contractId, systemId, positionId, direction, revision", move);
        Assert.Contains("await RunMovePreviewAsync(snapshot, revision, preview, false, systemId,", move);
        Assert.Contains("if (_moveReadbackPending && TryQueueMoveStep(direction)) return;", Source("EstimateView.Sections.cs"));
        Assert.Contains("EstimateMovePreview.TryPlanArrowStep(current,", move);
        Assert.Contains("PublishMovePreview(step.Preview, priorMoneyPending || step.ChangesMoneyOwner,", move);
        Assert.Contains("_queuedMoveSteps.Enqueue(new(step, _moveMoneyPending, _moveAutoExpandedSections.ToHashSet()))", move);
        Assert.Contains("RestoreMoveExpansions(priorExpanded)", move);
        Assert.Contains("PublishMovePreview(current, priorMoneyPending, 0)", move);
        Assert.Contains("old.IsAmountPending == amountPending", move);
        Assert.Contains("СМР · сверка…", move);
        Assert.Contains("confirmedMoneyPending = moneyPending;", move);
        Assert.Contains("confirmedMoneyPending = pending.MoneyPending;", move);
        Assert.Contains("confirmedExpanded = pending.Expanded;", move);
        Assert.Contains("RestoreMoveExpansions(confirmedExpanded)", move);
        Assert.Contains("else if (restoreMoney && _estimate is { } confirmed)", move);
        Assert.Contains("allowCrossSystem: !_inlineStagesOn && !_doc.IsStage", drag);
        Assert.Contains("allowReparent: !_inlineStagesOn && !_doc.IsStage", drag);
        Assert.Contains("if (!_queuedMoveSteps.TryPeek(out _))", move);
        Assert.Contains("await gesture.Task;", move);
        Assert.Contains("ReferenceEquals(draggedPreview, _movePreview)", move);
        Assert.Contains("QueueDragPlacement(preview, source, destination)", drag);
        Assert.Contains("ReferenceEquals(data.Preview, _movePreview)", drag);
        Assert.Contains("data.Revision == _publishedEstimateRevision", drag);
        Assert.Contains("completion?.TrySetResult(true);", drag);
        Assert.Contains("var rows = DragRows;", drag);
        Assert.Contains("EstimateMovePreview.TryPlanPositionPlacement(preview, source.Ids,", drag);
        Assert.Contains("EstimateMovePreview.TryPlanSectionPlacement(preview, source.Ids[0],", drag);
        Assert.Contains("QueueMovePlacement(preview, step)", drag);
        Assert.Contains("allowFollowupSteps: true", drag);
        Assert.True(move.IndexOf("!ReferenceEquals(snapshot, _estimate) || !MoveSequenceContextCurrent()", StringComparison.Ordinal) <
            move.IndexOf("var pending = _queuedMoveSteps.Dequeue();", StringComparison.Ordinal));
        Assert.Contains("var expectedRevision = _serverRevision;", move);
        Assert.Contains("WriteQueuedArrowStep(pending.Step, expectedRevision)", move);
        Assert.Contains("EstimateMovePreview.PositionsArrowStep p => SqlServerDatabase.DragPositions(", move);
        Assert.Contains("EstimateMovePreview.ComponentArrowStep p => SqlServerDatabase.MovePosition(", move);
        Assert.Contains("SqlServerDatabase.DragSubsection(_sqlConnectionString, _contractId,", move);
        Assert.Contains("EstimateMovePreview.SectionArrowStep p => SqlServerDatabase.DragSystem(", move);
        Assert.Contains("allowFollowupSteps: row.IsSub", move);
        Assert.Contains("allowFollowupSteps: true", sections);
        Assert.Contains("var index = _movePreviewIndex ?? RowViewIndex;", move);
        Assert.Contains("confirmedPreview = pending.Step.Preview;", move);
        Assert.Contains("PublishMovePreview(confirmedPreview, confirmedMoneyPending, 0)", move);
        Assert.Contains("_queuedMoveSteps.Clear();", move);
        Assert.Contains("if (acquired) _writeLock.Release();", move);
        var spec = Source("EstimateView.SpecificationUpdate.cs");
        Assert.Contains("bool TargetCurrent() => _isKp && !_doc.IsStage && !_doc.StageRest", spec);
        Assert.Contains("ReferenceEquals(document, _doc) && CommandWriteCurrent(snapshot, revision)", spec);
        Assert.Contains("plan.ContractId != _contractId || !sameDocument", spec);
        Assert.Contains("baseline.MatchesDocument(plan.DocumentBaseline)", spec);
        Assert.Contains("expected => expected == revision", spec);
        Assert.Contains("Актуализация подтверждена. Выполняется сверка…\", TargetCurrent,", spec);
    }

    [Fact]
    public void EmptyScopedStageBatchRequestsAuthoritativeRefreshWithoutWriting()
    {
        var source = Source("EstimateView.InlineStages.Batch.cs");
        var first = source.IndexOf("if (preview.Count == 0)", StringComparison.Ordinal);
        Assert.True(first >= 0);
        var last = source.IndexOf("if (preview.Any", first, StringComparison.Ordinal);
        Assert.True(last > first);
        var empty = source[first..last];
        Assert.Contains("_scopedReadNonce is not null && ScopedStageReady(data)", empty);
        Assert.Contains("ReferenceEquals(data, _inlineStagesData)", empty);
        Assert.Contains("SelectedStageSourceIds().SequenceEqual(selected)", empty);
        Assert.Contains("RequestRefresh();", empty);
        Assert.DoesNotContain("SubmitScopedStage", empty);
        Assert.DoesNotContain("ChangeSelected", empty);

        var scoped = Source("EstimateView.ScopedStages.cs");
        var selected = scoped[scoped.IndexOf("private async Task RunScopedStageBatchAsync", StringComparison.Ordinal)..];
        var capture = selected.IndexOf("CaptureOwnedSelectionAsync(", StringComparison.Ordinal);
        var plan = selected.IndexOf("CreateBatchOwnedSchema32(", StringComparison.Ordinal);
        var noOp = selected.IndexOf("if (command is null) { RequestRefresh(); return; }", StringComparison.Ordinal);
        var confirm = selected.IndexOf("if (!confirm()", StringComparison.Ordinal);
        var guard = selected.IndexOf("|| !Current()) return;", confirm, StringComparison.Ordinal);
        var submit = selected.IndexOf("await SubmitScopedStageAsync(", StringComparison.Ordinal);
        Assert.True(capture >= 0 && plan > capture && noOp > plan && confirm > noOp && guard > confirm && submit > guard);
        Assert.Contains("SelectedStageSourceIds().SequenceEqual(selected)", selected[..plan]);
        Assert.Contains("CaptureScopedStageOwner(snapshot, nonce)", selected[..plan]);
        var owner = scoped[scoped.IndexOf("private Func<bool> CaptureScopedStageOwner", StringComparison.Ordinal)..
            scoped.IndexOf("private static bool IsScopedStageCommand", StringComparison.Ordinal)];
        Assert.Contains("_scopedSession == session", owner);
        Assert.Contains("ReferenceEquals(estimate, _estimate)", owner);
        Assert.Contains("CanRunInlineStageCommand(snapshot)", owner);
        Assert.Contains("await PrepareScopedStageBatchAsync", selected[..plan]);
        Assert.Contains("if (!Current())", selected[plan..noOp]);
        Assert.DoesNotContain("CaptureOwnedSelectionAsync(", selected[confirm..submit]);

        var whole = scoped[scoped.IndexOf("else if (action is \"put\" or \"clear\")", StringComparison.Ordinal)..];
        capture = whole.IndexOf("CaptureOwnedSelectionAsync(", StringComparison.Ordinal);
        plan = whole.IndexOf("CreateClearOwnedSchema32(", StringComparison.Ordinal);
        confirm = whole.IndexOf("if (!ConfirmStageCommand(", StringComparison.Ordinal);
        guard = whole.IndexOf("if (!Current())", confirm, StringComparison.Ordinal);
        submit = whole.IndexOf("await SubmitScopedStageAsync(", StringComparison.Ordinal);
        Assert.True(capture >= 0 && plan > capture && confirm > plan && guard > confirm && submit > guard);
        Assert.DoesNotContain("CaptureOwnedSelectionAsync(", whole[confirm..submit]);
        Assert.Contains("await PrepareScopedStageBatchAsync", whole[..plan]);
        Assert.Contains("if (!Current())", whole[plan..confirm]);
        Assert.Contains("if (!Current())", whole[guard..submit]);
        Assert.Contains("Task.Run<SqlWritePreparedCommand?>(() =>", scoped);
        Assert.Contains("return command is null ? null : SqlWriteExecutor.Prepare(command.Intent, command);", scoped);

        var owned = source.IndexOf("await RunScopedStageBatchAsync(data, action, stageId, selected, Confirm);", StringComparison.Ordinal);
        var legacyConfirm = source.IndexOf("if (!Confirm()) return;", StringComparison.Ordinal);
        Assert.True(owned >= 0 && legacyConfirm > owned);
    }
}
