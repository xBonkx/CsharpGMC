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
        Assert.Contains("GridEditInteraction.FinishRowAfterCellEdit(grid, e,", route);
        Assert.Contains("visit == " + visit, route);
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
        Assert.Contains("ReferenceEquals(view.CurrentEditItem, row)", route);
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
