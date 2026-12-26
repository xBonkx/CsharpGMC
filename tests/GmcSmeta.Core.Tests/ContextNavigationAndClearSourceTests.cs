namespace GmcSmeta.Core.Tests;

public sealed class ContextNavigationAndClearSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void NavigationTargetsHeaderNotExpandedChildrenOrOldSelection()
    {
        var main = Source("MainWindow.xaml.cs");
        Assert.Contains("TreeViewItem? target = keyboard ? FocusedNavigationNode() : NavigationNodeUnderMouse();", main);
        Assert.Contains("if (keyboard && target is null)", main);
        Assert.Contains("Border { Name: \"HeaderBorder\", TemplatedParent: TreeViewItem item }", main);
        Assert.Contains("if (node is TreeViewItem) return null;", main);
        Assert.Contains("x:Name=\"HeaderBorder\"", Source("MainWindow.xaml"));
        Assert.Contains("ReferenceEquals(currentNode, target)", main);
        Assert.Contains("Equals(fresh, selected)", main);
        Assert.Contains("Equals(current, doc)", main);
        Assert.Contains("RunDocumentWrite(() => DeleteSqlServerContractFlow(doc))", main);
        Assert.Contains("AddDocumentFileMenu(menu, doc, ValidDocumentTarget)", main);
        Assert.Contains("menuTarget?.Invoke() != false", main);
    }

    [Fact]
    public void NavigationKeyboardRequiresFocusedSelectedNodeAndDoesNotStealEditorF2()
    {
        var main = Source("MainWindow.xaml.cs");
        var start = main.IndexOf("private void Window_PreviewKeyDown", StringComparison.Ordinal);
        var end = main.IndexOf("private ObjectRow? CommandObject()", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var route = main[start..end];
        Assert.Contains("FocusedNavigationNode() is { Tag: ObjectRow target } node", route);
        Assert.Contains("!e.IsRepeat && _objectNodes.TryGetValue(target.Id, out var currentNode)", route);
        Assert.Contains("ReferenceEquals(currentNode, node)", route);
        Assert.Contains("RenameObject(target);", route);
        Assert.DoesNotContain("RenameSelectedObject", route);
        Assert.Contains("FocusedNavigationNode() => ContextMenuTarget.KeyboardTreeNode(NavigationTree)", main);
        var shared = Source("ContextMenuTarget.cs");
        Assert.Contains("!tree.IsKeyboardFocusWithin", shared);
        Assert.Contains("Keyboard.FocusedElement is not TreeViewItem { IsSelected: true, IsEnabled: true, IsVisible: true } item", shared);
        Assert.Contains("ReferenceEquals(tree.SelectedItem, item) || ReferenceEquals(tree.SelectedItem, item.Header)", shared);
        Assert.Contains("return ReferenceEquals(owner, tree) ? item : null;", shared);
        Assert.Contains("ContextMenuTarget.OpenRowMenu(keyboard ? target! : NavigationTree, e, menu);", main);
    }

    [Theory]
    [InlineData("Цена клиенту", "price")]
    [InlineData("Закуп за ед.", "purchase_price")]
    [InlineData("Факт по счёту", "cost_price")]
    [InlineData("Поставщик", "supplier")]
    [InlineData("Пометки", "cost_note")]
    public void MaterialsClearUsesActualColumnAndCapturedDocument(string caption, string field)
    {
        var code = Source("EstimateView.Materials.cs");
        Assert.Contains("\"" + caption + "\" => (\"" + field + "\",", code);
        Assert.Contains("ContextMenuTarget.TargetCell(MaterialsGrid, e)", code);
        Assert.Contains("CanExecute() && GridSelectionScope.ContainsCell(MaterialsGrid, cell) && MaterialsClearIds(clear.Field, cell.Column).SequenceEqual(clearIds)", code);
        Assert.Contains("contractId != _contractId || connectionString != _sqlConnectionString", code);
        Assert.Contains("ClearMaterialCells(connection, contract, ids, field, expected)", code);
        Assert.Contains("MessageBoxResult.No", code);
    }

    [Fact]
    public void ClearingAnExistingPurchasePlanUsesTheExactSingleRowWriterAndKeepsTheModalOwner()
    {
        var code = Source("EstimateView.Materials.cs");
        var select = code.IndexOf("private MaterialsRow[]? ScopedMaterialsSelection(", StringComparison.Ordinal);
        var submit = code.IndexOf("private async Task SubmitScopedMaterialsSelectionAsync(", StringComparison.Ordinal);
        Assert.Contains("clearExistingPlan: ExistingMaterialsPlanClear(field, ids, rows)", code[select..submit]);
        Assert.Contains("ScopedExistingMaterialsPrice(row, field, cursor) is { } direct", code);
        Assert.Contains("direct.Cell.Value.Value is not null || direct.Cell.FormulaEvidence.Value is not null", code);
        Assert.Contains("markupRow: existingPlanRow", code[submit..]);

        var start = code.IndexOf("private async Task ClearMaterialsAsync(", StringComparison.Ordinal);
        var end = code.IndexOf("if (!MaterialsSnapshotReady", start, StringComparison.Ordinal);
        var clear = code[start..end];
        Assert.Contains("ExistingMaterialsPlanClear(field, ids, selection)", clear);
        Assert.Contains("field == \"cost_price\" || existingPlanClear", clear);
        Assert.Contains("!ReferenceEquals(clearSource, selection[0].Source)", clear);
        Assert.True(clear.IndexOf("MessageBoxResult.Yes) return", StringComparison.Ordinal) <
            clear.IndexOf("ownerBeforeAdmission: exactClear ? ExactClearCurrent : null", StringComparison.Ordinal));
    }
    [Fact]
    public void LargeMaterialsClearRequiresExplicitRootsAndKeepsTheCapturedSelection()
    {
        var code = Source("EstimateView.Materials.cs");
        var gate = code[code.IndexOf("private MaterialsRow[]? ScopedMaterialsSelection(")..code.IndexOf("private async Task SubmitScopedMaterialsSelectionAsync(")];
        Assert.Contains("\"price\" or \"purchase_price\" => SqlFeedSnapshot.MaxLargeRows", gate);
        Assert.Contains("rows.Length != ids.Length", gate);
        Assert.Contains("row.IsSub || row.IsGroup || row.IsSystemHeader || row.IsWork", gate);
        Assert.Contains("NativeProcurementId: null, Fact: null", gate);
        Assert.Contains("targets.SetEquals(ids)", gate);
        var submit = code[code.IndexOf("private async Task SubmitScopedMaterialsSelectionAsync(")..code.IndexOf("private static ScopedCells? ReadScopedMaterialsCells(")];
        Assert.Contains("RunScopedPalettePreparationAsync", submit);
        Assert.Contains("ownerBeforeAdmission", submit);
    }

}
