namespace GmcSmeta.Core.Tests;

public sealed class SharedEstimateInteractionSourceTests
{
    [Theory]
    [InlineData("EstimateView.Materials.cs", "MaterialsGrid_CellEditEnding", "_materialsFeedVisit", "FlushMaterialsCellFilter")]
    [InlineData("EstimateView.CostSummary.cs", "SummaryGrid_CellEditEnding", "_summaryFeedVisit", "FlushDeferredSummaryRows")]
    [InlineData("EstimateView.CostTotals.cs", "TotalsGrid_CellEditEnding", "_totalsFeedVisit", "_totalsTransportInput")]
    public void DelayedEditorCleanupPinsTheVisitAndUsesTheCommonRowFence(string file, string method, string visit, string special)
    {
        var source = AppResourceSource.ReadSource(file);
        var route = source[source.IndexOf(" void " + method + "(", StringComparison.Ordinal)..];
        Assert.Matches(@"GridEditInteraction\.FinishRowAfterCellEdit\(grid,\s*e,", route);
        Assert.Matches(@"visit\s*==\s*"+visit, route);
        Assert.Contains(special, route);
    }

    [Fact]
    public void DelayedRowFenceCannotFinishAReplacementRowOrHiddenVisit()
    {
        var source = AppResourceSource.ReadSource("GridEditInteraction.cs");
        var start = source.IndexOf("internal static void FinishRowAfterCellEdit", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var route = source[start..source.IndexOf("internal static bool FinishIdleRowEdit", start, StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(grid.ItemsSource, source)", route);
        Assert.Contains("var ending=EndingNativeEditor(grid,e);", route);
        Assert.Contains("!retired && grid.IsLoaded && grid.IsVisible && ownerCurrent()", route);
        Assert.Contains("ReferenceEquals(grid.Items, items)", route);
        Assert.Contains("current is null || ending is not null && ReferenceEquals(ending,AcceptedCurrentEditor(grid))", route);
        Assert.Contains("ReferenceEquals(view.CurrentEditItem,row) ||", route);
        Assert.Contains("!HasPendingEdit(grid)))FinishIdleRowEdit(grid,Current)", route);
        // Accepted native editor identity is checked before row commit, not
        // merely its value, row key or whichever cell is active later.
        Assert.Contains("!ReferenceEquals(ticket.Row,e.Row) || !ReferenceEquals(ticket.Column,e.Column)", source);
        Assert.Contains("!ReferenceEquals(ticket.Element,e.EditingElement)", source);
        Assert.Contains("!ReferenceEquals(ticket.Element,element) || !ticket.Mounted(grid)", source);
        var idle = source[source.IndexOf("internal static bool FinishIdleRowEdit", start, StringComparison.Ordinal)..
            source.IndexOf("internal static bool IsEditorInput", start, StringComparison.Ordinal)];
        Assert.Contains("!SameContext() || !editView.IsEditingItem || editView.IsAddingNew", idle);
        Assert.Contains("!ReferenceEquals(editView.CurrentEditItem, owner)", idle);
        Assert.Contains("!grid.CommitEdit(DataGridEditingUnit.Row,true) || !SameContext() || HasPendingEdit(grid)", idle);
        Assert.Contains("!e.Cancel", route);
        Assert.Contains("if (Current()) after?.Invoke();", route);
        Assert.Contains("grid.IsVisibleChanged += Retire;", route);
        Assert.Contains("grid.IsVisibleChanged -= Retire;", route);
    }

    [Fact]
    public void EstimateAreaAndFormulasFindTheActualEditorThroughTheSharedFinder()
    {
        var cells = AppResourceSource.ReadSource("EstimateView.Cells.cs");
        var formulas = AppResourceSource.ReadSource("EstimateView.Formulas.cs");
        Assert.DoesNotContain("private static TextBox? FindTextBox(", cells);
        Assert.Contains("GridEditInteraction.FindTextEditor(e.EditingElement)", cells);
        Assert.Contains("GridEditInteraction.FindTextEditor(e.EditingElement)", formulas);
        Assert.DoesNotContain("MaterialsEditorTextBox", AppResourceSource.ReadSource("EstimateView.Materials.cs"));
    }
}
