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
    [InlineData("CostSummaryPane.SummaryRoundTrip.cs")]
    [InlineData("ActsEditorView.CreateAct.cs")]
    [InlineData("ActsEditorView.MoreCommands.cs")]
    public void CommandsUseSharedCellThenRowCommit(string file)
    {
        var app = AppResourceSource.AppDirectory();
        var source = File.ReadAllText(Path.Combine(app, file));
        Assert.Contains("GridEditInteraction.TryCommitEditor(", source);
        var shared = File.ReadAllText(Path.Combine(app, "GridEditInteraction.cs"));
        Assert.Contains("grid.CommitEdit(DataGridEditingUnit.Cell, true) &&", shared);
        Assert.Contains("grid.CommitEdit(DataGridEditingUnit.Row, true);", shared);
    }
}
