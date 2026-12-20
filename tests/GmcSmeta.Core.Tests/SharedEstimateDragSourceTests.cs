using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SharedEstimateDragSourceTests
{
    [Fact]
    public void MaterialsGripDoesNotRebuildSelectionAtTheDragThreshold()
    {
        var source = AppResourceSource.ReadSource("EstimateView.Materials.DragDrop.cs");
        var start = source.IndexOf("private void MaterialsDragMouseMove", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var route = source[start..source.IndexOf("private bool MaterialsDragCurrent", start, StringComparison.Ordinal)];
        Assert.Contains("GridSelectionScope.MatchesRows(grid, gesture.Selection)", route);
        Assert.DoesNotContain("SelectedCells.Clear()", route);
        Assert.DoesNotContain("SelectedCells.Add(", route);
        Assert.Contains("MaterialsGestureCurrent(gesture, grid)", route);
    }

    [Fact]
    public void BeforeAnchorUsesLastStationaryRootInThatSystemEvenForInterleavedBlocks()
    {
        (long Id, long SystemId)[] roots = [(10, 1), (20, 2), (11, 1), (12, 1), (21, 2), (13, 1), (22, 2)];
        var before = EstimateDragPlan.PreviousSurvivorRoots(roots, new HashSet<long> { 11, 12, 21 });
        Assert.Null(before[10]);
        Assert.Null(before[20]);
        Assert.Equal<long?>(10, before[13]);
        Assert.Equal<long?>(20, before[22]);
        Assert.DoesNotContain((long?)11, before.Values);
        Assert.DoesNotContain((long?)12, before.Values);
        Assert.DoesNotContain((long?)21, before.Values);
    }

    [Fact]
    public void BothDragGridsPrepareAnchorLookupsBeforePointerMovement()
    {
        var estimate = AppResourceSource.ReadSource("EstimateView.DragDrop.cs");
        var start = estimate.IndexOf("private bool TryDragTargetAt", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var hover = estimate[start..estimate.IndexOf("private void EstimateGrid_DragOver", start, StringComparison.Ordinal)];
        Assert.Contains("data.Before", hover);
        Assert.DoesNotContain(".ToDictionary(", hover);
        Assert.DoesNotContain("data.Ids.ToHashSet()", hover);
        Assert.Contains("EstimateDragPlan.PreviousSurvivorRoots", estimate[..start]);
        Assert.Contains("EstimateDragPlan.PreviousSurvivorRoots", AppResourceSource.ReadSource("EstimateView.Materials.DragDrop.cs"));
    }
}
