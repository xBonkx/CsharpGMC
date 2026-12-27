namespace GmcSmeta.Core.Tests;

public sealed class ScopedStageSourceOwnershipTests
{
    [Fact]
    public void ScopedCellAllocationChecksCurrentEditablePageBeforeCaptureAndFifoAdmission()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.ScopedStages.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var drain = source[source.IndexOf("private async Task DrainScopedStageCellsAsync", StringComparison.Ordinal)..
            source.IndexOf("private async Task RunScopedStageBatchAsync", StringComparison.Ordinal)];
        var capture = drain.IndexOf("CaptureOwnedSchema32Async(", StringComparison.Ordinal);
        Assert.True(capture > 0);
        Assert.Contains("if (!Current())", drain[..capture]);
        Assert.Contains("StageCellContextCurrent(session)", drain[..capture]);
        Assert.Contains("!_doc.IsKpArchived", drain[..capture]);
        Assert.Contains("main.IsCurrentEstimatePage(_contractId, _objectId, this)", drain[..capture]);
        Assert.Contains("if (!Current() || original.Group.Epoch != epoch", drain[capture..]);
        Assert.Contains("original.Group.ObjectId != objectId", drain[capture..]);
        Assert.Contains("DispatchScopedEstimateAsync(prepared, connection, nonce, epoch, Current)", drain[capture..]);
    }

    [Fact]
    public void InPlaceQuantityAndFormulaCheckSectionTopologyBeforeDmlAndBeforeReceipt()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlStageAllocationCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var witness = source.IndexOf("var inPlaceSections = inputs.Where(x => !Removes(x)", StringComparison.Ordinal);
        var dml = source.IndexOf("SqlServerStages.ApplyScopedAllocations(", StringComparison.Ordinal);
        var preDml = source.LastIndexOf("Evidence(current, current.Rows[i]", dml, StringComparison.Ordinal);
        var postDml = source.IndexOf("!PreservesSectionEdges(InPlaceSectionEvidence(current, before, input)", dml, StringComparison.Ordinal);
        var receipt = source.IndexOf("var receipt = new SqlWriteReceipt", dml, StringComparison.Ordinal);
        Assert.True(witness >= 0 && preDml > witness && dml > preDml && postDml > dml && receipt > postDml);
        Assert.Contains("inPlaceSections.Length == 0 ? SqlActSignatureCommand.Digest(existing)", source[witness..preDml]);
        Assert.Contains("dp.contract_id=sy.contract_id", source);
        Assert.Contains("dp.stage_sys_src=sp.id", source);
        Assert.Contains("destinationSection.Id != d[0].SystemId", source);
        Assert.Contains("sourceSection.Id != a[0].SystemId", source);
        Assert.Contains("r.GetInt32(r.FieldCount - 1) != 1", source);
        Assert.Contains("new object?[r.FieldCount - 5]", source);
        Assert.Contains("var byStage = quantities.ToDictionary(q => q.Stage)", source);
        var physical = source.IndexOf("VerifyScopedRemovedAllocationRows(conn, tx, removedPhysicalIds);",
            postDml, StringComparison.Ordinal);
        Assert.True(physical > postDml && receipt > physical);
        Assert.Contains("VerifyScopedRemovedAllocationRows(conn, tx, removedPhysicalIds, token)", source);
        Assert.Contains("batch.SelectMany(cell => cell.RemovedPhysicalIds).Distinct().ToArray()", source);
        Assert.Contains("!MatchesReceiptIdentity(before[input.SourceId], row, input,", source);
        Assert.Contains("OPTION(MAXRECURSION 128)", source);
        Assert.Contains("Path = SectionPathEvidence(snapshot, x.StageId, sourceSystem, pathDigests)", source);
        Assert.Contains("GroupEvidence(current, pruneSections) != GroupEvidence(original, pruneSections)", source);
        var transition = source.IndexOf("var removedSections = VerifySectionTransitions(current, after, inputs, pruneSections, createdSections);",
            postDml, StringComparison.Ordinal);
        var sectionAbsence = source.IndexOf("VerifyScopedRemovedAllocationSections(conn, tx, removedSections);",
            transition, StringComparison.Ordinal);
        Assert.True(transition > postDml && sectionAbsence > transition && receipt > sectionAbsence);
        Assert.Contains("var prune = PlanOwnedSectionUndo(original, after, inputs);", source);
        var inverseStart = source.IndexOf("internal SqlStageAllocationCommand CreateInverse", StringComparison.Ordinal);
        Assert.True(inverseStart > receipt);
        var inverse = source[inverseStart..];
        Assert.Contains("SqlWriteUndoStep.FromConfirmed(owner, Intent, result).CreateInverse", inverse);
        Assert.Contains("var after = confirmedReadback ?? throw", inverse);
        Assert.Contains("after with { Rows = after.Rows.Where", inverse);
        Assert.Contains("!command.Intent.Changes.SequenceEqual(inverse.Changes)", inverse);
        Assert.DoesNotContain("CaptureOwned", inverse);
        Assert.Contains("removal.Contains(p.Key) ? p.Value : p.Value.Select(n => n with { CopyDigest = \"\" })", source);
        Assert.Contains("next.CopyDigest != previous.CopyDigest", source);
        Assert.Contains("Изменены чужие распределения.", source);
        Assert.Contains("confirmedRemovedSections ?? pruneSections.Select(s => s.Section.Id).ToArray()", source);
        Assert.Contains("batch.SelectMany(cell => cell.RemovedPhysicalSectionIds).Distinct().ToArray()", source);
        Assert.Contains("!MatchesReadbackSectionEdges(current, SectionEdges)", source);

        var bulk = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db",
            "SqlServerStages.ScopedAllocation.cs"));
        var apply = bulk.IndexOf("DeleteScopedAllocationBatch(conn, tx, edits);", StringComparison.Ordinal);
        var audit = bulk.IndexOf("SqlServerDatabase.LogPositionChanges", StringComparison.Ordinal);
        var refresh = bulk.IndexOf("RefreshAllocationMoneyAndRest", StringComparison.Ordinal);
        Assert.True(apply >= 0 && audit > apply && refresh > audit);
        var inline = bulk.IndexOf("DeleteScopedAllocationBatch(conn, tx, [edit]);", StringComparison.Ordinal);
        var inlinePrune = bulk.IndexOf("DropScopedEmptySystem(conn, tx, fullId, stageId, prior.SystemId);",
            StringComparison.Ordinal);
        var positive = bulk.IndexOf("SetQtyCore(conn, tx, stageId, fullId", StringComparison.Ordinal);
        Assert.True(inline > apply && inlinePrune > inline && positive > inlinePrune && audit > positive);
        Assert.Contains("if (SqlStageAllocationCommand.Removes(input))", bulk);
        Assert.Contains("if (!SqlStageAllocationCommand.Removes(edit.Input))", bulk);
        Assert.Contains("if (input.Inline)", bulk[inline..inlinePrune]);
        Assert.DoesNotContain("RequireNoAllocationCascade(", bulk);
        Assert.DoesNotContain("DropStageRow(", bulk);
        var prune = bulk.IndexOf("PruneOwnedAllocationSections(conn, tx, fullId, prune);", StringComparison.Ordinal);
        Assert.True(prune > audit && refresh > prune);
        Assert.Contains("Owned section contains peer rows or links", bulk);
        Assert.Contains("WHILE @depth>=0", bulk);
        Assert.Contains("IF @@ROWCOUNT<>@wanted", bulk);
        Assert.Contains("AND DATALENGTH(sy.source_num)=0", bulk);
        Assert.Contains("AND (sy.smr_amount=m.amount OR sy.smr_amount IS NULL AND m.amount IS NULL)", bulk);
        Assert.Contains("referenced_object_id=OBJECT_ID(N'dbo.systems') AND delete_referential_action<>0", bulk);
        var proof = bulk.IndexOf("Stage deletion row ownership changed", StringComparison.Ordinal);
        var deps = bulk.IndexOf("Stage deletion has dependent data", StringComparison.Ordinal);
        var fk = bulk.IndexOf("Unexpected stage foreign-key cascade", StringComparison.Ordinal);
        var children = bulk.IndexOf("DELETE p FROM dbo.positions p JOIN @members m", StringComparison.Ordinal);
        var parents = bulk.IndexOf("DELETE p FROM dbo.positions p JOIN @members m", children + 1, StringComparison.Ordinal);
        Assert.True(proof >= 0 && deps > proof && fk > deps && children > fk && parents > children);
        Assert.Contains("IF @@ROWCOUNT<>@children", bulk);
        Assert.Contains("IF @@ROWCOUNT<>(@expected-@children)", bulk);
        Assert.Contains("SqlDbType.Xml", bulk);
        Assert.Contains("d.id=p.id", bulk);
        Assert.Contains("d.id=p.stage_src", bulk);
        Assert.DoesNotContain("DELETE FROM dbo.procurement", bulk);
        Assert.DoesNotContain("DELETE FROM dbo.movements", bulk);
        Assert.DoesNotContain("DELETE FROM dbo.shipment_lines", bulk);
    }

    [Fact]
    public void SameQuantityWithChangedDisplayedFormulaIsRejectedBeforeQueueing()
    {
        const string relative="src/GmcSmeta.App/EstimateView.ScopedStages.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative))) root=root.Parent;
        Assert.NotNull(root);
        var scoped=File.ReadAllText(Path.Combine(root!.FullName,relative));
        Assert.Contains("string.Equals(n.RawFormulas ?? \"\", row.Formulas, StringComparison.Ordinal)", scoped);
        var capture = scoped.IndexOf("var original = await SqlStageAllocationCommand.CaptureOwnedSchema32Async(", StringComparison.Ordinal);
        var exact = scoped.IndexOf("!MatchesFrozenStageSource(edit, original)", capture, StringComparison.Ordinal);
        var enqueue = scoped.IndexOf("await DispatchScopedEstimateAsync(prepared, connection, nonce, epoch, Current)", exact, StringComparison.Ordinal);
        Assert.True(capture >= 0 && exact > capture && enqueue > exact);

        // Bulk and whole-stage actions use the same graph matcher as a cell.
        Assert.Contains("MatchesStageSourceGraph(shown, original.Rows[0].Source)", scoped);
        Assert.Contains("original.Rows.SelectMany(r => r.Source)", scoped);
        Assert.Contains("roots.Contains(r.ParentPositionId ?? r.Id)", scoped);
        Assert.Contains("!byId.Remove(row.Id, out var n)", scoped);
        Assert.Contains("return byId.Count == 0;", scoped);
        Assert.Equal(3, scoped.Split("!MatchesScopedBatchSource(original)").Length - 1);
        var transfer=scoped.LastIndexOf("var original=await SqlStageAllocationCommand.CaptureOwnedSelectionAsync",StringComparison.Ordinal);
        var transferProof=scoped.IndexOf("!MatchesScopedBatchSource(original)",transfer,StringComparison.Ordinal);
        var transferPrepare=scoped.IndexOf("CreateTransferOwnedSchema32",transferProof,StringComparison.Ordinal);
        var transferSubmit=scoped.IndexOf("await SubmitScopedEstimateAsync(prepared",transferPrepare,StringComparison.Ordinal);
        Assert.True(transfer>=0 && transferProof>transfer && transferPrepare>transferProof && transferSubmit>transferPrepare);
        Assert.Contains("data.Cursor.IsCompletedContinuationOf(floor)", scoped);
        Assert.Contains("cursor.IsCompletedContinuationOf(_scopedCursor)", scoped);
        Assert.Contains("shown.PerStage.Length != snapshot.Stages.Count", scoped);
        Assert.Contains("shown.StageFormulas.Count != snapshot.Stages.Count", scoped);
        Assert.Contains("if (remaining != shown.Rest) return false;", scoped);
        Assert.Contains("var targetStages = original.TargetStages.ToHashSet()", scoped);
        Assert.Contains("displayed: session.Snapshot.ScopedCursor", scoped);
        Assert.Equal(2, scoped.Split("displayed: snapshot.ScopedCursor").Length - 1);
        Assert.Contains("displayed:snapshot.ScopedCursor",scoped[transfer..transferProof]);
        var queue=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","EstimateView.InlineStages.Queue.cs"));
        Assert.Contains("cursor.IsCompletedContinuationOf(_scopedCursor)",queue);
        var command=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlStageAllocationCommand.cs"));
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed)",command);
    }

    [Fact]
    public void StageModalRevalidatesItsLaunchOwnerBeforePreparingOrSubmitting()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.ScopedStages.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var owner = source[source.IndexOf("private Func<bool> CaptureScopedStageOwner", StringComparison.Ordinal)..
            source.IndexOf("private static bool IsScopedStageCommand", StringComparison.Ordinal)];
        foreach (var witness in new[] { "_inlineStagesVersion == version", "_scopedSession == session",
            "visits == (_materialsFeedVisit, _summaryFeedVisit, _totalsFeedVisit)",
            "_scopedReadNonce == nonce", "_sqlConnectionString == connection", "_contractId == contract",
            "ReferenceEquals(estimate, _estimate)", "ReferenceEquals(cursor, _scopedCursor)",
            "ReferenceEquals(observed, _scopedStageObservedCursor)", "ReferenceEquals(feed, _scopedFeedCursor)",
            "CanRunInlineStageCommand(snapshot)" })
            Assert.Contains(witness, owner);
        var action = source[source.IndexOf("private async Task InvokeScopedStageActionAsync", StringComparison.Ordinal)..
            source.IndexOf("private static bool MatchesFrozenStageSource", StringComparison.Ordinal)];
        foreach (var pair in new[] { ("dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Value)", "SqlStageRenameCommand.CreateOwnedSchema32"),
            ("var dialog = new StageMoneyDialog", "SqlStageTargetCommand.CreateMoneyOwnedSchema32"),
            ("var dialog = new StageSystemsMoneyDialog", "SqlStageTargetCommand.CreateSystemsOwnedSchema32"),
            ("if (!ConfirmStageCommand(stage.Rest", "SqlStageDeleteCommand.CreateOwnedSchema32") })
        {
            var start = action.IndexOf(pair.Item1, StringComparison.Ordinal);
            var end = action.IndexOf(pair.Item2, start, StringComparison.Ordinal);
            Assert.Contains("if (!Current()) return;", action[start..end]);
        }
        Assert.Contains("data.Cursor.IsCompletedContinuationOf(displayed)", action);
        var batch = source[source.IndexOf("private async Task RunScopedStageBatchAsync", StringComparison.Ordinal)..
            source.IndexOf("// Hashing and scope preparation", StringComparison.Ordinal)];
        Assert.Contains("SelectedStageSourceIds().SequenceEqual(selected)", batch);
        Assert.Contains("if (!confirm() || !Current()) return;", batch);
        Assert.Contains("current: Current", action);
        Assert.Contains("current: Current", batch);
    }

    [Fact]
    public void ScopedEstimateTrashObservesOwnerAcrossModalWithoutRequiringInlineStages()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.ScopedStages.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var open = source.IndexOf("internal async Task OpenScopedStageTrashAsync", StringComparison.Ordinal);
        Assert.True(open >= 0);
        var end = source.IndexOf("private bool CanReverseScopedConditionalHistory", open, StringComparison.Ordinal);
        Assert.True(end > open);
        var modal = source[open..end];
        var track = modal.IndexOf("Unloaded += RetireOwner;", StringComparison.Ordinal);
        var show = modal.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        var untrack = modal.IndexOf("Unloaded -= RetireOwner;", StringComparison.Ordinal);
        var guard = modal.IndexOf("if (!owner()) return;", untrack, StringComparison.Ordinal);
        var prepare = modal.IndexOf("SqlTrashForgetCommand.CreateOwnedSchema32", StringComparison.Ordinal);
        Assert.True(track >= 0 && show > track && untrack > show && guard > untrack && prepare > guard);
        Assert.Contains("CaptureScopedStageOwner(null, nonce)", modal[..show]);
        Assert.Contains("IsVisibleChanged += RetireVisibility", modal[..show]);
        Assert.Contains("IsVisibleChanged -= RetireVisibility", modal[show..guard]);
        Assert.Contains("!retired && launchOwner() && CanTransferDocument", modal[..show]);
        var floor = modal.IndexOf("var floor = SqlFeedSnapshot.RequireRecoveryBasis(cursor, _scopedFeedCursor);", StringComparison.Ordinal);
        var dialog = modal.IndexOf("new TrashWindow(_sqlConnectionString, nonce, 0, cursor.ProtocolEpoch,", StringComparison.Ordinal);
        Assert.True(floor >= 0 && dialog > floor && show > dialog);
        Assert.Contains("floor = SqlFeedSnapshot.RequireRecoveryBasis(floor, _scopedStageObservedCursor);", modal[floor..dialog]);
        Assert.Contains("scopedReadCurrent: owner, scopedReadFloor: floor", modal[dialog..show]);
        foreach (var selection in new[] { "nonce, discard", "nonce, standalone", "nonce, original" })
            Assert.Contains(selection + ", Guid.NewGuid(), session)", modal[guard..]);
        Assert.DoesNotContain("DispatchScopedEstimateAsync", modal);
        Assert.Contains("ReferenceEquals(window, Window.GetWindow(this))", source);
    }
}
