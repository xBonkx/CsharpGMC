using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsTileTotalsTests
{
    private static CostMaterialsPosition Row(long id, decimal qty, decimal price, decimal? plan,
        decimal? fact = null, long? parent = null, bool work = false) =>
        new(id, 1, parent, "row", "шт", qty, price, plan, fact, "", "", "", work);

    [Fact]
    public void MaterialsPreserveCoverageFactComponentsAndWorkRules()
    {
        var counts = MaterialsTileTotals.Count(new[]
        {
            Row(1,2,100,30,40), Row(2,3,200,5,parent:1),
            Row(3,1,80,null), Row(4,1,50,null,work:true),
            Row(5,2,0,10), Row(6,1,70,20,work:true)
        });
        Assert.Equal((280m,135m,270m,1,1),counts);
    }

    [Fact]
    public void EmptyAndZeroCostHaveDistinctCoverage()
    {
        Assert.Equal((0m,0m,0m,0,0),MaterialsTileTotals.Count(Array.Empty<CostMaterialsPosition>()));
        Assert.Equal((100m,0m,100m,0,0),MaterialsTileTotals.Count(new[]{Row(1,1,100,10,0)}));
    }

    [Fact]
    public void GroupedCountsMatchSeparateTotalsIncludingComponentsAndEmptySystems()
    {
        var rows = Enumerable.Range(1, 2501).Select(i =>
            Row(i, i / 100m, i % 7 == 0 ? 0m : 12.345m,
                i % 3 == 0 ? null : 0.015m, i % 5 == 0 ? 0m : null,
                i % 4 == 0 ? i - 1 : null, i % 11 == 0)
                with { SystemId = i % 3 + 1 }).ToArray();
        var combined = MaterialsTileTotals.CountBySystem(rows);
        Assert.Equal(MaterialsTileTotals.Count(rows), combined.Total);
        foreach (var group in rows.GroupBy(r => r.SystemId))
            Assert.Equal(MaterialsTileTotals.Count(group), combined.BySystem[group.Key]);
        Assert.Equal((0m,0m,0m,0,0), combined.BySystem.GetValueOrDefault(999L));
        var empty = MaterialsTileTotals.CountBySystem(Array.Empty<CostMaterialsPosition>());
        Assert.Equal((0m,0m,0m,0,0), empty.Total);
        Assert.Empty(empty.BySystem);
    }

    [Fact]
    public void GroupedCountsObserveCancellationWithoutChangingFinancialRules()
    {
        var rows = Enumerable.Range(1, 2500).Select(i => Row(i, 2m, 100m, 15m)).ToArray();
        using var cancel = new CancellationTokenSource();
        var normal = MaterialsTileTotals.CountBySystem(rows);
        var cancellable = MaterialsTileTotals.CountBySystem(rows, cancel.Token);
        Assert.Equal(normal.Total, cancellable.Total);
        Assert.Equal(normal.BySystem[1], cancellable.BySystem[1]);
        IEnumerable<CostMaterialsPosition> Interrupted()
        {
            yield return rows[0];
            cancel.Cancel();
            yield return rows[1];
        }
        Assert.Throws<OperationCanceledException>(() => MaterialsTileTotals.CountBySystem(Interrupted(), cancel.Token));
        Assert.Throws<OperationCanceledException>(() =>
            MaterialsTileTotals.CountBySystem(Array.Empty<CostMaterialsPosition>(), cancel.Token));
    }

    private static CostMaterialsData Snapshot(IReadOnlyList<CostMaterialsPosition> rows) =>
        new([(1L, "A", false, (long?)null), (2L, "B", false, (long?)null),
            (3L, "C", false, (long?)null)], rows, 0m, null, false);

    [Fact]
    public void ExactDeltaMatchesFullTotalsAfterRepeatedPriceAndQuantityEdits()
    {
        var data = Snapshot(Enumerable.Range(1, 2501).Select(i =>
            Row(i, i / 100m, i % 7 == 0 ? 0m : 12.345m,
                i % 3 == 0 ? null : 0.015m, i % 5 == 0 ? 0m : null,
                i % 4 == 0 ? i - 1 : null, i % 11 == 0)
                with { SystemId = i % 3 + 1 }).ToArray());
        var counts = MaterialsTileTotals.CountBySystem(data.Positions);
        var total = MaterialsTileTotals.CountSnapshot(data.Positions);
        for (var edit = 0; edit < 50; edit++)
        {
            var rows = data.Positions.ToArray();
            var index = edit * 47;
            rows[index] = rows[index] with { Plan = edit / 10m, Fact = null, Qty = edit - 12m, CostNote = "changed" };
            var next = data with { Positions = rows };
            var plan = Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(data, next));
            counts = Assert.IsType<MaterialsTileTotals.GroupedCounts>(MaterialsTileTotals.TryApplyExactDelta(counts, plan));
            total = Assert.IsType<MaterialsTileTotals.TotalCounts>(MaterialsTileTotals.TryApplyExactTotalDelta(total, plan));
            var expected = MaterialsTileTotals.CountBySystem(rows);
            Assert.Equal(expected.Total, counts.Total);
            Assert.Equal(MaterialsTileTotals.Count(rows), total.Total);
            foreach (var system in expected.BySystem)
                Assert.Equal(system.Value, counts.BySystem[system.Key]);
            data = next;
        }
    }

    [Fact]
    public void ExactDeltaRejectsDifferentSourceAndUnprovedAmounts()
    {
        var data = Snapshot(new[] { Row(1, 1m, 100m, 10m) });
        var counts = MaterialsTileTotals.CountBySystem(data.Positions);
        var other = data with { Positions = data.Positions.ToArray() };
        var changed = other with { Positions = new[] { other.Positions[0] with { Plan = 20m } } };
        Assert.Null(MaterialsTileTotals.TryApplyExactDelta(counts,
            Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(other, changed))));
        foreach (var price in new[] { 0.000000001m, 1_000_000_000_001m })
        {
            var next = data with { Positions = new[] { data.Positions[0] with { Plan = price } } };
            var forward = Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(data, next));
            Assert.Null(MaterialsTileTotals.TryApplyExactDelta(counts, forward));
            var reverse = Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(next, data));
            Assert.Null(MaterialsTileTotals.TryApplyExactDelta(MaterialsTileTotals.CountBySystem(next.Positions), reverse));
        }
    }

    [Fact]
    public void TransportOnlyPatchReusesBothFinancialSnapshots()
    {
        var data = Snapshot(Enumerable.Range(1, 2500).Select(i => Row(i, 2m, 100m, 15m)).ToArray());
        var next = data with { TransportAmount = 100m, TransportCost = 25m };
        var grouped = MaterialsTileTotals.CountBySystem(data.Positions);
        var ordered = MaterialsTileTotals.CountSnapshot(data.Positions);
        var plan = Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(data, next));
        Assert.Empty(plan.Changed);
        Assert.Empty(plan.FinancialSystems);
        Assert.Same(grouped, MaterialsTileTotals.TryApplyExactDelta(grouped, plan));
        Assert.Same(ordered, MaterialsTileTotals.TryApplyExactTotalDelta(ordered, plan));
    }

    [Fact]
    public void TextOnlyPatchAdvancesSourceWithoutRecalculatingMoney()
    {
        var data = Snapshot(new[] { Row(1, 1m, 100m, 10m) });
        var counts = MaterialsTileTotals.CountBySystem(data.Positions);
        var next = data with { Positions = new[] { data.Positions[0] with { CostNote = "note" } } };
        var plan = Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(data, next));
        var after = Assert.IsType<MaterialsTileTotals.GroupedCounts>(MaterialsTileTotals.TryApplyExactDelta(counts, plan));
        Assert.Same(counts.BySystem, after.BySystem);
        var third = next with { Positions = new[] { next.Positions[0] with { Plan = 20m } } };
        var price = Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(next, third));
        var result = Assert.IsType<MaterialsTileTotals.GroupedCounts>(MaterialsTileTotals.TryApplyExactDelta(after, price));
        Assert.Equal(MaterialsTileTotals.Count(third.Positions), result.Total);
    }

    [Fact]
    public void OrderedTotalsRequireExactSourceAndRetainUnsafeFallback()
    {
        var data = Snapshot(new[] { Row(1, 1m, 100m, 10m), Row(2, 2m, 0m, 5m, parent: 1) });
        var counts = MaterialsTileTotals.CountSnapshot(data.Positions);
        var text = data with { Positions = new[] { data.Positions[0] with { CostNote = "note" }, data.Positions[1] } };
        var note = MaterialsKpPatchPlan.TryCreate(data, text, orderedMode: "sup")!;
        var after = Assert.IsType<MaterialsTileTotals.TotalCounts>(MaterialsTileTotals.TryApplyExactTotalDelta(counts, note));
        Assert.Equal(counts.Total, after.Total);
        var component = text with { Positions = new[] { text.Positions[0], text.Positions[1] with { Fact = 0m } } };
        var patch = MaterialsKpPatchPlan.TryCreate(text, component, orderedMode: "sup")!;
        Assert.Null(MaterialsTileTotals.TryApplyExactTotalDelta(counts, patch));
        var result = Assert.IsType<MaterialsTileTotals.TotalCounts>(MaterialsTileTotals.TryApplyExactTotalDelta(after, patch));
        Assert.Equal(MaterialsTileTotals.Count(component.Positions), result.Total);
        foreach (var price in new[] { 0.000000001m, 1_000_000_000_001m })
        {
            var next = data with { Positions = new[] { data.Positions[0] with { Plan = price }, data.Positions[1] } };
            Assert.Null(MaterialsTileTotals.TryApplyExactTotalDelta(counts, MaterialsKpPatchPlan.TryCreate(data, next)!));
            Assert.Null(MaterialsTileTotals.TryApplyExactTotalDelta(MaterialsTileTotals.CountSnapshot(next.Positions),
                MaterialsKpPatchPlan.TryCreate(next, data)!));
        }
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => MaterialsTileTotals.CountSnapshot(data.Positions, cancel.Token));
    }

    [Fact]
    public void ViewChangesReuseOnlyExactPositionSourceAndKeepDeltaProof()
    {
        var data = Snapshot(new[] { Row(1, 2m, 100m, 15m), Row(2, 1m, 0m, 5m, parent: 1) });
        var grouped = MaterialsTileTotals.CountBySystem(data.Positions);
        Assert.Same(grouped, MaterialsTileTotals.TryReuseGrouped(data.Positions, grouped));
        var total = Assert.IsType<MaterialsTileTotals.TotalCounts>(
            MaterialsTileTotals.TryReuseTotal(data.Positions, null, grouped));
        Assert.Equal(MaterialsTileTotals.CountSnapshot(data.Positions).Total, total.Total);
        Assert.Same(total, MaterialsTileTotals.TryReuseTotal(data.Positions, total, grouped));
        var fromOrdered = MaterialsTileTotals.CountBySystem(data.Positions, default, total);
        Assert.Equal(grouped.Total, fromOrdered.Total);
        Assert.Equal(grouped.BySystem.ToArray(), fromOrdered.BySystem.ToArray());
        Assert.Equal(grouped.ExactDeltaSafe, fromOrdered.ExactDeltaSafe);
        var different = data.Positions.ToArray();
        Assert.Null(MaterialsTileTotals.TryReuseGrouped(different, grouped));
        Assert.Null(MaterialsTileTotals.TryReuseTotal(different, total, grouped));
        var next = data with { Positions = new[] { data.Positions[0] with { Plan = 20m }, data.Positions[1] } };
        var plan = Assert.IsType<MaterialsKpPatchPlan>(MaterialsKpPatchPlan.TryCreate(data, next));
        var changedGroups = MaterialsTileTotals.CountBySystem(next.Positions, default, total);
        Assert.Equal(MaterialsTileTotals.Count(next.Positions), changedGroups.Total);
        var updated = Assert.IsType<MaterialsTileTotals.TotalCounts>(MaterialsTileTotals.TryApplyExactTotalDelta(total, plan));
        Assert.Equal(MaterialsTileTotals.Count(next.Positions), updated.Total);
    }

    [Fact]
    public void GroupedReuseDoesNotPromoteUnsafeProofAndObservesCancellation()
    {
        var data = Snapshot(new[] { Row(1, 1m, 100m, 0.000000001m) });
        var grouped = MaterialsTileTotals.CountBySystem(data.Positions);
        var total = Assert.IsType<MaterialsTileTotals.TotalCounts>(
            MaterialsTileTotals.TryReuseTotal(data.Positions, null, grouped));
        var next = data with { Positions = new[] { data.Positions[0] with { Plan = 20m } } };
        Assert.Null(MaterialsTileTotals.TryApplyExactTotalDelta(total, MaterialsKpPatchPlan.TryCreate(data, next)!));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => MaterialsTileTotals.TryReuseGrouped(data.Positions, grouped, cancel.Token));
        Assert.Throws<OperationCanceledException>(() => MaterialsTileTotals.TryReuseTotal(data.Positions, total, grouped, cancel.Token));
    }

    [Fact]
    public void TransportAddsRevenueAndOnlyKnownCostAddsCoverage()
    {
        var counts = (100m,30m,80m,1,0);
        Assert.Equal((150m,50m,130m),MaterialsTileTotals.IncludeTransport(counts,50,20));
        Assert.Equal((150m,30m,80m),MaterialsTileTotals.IncludeTransport(counts,50,null));
        Assert.Equal((150m,30m,130m),MaterialsTileTotals.IncludeTransport(counts,50,0));
        Assert.Equal((100m,30m,80m),MaterialsTileTotals.IncludeTransport(counts,0,20));
    }
}
