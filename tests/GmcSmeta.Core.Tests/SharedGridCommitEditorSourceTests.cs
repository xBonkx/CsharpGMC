namespace GmcSmeta.Core.Tests;

public sealed class SharedGridCommitEditorSourceTests
{
    [Theory]
    [InlineData("GridSelectionScope.cs")]
    [InlineData("PreviewGridPaste.cs")]
    [InlineData("EstimateView.Cells.cs")]
    [InlineData("EstimateView.Import.cs")]
    [InlineData("EstimateView.Clipboard.cs")]
    [InlineData("EstimateView.Sections.cs")]
    [InlineData("EstimateView.Materials.cs")]
    [InlineData("EstimateView.SummaryRoundTrip.cs")]
    // The removed standalone CostSummaryPane round-trip shared the live EstimateView route above.
    [InlineData("ActsEditorView.CreateAct.cs")]
    [InlineData("ActsEditorView.MoreCommands.cs")]
    [InlineData("ActsEditorView.ExtraMenu.cs")]
    [InlineData("ActsEditorView.xaml.cs")]
    [InlineData("ActsEditorView.Adjustments.cs")]
    [InlineData("PassportsWindow.xaml.cs")]
    [InlineData("ActSectionAmountsDialog.cs")]
    [InlineData("ProcurementShopOrderPreview.cs")]
    [InlineData("ProcurementRequestDialog.cs")]
    [InlineData("ProcurementMovementDialog.cs")]
    [InlineData("StageSystemsMoneyDialog.xaml.cs")]
    [InlineData("ExcelImportPreviewWindow.cs")]
    [InlineData("ExcelExistingUpdatePreviewWindow.cs")]
    [InlineData("CatalogPickerWindow.cs")]
    [InlineData("PeopleWindow.xaml.cs")]
    [InlineData("MetalRegisterWindow.cs")]
    [InlineData("ProcurementPane.xaml.cs")]
    public void CommandsUseSharedCellThenRowCommit(string file)
    {
        var app = AppResourceSource.AppDirectory();
        var source = File.ReadAllText(Path.Combine(app, file));
        Assert.Contains("GridEditInteraction.TryCommitEditor(", source);
        var shared = File.ReadAllText(Path.Combine(app, "GridEditInteraction.cs"));
        Assert.Contains("grid.CommitEdit(DataGridEditingUnit.Cell, true) &&", shared);
        Assert.Contains("grid.CommitEdit(DataGridEditingUnit.Row, true) && SameTarget();", shared);
    }

    [Fact]
    public void CellAndRowCallbacksCannotRedirectTheFollowOnCommand()
    {
        var shared = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "GridEditInteraction.cs"));
        var start = shared.IndexOf("internal static bool TryCommitEditor(", StringComparison.Ordinal);
        var end = shared.IndexOf("internal static bool HasPendingEdit(", start, StringComparison.Ordinal);
        var method = shared[start..end];
        Assert.Contains("editView?.CurrentAddItem ?? editView?.CurrentEditItem", method);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, itemsSource)", method);
        Assert.Contains("ReferenceEquals(grid.CurrentCell.Item, cell.Item)", method);
        Assert.Contains("ReferenceEquals(grid.CurrentCell.Column, cell.Column)", method);
        Assert.Contains("PendingItem() is not { } pending || ReferenceEquals(pending, owner)", method);
        Assert.Contains("grid.CommitEdit(DataGridEditingUnit.Cell, true) && SameTarget()", method);
        Assert.Contains("grid.CommitEdit(DataGridEditingUnit.Row, true) && SameTarget()", method);
    }
}
