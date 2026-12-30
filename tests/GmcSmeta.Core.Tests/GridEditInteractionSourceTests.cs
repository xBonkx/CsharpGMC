namespace GmcSmeta.Core.Tests;

public sealed class GridEditInteractionSourceTests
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
    public void SharedDoubleClickUsesNativeEditAndPreservesGuards()
    {
        Assert.Contains("GridEditInteraction.Install();", Source("App.xaml.cs"));
        var code = Source("GridEditInteraction.cs");
        Assert.Contains("RegisterClassHandler(typeof(DataGrid), Mouse.PreviewMouseDownEvent", code);
        Assert.Contains("e.ClickCount != 2", code);
        Assert.DoesNotContain("singleClickPrice", code);
        Assert.Contains("Keyboard.Modifiers != ModifierKeys.None", code);
        Assert.Contains("grid.IsReadOnly", code);
        Assert.Contains("cell.IsEditing || cell.IsReadOnly", code);
        Assert.Contains("ButtonBase or TextBoxBase or Selector or Thumb", code);
        Assert.Contains("grid.BeginEdit(e)", code);
        Assert.Contains("ReferenceEquals(row.Item, grid.CurrentCell.Item)", code);
    }

    [Fact]
    public void MouseEditDoesNotFollowReusedRowAcrossProjectionChange()
    {
        var shared = Source("GridEditInteraction.cs");
        var from = shared.IndexOf("private static void BeginOnDoubleClick", StringComparison.Ordinal);
        var to = shared.IndexOf("internal static void FocusTextEditor", from, StringComparison.Ordinal);
        var route = shared[from..to];
        Assert.Contains("ReferenceEquals(grid.ItemsSource, itemsSource)", route);
        Assert.Contains("Ancestor<DataGrid>(cell) == grid", route);
        Assert.Contains("Ancestor<DataGridRow>(cell) == row", route);
        var focus = route.IndexOf("cell.Focus()", StringComparison.Ordinal);
        var select = route.IndexOf("grid.CurrentCell = ", StringComparison.Ordinal);
        var edit = route.IndexOf("grid.BeginEdit(e)", StringComparison.Ordinal);
        Assert.True(focus >= 0 && focus < select && select < edit);
        Assert.Contains("if (!SameTarget())", route[focus..select]);
        Assert.Contains("if (!SameTarget() || !SameCurrent())", route[select..edit]);
        Assert.Contains("e.Handled = true", route[focus..select]);
        Assert.Contains("e.Handled = true", route[select..edit]);
    }

    [Fact]
    public void EstimateMaterialsAndSummaryShareDirectTypingWithoutLateReselection()
    {
        var shared = Source("GridEditInteraction.cs");
        Assert.Contains("grid.Name is not (\"EstimateGrid\" or \"SummaryGrid\" or \"MaterialsGrid\"", shared);
        Assert.Contains("ReferenceEquals(cell.DataContext, current.Item)", shared);
        Assert.Contains("column is DataGridTemplateColumn ? grid.BeginEdit(e) : grid.BeginEdit()", shared);
        Assert.Contains("EditingCellContent(grid,mountedRow,cell) is not { } candidate", shared);
        Assert.Contains("if (retry && editor.IsKeyboardFocusWithin)", shared);
        Assert.Contains("FocusCurrentEditor(retry: true);", shared);
        Assert.Contains("editor.CaretIndex = start + e.Text.Length;", shared);
    }

    [Fact]
    public void FirstTypedCharacterCannotFollowAReplacedEditorThroughRoutedCallbacks()
    {
        var shared = Source("GridEditInteraction.cs");
        var from = shared.IndexOf("private static void BeginOnTyping", StringComparison.Ordinal);
        var to = shared.IndexOf("private static bool IsTotalsArticleCell", from, StringComparison.Ordinal);
        var route = shared[from..to];
        Assert.Contains("ReferenceEquals(grid.ItemsSource, itemsSource)", route);
        Assert.Contains("ReferenceEquals(EditingCellContent(grid,mountedRow,cell), content)", route);
        Assert.Contains("ReferenceEquals(FindTextEditor(content), editor)", route);
        var focus = route.IndexOf("editor.Focus()", StringComparison.Ordinal);
        var selection = route.IndexOf("editor.SelectAll()", StringComparison.Ordinal);
        var dispatch = route.IndexOf("editor.RaiseEvent(forwarded)", StringComparison.Ordinal);
        var write = route.IndexOf("editor.SelectedText = e.Text", StringComparison.Ordinal);
        var caret = route.IndexOf("editor.CaretIndex", StringComparison.Ordinal);
        Assert.True(focus >= 0 && focus < selection && selection < dispatch && dispatch < write && write < caret);
        Assert.Contains("!SameEditor()", route[focus..selection]);
        Assert.Contains("!SameEditor()", route[selection..dispatch]);
        Assert.Contains("SameEditor()", route[dispatch..write]);
        Assert.Contains("SameEditor()", route[write..caret]);
        Assert.Contains("e.Handled = true", route[..dispatch]);
    }

    [Fact]
    public void FinancialCellPasteUsesExistingEditorBeforeFocusAndRejectsOtherTargets()
    {
        var shared = Source("GridEditInteraction.cs");
        Assert.Contains("RegisterClassHandler(typeof(DataGrid), Keyboard.PreviewKeyDownEvent", shared);
        var start = shared.IndexOf("private static void PasteIntoFinancialCell", StringComparison.Ordinal);
        var end = shared.IndexOf("private static void BeginOnTyping", start, StringComparison.Ordinal);
        var route = shared[start..end];
        Assert.Contains("e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control", route);
        Assert.Contains("grid.Name is not (\"MaterialsGrid\" or \"SummaryGrid\")", route);
        Assert.Contains("grid.IsReadOnly", route);
        Assert.Contains("IsEditorInput(source)", route);
        Assert.Contains("IsEditing: true, IsEnabled: true, IsReadOnly: false", route);
        Assert.Contains("Ancestor<DataGrid>(cell) != grid", route);
        Assert.Contains("cell.Column != column || !ReferenceEquals(cell.DataContext, current.Item)", route);
        Assert.Contains("if (TryPasteInEditingCell(grid)) e.Handled = true;", route);
        Assert.DoesNotContain("PasteRows", route);
    }

    [Fact]
    public void TextCellsRejectNativeSingleClickAndModifiedSelectionWithoutReplacingSelection()
    {
        var shared = Source("GridEditInteraction.cs");
        Assert.Contains("RegisterClassHandler(typeof(DataGridCell), CommandManager.PreviewCanExecuteEvent", shared);
        Assert.Contains("e.Command != DataGrid.BeginEditCommand", shared);
        Assert.Contains("{ ChangedButton: MouseButton.Left } mouse", shared);
        Assert.Contains("mouse.ClickCount != 1 && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0", shared);
        Assert.Contains("e.ChangedButton != MouseButton.Left || e.ClickCount != 2 || Keyboard.Modifiers != ModifierKeys.None", shared);
        Assert.Contains("cell.Column is DataGridCheckBoxColumn or DataGridComboBoxColumn", shared);
        var panel = Source("EstimateSummaryPanel.xaml.cs");
        Assert.DoesNotContain("ClickCount", panel);
        Assert.Contains("Owner?.SummaryGrid_BeginningEdit(sender, e);", panel);
        Assert.Contains("QueueSummaryCellAsync(", Source("EstimateView.CostSummary.cs"));
    }

    [Theory]
    [InlineData("EstimateView.Materials.cs")]
    [InlineData("EstimateView.CostSummary.cs")]
    [InlineData("EstimateView.CostTotals.cs")]
    public void FinancialEditorsUseSingleGuardedFocusCallback(string file)
    {
        var code = Source(file);
        if (file == "EstimateView.CostSummary.cs")
        {
            var preparing = code[code.IndexOf("internal void SummaryGrid_PreparingCellForEdit(", StringComparison.Ordinal)..
                code.IndexOf("internal void SummaryGrid_CellEditEnding(", StringComparison.Ordinal)];
            Assert.Contains("var captured=_scopedSummaryInlineEdit;", preparing);
            Assert.Contains("_mixedSummaryDraft is { Reopening: true } draft && ReferenceEquals(draft.Edit.Row,e.Row.Item)", preparing);
            Assert.Contains("ReferenceEquals(draft.Edit.Column,e.Column)) {RememberSummaryEditor(captured,e);return;}", preparing);
            Assert.Contains("GridEditInteraction.FocusTextEditor(grid, e, trackAcceptedEditor: _scopedReadNonce is not null && captured is not null && SummaryColumnKey(e.Column)!=\"supplier\");", preparing);
            Assert.Single(preparing.Split("GridEditInteraction.FocusTextEditor(", StringSplitOptions.None).Skip(1));
        }
        else
        {
            var method = file == "EstimateView.Materials.cs" ? "MaterialsGrid" : "TotalsGrid";
            var preparing = code[code.IndexOf(method+"_PreparingCellForEdit(", StringComparison.Ordinal)..
                code.IndexOf(method+"_CellEditEnding(", StringComparison.Ordinal)];
            Assert.Single(preparing.Split("GridEditInteraction.FocusTextEditor(", StringSplitOptions.None).Skip(1));
            Assert.Matches(@"GridEditInteraction\.FocusTextEditor\(grid,\s*e,\s*trackAcceptedEditor:", preparing);
            Assert.Contains("_scopedReadNonce is not null", preparing);
            if(file == "EstimateView.Materials.cs")
                Assert.Contains("captured is {Field:\"name\" or \"unit\"}", preparing);
            else
            {
                Assert.Contains("captured is not null", preparing);
                Assert.Contains("ReferenceEquals(captured.Row,e.Row.Item) && ReferenceEquals(captured.Column,e.Column)", preparing);
            }
        }
        Assert.DoesNotContain("editor.Loaded += onLoaded", code);
        var shared = Source("GridEditInteraction.cs");
        Assert.Contains("DispatcherPriority.Loaded", shared);
        Assert.Contains("!grid.IsKeyboardFocusWithin", shared);
        Assert.Contains("ReferenceEquals(grid.CurrentCell.Item, item)", shared);
        Assert.Contains("IsEditing: true", shared);
        var focusStart = shared.IndexOf("internal static void FocusTextEditor", StringComparison.Ordinal);
        var focusEnd = shared.IndexOf("internal static bool TryPasteInEditingCell", focusStart, StringComparison.Ordinal);
        Assert.Equal(1, shared[focusStart..focusEnd].Split("editor.SelectAll();", StringSplitOptions.None).Length - 1);
        Assert.Contains("private static void BeginOnTyping", shared);
    }

    [Fact]
    public void DeferredEditorFocusCannotSelectTextAfterSynchronousOwnershipChange()
    {
        var shared = Source("GridEditInteraction.cs");
        var from = shared.IndexOf("internal static void FocusTextEditor", StringComparison.Ordinal);
        var to = shared.IndexOf("internal static bool TryPasteInEditingCell", from, StringComparison.Ordinal);
        var route = shared[from..to];
        Assert.Contains("ReferenceEquals(grid.ItemsSource, itemsSource)", route);
        Assert.Contains("ReferenceEquals(EditingCellContent(grid,row,cell), element)", route);
        Assert.Contains("ReferenceEquals(pinnedEditor, editor)", route);
        var template = route.IndexOf("ApplyInputTemplate(grid,presenter,", StringComparison.Ordinal);
        var focus = route.IndexOf("editor.Focus()", StringComparison.Ordinal);
        var select = route.IndexOf("editor.SelectAll();", StringComparison.Ordinal);
        var retry = route.IndexOf("QueueFocusRetry(grid,retry);", StringComparison.Ordinal);
        Assert.True(template >= 0 && template < focus && focus < select && select < retry);
        Assert.Contains("!OwnsEdit()", route[template..focus]);
        Assert.Contains("!OwnsEdit()", route[focus..select]);
        Assert.Contains("!ReferenceEquals(FindTextEditor(element), editor)", route[focus..select]);
        Assert.Contains("if (ownershipLost) return;", route[select..retry]);
        Assert.Contains("FocusCurrentEditor(retry: true);", route[select..retry]);
        Assert.Contains("if(_typingFocusGesture?.TryDefer(grid,row,column,element,itemsSource,pinnedEditor,retry)==true)return;", route[select..retry]);
        var queue = shared[shared.IndexOf("private static void QueueFocusRetry", StringComparison.Ordinal)..from];
        Assert.Contains("grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,retry);", queue);
        Assert.Contains("else QueueFocusRetry(grid,pending);", shared);
    }

    [Fact]
    public void IdleRowCleanupRefusesReplacementProjectionAndNewAddTransaction()
    {
        var shared = Source("GridEditInteraction.cs");
        var start = shared.IndexOf("internal static bool FinishIdleRowEdit", StringComparison.Ordinal);
        var end = shared.IndexOf("internal static bool IsEditorInput", start, StringComparison.Ordinal);
        var route = shared[start..end];
        var probe = route.IndexOf("EditingCellContent(grid)", StringComparison.Ordinal);
        var commit = route.IndexOf("grid.CommitEdit(DataGridEditingUnit.Row,true)", StringComparison.Ordinal);
        Assert.True(probe > 0 && commit > probe);
        Assert.Contains("if(!FinishAcceptedCurrentEditor(grid,ownerCurrent))return false;", route[..probe]);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, itemsSource)", route[..probe]);
        Assert.Contains("ReferenceEquals(grid.Items, editView)", route[..probe]);
        Assert.Contains("ReferenceEquals(grid.CurrentCell.Item, cell.Item)", route[..probe]);
        Assert.Contains("ReferenceEquals(grid.CurrentCell.Column, cell.Column)", route[..probe]);
        Assert.Contains("EditingCellContent(grid) is not null || HasUnacceptedTrackedEditor(grid)", route[probe..commit]);
        Assert.Contains("!SameContext() || !editView.IsEditingItem || editView.IsAddingNew", route[probe..commit]);
        Assert.Contains("ReferenceEquals(editView.CurrentEditItem, owner)", route[probe..commit]);
        Assert.Contains("!SameContext() || HasPendingEdit(grid)", route[commit..]);
        Assert.Contains("RetireSettledNativeEditors(grid,SameContext);", route[commit..]);
        Assert.Contains("!HasLayoutBlockingEdit(grid) && SameContext() && !HasPendingEdit(grid)", route[commit..]);
        // A realized editor is closed only by its native exact already-accepted ticket.
        var accepted = shared[shared.IndexOf("private static bool FinishAcceptedCurrentEditor(", StringComparison.Ordinal)..
            shared.IndexOf("private static bool HasTrackedEditingCell(", StringComparison.Ordinal)];
        Assert.Contains("if(AcceptedCurrentEditor(grid) is not {} ticket || ownerCurrent?.Invoke()==false)return false;", accepted);
        Assert.Contains("ReferenceEquals(ticket.Source,grid.ItemsSource)", accepted);
        Assert.Contains("ReferenceEquals(ticket.Item,grid.CurrentCell.Item)", accepted);
        Assert.Contains("ReferenceEquals(ticket.Column,grid.CurrentCell.Column)", accepted);
        Assert.Contains("SameCell() && ReferenceEquals(AcceptedCurrentEditor(grid),ticket)", accepted);
        Assert.Contains("grid.CommitEdit(DataGridEditingUnit.Cell,true) && SameCell() && EditingCellContent(grid) is null", accepted);
        var retire = shared[shared.IndexOf("private static void RetireSettledNativeEditors(", StringComparison.Ordinal)..
            shared.IndexOf("internal static bool HasLayoutBlockingEdit(", StringComparison.Ordinal)];
        Assert.Contains("!NativeRowIdle(grid)", retire);
        Assert.Contains("EditingCellContent(grid) is not null", retire);
        var orphan = shared[shared.IndexOf("private static bool NativeRowIdle", StringComparison.Ordinal)..
            shared.IndexOf("private static void RetireSettledNativeEditors(", StringComparison.Ordinal)];
        Assert.Contains("{IsEditingItem:false,IsAddingNew:false}", orphan);
        Assert.Contains("edit.Mounted(grid) && edit.Accepted && edit.AcceptedBox is {} box", orphan);
        Assert.Contains("!edit.Cell.IsKeyboardFocusWithin", orphan);
        Assert.Contains("ReferenceEquals(current,edit.Element)", orphan);
        Assert.Contains("!Validation.GetHasError(edit.Cell)", orphan);
        Assert.Contains("ownerCurrent?.Invoke()==false || !ExactPresentation() || ownerCurrent?.Invoke()==false || !ExactPresentation()", orphan);
        Assert.True(orphan.IndexOf("!ExactPresentation()", StringComparison.Ordinal) < orphan.IndexOf("edit.Cell.IsEditing=false", StringComparison.Ordinal));
    }

    [Fact]
    public void OrdinaryAreaTypingAndClearingRecheckThePinnedEditorBeforeFifoAndDoNotClearItsReplacement()
    {
        var cells = Source("EstimateView.Cells.cs");
        var commit = cells[cells.IndexOf("private void EstimateGrid_CellEditEnding(", StringComparison.Ordinal)..
            cells.IndexOf("private static string? Field(", StringComparison.Ordinal)];
        var exact = commit.IndexOf("bool AreaCommitCurrent()", StringComparison.Ordinal);
        var submit = commit.IndexOf("TrySubmitScopedCell(row, field, input, AreaOwnerCurrent)", StringComparison.Ordinal);
        var release = commit.IndexOf("if (!e.Cancel && field == \"area_manual\" && ReferenceEquals(areaCommit, _scopedAreaEdit))", StringComparison.Ordinal);
        Assert.True(exact >= 0 && submit > exact && release > submit);
        Assert.Contains("!ReferenceEquals(areaCommit, _scopedAreaEdit)", commit[exact..submit]);
        var handoff = commit[exact..submit];
        Assert.Contains("areaOriginal, _scopedEstimateVisit);", cells);
        Assert.Contains("var areaRefused = true;", handoff);
        Assert.Contains("areaRefused = _detached || !EstimateTablePanel.IsLoaded || !EstimateTablePanel.IsVisible ||", handoff);
        Assert.Contains("areaCommit?.Visit != _scopedEstimateVisit || !AreaCommitCurrent() ||", handoff);
        Assert.Contains("return !areaRefused;", handoff);
        Assert.Contains("ordinaryRootArea && pinned.Visit != _scopedEstimateVisit", handoff);
        Assert.Contains("field == \"area_manual\" && (ordinaryRootArea || string.IsNullOrWhiteSpace(input))", handoff);
        Assert.Contains("areaCommit?.Row is { IsSub: false, Source.ParentPositionId: null }", commit[..exact]);
        Assert.Contains("_doc is { Kind: \"kp\", IsStage: false }", commit[..exact]);
        Assert.Contains("AreaOwnerCurrent) || areaRefused", commit[submit..release]);

        var scoped = Source("EstimateView.ScopedCells.cs");
        Assert.Contains("SubmitScopedCellAsync(prepared, ids, row.Source.Name, field, input, ownerBeforeAdmission)", scoped);
        Assert.Matches(@"recoveryPositions: ids.Count == 0 \? null : ids,\s+ownerBeforeAdmission: ownerBeforeAdmission", scoped);
        var shared = Source("EstimateView.ScopedDiscount.cs");
        var dispatch = shared[shared.IndexOf("private async Task<ScopedDispatchOutcome> DispatchScopedEstimateAsync(", StringComparison.Ordinal)..];
        var refusal = dispatch.IndexOf("if (ownerBeforeAdmission?.Invoke() == false)", StringComparison.Ordinal);
        var reserve = dispatch.IndexOf("var reservation = _scopedOrder.Reserve();", StringComparison.Ordinal);
        Assert.True(refusal >= 0 && reserve > refusal);
        Assert.Contains("OwnerRefused: true", dispatch[refusal..reserve]);
    }

    [Fact]
    public void EstimateFocusesTemplateEditorAndRoutesPasteBeforeStructuralImport()
    {
        var cells = Source("EstimateView.Cells.cs");
        Assert.Contains("GridEditInteraction.FocusTextEditor(EstimateGrid, e);", cells);
        // Scoped manual area must use the exact original presented on entry,
        // never the latest projection or the legacy writer after a mode change.
        Assert.Contains("_scopedAreaEdit = new(areaRow, e.Column, areaEditor, areaNonce, _sqlConnectionString,", cells);
        Assert.Contains("!ReferenceEquals(pinned.Column, e.Column)", cells);
        Assert.Contains("!ReferenceEquals(pinned.Editor, editor)", cells);
        Assert.Contains("pinned.Connection != _sqlConnectionString", cells);
        Assert.Contains("pinned.Contract != _contractId", cells);
        Assert.Contains("pinned.Session != _scopedSession", cells);
        Assert.Contains("pinned.Cursor is not { IsPartial: false } || !ReferenceEquals(pinned.Cursor, _scopedCursor)", cells);
        var areaGuard = cells.IndexOf("pinned.Nonce != _scopedReadNonce", StringComparison.Ordinal);
        var submit = cells.IndexOf("e.Cancel = !TrySubmitScopedCell(row, field, input, AreaOwnerCurrent)", StringComparison.Ordinal);
        var otherSubmit = cells.IndexOf("(directOrigin?.GroupFifo is not null || CanEditIdentityCell(row, field) || field==\"note\" && AddressedNoteEditorReady(row,out _,out _))", StringComparison.Ordinal);
        var legacy = cells.IndexOf("else QueueSave(row.Id, field, input);", StringComparison.Ordinal);
        var competingFormula = cells.IndexOf("resolved=ResolveEstimateFormulaEdit(e,out formulaUnchanged,out scopedFormulaInput);", StringComparison.Ordinal);
        var competingStage = cells.IndexOf("!SaveInlineStageCell(row, e.Column, stageEditor.Text)", StringComparison.Ordinal);
        var competingDraft = cells.IndexOf("!CommitPendingInsertCell(row, field, input)", StringComparison.Ordinal);
        Assert.True(areaGuard >= 0 && areaGuard < competingFormula && areaGuard < competingStage && areaGuard < competingDraft);
        Assert.Contains("if ((_scopedAreaEdit is not null ||", cells);
        Assert.Contains("field != \"area_manual\" || _inlineStageColumns.Contains(e.Column)", cells);
        Assert.True(areaGuard >= 0 && submit > areaGuard && otherSubmit > submit && legacy > otherSubmit);
        Assert.Contains("? () => TextCommitCurrent() && FormulaCommitCurrent()", cells[otherSubmit..legacy]);
        Assert.Contains("(field != \"area_manual\" || AreaCommitCurrent()) : null", cells[otherSubmit..legacy]);
        Assert.Contains("financialEditorCurrent:() => TextCommitCurrent() && FormulaCommitCurrent()", cells[otherSubmit..legacy]);
        Assert.Contains("!ReferenceEquals(pinned.Row, row)", cells);
        Assert.Contains("!ReferenceEquals(pinned.Original, DisplayedAreaOriginal(row.Id))", cells);
        Assert.Contains("string.Equals(input, AreaOriginalText(areaOriginal), StringComparison.Ordinal)", cells);
        Assert.Contains("if (!e.Cancel && field == \"area_manual\" && ReferenceEquals(areaCommit, _scopedAreaEdit)) _scopedAreaEdit = null;", cells);
        // Exact text originals are pinned before typing/clearing. An own
        // FIFO receipt is preferred to the initial snapshot, never a later
        // peer original. Losing the editor or protocol cannot allow fallback.
        Assert.Contains("field is \"note\" or \"basis\" or \"name\" or \"unit\"", cells);
        Assert.Contains("BeginScopedTextEdit(e);", cells);
        Assert.Contains("DisplayedTextOriginal(row.Id, field) is not { } original", cells);
        Assert.Contains("_scopedCellBurst?.Text.GetValueOrDefault((id, field))", cells);
        Assert.Contains("editor.Unloaded += ScopedTextEditor_Unloaded;", cells);
        Assert.Contains("textEdit.Editor.Unloaded -= ScopedTextEditor_Unloaded;", cells);
        Assert.Contains("_scopedTextEditStarted || ", cells);
        Assert.Contains("!ReferenceEquals(textEdit.Editor, editor)", cells);
        Assert.Contains("textEdit.Nonce != _scopedReadNonce", cells);
        Assert.Contains("textEdit.Connection != _sqlConnectionString", cells);
        Assert.Contains("textEdit.Contract != _contractId", cells);
        Assert.Contains("textEdit.Session != _scopedSession", cells);
        Assert.Contains("!ReferenceEquals(textEdit.Cursor, _scopedCursor)", cells);
        var textGuard = cells.IndexOf("!ReferenceEquals(textEdit.Original, DisplayedTextOriginal(row.Id, field))", StringComparison.Ordinal);
        var textNoOp = cells.IndexOf("string.Equals(input, text.InitialInput, StringComparison.Ordinal)", StringComparison.Ordinal);
        Assert.True(textGuard >= 0 && textNoOp > textGuard && otherSubmit > textNoOp && legacy > otherSubmit);
        // A retained scoped text edit must not be reinterpreted as a draft,
        // stage or other field when a stale event comes back from WPF.
        var formula = cells.IndexOf("resolved=ResolveEstimateFormulaEdit(e,out formulaUnchanged,out scopedFormulaInput);", StringComparison.Ordinal);
        var stage = cells.IndexOf("!SaveInlineStageCell(row, e.Column, stageEditor.Text)", StringComparison.Ordinal);
        var draft = cells.IndexOf("!CommitPendingInsertCell(row, field, input)", StringComparison.Ordinal);
        Assert.True(textGuard < formula && textGuard < stage && textGuard < draft);
        Assert.Contains("row is not { IsPendingInsert: false, IsSystem: false, IsTypeHeader: false }", cells);

        Assert.Contains("_scopedTextEdit is { PreserveUntouched: true }", cells);
        Assert.Contains("editor.Text, e.EditingEventArgs is not TextCompositionEventArgs", cells);
        Assert.Contains("if (!e.Cancel && IsEstimateTextField(field)) EndScopedTextEdit();", cells);
        var writer = Source("EstimateView.ScopedCells.cs");
        Assert.Contains("_scopedCellBurst?.Text.GetValueOrDefault((row.Id, field))", writer);
        Assert.Contains("SqlSchema32NoteCommand.Create(nonce, field==\"note\"?MixedNoteWriterOriginal(\"estimate\",original):original, Guid.NewGuid(), _scopedSession, input)", writer);
        var mixed = Source("EstimateView.CostTabIdentity.cs");
        var noteRebase = mixed[mixed.IndexOf("private SqlNoteWriteBaseline MixedNoteWriterOriginal", StringComparison.Ordinal)..
            mixed.IndexOf("private SqlEstimateIdentityCommand CreateMixedAwareRootText", StringComparison.Ordinal)];
        Assert.Contains("!InputVisitCurrent(lease)", noteRebase);
        Assert.Contains("!ConfirmedMixedNoteEditor(burst,note.PositionId,note.Field,mode)", noteRebase);
        Assert.Contains("RebaseConfirmedTextNote(source,head.Command,head.Completion.Result.ScopedResult,note,_scopedSession)", noteRebase);
        Assert.Contains("throw new SqlWriteDependencyException", noteRebase);
        var shared = Source("GridEditInteraction.cs");
        Assert.Contains("presenter.ApplyTemplate();", shared);
        Assert.Contains("if (FocusCurrentEditor()) return;", shared);
        Assert.Contains("ApplicationCommands.Paste.Execute(null, editor);", shared);
        Assert.Contains("e.EditingEventArgs is not TextCompositionEventArgs", shared);
        var shortcuts = Source("EstimateView.Undo.cs");
        var cellPaste = shortcuts.IndexOf("GridEditInteraction.TryPasteInEditingCell(EstimateGrid)", StringComparison.Ordinal);
        var rowPaste = shortcuts.IndexOf("PasteRows_Click(sender, e)", StringComparison.Ordinal);
        Assert.True(cellPaste >= 0 && rowPaste > cellPaste);
    }

    [Fact]
    public void UnchangedFinancialEditorsDoNotWriteAndCacheDoesNotResetMaterialEdit()
    {
        var materials = Source("EstimateView.Materials.cs");
        Assert.Contains("if (text == (column switch", materials);
        Assert.Contains("=> row.Supplier", materials);
        // e4f7b4d5: проверка редактирования вынесена в общий хелпер HasGridEdit.
        Assert.Contains("if (!force && (HasGridEdit(MaterialsGrid) || _materialsBusy)) return;", materials);
        Assert.Contains("grid is not null && GridEditInteraction.HasLayoutBlockingEdit(grid);", Source("EstimateView.xaml.cs"));
        Assert.Contains("HasPendingEdit(grid) || EditingCellContent(grid) is not null || HasTrackedEditingCell(grid);", Source("GridEditInteraction.cs"));
        Assert.Contains("HasTrackedEditingCell(DataGrid grid)=>LiveNativeEditors(grid)?.Count>0", Source("GridEditInteraction.cs"));
        Assert.Contains("IEditableCollectionView { IsEditingItem: true }", Source("GridEditInteraction.cs"));
        Assert.Contains("IEditableCollectionView { IsAddingNew: true }", Source("GridEditInteraction.cs"));
        Assert.Contains("MaterialsVisibleRows.SameReferences(existing, result)", materials);
        var summary = Source("EstimateView.CostSummary.cs");
        var summaryEdit = summary.IndexOf("internal void SummaryGrid_CellEditEnding(", StringComparison.Ordinal);
        Assert.True(summaryEdit >= 0);
        const string noOp = "if (CostEditorUnchanged(originalEdit?.NativeLiteral,SummaryInlineText(row,column),text))";
        var guard = summary.IndexOf(noOp, summaryEdit, StringComparison.Ordinal);
        var scopedWrite = summary.IndexOf("_ = SubmitScopedCellAsync(prepared, ids, row.Name, field, text,", summaryEdit, StringComparison.Ordinal);
        var legacyWrite = summary.IndexOf("_ = SummaryCommitAsync(column, ids, text, _summaryRevision);", summaryEdit, StringComparison.Ordinal);
        Assert.True(guard >= summaryEdit && scopedWrite > guard && legacyWrite > scopedWrite);
        var noOpBranch = summary[(guard + noOp.Length)..summary.IndexOf('}', guard)];
        Assert.Matches(@"^\s*\{\s*HandedOff\(originalEdit,text\);\s*return;\s*$", noOpBranch);
        var handoff = summary[summary.IndexOf("void ClearEdit(ScopedSummaryInlineEdit? edit)", summaryEdit, StringComparison.Ordinal)..
            summary.IndexOf("if (e.EditAction != DataGridEditAction.Commit)", summary.IndexOf("void ClearEdit(ScopedSummaryInlineEdit? edit)", summaryEdit, StringComparison.Ordinal), StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(_scopedSummaryInlineEdit,edit))_scopedSummaryInlineEdit=null", handoff);
        Assert.Contains("endingEditor?.Text==input", handoff);
        Assert.Contains("GridEditInteraction.MarkAcceptedCellEdit(ownerGrid,e);", handoff);
        Assert.Contains("if(edit is not null)edit.HandedOffInput=input;", handoff);
        Assert.Contains("try { ResolvedNativeEditor(input); }", handoff);
        Assert.Contains("finally { ClearEdit(edit); }", handoff);
        Assert.DoesNotContain("SubmitScopedCellAsync", handoff);
        Assert.DoesNotContain("SummaryCommitAsync", handoff);
        var unchanged = Source("EstimateView.PricePreview.cs");
        Assert.Contains("literal is null ? input==displayed : literal.Length==0 ? string.IsNullOrWhiteSpace(input)", unchanged);
        Assert.Contains("string.Equals(formula,NumberText.FormulaText(input),StringComparison.Ordinal)", unchanged);
        Assert.Contains(": NumberText.SamePlainLiteral(literal,input);", unchanged);
        var totals = Source("EstimateView.CostTotals.cs");
        var totalsNoOp = totals.IndexOf("if (editor.Text == ((transport is { Standalone: true } ? transport.OpenInput : null) ??", StringComparison.Ordinal);
        var totalsField = totals.IndexOf("var field = TotalsField(row.Key, column);", totalsNoOp, StringComparison.Ordinal);
        Assert.True(totalsNoOp >= 0 && totalsField > totalsNoOp);
        var totalsBranch = totals[totalsNoOp..totalsField];
        Assert.Contains("PendingArticlePredecessor(row,column)?.Recovery.Input ?? (column == \"cost\" ? row.CostRaw : row.SellRaw)", totalsBranch);
        Assert.Contains("if (transport is not null) { transport.HandedOffInput = editor.Text; Resolved(editor.Text); }", totalsBranch);
        Assert.Contains("return;", totalsBranch);
        Assert.DoesNotContain("Submit", totalsBranch);
    }
}
