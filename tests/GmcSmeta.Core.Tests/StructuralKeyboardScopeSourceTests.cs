namespace GmcSmeta.Core.Tests;

public sealed class StructuralKeyboardScopeSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void InsertAndBracketRoutesShareExactKeyboardGate()
    {
        var source = Source("EstimateView.Undo.cs");
        var bracketAt=source.IndexOf("if (inTable && ctrl && (e.Key == Key.Oem6 || e.Key == Key.Oem4))",StringComparison.Ordinal);
        var insertAt=source.IndexOf("if (inTable && key == Key.Insert)",StringComparison.Ordinal);
        var altAt=source.IndexOf("if (inTable && modifiers == ModifierKeys.Alt)",insertAt,StringComparison.Ordinal);
        Assert.True(bracketAt>=0 && insertAt>bracketAt && altAt>insertAt);
        var bracket=source[bracketAt..insertAt];
        Assert.Contains("if (_scopedReadNonce is not null",bracket);
        Assert.Contains("? EstimateGrid.IsKeyboardFocusWithin && CanStartScopedIndent(EstimateGrid.SelectedItem as EditableEstimateRow, key == Key.Oem6)",bracket);
        Assert.Contains(": CanRunStructuralKeyboardCommand(positionInsert: false, allowEmptyRoot: false))",bracket);
        Assert.Contains("IndentSelectedAsync(key == Key.Oem6)",bracket);

        var insert=source[insertAt..altAt];
        var firstDispatch=insert.IndexOf("AddRow_Click(sender, e);",StringComparison.Ordinal);
        Assert.True(firstDispatch>0);
        var gate=insert[..firstDispatch];
        Assert.Contains("if (_scopedReadNonce is not null)",gate);
        Assert.Contains("ContextMenuTarget.KeyboardCell(EstimateGrid)",gate);
        Assert.Contains("modifiers is not (ModifierKeys.None or ModifierKeys.Shift) || !cell.IsValid || cell.Item is not EditableEstimateRow anchor",gate);
        Assert.Contains("!ReferenceEquals(EstimateGrid.SelectedItem, anchor)",gate);
        Assert.Contains("!BlankInsertActionReady(anchor,component:modifiers==ModifierKeys.Shift)) return;",gate);
        Assert.Contains("else if (!CanRunStructuralKeyboardCommand(positionInsert, allowEmptyRoot: ctrlShift || modifiers == ModifierKeys.None)) return;",gate);
        Assert.Contains("if (modifiers == ModifierKeys.None) { AddRow_Click(sender, e);",insert);
        Assert.Contains("if (modifiers == ModifierKeys.Shift) { AddComponent_Click(sender, e);",insert);
        Assert.Contains("if (ctrlShift) { AddSection_Click(sender, e);",insert);
        Assert.Contains("if (modifiers == (ModifierKeys.Control | ModifierKeys.Alt))",insert);
        Assert.Contains("AddSubsection_Click(sender, e);",insert);
    }

    [Fact]
    public void StructuralGateRejectsForeignHiddenMixedOrFilteredTargets()
    {
        var source = Source("EstimateView.Undo.cs");
        Assert.Contains("!ReferenceEquals(owner, EstimateGrid)", source);
        Assert.Contains("ContextMenuTarget.KeyboardCell(EstimateGrid)", source);
        Assert.Contains("EstimateGrid.SelectedItems.Count != 1", source);
        Assert.Contains("!ReferenceEquals(EstimateGrid.SelectedItem, anchor)", source);
        Assert.Contains("allowEmptyRoot && _rows.Count == 0 && EstimateGrid.SelectedItems.Count == 0", source);
        Assert.Contains("if (IsRealCommandRow(anchor)) return true;", source);
    }

    [Fact]
    public void OnlyPositionInsertMayUseAnOwnedPendingDraft()
    {
        var source = Source("EstimateView.Undo.cs");
        Assert.Contains("var positionInsert = modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift;", source);
        Assert.Contains("return positionInsert && CanUsePendingInsertAnchor(anchor)", source);
        var pending = Source("EstimateView.PendingInsert.cs");
        Assert.Contains("FindPendingInsert(row.Id) is { Failed: false } pending", pending);
        Assert.Contains("row.IsPendingInsert && row.Id < 0", pending);
        Assert.Contains("ReferenceEquals(row, ownedRow)", pending);
        Assert.DoesNotContain("anchor.IsPendingInsert && !anchor.IsVirtual", source);
        Assert.Contains("!positionInsert && (HasUnsettledCacheWrites || !CanAppendImport(_serverRevision))", source);
    }

    [Fact]
    public void FirstPositionUsesAtomicServerRouteOnlyInActuallyEmptyEstimate()
    {
        var source = Source("EstimateView.Sections.cs");
        Assert.Contains("Systems: 0, Positions: 0", source);
        Assert.Contains("snapshot.Rows.Count == 0", source);
        Assert.Contains("!_doc.IsStage", source);
        Assert.Contains("string.IsNullOrWhiteSpace(EstimateSearch.Text) && CanAppendImport(_serverRevision)", source);
        Assert.Contains("!component && selected is null && CanAutoCreateFirstSection()", source);
        Assert.Contains("SqlServerDatabase.AddFirstPosition(", source);
        Assert.Contains("_editAfterReload = true;", source);
        Assert.Contains("(!positionInsert || CanAutoCreateFirstSection())", Source("EstimateView.Undo.cs"));
        Assert.Contains("emptyDocument && CanAutoCreateFirstSection()", Source("EstimateView.TemporaryView.cs"));
    }

    [Fact]
    public void IndentRevalidatesActivePageAfterQueueWait()
    {
        var source = Source("EstimateView.Sections.cs");
        var start = source.IndexOf("private async Task IndentSelectedAsync", StringComparison.Ordinal);
        var end = source.IndexOf("private async void MoveUp_Click", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var route = source[start..end];
        var wait = route.IndexOf("await _writeLock.WaitAsync()", StringComparison.Ordinal);
        var guard = route.IndexOf("if (!ActiveEstimateWriter() || _serverConflict", StringComparison.Ordinal);
        var write = route.IndexOf("SqlServerDatabase.MakeSubposition(", StringComparison.Ordinal);
        Assert.True(wait >= 0 && guard > wait && write > guard);
        Assert.Contains("!ReferenceEquals(EstimateGrid.SelectedItem, selected)", route);
        Assert.Contains("_serverRevision != revision", route);
    }
    [Fact]
    public void QueuedPositionInsertRechecksOwnerAndUsesPinnedSqlTarget()
    {
        var source = Source("EstimateView.Sections.cs");
        var entry = source.IndexOf("private async Task AddPositionAsync", StringComparison.Ordinal);
        Assert.True(entry >= 0);
        var wait = source.IndexOf("await _writeLock.WaitReservedAsync(reservation);", entry, StringComparison.Ordinal);
        Assert.True(wait > entry);
        var guard = source.IndexOf("if (!ActiveEstimateWriter() || _contractId != contractId || _sqlConnectionString != connectionString ||", wait, StringComparison.Ordinal);
        Assert.True(guard > wait);
        var write = source.IndexOf("SqlServerDatabase.AddPosition(", guard, StringComparison.Ordinal);
        Assert.True(write > guard);
        Assert.Contains("var contractId = _contractId;", source[entry..wait]);
        Assert.Contains("var connectionString = _sqlConnectionString;", source[entry..wait]);
        Assert.Contains("baseline.ContractId != contractId", source[guard..write]);
        Assert.Contains("connectionString, contractId, systemId, realAfterId, realParentId", source[write..]);
    }

    [Fact]
    public void OwnedPositionFocusRequiresTheExactPublishedNativeRowAndOwner()
    {
        var route=Source("EstimateView.ScopedRootInsert.cs");
        var focus=route.Split("private int? ScopedInsertedPositionFocus(")[1].Split("private bool CanStartScopedPositionInsert")[0];
        Assert.Contains("pending.Command.Intent.ClientSessionId!=_scopedSession",focus);
        Assert.Contains("root.FixtureNonce!=_scopedReadNonce",focus);
        Assert.Contains("displayed.ContractId!=_contractId",focus);
        Assert.Contains("root.MatchesCreatedPositionProjection(displayed,createdId)",focus);
        Assert.Contains("MatchesScopedStructuralChange(loaded,change)",focus);
        Assert.Contains("return (int)createdId",focus);
        Assert.DoesNotContain("_focusAfterReload",focus);
    }

    [Fact]
    public void InsertAutoEditBelongsToTheSubmittingVisitAndOnlyASuccessfullyPublishedProjection()
    {
        var route = Source("EstimateView.ScopedRootInsert.cs");
        var focus = route.Split("private int? ScopedInsertedPositionFocus(")[1].Split("private bool CanStartScopedPositionInsert")[0];
        Assert.Contains("!TakeScopedInsertFocus(pending.Command.Intent.OperationId) || !pending.HistoryOwnerCurrent", focus);
        var take = route.Split("private bool TakeScopedInsertFocus(")[1].Split("private int? ScopedInsertedPositionFocus(")[0];
        Assert.Contains("owner.Operation != operation", take);
        Assert.Contains("_scopedInsertFocus = null;", take);
        Assert.Contains("return owner.Current()", take);
        var capture = route.Split("private void CaptureScopedInsertFocus(")[1].Split("private int? ScopedInsertedPositionFocus(")[0];
        Assert.Contains("visit == _scopedEstimateVisit", capture);
        Assert.Contains("ReferenceEquals(column, grid.CurrentCell.Column)", capture);
        Assert.Contains("Anchor() == anchor", capture);
        Assert.Contains("ReferenceEquals(grid.SelectedItem, grid.CurrentItem)", capture);
        Assert.Contains("ScopedInsertEditorMayFocus", capture);
        Assert.Contains("if (!component) CaptureScopedInsertFocus(operation, visit)", route);
        Assert.Contains("if (!undo && !root.IsCatalogInsert && !root.IsClipboardInsert) CaptureScopedInsertFocus(prepared.Intent.OperationId, visit)", route);
        var doc = Source("EstimateView.xaml.cs").Split("private bool SetDocument(")[1].Split("private void PublishEstimateMoney(")[0];
        var filter = doc.IndexOf("if (!ApplyFilter(", StringComparison.Ordinal);
        var choose = doc.IndexOf("ScopedInsertedPositionFocus(scopedInsert)", StringComparison.Ordinal);
        var focusId = doc.IndexOf("insertedFocus ?? _focusAfterReload ?? selectedId", StringComparison.Ordinal);
        Assert.True(filter >= 0 && choose > filter && focusId > choose);
        Assert.Contains("(insertedFocus is null && !scopedCreatedSystemFocus || ScopedInsertEditorMayFocus)", doc);
        Assert.Contains("(!scopedCreatedSystemFocus || ScopedInsertEditorMayFocus)", doc);
        Assert.Contains("ReferenceEquals(EstimateGrid.SelectedItem,selected) && EstimateGrid.SelectedItems.Count == 1", doc);
        Assert.Contains("FocusOwnerCurrent() && ScopedInsertEditorMayFocus", doc);
        Assert.Contains("GridSelectionScope.RestoreCurrentCell(EstimateGrid,selected,NameColumn)", doc);
        Assert.Contains("EstimateGrid.CurrentCell.Equals(focusCell)", doc);
        Assert.Contains("ReferenceEquals(EstimateGrid.SelectedItem, selected)", doc);
        Assert.Contains("EstimateGrid.Items.Contains(selected) && FocusOwnerCurrent()", doc);
    }

    [Fact]
    public void OwnedPositionInsertBindsDisplayedVisitAndResolvesGeneratedHistoryBeforeDispatch()
    {
        var route=Source("EstimateView.ScopedRootInsert.cs");
        Assert.Contains("_scopedPositionInsertOriginals is not { } originals",route);
        Assert.Contains("!originals.TryGetValue(row.Source.SystemId,out var original)",route);
        Assert.DoesNotContain("CaptureForDisplayedAsync",route);
        var insert=route.IndexOf("private async Task InsertScopedPositionAsync",StringComparison.Ordinal);
        var capture=route.IndexOf("var owner=_scopedSession;",insert,StringComparison.Ordinal);
        var anchor=route.IndexOf("long? parent=component?source.ParentPositionId??row.Id:null;",capture,StringComparison.Ordinal);
        var commit=route.IndexOf("GridEditInteraction.TryCommitEditor",anchor,StringComparison.Ordinal);
        var guard=route.IndexOf("_scopedSession!=owner || _sqlConnectionString!=cs",commit,StringComparison.Ordinal);
        var dispatch=route.IndexOf("SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,original,operation,owner,after,parent)",guard,StringComparison.Ordinal);
        Assert.True(insert>=0 && capture>insert && anchor>capture && commit>anchor && guard>commit && dispatch>guard);
        Assert.Contains("!ReferenceEquals(originals,_scopedPositionInsertOriginals)",route[guard..dispatch]);
        Assert.Contains("ReferenceEquals(EstimateGrid.CurrentItem,row) && CommandSelectionCurrent([row])",route[guard..dispatch]);
        Assert.Contains("prepainted ? LocallyReserved()",route[guard..dispatch]);
        Assert.Contains("burst.Entries[0].Operation==operation",route[guard..dispatch]);
        Assert.Contains("!CanStartScopedPositionInsert(row,component)",route[guard..dispatch]);
        var afterPreparation=route.IndexOf("!RootOwnerBeforeAdmission() || !ScopedEstimateReady(snapshot)",dispatch,StringComparison.Ordinal);
        var submitPrepared=route.IndexOf("await SubmitScopedEstimateAsync(prepared,",dispatch,StringComparison.Ordinal);
        Assert.True(afterPreparation>dispatch && submitPrepared>afterPreparation);
        Assert.Contains("ownerBeforeAdmission: RootOwnerBeforeAdmission",route[submitPrepared..]);
        Assert.Contains("_scopedCursor?.IsCompletedContinuationOf(cursor)!=true",route[commit..dispatch]);
        var workspace = new DirectoryInfo(AppContext.BaseDirectory);
        while (workspace is not null && !File.Exists(Path.Combine(workspace.FullName, "src", "GmcSmeta.Core", "Db", "SqlRootPositionInsertCommand.cs")))
            workspace = workspace.Parent;
        Assert.NotNull(workspace);
        var adapter=File.ReadAllText(Path.Combine(workspace!.FullName, "src", "GmcSmeta.Core", "Db", "SqlRootPositionInsertCommand.cs"));
        Assert.Contains("checkpoint.Cursor.IsCompletedContinuationOf(displayed)", adapter);
        Assert.DoesNotContain("checkpoint.Cursor.Version!=displayed.Version", adapter);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)",route);
        Assert.Contains("original.Identity!=identity",route);
        Assert.Contains("original.Name!=section.Source.Name",route);
        Assert.DoesNotContain("SqlServerDatabase.AddPosition",route);
        Assert.DoesNotContain("new ContractCellSaveQueue",route);
        Assert.Contains("_scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) != true",route);
        Assert.Contains("writeGuard: RootInsertReady",Source("EstimateView.TemporaryView.cs"));
        Assert.Contains("await TryRunScopedRootHistoryAsync(undo, previous)",Source("EstimateView.ScopedDiscount.cs"));
        var resolve=route.IndexOf("ResolveConfirmedNativeIdAsync",StringComparison.Ordinal);
        var current=route.IndexOf("!SameHistoryOwner()",resolve,StringComparison.Ordinal);
        var submit=route.IndexOf("await SubmitScopedEstimateAsync",current,StringComparison.Ordinal);
        Assert.True(resolve>=0 && current>resolve && submit>current);
        Assert.Contains("root.CreateUndo(owner,previous.Result,Guid.NewGuid(),id)",route);
        Assert.Contains("root.CreateRedo(owner,previous.Result,Guid.NewGuid())",route);
    }

    [Fact]
    public void OwnSingleInsertUndoUsesExactNativeDeletePreviewWithoutChangingTheWriter()
    {
        var route = Source("EstimateView.ScopedRootInsert.cs").Split("private async Task<bool> TryRunScopedRootHistoryAsync")[1];
        Assert.Contains("undo && firstIds is null && !root.IsClipboardInsert ? id : 0", route);
        Assert.Contains("ShowDeletePreview(snapshot, [previewId])", route);
        Assert.Contains("ReferenceEquals(shownDelete, _deletePreview) && DisplayCurrent()", route);
        Assert.Contains("outcome != PendingCellOutcome.Confirmed", route);
        Assert.Contains("RestoreRejectedDelete(snapshot", route);
        Assert.Contains("ownerBeforeAdmission: OwnerBeforeAdmission, displayAccepted: BeginDeleteDisplay", route);
        Assert.Contains("cellOutcome: CompleteDeleteDisplay", route);
    }

    [Fact]
    public void OrdinaryRootInsertPinsThePreCommitVisitAndExactAnchorThroughFifoAdmission()
    {
        var route = Source("EstimateView.ScopedRootInsert.cs").Split("private async Task InsertScopedPositionAsync")[1]
            .Split("private async Task<bool> TryRunScopedRootHistoryAsync")[0];
        var visit = route.IndexOf("var visit = _scopedEstimateVisit;", StringComparison.Ordinal);
        var commit = route.IndexOf("GridEditInteraction.TryCommitEditor", StringComparison.Ordinal);
        var admit = route.IndexOf("ownerBeforeAdmission: RootOwnerBeforeAdmission", StringComparison.Ordinal);
        Assert.True(visit >= 0 && visit < commit && commit < admit);
        var handoff = route.Split("bool RootOwnerBeforeAdmission()")[1].Split(';')[0];
        Assert.Contains("!TargetChanged()", handoff);
        Assert.Contains("visit == _scopedEstimateVisit && EstimateTablePanel.IsVisible", handoff);
        Assert.Contains("ReferenceEquals(window, Window.GetWindow(this))", handoff);
        Assert.Contains("ReferenceEquals(EstimateGrid.SelectedItem, row)", handoff);
        Assert.Contains("CommandSelectionCurrent([row])", handoff);
        Assert.DoesNotContain("CanStartScopedPositionInsert", handoff); // the pending write now belongs to this insert
    }

    [Fact]
    public void OwnPositionInsertUndoRedoRechecksTheNativeHistoryOwnerBeforeFifoAdmission()
    {
        var route = Source("EstimateView.ScopedRootInsert.cs").Split("private async Task<bool> TryRunScopedRootHistoryAsync", StringSplitOptions.None)[1];
        var resolve = route.IndexOf("ResolveConfirmedNativeIdAsync(cs,owner,previous.Result,cursor)", StringComparison.Ordinal);
        var prepare = route.IndexOf("var command=undo?(firstIds is not null", StringComparison.Ordinal);
        var submit = route.IndexOf("ownerBeforeAdmission: OwnerBeforeAdmission", StringComparison.Ordinal);
        Assert.True(resolve >= 0 && prepare > resolve && submit > prepare);
        Assert.Contains("var source = undo ? _scopedUndo : _scopedRedo", route);
        Assert.Contains("source.Count != 0 && ReferenceEquals(source[^1].Command, previous.Command)", route);
        Assert.Contains("ReferenceEquals(source[^1].Result, previous.Result)", route);
        Assert.Contains("visit == _scopedEstimateVisit", route);
        var guard = route.Split("bool OwnerBeforeAdmission()", StringSplitOptions.None)[1]
            .Split("var command=undo?", StringSplitOptions.None)[0];
        Assert.Contains("SameHistoryOwner()", guard);
        Assert.Contains("ReferenceEquals(window, Window.GetWindow(this))", guard);
        Assert.Contains("EstimateTablePanel.IsVisible", guard);
        Assert.Contains("ReferenceEquals(currentItem, grid.CurrentItem)", guard);
        Assert.Contains("ReferenceEquals(currentColumn, grid.CurrentCell.Column)", guard);
        Assert.Contains("SequenceEqual(selection, ReferenceEqualityComparer.Instance)", guard);
        Assert.DoesNotContain("ScopedHistoryReady", guard);
        Assert.DoesNotContain("_pendingWrites", guard);
        var dispatch = Source("EstimateView.ScopedDiscount.cs").Split("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync(", StringSplitOptions.None)[1];
        var revalidate = dispatch.IndexOf("ownerBeforeAdmission?.Invoke()", StringComparison.Ordinal);
        var reserve = dispatch.IndexOf("_scopedOrder.Reserve()", StringComparison.Ordinal);
        Assert.True(revalidate >= 0 && reserve > revalidate);
    }

}
