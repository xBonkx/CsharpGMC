namespace GmcSmeta.Core.Tests;

public sealed class ScopedStageSourceOwnershipTests
{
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
        var transition = source.IndexOf("var removedSections = VerifySectionTransitions(current, after, inputs, pruneSections);",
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
        var enqueue = scoped.IndexOf("await DispatchScopedEstimateAsync(prepared, connection, nonce, epoch)", exact, StringComparison.Ordinal);
        Assert.True(capture >= 0 && exact > capture && enqueue > exact);

        // Bulk and whole-stage actions use the same graph matcher as a cell.
        Assert.Contains("MatchesStageSourceGraph(shown, original.Rows[0].Source)", scoped);
        Assert.Contains("original.Rows.SelectMany(r => r.Source)", scoped);
        Assert.Contains("roots.Contains(r.ParentPositionId ?? r.Id)", scoped);
        Assert.Contains("!byId.Remove(row.Id, out var n)", scoped);
        Assert.Contains("return byId.Count == 0;", scoped);
        Assert.Equal(2, scoped.Split("!MatchesScopedBatchSource(original)").Length - 1);
        Assert.Contains("data.Cursor.IsCompletedContinuationOf(cursor)", scoped);
        Assert.Contains("cursor.IsCompletedContinuationOf(_scopedCursor)", scoped);
        Assert.Contains("shown.PerStage.Length != snapshot.Stages.Count", scoped);
        Assert.Contains("shown.StageFormulas.Count != snapshot.Stages.Count", scoped);
        Assert.Contains("if (remaining != shown.Rest) return false;", scoped);
        Assert.Contains("var targetStages = original.TargetStages.ToHashSet()", scoped);
        Assert.Contains("displayed: session.Snapshot.ScopedCursor", scoped);
        Assert.Equal(2, scoped.Split("displayed: snapshot.ScopedCursor").Length - 1);
        var queue=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","EstimateView.InlineStages.Queue.cs"));
        Assert.Contains("cursor.IsCompletedContinuationOf(_scopedCursor)",queue);
        var command=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlStageAllocationCommand.cs"));
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed)",command);
    }
}
