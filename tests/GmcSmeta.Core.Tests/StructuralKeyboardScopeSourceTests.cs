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
        Assert.Contains("if (!CanRunStructuralKeyboardCommand(positionInsert, allowEmptyRoot: ctrlShift || modifiers == ModifierKeys.None)) return;", source);
        Assert.Contains("if (CanRunStructuralKeyboardCommand(positionInsert: false, allowEmptyRoot: false))", source);
        Assert.Contains("AddRow_Click(sender, e);", source);
        Assert.Contains("AddComponent_Click(sender, e);", source);
        Assert.Contains("AddSection_Click(sender, e);", source);
        Assert.Contains("AddSubsection_Click(sender, e);", source);
        Assert.Contains("IndentSelectedAsync(key == Key.Oem6)", source);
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
        var dispatch=route.IndexOf("SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),owner,after,parent)",guard,StringComparison.Ordinal);
        Assert.True(insert>=0 && capture>insert && anchor>capture && commit>anchor && guard>commit && dispatch>guard);
        Assert.Contains("!ReferenceEquals(originals,_scopedPositionInsertOriginals)",route[guard..dispatch]);
        Assert.Contains("!ReferenceEquals(EstimateGrid.CurrentItem,row)",route[guard..dispatch]);
        Assert.Contains("!CanStartScopedPositionInsert(row,component)",route[guard..dispatch]);
        Assert.Contains("_scopedCursor?.IsCompletedContinuationOf(cursor)!=true",route[commit..dispatch]);
        var workspace = new DirectoryInfo(AppContext.BaseDirectory);
        while (workspace is not null && !File.Exists(Path.Combine(workspace.FullName, "src", "GmcSmeta.Core", "Db", "SqlRootPositionInsertCommand.cs")))
            workspace = workspace.Parent;
        Assert.NotNull(workspace);
        var adapter=File.ReadAllText(Path.Combine(workspace!.FullName, "src", "GmcSmeta.Core", "Db", "SqlRootPositionInsertCommand.cs"));
        Assert.Contains("checkpoint.Cursor.IsCompletedContinuationOf(displayed)", adapter);
        Assert.DoesNotContain("checkpoint.Cursor.Version!=displayed.Version", adapter);
        Assert.Contains("!ReferenceEquals(cursor,_scopedCursor)",route);
        Assert.Contains("original.Identity!=identity",route);
        Assert.Contains("original.Name!=section.Source.Name",route);
        Assert.DoesNotContain("SqlServerDatabase.AddPosition",route);
        Assert.DoesNotContain("new ContractCellSaveQueue",route);
        Assert.Contains("_scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) != true",route);
        Assert.Contains("writeGuard: RootInsertReady",Source("EstimateView.TemporaryView.cs"));
        Assert.Contains("await TryRunScopedRootHistoryAsync(undo, previous)",Source("EstimateView.ScopedDiscount.cs"));
        var resolve=route.IndexOf("ResolveConfirmedNativeIdAsync",StringComparison.Ordinal);
        var current=route.IndexOf("(undo?_scopedUndo:_scopedRedo)[^1]!=previous",StringComparison.Ordinal);
        var submit=route.IndexOf("await SubmitScopedEstimateAsync",current,StringComparison.Ordinal);
        Assert.True(resolve>=0 && current>resolve && submit>current);
        Assert.Contains("root.CreateUndo(owner,previous.Result,Guid.NewGuid(),id)",route);
        Assert.Contains("root.CreateRedo(owner,previous.Result,Guid.NewGuid())",route);
    }

}
