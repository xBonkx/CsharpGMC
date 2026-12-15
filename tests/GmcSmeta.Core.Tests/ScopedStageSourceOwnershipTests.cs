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

        var bulk = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db",
            "SqlServerStages.ScopedAllocation.cs"));
        var apply = bulk.IndexOf("DeleteScopedAllocationBatch(conn, tx, edits);", StringComparison.Ordinal);
        var audit = bulk.IndexOf("SqlServerDatabase.LogPositionChanges", StringComparison.Ordinal);
        var refresh = bulk.IndexOf("RefreshAllocationMoneyAndRest", StringComparison.Ordinal);
        Assert.True(apply >= 0 && audit > apply && refresh > audit);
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
        Assert.Contains("displayed: session.Snapshot.ScopedCursor", scoped);
        Assert.Equal(2, scoped.Split("displayed: snapshot.ScopedCursor").Length - 1);
        var queue=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","EstimateView.InlineStages.Queue.cs"));
        Assert.Contains("cursor.IsCompletedContinuationOf(_scopedCursor)",queue);
        var command=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlStageAllocationCommand.cs"));
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed)",command);
    }
}
