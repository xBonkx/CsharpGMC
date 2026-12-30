namespace GmcSmeta.Core.Tests;

public sealed class EstimateKeyboardRouteSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void AltInsertUsesNormalizedSystemKey()
    {
        var source = Source("EstimateView.Undo.cs");
        Assert.Contains("var key = e.Key == Key.System ? e.SystemKey : e.Key;", source);
        Assert.Contains("if (inTable && key == Key.Insert)", source);
        Assert.Contains("AddSubsection_Click(sender, e);", source);
    }

    [Fact]
    public void ScopedIndentPinsExactDisplayedTargetBeforeEditorCallbacks()
    {
        var route = Source("EstimateView.ScopedIndent.cs");
        Assert.Contains("_scopedCursor is { IsPartial: false }", route);
        Assert.Contains("ReferenceEquals(EstimateGrid.CurrentItem, row)", route);
        Assert.Contains("SqlPositionIndentCommand.SupportsOwner(identity)", route);
        var capture = route.IndexOf("var owner = _scopedSession;", StringComparison.Ordinal);
        var commit = route.IndexOf("GridEditInteraction.TryCommitEditor(EstimateGrid)", StringComparison.Ordinal);
        var prepare = route.IndexOf("SqlPositionIndentCommand.CreateOwnedSchema32(nonce, original", StringComparison.Ordinal);
        var submit = route.IndexOf("await SubmitScopedEstimateAsync", StringComparison.Ordinal);
        Assert.True(capture >= 0 && commit > capture && prepare > commit && submit > prepare);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)", route);
        Assert.Contains("ReferenceEquals(identity, _scopedStructureIdentity)", route);
        Assert.Contains("owner == _scopedSession && connection == _sqlConnectionString", route);
        Assert.Contains("!TryCaptureScopedIndent(snapshot, row, makeSub, out var original)", route);
        Assert.Contains("if (!Current())", route);
        Assert.Contains("CanStartScopedIndent", Source("EstimateView.TemporaryView.cs"));
        Assert.Contains("CanStartScopedIndent", Source("EstimateView.Undo.cs"));
    }

    [Fact]
    public void ScopedSectionCommandsKeepOwnerAcrossEditorMenuAndModalCallbacks()
    {
        var keyboard = Source("EstimateView.Undo.cs");
        var gate = keyboard.IndexOf("if (_scopedReadNonce is not null && key == Key.F2 && anchor.IsSystem)", StringComparison.Ordinal);
        Assert.True(gate >= 0 && gate < keyboard.IndexOf("if (!CanAppendImport(_serverRevision))", gate, StringComparison.Ordinal));
        Assert.Contains("ScopedStructureReady(renameDocument, selection, reorder: false)", keyboard);
        var route = Source("EstimateView.ScopedStructure.cs");
        Assert.Contains("_scopedCursor is not { IsPartial: false }", route);
        Assert.Contains("SqlSectionRenameCommand.FixtureKind", route);
        Assert.Contains("SqlSectionOrderCommand.FixtureKind", route);
        Assert.Contains("context.Nonce == _scopedReadNonce && context.Owner == _scopedSession", route);
        Assert.Contains("context.Connection == _sqlConnectionString && context.Identity == (_scopedStructureIdentity ?? _scopedArticleOriginal?.LegalOwner)", route);
        Assert.Contains("_scopedCursor?.IsCompletedContinuationOf(context.Cursor) == true", route);
        var rename = route.IndexOf("private async Task RenameScopedSectionAsync", StringComparison.Ordinal);
        var capture = route.IndexOf("CaptureScopedSectionContext(snapshot, row)", rename, StringComparison.Ordinal);
        var commit = route.IndexOf("GridEditInteraction.TryCommitEditor(EstimateGrid)", rename, StringComparison.Ordinal);
        var prompt = route.IndexOf("prompt.ShowDialog()", rename, StringComparison.Ordinal);
        var verify = route.IndexOf("!ScopedSectionContextCurrent(context, reorder: false)", prompt, StringComparison.Ordinal);
        var prepare = route.IndexOf("SqlSectionRenameCommand.CreateOwnedSchema32(context.Nonce", verify, StringComparison.Ordinal);
        Assert.True(capture > rename && commit > capture && prompt > commit && verify > prompt && prepare > verify);
        var picker = route.IndexOf("picker.ShowDialog()", StringComparison.Ordinal);
        Assert.True(picker >= 0);
        Assert.Contains("bool OwnerCurrent() => ReferenceEquals(source,row.Source) && ScopedSectionOwnerCurrent(context)",route[..picker]);
        Assert.Contains("bool Current() => OwnerCurrent() && ScopedSectionContextCurrent(context,reorder:true);", route[..picker]);
        var admission=route.IndexOf("bool Admission() => Ready() || BeforeAdmission()",picker,StringComparison.Ordinal);
        var prepareOrder=route.IndexOf("await Task.Run(()=>EstimateMovePreview.TryPlanSectionPlacement",picker,StringComparison.Ordinal);
        var dispatch=route.IndexOf("ownerBeforeAdmission:Admission",picker,StringComparison.Ordinal);
        Assert.True(admission>picker && prepareOrder>admission && dispatch>prepareOrder);
        Assert.Contains("!Current()",route[picker..admission]);
        Assert.Contains("&& Ready()",route[prepareOrder..dispatch]);
        Assert.Contains("bool Ready() => Current() && PlacementCurrent();",route[picker..admission]);
        Assert.Contains("bool BeforeAdmission() => OwnerCurrent() && PlacementCurrent() && _scopedWritePending",route[picker..admission]);
        Assert.Contains("Volatile.Read(ref _pendingWrites)==1 && ScopedQueuePending==0",route[picker..admission]);
        Assert.Contains("!rename.MatchesReadbackScope(current)", route);
        Assert.Contains("!sections.MatchesReadbackScope(current)", route);
        var menu = Source("EstimateView.TemporaryView.cs");
        Assert.Contains("CaptureScopedSectionContext(document, selected)", menu);
        Assert.Contains("ScopedSectionContextCurrent(sectionContext, reorder: false)", menu);
        Assert.Contains("ScopedSectionContextCurrent(sectionContext, reorder: true)", menu);
    }

    [Fact]
    public void ScopedPositionOrderRetainsSelectedBlockAndNativeOwner()
    {
        var route = Source("EstimateView.ScopedStructure.cs");
        Assert.Contains("SqlPositionOrderCommand.FixtureKind", route);
        Assert.Contains("basis.Nonce == _scopedReadNonce", route);
        Assert.Contains("basis.Owner == _scopedSession && basis.Connection == _sqlConnectionString", route);
        Assert.Contains("basis.Identity == _scopedStructureIdentity", route);
        Assert.Contains("_scopedCursor?.IsCompletedContinuationOf(basis.Cursor) == true", route);
        Assert.Contains("ScopedStructureReady(basis.Snapshot, basis.Selection, reorder: true)", route);
        var move = route.IndexOf("private async Task MoveScopedSelectionAsync", StringComparison.Ordinal);
        var capture = route.IndexOf("CaptureScopedPositionOrderBasis(snapshot, selection)", move, StringComparison.Ordinal);
        var commit = route.IndexOf("GridEditInteraction.TryCommitEditor(EstimateGrid)", move, StringComparison.Ordinal);
        var verify = route.IndexOf("!ScopedPositionOrderBasisCurrent(positionBasis)", commit, StringComparison.Ordinal);
        var plan = route.IndexOf("EstimateMovePreview.TryPlanArrowStep", verify, StringComparison.Ordinal);
        Assert.True(move >= 0 && capture > move && commit > capture && verify > commit && plan > verify);
        Assert.Contains("!order.MatchesReadbackScope(current)", route);
        Assert.Contains("!ScopedPositionOrderBasisCurrent(basis)", Source("EstimateView.DragDrop.cs"));
        Assert.Contains("CaptureScopedPositionOrderBasis(document, selection)", Source("EstimateView.TemporaryView.cs"));
        Assert.Contains("ScopedPositionOrderBasisCurrent(positionOrderBasis)", Source("EstimateView.TemporaryView.cs"));
        Assert.Contains("(anchor.IsSystem || ScopedPositionOrderAdmitted)", Source("EstimateView.Undo.cs"));
    }

    [Fact]
    public void SectionKeyboardCommandsUseExistingGuardedRoutes()
    {
        var source = Source("EstimateView.Undo.cs");
        Assert.Contains("RenameSection_Click(sender, e);", source);
        Assert.Contains("DeleteSection_Click(sender, e);", source);
        Assert.Contains("ReferenceEquals(EstimateGrid.CurrentItem, selectedSection)", source);
        Assert.Contains("if (e.IsRepeat) return;", source);
        Assert.Contains("selection.Any(row => ReferenceEquals(row, anchor)) && CanDeletePendingDrafts(selection)", source);
        Assert.Contains("if (key == Key.Delete && selection.All(row => !row.IsSystem))", source);
        Assert.Contains("return CanQueuePositionDelete(selection);", source);
        Assert.Contains("TextBoxBase or PasswordBox or ComboBox", source);
    }

    [Fact]
    public void SectionNameDoubleClickUsesGuardedRenameWithoutChangingDragOrCellEditing()
    {
        var source = Source("EstimateView.DragDrop.cs");
        var start = source.IndexOf("private bool TryRenameSectionOnDoubleClick", StringComparison.Ordinal);
        var end = source.IndexOf("private void EstimateGrid_DragMouseDown", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var route = source[start..end];
        foreach (var guard in new[] { "e.ClickCount != 2", "MouseButton.Left", "ModifierKeys.None",
            "cell?.Column != NameColumn", "VisualAncestor<DataGrid>(cell) != EstimateGrid",
            "VisualAncestor<Button>(hit)", "GridEditInteraction.HasActiveCellEditor(EstimateGrid)",
            "IsSystem: true, IsVirtual: false", "ReferenceEquals(EstimateGrid.CurrentItem, section)",
            "ReferenceEquals(EstimateGrid.SelectedItem, section)", "EstimateGrid.SelectedItems.Count != 1",
            "!IsRealCommandRow(section)" })
            Assert.Contains(guard, route);
        Assert.Matches(@"!\(_scopedReadNonce is not null && _estimate is \{ \} scopedDocument\s*\? ScopedStructureReady\(scopedDocument, new\[\] \{ section \}, reorder: false\)\s*:\s*CanAppendImport\(_serverRevision\)\)", route);
        Assert.Contains("e.Handled = true;", route);
        Assert.Contains("RenameSection_Click(EstimateGrid, e);", route);
        var dispatch = source.IndexOf("if (TryRenameSectionOnDoubleClick(e)) return;", end, StringComparison.Ordinal);
        Assert.True(dispatch > end && dispatch < source.IndexOf("if (!CanDragEstimate", end, StringComparison.Ordinal));
        var grip = source.IndexOf("VisualAncestor<RowDragHandle>(hit) is null", end, StringComparison.Ordinal);
        Assert.True(grip > dispatch && grip < source.IndexOf("if (!CanDragEstimate", end, StringComparison.Ordinal));
        Assert.Contains("e.Handled = true; // unavailable grips must not fall through to range selection", source);
        Assert.Contains("Click=\"ToggleSection_Click\"", Source("EstimateView.xaml"));
    }

    [Fact]
    public void SectionRenamePublishesBeforeWaitAndRestoresOnFailure()
    {
        var source = Source("EstimateView.Sections.cs");
        var start = source.IndexOf("private async void RenameSection_Click", StringComparison.Ordinal);
        var end = source.IndexOf("private async void AddRow_Click", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var route = source[start..end];
        var reserve = route.IndexOf("_writeLock.Reserve()", StringComparison.Ordinal);
        var preview = route.IndexOf("selected.Name = name;", StringComparison.Ordinal);
        var wait = route.IndexOf("await _writeLock.WaitReservedAsync(reservation);", StringComparison.Ordinal);
        var sql = route.IndexOf("SqlServerDatabase.RenameSection(", StringComparison.Ordinal);
        Assert.True(reserve >= 0 && preview > reserve && wait > preview && sql > wait);
        Assert.Contains("!ReferenceEquals(snapshot, _estimate)", route);
        Assert.Contains("_serverRevision != revision", route);
        Assert.Contains("selected.Source.SystemId != systemId", route);
        Assert.Contains("selected.Name = previousName;", route);
        Assert.Contains("var previousName = selected.Source.Name;", route);
        Assert.Contains("if (acquired) _writeLock.Release();", route);
        Assert.Contains("else reservation.Dispose();", route);
        Assert.Contains("InvalidateSparseReadback();", route);
        Assert.Contains("if (ReferenceEquals(EstimateGrid.SelectedItem, selected))", route);
        Assert.DoesNotContain("EstimateGrid.ItemsSource =", route);
        Assert.DoesNotContain("selected.Source =", route);
    }

    [Fact]
    public void SharedKeyboardMenuNeverFallsBackToStaleSelectedItem()
    {
        var source = Source("ContextMenuTarget.cs");
        Assert.Contains("grid.IsEnabled && grid.IsKeyboardFocusWithin", source);
        Assert.Contains("ReferenceEquals(cell.Item, grid.CurrentItem)", source);
        Assert.Contains("GridSelectionScope.IsCurrentVisibleCell(grid, cell)", source);
        Assert.Contains("grid.SelectedCells.Contains(cell) : GridSelectionScope.IsSelectedRow(grid, cell.Item)", source);
        Assert.Contains("GridSelectionScope.IsCurrentRow(grid, current)", source);
        Assert.Contains("GridSelectionScope.IsSelectedRow(grid, current) ? current : null", source);
        var scope = Source("GridSelectionScope.cs");
        var live = scope[scope.IndexOf("internal static bool IsCurrentRow(DataGrid grid, object item)", StringComparison.Ordinal)..
            scope.IndexOf("internal static bool IsSelectedRow(DataGrid grid, object item)", StringComparison.Ordinal)];
        Assert.Contains("var items = grid.Items;", live);
        Assert.Contains("int index = items.CurrentPosition;", live);
        Assert.Contains("(uint)index < (uint)items.Count && ReferenceEquals(items[index], item)", live);
        Assert.Contains("index = items.IndexOf(item);", live);
        Assert.Contains("return index >= 0 && ReferenceEquals(items[index], item);", live);
        Assert.Contains("ReferenceEquals(grid.SelectedItems[index], item)", scope);
        Assert.DoesNotContain("grid.SelectedItem as T", source);
    }

    [Fact]
    public void RepeatMutationShortcutsAreConsumedBeforeDispatch()
    {
        var source = Source("EstimateView.Undo.cs");
        var guard = source.IndexOf("if (e.IsRepeat && IsOneShotEstimateShortcut", StringComparison.Ordinal);
        Assert.True(guard >= 0);
        Assert.True(guard < source.IndexOf("GridEditInteraction.TryPasteInEditingCell", StringComparison.Ordinal));
        Assert.Contains("ModifierKeys.Control => key is Key.V or Key.D or Key.K or Key.M or Key.Oem4 or Key.Oem6", source);
        Assert.Contains("ModifierKeys.Control | ModifierKeys.Alt => key == Key.Insert", source);
        Assert.Contains("ModifierKeys.Alt => key is Key.Up or Key.Down", source);
        Assert.Contains("if (!inTable) return false;", source);
    }

    [Fact]
    public void ActiveTemplateEditorCannotRouteStructuralCommands()
    {
        var grid = Source("GridEditInteraction.cs");
        Assert.Contains("HasActiveCellEditor(DataGrid grid) => ActiveEditorContent(grid) is not null", grid);
        Assert.Contains("Ancestor<DataGridCell>(element) is not { IsEditing: true } cell", grid);
        Assert.Contains("node is TextBoxBase or PasswordBox or ComboBox", grid);
        var estimate = Source("EstimateView.Undo.cs");
        var paste = estimate.IndexOf("GridEditInteraction.TryPasteInEditingCell", StringComparison.Ordinal);
        var guard = estimate.IndexOf("GridEditInteraction.HasActiveCellEditor(EstimateGrid)", StringComparison.Ordinal);
        Assert.True(paste >= 0 && guard > paste);
        Assert.True(guard < estimate.IndexOf("DeletePosition_Click(sender, e)", StringComparison.Ordinal));
    }

    [Fact]
    public void ProcurementF4RetainsEditorAndExactSelection()
    {
        var source = Source("ProcurementPane.xaml.cs");
        var start = source.IndexOf("private void BuyGrid_OrderShortcut", StringComparison.Ordinal);
        var end = source.IndexOf("private void BuyGrid_ContextMenuOpening", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var route = source[start..end];
        Assert.Contains("GridEditInteraction.IsEditorInput", route);
        Assert.Contains("if (e.IsRepeat) return;", route);
        Assert.Contains("if (!CanStartOperation) return;", route);
        Assert.Contains("GridEditInteraction.HasPendingEdit(BuyGrid)", route);
        Assert.Contains("OpenScopedBuyOrder(scopedSelection)", route);
        Assert.Contains("GridEditInteraction.HasActiveCellEditor(BuyGrid)", route);
        Assert.Contains("ReferenceEquals(row, anchor)", route);
        Assert.Contains("revision != _revision || attachment != _attachmentGeneration || generation != _reloadGeneration", route);
        Assert.Contains("!ReferenceEquals(anchor, BuyGrid.CurrentItem) || !ContextMenuTarget.KeyboardCell(BuyGrid).Equals(target)", route);
        Assert.Contains("!CurrentBuyingSelection(selection)", route);
        Assert.Contains("!SelectedBuyingIds().SequenceEqual(ids)", route);
        var commit = route.IndexOf("GridEditInteraction.TryCommitEditor(BuyGrid)", StringComparison.Ordinal);
        Assert.True(commit >= 0 && commit < route.IndexOf("ProcurementOrder_Click(sender, e)", StringComparison.Ordinal));
    }

    [Fact]
    public void CellMenuUsesSameKeyboardTargetAndRejectsNestedGrid()
    {
        var source = Source("ContextMenuTarget.cs");
        Assert.Contains("return KeyboardCell(grid);", source);
        Assert.Contains("var current = KeyboardCell(grid);", source);
        Assert.Contains("current.IsValid && (captured is not { } expected ||", source);
        Assert.Contains("ReferenceEquals(current.Item, expected.Item) && current.Equals(expected)", source);
        Assert.Contains("var cell = captured ?? MouseCellAt(grid, Mouse.GetPosition(grid));", source);
        Assert.Contains("captured.HasValue && !GridSelectionScope.IsCurrentVisibleCell(grid, cell)", source);
        Assert.Contains("!ReferenceEquals(owningGrid, grid)", source);
        Assert.Contains("ItemsControl.ItemsControlFromItemContainer(row) != grid", source);
    }

    [Fact]
    public void EstimateShortcutsRejectHiddenOrStaleAnchorBeforeDispatch()
    {
        var source = Source("EstimateView.Undo.cs");
        var guard = source.IndexOf("!ContextMenuTarget.KeyboardCell(EstimateGrid).IsValid", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < source.IndexOf("DeletePosition_Click(sender, e)", StringComparison.Ordinal));
        Assert.Contains("EstimateGrid.Items.Count > 0", source);
        var shared = Source("ContextMenuTarget.cs");
        Assert.Contains("GridSelectionScope.IsCurrentVisibleCell(grid, cell)", shared);
        Assert.Contains("GridSelectionScope.IsSelectedRow(grid, cell.Item)", shared);
        var scope = Source("GridSelectionScope.cs");
        Assert.Contains("cell.Column is not { Visibility: Visibility.Visible }", scope);
        Assert.Contains("!grid.Columns.Contains(cell.Column)", scope);
        Assert.Contains("return IsCurrentRow(grid, cell.Item);", scope);
    }

    [Fact]
    public void ThreeGridSearchShortcutUsesOnlyVisibleTargetBeforeContractRouting()
    {
        var source = Source("EstimateView.Undo.cs");
        Assert.Contains("\"estimate\" => (EstimateSearch, EstimateGrid)", source);
        Assert.Contains("\"materials\" => (MaterialsSearch, MaterialsGrid)", source);
        Assert.Contains("\"summary\" => (SummarySearch, SummaryGrid)", source);
        Assert.Contains("GridSearchShortcut.TryFocus(target.Search, target.Grid,", source);
        var shared = Source("GridSearchShortcut.cs");
        Assert.Contains("!ReferenceEquals(search, focusedElement) && GridEditInteraction.IsEditorInput(focusedElement)", shared);
        Assert.Contains("search is { IsLoaded: true, IsVisible: true, IsEnabled: true }", shared);
        Assert.Contains("grid is { IsLoaded: true, IsVisible: true }", shared);
        var focusTransfer = shared.IndexOf("!search.Focus()", StringComparison.Ordinal);
        var recheck = shared.IndexOf("!CanOwnShortcut(search, grid)", focusTransfer, StringComparison.Ordinal);
        var selectAll = shared.IndexOf("search.SelectAll();", StringComparison.Ordinal);
        Assert.True(focusTransfer >= 0 && recheck > focusTransfer && selectAll > recheck);
        Assert.Contains("GridEditInteraction.HasActiveCellEditor(grid)", shared);
        Assert.Contains("search.SelectAll();", shared);
        var handler = source.IndexOf("private void EstimateView_PreviewKeyDown", StringComparison.Ordinal);
        var focus = source.IndexOf("TryFocusVisibleGridSearch()", handler, StringComparison.Ordinal);
        var guard = source.IndexOf("if (_isContract && _activeContractWorkspace != \"estimate\") return;", handler, StringComparison.Ordinal);
        Assert.True(handler >= 0 && focus > handler && guard > focus);
    }

    [Fact]
    public void MaterialsClearUsesSharedFocusedAnchorAndIgnoresRepeat()
    {
        var source = Source("EstimateView.Materials.cs");
        var start = source.IndexOf("private async void MaterialsGrid_PreviewKeyDown", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task ClearMaterialsAsync", start, StringComparison.Ordinal);
        var route = source[start..end];
        Assert.Contains("GridEditInteraction.IsEditorInput(e.OriginalSource as DependencyObject)", route);
        Assert.Contains("ContextMenuTarget.KeyboardCell(grid)", route);
        Assert.Contains("if (!cell.IsValid || cell.Column is not { } column) return;", route);
        Assert.True(route.IndexOf("if (e.IsRepeat) return;", StringComparison.Ordinal) <
            route.IndexOf("await ClearMaterialsAsync(", StringComparison.Ordinal));
    }

    [Fact]
    public void KeyboardMenuRejectsStaleCellAndLeavesEditorMenuAlone()
    {
        var source = Source("EstimateView.TemporaryView.cs");
        Assert.Contains("Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox", source);
        Assert.Contains("GridEditInteraction.IsEditorInput", source);
        Assert.Contains("keyboard && GridEditInteraction.HasActiveCellEditor(EstimateGrid)", source);
        Assert.Contains("!EstimateGrid.IsKeyboardFocusWithin", source);
        Assert.Contains("!EstimateGrid.SelectedItems.Contains(targetCell.Item)", source);
        Assert.Contains("!ReferenceEquals(EstimateGrid.CurrentItem, targetCell.Item)", source);
    }

    [Fact]
    public void SharedKeyboardTargetRequiresActualFocusedRowOrCell()
    {
        var source = Source("ContextMenuTarget.cs");
        Assert.Contains("GridEditInteraction.HasActiveCellEditor(grid)", source);
        Assert.Contains("if (!ReferenceEquals(owner, grid)) return false;", source);
        Assert.Contains("if (focusedRow is null ||", source);
        Assert.Contains("node is not DataGridRowHeader && GridEditInteraction.IsInteractiveCellPart(node)", source);
        Assert.Contains("node is ButtonBase or TextBoxBase or Selector or Thumb or PasswordBox or ScrollBar", Source("GridEditInteraction.cs"));
        Assert.Contains("ItemsControl.ItemsControlFromItemContainer(focusedRow) != grid", source);
        Assert.Contains("!ReferenceEquals(focusedRow.Item, grid.CurrentItem)", source);
        Assert.Contains("ReferenceEquals(focusedCell.Column, grid.CurrentCell.Column)", source);
    }
    [Fact]
    public void EditingAndClipboardShortcutsRequireTheActualFocusedCellAndMenuScope()
    {
        var source = Source("EstimateView.Undo.cs");
        var gate = source.IndexOf("!CanRunEditingClipboardShortcut(key, modifiers, replacementClipboard)", StringComparison.Ordinal);
        Assert.True(gate >= 0);
        foreach (var route in new[] { "RenameSection_Click(sender, e)", "DeletePosition_Click(sender, e)",
            "MoveSection_Click(sender, e)", "ReplaceRows_Click(sender, e)", "CopySelectedRows()",
            "PasteRows_Click(sender, e)", "Duplicate_Click(sender, e)", "AddFromCatalog_Click(sender, e)" })
            Assert.True(source.IndexOf(route, gate, StringComparison.Ordinal) > gate, route);
        var start = source.IndexOf("private bool CanRunEditingClipboardShortcut", StringComparison.Ordinal);
        var end = source.IndexOf("private static bool IsOneShotEstimateShortcut", start, StringComparison.Ordinal);
        var policy = source[start..end];
        Assert.Contains("ContextMenuTarget.KeyboardCell(EstimateGrid)", policy);
        Assert.Matches(@"var areaDelete\s*=\s*key\s*==\s*Key\.Delete\s*&&\s*_scopedReadNonce is not null\s*&&\s*selection\.Length\s*==\s*1;", policy);
        Assert.Matches(@"if \(!CommandSelectionCurrent\(selection, allowAreaSummary: reorder \|\| areaDelete\) \|\| !selection\.Any\(row => ReferenceEquals\(row, anchor\)\)\)\s*return false;", policy);
        Assert.Matches(@"if \(key == Key\.Delete && selection\.All\(row => !row\.IsSystem\)\)\s*return CanQueuePositionDelete\(selection\);", policy);
        Assert.True(policy.IndexOf("!CommandSelectionCurrent(selection, allowAreaSummary: reorder || areaDelete)", StringComparison.Ordinal) <
            policy.IndexOf("return CanQueuePositionDelete(selection);", StringComparison.Ordinal));
        Assert.Contains("!CanAppendImport(_serverRevision)", policy);
        var scopedOrder = policy.IndexOf("if (_scopedReadNonce is not null && reorder)", StringComparison.Ordinal);
        Assert.True(scopedOrder >= 0 && scopedOrder < policy.IndexOf("!CanAppendImport(_serverRevision)", StringComparison.Ordinal));
        Assert.Contains("ScopedStructureReady(document, selection, reorder: true)", policy);
        Assert.Contains("Key.Delete => single || positionsOnly", policy);
        Assert.Contains("Key.Up or Key.Down when modifiers == ModifierKeys.Alt", policy);
        Assert.Contains("CanReorderEstimateRows && (single || positionsOnly && IsDragPilot())", policy);
        Assert.Contains("Key.K => single", policy);
        Assert.Contains("Key.M => positionsOnly && CanPlaceEstimateRows", policy);
        Assert.Contains("row.Source.ParentPositionId is null && !row.Source.OutOfKp", policy);
        Assert.Contains("Key.V => single", policy);
        Assert.Contains("ReferenceEquals(Keyboard.FocusedElement, EstimateGrid)", policy);
        Assert.Contains("_rows.Count == 0 && EstimateGrid.SelectedItems.Count == 0", policy);
    }

}
