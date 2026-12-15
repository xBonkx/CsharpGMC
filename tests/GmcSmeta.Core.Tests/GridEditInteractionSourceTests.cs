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
        Assert.Contains("e.ClickCount is not (1 or 2)", code);
        Assert.Contains("column.SortMemberPath != \"supplier\"", code);
        Assert.Contains("Keyboard.Modifiers != ModifierKeys.None", code);
        Assert.Contains("grid.IsReadOnly", code);
        Assert.Contains("cell.IsEditing || cell.IsReadOnly", code);
        Assert.Contains("ButtonBase or TextBoxBase or Selector or Thumb", code);
        Assert.Contains("grid.BeginEdit(e)", code);
        Assert.Contains("ReferenceEquals(row.Item, grid.CurrentCell.Item)", code);
    }

    [Fact]
    public void EstimateMaterialsAndSummaryShareDirectTypingWithoutLateReselection()
    {
        var shared = Source("GridEditInteraction.cs");
        Assert.Contains("grid.Name is not (\"EstimateGrid\" or \"SummaryGrid\" or \"MaterialsGrid\"", shared);
        Assert.Contains("ReferenceEquals(cell.DataContext, current.Item)", shared);
        Assert.Contains("column is DataGridTemplateColumn ? grid.BeginEdit(e) : grid.BeginEdit()", shared);
        Assert.Contains("EditingCellContent(grid) is not { } content", shared);
        Assert.Contains("if (retry && editor.IsKeyboardFocusWithin) return true;", shared);
        Assert.Contains("FocusCurrentEditor(retry: true);", shared);
        Assert.Contains("editor.CaretIndex = start + e.Text.Length;", shared);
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
    public void SummaryNamesRequireDoubleMouseClickWithoutBlockingKeyboard()
    {
        var shared = Source("GridEditInteraction.cs");
        Assert.Contains("grid.Name == \"SummaryGrid\" && column.SortMemberPath == \"name\"", shared);
        Assert.Contains("if (e.ClickCount == 1 && doubleClickOnly) return;", shared);
        var panel = Source("EstimateSummaryPanel.xaml.cs");
        Assert.Contains("e.EditingEventArgs is MouseButtonEventArgs { ClickCount: < 2 }", panel);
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
        Assert.Contains("GridEditInteraction.FocusTextEditor(grid, e);", code);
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
    public void EstimateFocusesTemplateEditorAndRoutesPasteBeforeStructuralImport()
    {
        var cells = Source("EstimateView.Cells.cs");
        Assert.Contains("GridEditInteraction.FocusTextEditor(EstimateGrid, e);", cells);
        // Scoped manual area must use the exact original presented on entry,
        // never the latest projection or the legacy writer after a mode change.
        Assert.Contains("_scopedAreaEdit = (areaRow, areaNonce, areaOriginal);", cells);
        var areaGuard = cells.IndexOf("pinned.Nonce != _scopedReadNonce", StringComparison.Ordinal);
        var submit = cells.IndexOf("e.Cancel = !TrySubmitScopedCell(row, field, input);", StringComparison.Ordinal);
        var legacy = cells.IndexOf("else QueueSave(row.Id, field, input);", StringComparison.Ordinal);
        Assert.True(areaGuard >= 0 && submit > areaGuard && legacy > submit);
        Assert.Contains("!ReferenceEquals(pinned.Row, row)", cells);
        Assert.Contains("!ReferenceEquals(pinned.Original, currentOriginal)", cells);
        Assert.Contains("string.Equals(input, areaOriginal.InputText, StringComparison.Ordinal)", cells);
        Assert.Contains("if (!e.Cancel && field == \"area_manual\") _scopedAreaEdit = null;", cells);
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
        Assert.Contains("HasGridEdit(DataGrid? grid) => GridEditInteraction.HasPendingEdit(grid)", Source("EstimateView.xaml.cs"));
        Assert.Contains("IEditableCollectionView { IsEditingItem: true }", Source("GridEditInteraction.cs"));
        Assert.Contains("IEditableCollectionView { IsAddingNew: true }", Source("GridEditInteraction.cs"));
        Assert.Contains("MaterialsVisibleRows.SameReferences(existing, result)", materials);
        Assert.Contains("if (text == (column switch", Source("EstimateView.CostSummary.cs"));
        Assert.Contains("if (editor.Text == (column == \"cost\" ? row.CostRaw : row.SellRaw)) return;", Source("EstimateView.CostTotals.cs"));
    }
}
