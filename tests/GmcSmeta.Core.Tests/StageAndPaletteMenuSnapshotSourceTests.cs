namespace GmcSmeta.Core.Tests;

public sealed class StageAndPaletteMenuSnapshotSourceTests
{
    private static string Read(string project, string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", project)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path));
    }

    [Fact]
    public void StageRowsMenuGuardsAllActionsAgainstChangedSelection()
    {
        var code = Read("GmcSmeta.App", "EstimateView.InlineStages.cs");
        Assert.Contains("ReferenceEquals(snapshot, _inlineStagesData)", code);
        Assert.Contains("!stage.Rest && !stage.Locked && stage.StageSum is null", code);
        Assert.Contains("snapshot.Stages.Any(item => ReferenceEquals(item, stage))", code);
        Assert.Contains("ReferenceEquals(snapshot.Rest, stage)", code);
        Assert.Contains("if (!Allowed()) return;", code);
        Assert.Contains("CanDeleteScopedInlineStage(snapshot, stage)", code);
        var commands = Read("GmcSmeta.App", "EstimateView.InlineStages.Commands.cs");
        Assert.Contains("if (!CanRunInlineStageCommand(snapshot)) return;", commands);
        Assert.Contains("stage is null || stage.Rest || stage.Locked || stage.StageSum is not null", commands);
        Assert.Contains("stage.Id, action, snapshot", code);
    }

    [Fact]
    public void InlineStageNavigationAwaitsRevisionFencedMetadataAndChecksFullIdentity()
    {
        var menu = Read("GmcSmeta.App", "EstimateView.InlineStages.cs");
        Assert.Contains("snapshot.Revision, snapshot.ScopedCursor, CanOpen", menu);
        Assert.Contains("ReferenceEquals(snapshot.Rest, stage)", menu);
        Assert.Contains("!_serverConflict", menu);
        Assert.Contains("snapshot.ScopedCursor is { } stageCursor", menu);
        Assert.Contains("stageCursor.IsCompletedContinuationOf(_scopedCursor)", menu);
        var code = Read("GmcSmeta.App", "MainWindow.SqlServer.cs");
        var start = code.IndexOf("internal async void NavigateToStageEstimate", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = code.IndexOf("private void EditSqlServerContractProperties", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var method = code[start..end];
        Assert.Contains("var loaded = await Task.Run", method);
        var scoped = method.IndexOf("if (nonce is not null)", StringComparison.Ordinal);
        Assert.True(scoped >= 0 && scoped < method.IndexOf("SqlServerDatabase.OpenAsync(connection, token)", StringComparison.Ordinal));
        Assert.Contains("Workspace.ReadScopedObjectNavigation", method);
        var cursorGuard = method.IndexOf("SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, stageCursor)", StringComparison.Ordinal);
        Assert.True(cursorGuard > scoped && cursorGuard < method.IndexOf("Workspace.ReadScopedObjectNavigation", StringComparison.Ordinal));
        Assert.DoesNotContain("cursor.ProtocolEpoch != sourceCursor.ProtocolEpoch", method);
        Assert.Contains("stageCursor?.IsCompletedContinuationOf(sourceCursor) != true", method);
        Assert.Contains("source.ScopedCursor == sourceCursor", method);
        Assert.Contains("PublishScopedObjectRows(owned)", method);
        Assert.Contains("OpenScopedEstimate(target, connection, nonce, rebuildTree: true)", method);
        Assert.Contains("source.ScopedNonce == nonce", method);
        Assert.Contains("await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false) != expectedRevision", method);
        Assert.Contains("if (!Current()) return;", method);
        Assert.Contains("d.StageOf == fullId", method);
        Assert.Contains("d.StageRest == isRest", method);
        Assert.Contains("d.ObjectId == objectId", method);
        Assert.Contains("ReferenceEquals(PageHost.Content, source)", method);
        Assert.DoesNotContain("ReloadAndSelect(objectId);", method);
        Assert.True(method.IndexOf("ApplyNavigationData", StringComparison.Ordinal) <
            method.IndexOf("OpenEstimate(stageId);", StringComparison.Ordinal));
    }

    [Fact]
    public void SupersededStageNavigationCancelsOnlyItsOwnReadAndKeepsTheNewestPublicationFence()
    {
        var code = Read("GmcSmeta.App", "MainWindow.SqlServer.cs");
        var route = code.Split("internal async void NavigateToStageEstimate(")[1]
            .Split("private void EditSqlServerContractProperties(")[0];
        Assert.Contains("if (_startupClosed || !_ready || _serverConn is null", route);
        var preflight = route.IndexOf("!source.CanOpenOwnedFiles(connection, nonce))) return;", StringComparison.Ordinal);
        var request = route.IndexOf("var request = ++_stageNavigationRequest;", StringComparison.Ordinal);
        var register = route.IndexOf("_stageNavigationCancellation = cancellation;", StringComparison.Ordinal);
        var cancel = route.IndexOf("previous?.Cancel();", StringComparison.Ordinal);
        var owned = route.IndexOf("await SqlFeedSnapshot.RunOwnedSchema32Async", StringComparison.Ordinal);
        Assert.True(preflight >= 0 && request > preflight && register > request && cancel > register && owned > cancel);
        Assert.Contains("using var cancellation = new CancellationTokenSource();", route);
        Assert.Contains("var token = cancellation.Token;", route);
        Assert.Contains("bool Current() => !token.IsCancellationRequested", route);
        Assert.Contains("request == _stageNavigationRequest", route);
        Assert.Contains("navigation == _estimateOpenGeneration && dataGeneration == _navigationDataGeneration", route);
        Assert.Matches(@"Workspace\.ReadScopedObjectNavigation\(conn, tx, objectId, stageId, cursor, ct\);\s*\}, token\);\s*if \(!Current\(\)\) return;", route);
        Assert.Contains("await SqlServerDatabase.OpenAsync(connection, token).ConfigureAwait(false)", route);
        Assert.Contains("Workspace.ReadConsistentNavigation(conn, token)", route);
        Assert.Matches(@"return data;\s*\}, token\);\s*if \(!Current\(\)\) return;", route);
        Assert.Contains("catch (OperationCanceledException) when (token.IsCancellationRequested)", route);
        Assert.Matches(@"catch \(Exception ex\)\s*\{\s*if \(!Current\(\)\) return;\s*LogError\(ex\);", route);
        Assert.Contains("if (ReferenceEquals(_stageNavigationCancellation, cancellation)) _stageNavigationCancellation = null;", route);
    }

    [Fact]
    public void InlineStageReadOwnsExactEstimateThroughFinalBinding()
    {
        var code = Read("GmcSmeta.App", "EstimateView.InlineStages.cs");
        var start = code.IndexOf("private async Task<bool> RefreshInlineStagesAsync()", StringComparison.Ordinal);
        var end = code.IndexOf("private static readonly string[] StageTints", start, StringComparison.Ordinal);
        var read = code[start..end];
        Assert.Contains("_estimate is not { } estimate", read);
        Assert.Contains("ReferenceEquals(estimate, _estimate) && nonce == _scopedReadNonce", read);
        Assert.Contains("if (!ReadOwnerCurrent()) return false;", read[..read.IndexOf("var data = nonce", StringComparison.Ordinal)]);
        var continuation = read[read.IndexOf("}, token);", StringComparison.Ordinal)..];
        Assert.Contains("if (!ReadOwnerCurrent()) return false;", continuation[..continuation.IndexOf("published = _inlineStagesData = data", StringComparison.Ordinal)]);
        Assert.Contains("bool Current() => ReadOwnerCurrent() && data.Revision == _serverRevision", continuation);
        Assert.Contains("if (ReadOwnerCurrent())", continuation);
        Assert.Contains("published is not null && ReferenceEquals(published, _inlineStagesData)", continuation);
    }

    [Fact]
    public void LegacyInlineStageChecksServerRevisionBeforePublishingOpenRequest()
    {
        var code = Read("GmcSmeta.App", "MainWindow.SqlServer.cs");
        var start = code.IndexOf("internal async void NavigateToStageEstimate", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = code.IndexOf("private void EditSqlServerContractProperties", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var route = code[start..end];
        var legacy = route[route.IndexOf("var loaded = await Task.Run", StringComparison.Ordinal)..];
        var revisionCheck = "await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false) != expectedRevision";
        var first = legacy.IndexOf(revisionCheck, StringComparison.Ordinal);
        var read = legacy.IndexOf("Workspace.ReadConsistentNavigation(conn, token)", StringComparison.Ordinal);
        var last = legacy.LastIndexOf(revisionCheck, StringComparison.Ordinal);
        Assert.True(first >= 0 && read > first && last > read);
        Assert.Contains("if (!Current()) return;", legacy);
        Assert.Contains("d.StageOf == fullId", legacy);
        Assert.Contains("d.StageRest == isRest", legacy);
        Assert.Contains("OpenEstimate(stageId);", legacy);
    }

    [Fact]
    public void SelectedStageWriterRejectsDuplicateAndForeignIds()
    {
        var code = Read("GmcSmeta.Core", "Db/SqlServerStages.SelectedRows.cs");
        Assert.Contains("ids.Count != sourceIds.Count", code);
        Assert.Contains("selected.Length != ids.Count", code);
        Assert.Contains("IsolationLevel.Serializable", code);
        Assert.Contains("StageWriteProblem(conn, tx, fullId, stageId)", code);
    }

    [Fact]
    public void StageInlineAndBulkReuseOneAllocationMutationAndPreserveLegacyDifferences()
    {
        var code = Read("GmcSmeta.Core", "Db/SqlServerStages.cs");
        Assert.Contains("srcQty, qty, currentId, qtyFormula, inlineEdit: true);", code);
        Assert.Contains("row.Qty, qty, currentId, qtyFormula: null, inlineEdit: false);", code);
        var start = code.IndexOf("long fullId, long sourceId, long sourceSystemId, decimal sourceQty,", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = code.IndexOf("    private static decimal CurrentQty", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var mutation = code[start..end];
        Assert.Contains("commitmentChecked = RequireUncommittedQuantity(conn, tx, protectedRow, qty);", mutation);
        Assert.Contains("if (scopedCommitmentChecked is null && currentId is long protectedRow)", mutation);
        var scoped = Read("GmcSmeta.Core", "Db/SqlServerStages.ScopedAllocation.cs");
        var exact = scoped.IndexOf("ScopedRootQuantityChanges(prior.Quantity, input.Quantity)", StringComparison.Ordinal);
        var guard = scoped.IndexOf("RequireStageUncommitted(conn, tx, prior!.Id);", exact, StringComparison.Ordinal);
        var write = scoped.IndexOf("SetQtyCore(conn, tx, stageId, fullId", guard, StringComparison.Ordinal);
        Assert.True(exact >= 0 && guard > exact && write > guard);
        Assert.Contains("scopedCommitmentChecked: commitmentChecked", scoped);
        Assert.Contains("!before.Equals(SqlWriteValue.From((double)requested))", scoped);
        var ui = Read("GmcSmeta.App", "EstimateView.InlineStages.cs");
        Assert.Contains("var sameQuantity = _scopedReadNonce is not null", ui);
        Assert.Contains("? change.PreviousQuantity == change.Row.PerStage[index]", ui);
        Assert.Contains("if (sameQuantity && previousFormula == (formula ?? \"\")) return true;", ui);
        Assert.Contains("parentSystem, sourceQty, qty, commitmentChecked, exactNativeQuantity, onCreatedComponent);", mutation);
        Assert.Contains("if (MatchesNativeStageChildQuantity(current.Quantity, value) && current.Formulas == formulas) continue;", code);
        Assert.Contains("RequireStageUncommitted(conn, tx, stageParentId);", code);
        var copyStart = code.IndexOf("private static long CopyStageRow", StringComparison.Ordinal);
        var syncStart = code.IndexOf("private static void SyncStageChildren", copyStart, StringComparison.Ordinal);
        var childWrite = code.IndexOf("private static void WriteStageChildQuantities", syncStart, StringComparison.Ordinal);
        var childEnd = code.IndexOf("private static void DropStageRow", childWrite, StringComparison.Ordinal);
        Assert.True(copyStart >= 0 && syncStart > copyStart && childWrite > syncStart && childEnd > childWrite);
        var copy = code[copyStart..syncStart];
        var sync = code[syncStart..childWrite];
        var batch = code[childWrite..childEnd];
        Assert.Contains("OUTPUT INSERTED.id INTO @created", copy);
        Assert.Contains("id <= 0 || reader.Read() || reader.NextResult()", copy);
        Assert.DoesNotContain("ExecuteScalar()", copy);
        Assert.Contains("reader.FieldCount != 2", sync);
        Assert.Contains("reader.FieldCount != 4", sync);
        Assert.Contains("if (reader.NextResult()) throw new InvalidDataException", sync);
        Assert.Contains("StageAllocationCommandPolicy.ScaleChild(child.Qty, sourceQty, assignedQty)", sync);
        Assert.Contains("WHERE p.parent_id=@parent AND p.stage_src=v.src", batch);
        Assert.Contains("SqlDmlCount.Execute(update) != changes.Count", batch);
        Assert.DoesNotContain("ExecuteScalar()", batch);
        Assert.DoesNotContain("tx.Commit()", copy + sync + batch);
        Assert.DoesNotContain("LockRevision", copy + sync + batch);
        Assert.Contains("dp.contract_id=@stage AND dp.stage_sys_src=src.parent_id", code);
        Assert.Contains("qty <= (inlineEdit ? (decimal)Eps : 0m)", mutation);
        Assert.Contains("else DropEmptySystems(conn, tx, stageId);", mutation);
        Assert.Contains("DropScopedEmptySystem(conn, tx, fullId, stageId, removal.SystemId)", mutation);
        Assert.Contains("sy.id=@system AND sy.contract_id=@stage", code);
        Assert.Contains("IF @@ROWCOUNT<>@children THROW", code);
        Assert.Contains("StageQtyFormulas(conn, tx, currentId.Value, qtyFormula)", mutation);
        var inlineStart = code.IndexOf("    private static string? SetStageQtyCore", StringComparison.Ordinal);
        var inlineEnd = code.IndexOf("    // ---------------------------------------------------------------- внутреннее", inlineStart, StringComparison.Ordinal);
        Assert.True(inlineStart >= 0 && inlineEnd > inlineStart);
        var inline = code[inlineStart..inlineEnd];
        Assert.Contains("StageAllocationCommandPolicy.MatchesQuantity", inline);
        Assert.Contains("RefreshAllocationMoneyAndRest", inline);
        Assert.DoesNotContain("BumpPositionRevision", inline);
        Assert.DoesNotContain("tx.Commit()", inline);
        Assert.DoesNotContain("BumpPositionRevision", mutation);
        Assert.DoesNotContain("tx.Commit()", mutation);
        var safety = Read("GmcSmeta.Core", "Db/SqlServerStages.Safety.cs");
        Assert.Contains("StageRowCommitment(conn, tx, stageRowId, includeSignedAct: true)", safety);
        Assert.Contains("StageRowCommitment(conn, tx, rowId, includeSignedAct: false)", code);
        Assert.Contains("a.signed=1 AND al.position_id IN", safety);
        Assert.Contains("m.shipment_id IS NOT NULL", safety);
        Assert.Contains("sh.fixed=1", safety);
        Assert.Contains("id=@id OR parent_id=@id", safety);
        Assert.Contains("SqlDmlCount.Execute(delete) != 1", code);
    }

    [Fact]
    public void StageBatchMutationHasNoIndependentRevisionOrCommitAndKeepsWholeGroupGuards()
    {
        var code = Read("GmcSmeta.Core", "Db/SqlServerStages.Batch.cs");
        var start = code.IndexOf("    private static (int Positions, int Changes, string? Error) ChangeSelectedCore", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var wrapper = code[..start];
        var mutation = code[start..];
        Assert.Contains("LockRevision(conn, tx)", wrapper);
        Assert.Contains("mutation.Changes == 0 ? rev : SqlServerDatabase.BumpPositionRevision", wrapper);
        Assert.Contains("tx.Commit()", wrapper);
        Assert.Contains("StageBatchPlanner.Matches", mutation);
        Assert.Contains("StageWriteProblem", mutation);
        Assert.True(mutation.IndexOf("StageWriteProblem", StringComparison.Ordinal) <
            mutation.IndexOf("SetQtyCore(conn, tx", StringComparison.Ordinal));
        Assert.Contains("RefreshAllocationMoneyAndRest", mutation);
        Assert.DoesNotContain("LockRevision", mutation);
        Assert.DoesNotContain("BumpPositionRevision", mutation);
        Assert.DoesNotContain("BeginTransaction", mutation);
        Assert.DoesNotContain("tx.Commit()", mutation);
    }

    [Fact]
    public void PaletteUsesCapturedConnectionAndExactSelectionAndReportsActualCount()
    {
        var code = Read("GmcSmeta.App", "EstimateView.Materials.cs");
        Assert.Contains("connection == _sqlConnectionString && revision == _materialsRevision", code);
        Assert.Contains("SequenceEqual(selection, ReferenceEqualityComparer.Instance)", code);
        Assert.Contains("Покрашено строк: {result.Changed}", code);
        var sql = Read("GmcSmeta.Core", "Db/SqlServerCostOperations.cs");
        Assert.Contains("sources.Count != ids.Distinct().Count()", sql);
    }

    [Fact]
    public void KsCopyAndMoveCheckOriginalMenuSnapshotWithoutDisablingSignedCopy()
    {
        var code = Read("GmcSmeta.App", "ActsEditorView.xaml.cs");
        Assert.Contains("bool CanExecute() => menuTarget.ScopedNonce is null && CanRead() && !_signed && !_contractLocked;", code);
        Assert.Contains("if (!CanRead()) return;", code);
        Assert.Contains("bool CanExtra() => CanRead() && CanOpenExtraEdit(hit)", code);
        Assert.Contains("EditExtraDialog(hit.PositionId, CanExtra)", code);
        var extra = Read("GmcSmeta.App", "ActsEditorView.ExtraMenu.cs");
        Assert.Contains("!menuCurrent() || !CanMoveExtra(row, actId, revision)", extra);
        Assert.Contains("!GridEditInteraction.TryCommitEditor(ActGrid)", extra);
    }
}
