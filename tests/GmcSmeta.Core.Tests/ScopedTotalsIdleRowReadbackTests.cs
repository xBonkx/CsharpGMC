namespace GmcSmeta.Core.Tests;

public sealed class ScopedTotalsIdleRowReadbackTests
{
    [Fact]
    public void NavigationCommitsTheTaggedEditorNotTheDestination()
    {
        var helper = AppResourceSource.ReadSource("EstimateView.CostTotals.Queue.cs");
        var guard = helper.Split("bool CurrentOwner() =>")[1]
            .Split("private Task TotalsCommitAsync")[0];
        Assert.DoesNotContain("grid.CurrentCell", guard);
        Assert.Contains("cell.IsEditing", guard);
        Assert.Contains("editor.Tag", guard);
        Assert.Contains("ReferenceEquals(cell.DataContext, row)", guard);
        Assert.Contains("ReferenceEquals(cell.Column, column)", guard);
        Assert.Contains("ReferenceEquals(VisualAncestor<DataGrid>(cell), grid)", guard);
        Assert.Contains("grid.CurrentCell.Equals(destination)", helper);
        var edit = AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        Assert.Contains("ReferenceEquals(e.Column.GetCellContent(row), e.EditingElement)", edit);
    }

    [Fact]
    public void CommittedTotalsCanRereadWithoutLeavingTheRow()
    {
        var handler = AppResourceSource.ReadSource("EstimateView.CostTotals.cs")
            .Split("private void TotalsGrid_CellEditEnding")[1];
        Assert.Contains("GridEditInteraction.FinishRowAfterCellEdit(grid,e,DispatcherPriority.Loaded", handler);
        Assert.Contains("visit==_totalsFeedVisit && ReferenceEquals(grid,TotalsGrid)",handler);
        Assert.Contains("ReferenceEquals(transport, _totalsTransportInput)", handler);
        var shared = AppResourceSource.ReadSource("GridEditInteraction.cs");
        var finish = shared[shared.IndexOf("internal static void FinishRowAfterCellEdit", StringComparison.Ordinal)..
            shared.IndexOf("internal static bool FinishIdleRowEdit", StringComparison.Ordinal)];
        Assert.Contains("Current() && !e.Cancel", finish);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(grid.Items, items)", finish);
        Assert.Contains("grid.IsLoaded && grid.IsVisible && ownerCurrent()", finish);
        Assert.Contains("current is null || ending is not null && ReferenceEquals(ending,AcceptedCurrentEditor(grid))", finish);
        Assert.Contains("ReferenceEquals(view.CurrentEditItem,row)", finish);
        Assert.Contains("!HasPendingEdit(grid)))FinishIdleRowEdit(grid,Current)", finish);
        Assert.Contains("RetireSettledNativeEditors(grid,Current)", finish);
    }
}
