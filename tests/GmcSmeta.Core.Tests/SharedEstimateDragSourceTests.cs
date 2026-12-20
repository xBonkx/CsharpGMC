using GmcSmeta.App;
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
    public void FrozenRootAnchorsMatchLegacyAcrossInterleavedSectionsWithoutRereadingRows()
    {
        static EditableEstimateRow Row(int id, int system, int? parent = null) => new(
            new EstimateRow(RowKind.Position, parent is null ? 1 : 2, id, id, parent is not null,
                "", $"Position {id}", "", 1, 0, 0, null, false, "")
            { SystemId = system, ParentPositionId = parent });
        var ordered = Enumerable.Range(1, 2500).Select(id => (Id: (long)id, SystemId: (long)(id % 3 + 1))).ToArray();
        var view = new CountingViewRows(ordered.SelectMany(row => new[]
        {
            Row((int)row.Id, (int)row.SystemId), Row(5000 + (int)row.Id, (int)row.SystemId, (int)row.Id)
        }).ToArray());
        var index = new EstimateRowViewIndex(view);
        var moving = new HashSet<long>(ordered.Where(row => row.Id is <= 10 or > 2000).Select(row => row.Id));
        var expected = EstimateDragPlan.PreviousSurvivorRoots(ordered, moving);
        var selected = Assert.IsType<EstimateRowViewIndex.DragPositionSelection>(
            index.FreezeDragPositions(moving.Reverse().Select(id => (int)id).Append(1)));
        Assert.Equal(ordered.Where(row => moving.Contains(row.Id)).Select(row => row.Id), selected.Ids);
        Assert.Null(selected.SingleSourceSystem);
        int reads = view.Reads;
        foreach (var (id, system) in ordered)
        {
            Assert.Equal(!moving.Contains(id), selected.TryGetAnchor((int)id, system, before: true, out var before));
            if (moving.Contains(id)) continue;
            Assert.Equal(expected[id], before);
            Assert.True(selected.TryGetAnchor((int)id, system, before: false, out var after));
            Assert.Equal(id, after);
            Assert.False(selected.TryGetAnchor((int)id, system + 1, before: true, out _));
        }
        var second = Assert.IsType<EstimateRowViewIndex.DragPositionSelection>(index.FreezeDragPositions([5, 2]));
        Assert.Equal(new long[] { 2, 5 }, second.Ids);
        Assert.Equal(3, second.SingleSourceSystem);
        Assert.Null(index.FreezeDragPositions([5002])); // components normalize to their root at the caller
        Assert.False(second.TryGetAnchor(5002, 3, before: true, out _));
        Assert.Equal(reads, view.Reads);
    }

    private sealed class CountingViewRows(IReadOnlyList<EditableEstimateRow> rows) : IReadOnlyList<EditableEstimateRow>
    {
        internal int Reads { get; private set; }
        public int Count => rows.Count;
        public EditableEstimateRow this[int i] { get { Reads++; return rows[i]; } }
        public IEnumerator<EditableEstimateRow> GetEnumerator()
        {
            for (var i = 0; i < Count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void EstimatePositionGestureFreezesOnlySelectedRootsAndHoverUsesConstantSizeOwnerChecks()
    {
        var estimate = AppResourceSource.ReadSource("EstimateView.DragDrop.cs");
        var start = estimate.IndexOf("private void EstimateGrid_DragMouseMove", StringComparison.Ordinal);
        var hit = estimate.IndexOf("private bool TryDragTargetAt", StringComparison.Ordinal);
        var drop = estimate.IndexOf("private async Task DropScopedOrderAsync", StringComparison.Ordinal);
        var press = estimate[start..hit];
        var hover = estimate[hit..estimate.IndexOf("private void EstimateGrid_DragOver", hit, StringComparison.Ordinal)];
        Assert.DoesNotContain("DragRows.Where", press);
        Assert.Contains("FreezeDragPositions", press);
        Assert.Contains("new ScopedTransferSelectionWatch(EstimateGrid, watchItems: true)", press);
        Assert.Contains("DragPayloadCurrent(data)", hover);
        Assert.DoesNotContain("CanStartScopedPositionTransfer", hover);
        Assert.DoesNotContain(".Selection.All", hover);
        Assert.DoesNotContain("data.Ids.Any", hover);
        Assert.Contains("TryGetAnchor", hover);
        Assert.Contains("!DragSelectionCurrent(basis.Selection)", estimate[drop..]);
    }

    [Fact]
    public void BothDragGridsAvoidRebuildingAnchorLookupsOnHover()
    {
        var estimate = AppResourceSource.ReadSource("EstimateView.DragDrop.cs");
        var start = estimate.IndexOf("private bool TryDragTargetAt", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var hover = estimate[start..estimate.IndexOf("private void EstimateGrid_DragOver", start, StringComparison.Ordinal)];
        Assert.Contains("positions.TryGetAnchor", hover);
        Assert.DoesNotContain(".ToDictionary(", hover);
        Assert.DoesNotContain("data.Ids.ToHashSet()", hover);
        Assert.Contains("FreezeDragPositions", estimate[..start]);
        Assert.Contains("EstimateDragPlan.PreviousSurvivorRoots", AppResourceSource.ReadSource("EstimateView.Materials.DragDrop.cs"));
    }
}
