using GmcSmeta.Core.Domain;
using static GmcSmeta.Core.Domain.EstimateDragPlan;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateBatchMoveTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void NoncontiguousSelectionMovesAsOneOrderedBlockWithComponents(int direction)
    {
        var rows = new EstimateDragPlan.Position[]
        {
            new(1, 7, null, 0), new(2, 7, null, 1), new(20, 7, 2, 2),
            new(3, 7, null, 3), new(4, 7, null, 4), new(40, 7, 4, 5),
            new(5, 7, null, 6), new(6, 8, null, 0)
        };
        var sections = new EstimateDragPlan.Section[] { new(7, null, 0, "П1"), new(8, null, 1, "П2") };
        var step = Assert.IsType<EstimateDragPlan.StepDestination>(
            EstimateDragPlan.PlanStep(rows, new long[] { 40, 2, 20 }, direction));
        Assert.Equal(new long[] { 2, 4 }, step.Roots);
        var plan = EstimateDragPlan.PlacePositions(rows, sections, step.Roots, step.SystemId, step.AfterId);
        Assert.Equal(direction < 0 ? new long[] { 2, 20, 4, 40, 1, 3, 5, 6 }
            : new long[] { 1, 3, 5, 2, 20, 4, 40, 6 }, plan.Assignments.Select(a => a.Id));
        Assert.False(EstimateDragPlan.ChangesPositionSystems(rows, plan));
    }

    [Fact]
    public void RejectsMixedSystemsAndBoundaryWithoutPartialMovement()
    {
        var rows = new EstimateDragPlan.Position[] { new(1, 7, null, 0), new(2, 7, null, 1), new(3, 8, null, 0) };
        Assert.Null(EstimateDragPlan.PlanStep(rows, new long[] { 1, 2 }, -1));
        Assert.Null(EstimateDragPlan.PlanStep(rows, new long[] { 1, 2 }, 1));
        Assert.Null(EstimateDragPlan.PlanStep(rows, new long[] { 1, 3 }, 1));
        Assert.Null(EstimateDragPlan.PlanStep(rows, new long[] { 1, 99 }, 1));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(100)]
    public void BlockOrderDoesNotDependOnSelectionEnumeration(int count)
    {
        var rows = Enumerable.Range(1, count + 2).Select(id =>
            new EstimateDragPlan.Position(id, 7, null, id - 1)).ToArray();
        var ids = Enumerable.Range(2, count).Reverse().Select(id => (long)id).ToArray();
        var step = Assert.IsType<EstimateDragPlan.StepDestination>(EstimateDragPlan.PlanStep(rows, ids, -1));
        Assert.Equal(ids.Reverse(), step.Roots);
        Assert.Null(step.AfterId);
    }

    [Fact]
    public void ArrowAnchorsMatchLegacyAcrossOrdersAndComponentAliases()
    {
        Position[] basis = [new(1, 7, null, 2), new(2, 7, null, 1), new(3, 7, null, 0),
            new(4, 7, 2, 0), new(5, 8, null, 1), new(6, 8, null, 0)];
        var rng = new Random(6301);
        for (var layout = 0; layout < 48; layout++)
        {
            var rows = basis.ToArray();
            rng.Shuffle(rows);
            for (int mask = 1; mask < 1 << rows.Length; mask++)
            {
                var ids = basis.Where((_, i) => (mask & (1 << i)) != 0).Select(r => r.Id).Reverse().ToArray();
                foreach (var direction in new[] { -1, 1 }) Check(rows, ids, direction);
            }
        }
        Check(basis, [], 1);
        Check(basis, [4, 4], 1);
        Check(basis, [7], 1);
        Check(basis, [4], 0);
        Check([..basis, new(7, 7, 4, 0)], [7], 1); // nested parent
        Check([..basis, new(7, 8, 2, 0)], [7], -1); // wrong system
        Check([..basis, new(7, 7, 9, 0)], [7], -1); // orphan
        var duplicate = basis.Append(basis[^1]).ToArray();
        Assert.Throws<ArgumentException>(() => LegacyPlanStep(duplicate, [2], -1));
        Assert.Throws<ArgumentException>(() => EstimateDragPlan.PlanStep(duplicate, [2], -1));
        static void Check(Position[] rows, long[] ids, int direction)
        {
            var expected = LegacyPlanStep(rows, ids, direction);
            var actual = EstimateDragPlan.PlanStep(rows, ids, direction);
            Assert.Equal(expected is null, actual is null);
            if (actual is null) return;
            Assert.Equal(expected!.SystemId, actual.SystemId);
            Assert.Equal(expected.AfterId, actual.AfterId);
            Assert.Equal(expected.Roots.ToArray(), actual.Roots.ToArray());
        }
    }

    [Theory]
    [InlineData(2500, 2)]
    [InlineData(10000, 100)]
    public void SparseArrowDoesNotAllocateAnEntireSystemOfRoots(int count, int selectionCount)
    {
        var rows = Enumerable.Range(1, count).Select(i => new Position(i, 7, null, i)).ToArray();
        var ids = Enumerable.Range(1, selectionCount).Select(i => (long)(i * (count / (selectionCount + 1)))).Reverse().ToArray();
        const int repeats = 32;
        long Measure(bool legacy)
        {
            long check = 0, start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < repeats; i++)
            {
                int direction = (i & 1) == 0 ? 1 : -1;
                var step = legacy ? LegacyPlanStep(rows, ids, direction) : EstimateDragPlan.PlanStep(rows, ids, direction);
                check += step!.Roots.Count;
            }
            var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.Equal((long)repeats * selectionCount, check);
            return bytes;
        }
        _ = Measure(true); _ = Measure(false);
        var before = Measure(true); var after = Measure(false);
        output.WriteLine($"{count} rows, {selectionCount} selected: {before / repeats} -> {after / repeats} bytes/PlanStep");
        Assert.True(before - after >= (long)repeats * count * IntPtr.Size,
            $"Expected at least the eliminated per-system root array: {before} -> {after}");
    }

    // Previous public implementation, retained only as an independent parity/allocation oracle.
    private static StepDestination? LegacyPlanStep(IReadOnlyList<Position> documentOrder,
        IReadOnlyList<long> selected, int direction)
    {
        if (direction is not (-1 or 1) || selected.Count == 0 ||
            selected.Count > MaxPositions || documentOrder.Count > MaxPositions ||
            selected.Distinct().Count() != selected.Count) return null;
        var byId = documentOrder.ToDictionary(p => p.Id);
        if (selected.Any(id => !byId.ContainsKey(id))) return null;
        var rootIds = selected.Select(id => byId[id].ParentId ?? id).ToHashSet();
        if (rootIds.Any(id => !byId.TryGetValue(id, out var root) ||
            root.ParentId is not null || root.SystemId <= 0)) return null;
        if (selected.Any(id => byId[id].SystemId != byId[byId[id].ParentId ?? id].SystemId)) return null;
        var roots = documentOrder.Where(p => rootIds.Contains(p.Id)).ToArray();
        if (roots.Length != rootIds.Count || roots.Select(p => p.SystemId).Distinct().Count() != 1)
            return null;
        var system = roots[0].SystemId;
        var order = documentOrder.Where(p => p.ParentId is null && p.SystemId == system).ToArray();
        var first = Array.FindIndex(order, p => rootIds.Contains(p.Id));
        var last = Array.FindLastIndex(order, p => rootIds.Contains(p.Id));
        if (first < 0 || last < 0) return null;
        long? anchor;
        if (direction < 0)
        {
            if (first == 0) return null;
            anchor = first < 2 ? null : order[first - 2].Id;
        }
        else
        {
            if (last == order.Length - 1) return null;
            anchor = order[last + 1].Id;
        }
        return new StepDestination(system, roots.Select(p => p.Id).ToArray(), anchor);
    }
}
