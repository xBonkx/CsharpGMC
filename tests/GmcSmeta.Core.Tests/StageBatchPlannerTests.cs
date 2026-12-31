using GmcSmeta.Core.Domain;
using Snapshot = GmcSmeta.Core.Domain.StageBatchPlanner.Snapshot;
using Change = GmcSmeta.Core.Domain.StageBatchPlanner.Change;
using StageAction = GmcSmeta.Core.Domain.StageBatchPlanner.Action;

namespace GmcSmeta.Core.Tests;

public sealed class StageBatchPlannerTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static StageBatchPlanner.Snapshot Row(long id, decimal full, params decimal[] stages) =>
        new(id, full, full - stages.Sum(), stages);

    [Fact]
    public void PutRemaining_OnlyAddsPositiveRestAndNeverClobbersOtherStages()
    {
        var rows = new[]
        {
            Row(101, 10, 2, 3), // 5 remains
            Row(102, 4, 5, 1), // over-allocated; skip
            Row(103, 3, 0, 3), // already fully allocated; skip
        };
        var changes = StageBatchPlanner.Plan(rows, new long[] { 101, 102, 103 },
            2, StageBatchPlanner.Action.PutRemaining, 1);
        var edit = Assert.Single(changes);
        Assert.Equal(101, edit.PositionId);
        Assert.Equal(1, edit.StageIndex);
        Assert.Equal(3m, edit.Before);
        Assert.Equal(8m, edit.After);
        Assert.Equal(new decimal[] { 2, 3 }, rows[0].PerStage);
        Assert.Equal(-2m, rows[1].Remaining);
    }

    [Fact]
    public void ReturnSelected_ClearsAllStagesButOnlySelectedPositions()
    {
        var rows = new[] { Row(1, 10, 2, 3, 0), Row(2, 4, 1, 3, 0) };
        var changes = StageBatchPlanner.Plan(rows, new long[] { 1 }, 3,
            StageBatchPlanner.Action.ReturnSelected);
        Assert.Equal(2, changes.Count);
        Assert.Equal(new[] { 0, 1 }, changes.Select(x => x.StageIndex));
        Assert.All(changes, x => Assert.Equal(1, x.PositionId));
        Assert.All(changes, x => Assert.Equal(0m, x.After));
    }

    [Fact]
    public void ScopedPlanChecksBudgetBeforeAccumulatingFurtherChanges()
    {
        var rows = new[] { Row(2, 4, 1, 3), Row(1, 10, 2, 3) };
        var selected = new long[] { 2, 1 };
        var accepted = StageBatchPlanner.Plan(rows, selected, 2, StageBatchPlanner.Action.ReturnSelected);
        var visited = new List<long>();
        var checkedPlan = StageBatchPlanner.Plan(rows, selected, 2, StageBatchPlanner.Action.ReturnSelected, -1,
            id => visited.Add(id));
        Assert.Equal(accepted.ToArray(), checkedPlan.ToArray());
        Assert.Equal(new long[] { 1, 1, 2, 2 }, visited.ToArray());
        visited.Clear();
        Assert.Throws<InvalidOperationException>(() => StageBatchPlanner.Plan(rows, selected, 2,
            StageBatchPlanner.Action.ReturnSelected, -1, id =>
            {
                visited.Add(id);
                if (visited.Count == 3) throw new InvalidOperationException("Budget exceeded.");
            }));
        Assert.Equal(new long[] { 1, 1, 2 }, visited.ToArray());
        Assert.Equal(new decimal[] { 2, 3 }, rows[1].PerStage);
    }

    [Fact]
    public void SnapshotCheckRejectsChangedThirdPartyStageAndRemainder()
    {
        var before = new[] { Row(1, 10, 2, 3), Row(2, 5, 0, 0) };
        var change = new[] { Row(1, 10, 2, 4), Row(2, 5, 0, 0) };
        Assert.True(StageBatchPlanner.Matches(before, before, new long[] { 1, 2 }, 2));
        Assert.False(StageBatchPlanner.Matches(before, change, new long[] { 1, 2 }, 2));
        Assert.False(StageBatchPlanner.Matches(before, before, new long[] { 1 }, 2));
        Assert.False(StageBatchPlanner.Matches(before, before, new long[] { 1, 3 }, 2));
        Assert.False(StageBatchPlanner.Matches(before, before, new long[] { 1, 1 }, 2));
    }

    [Fact]
    public void AChangedFullQuantityIsAlsoAConflict()
    {
        var before = new[] { Row(7, 5, 1) };
        var changed = new[] { Row(7, 6, 1) };
        Assert.False(StageBatchPlanner.Matches(before, changed, new long[] { 7 }, 1));
    }

    [Fact]
    public void ZeroStageNoOpDoesNotCreateChanges()
    {
        var rows = new[] { Row(1, 10) };
        Assert.Empty(StageBatchPlanner.Plan(rows, new long[] { 1 }, 0,
            StageBatchPlanner.Action.ReturnSelected));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10)]
    public void OutOfRangeTargetIsRejected(int target) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StageBatchPlanner.Plan(new[] { Row(1, 5, 0, 0) },
                new long[] { 1 }, 2, StageBatchPlanner.Action.PutRemaining, target));

    [Fact]
    public void MissingAndDuplicateSelectionIsRejected()
    {
        var rows = new[] { Row(1, 5, 0) };
        Assert.Throws<InvalidOperationException>(() =>
            StageBatchPlanner.Plan(rows, new long[] { 99 }, 1,
                StageBatchPlanner.Action.PutRemaining, 0));
        Assert.Throws<ArgumentException>(() =>
            StageBatchPlanner.Plan(rows, new long[] { 1, 1 }, 1,
                StageBatchPlanner.Action.PutRemaining, 0));
        Assert.Throws<ArgumentException>(() =>
            StageBatchPlanner.Plan(rows, Array.Empty<long>(), 1,
                StageBatchPlanner.Action.PutRemaining, 0));
    }

    [Fact]
    public void AStageWithoutOverrunCanAllocateManyRowsByTheirOwnRemain()
    {
        var rows = Enumerable.Range(1, 2501).Select(i =>
            Row(i, 10, 3, 2)).ToArray();
        var selected = rows.Select(x => x.PositionId).ToArray();
        var edits = StageBatchPlanner.Plan(rows, selected, 2,
            StageBatchPlanner.Action.PutRemaining, 1);
        Assert.Equal(2501, edits.Count);
        Assert.All(edits, x => Assert.Equal(7m, x.After));
        Assert.Equal(2, rows[0].PerStage.Count);
    }

    [Fact]
    public void AlignedPreviewAndFallbackReturnExactLegacyOrderAndArithmetic()
    {
        var rows = new[]
        {
            Row(1, 10m, 2m, 3m), Row(3, 4m, 5m, 1m), Row(5, 3m, 0m, 3m),
            Row(7, 1.000001m, 1m, 0m), Row(11, 1.000002m, 1m, 0m),
            Row(13, 1.234567m, 0.000001m, 0.234567m)
        };
        long[] selected = [1, 3, 5, 7, 11, 13];
        var shapes = new (IReadOnlyCollection<Snapshot> Rows, IReadOnlyCollection<long> Ids)[]
        {
            (rows, selected), // actual WPF shape
            (rows.Reverse().ToArray(), selected), (rows, selected.Reverse().ToArray()),
            (rows, new long[] { 13, 3 }), // selected subset
            (Array.AsReadOnly(rows), Array.AsReadOnly(selected)),
            (rows.Select(r => r with { PerStage = Array.AsReadOnly(r.PerStage.ToArray()) }).ToArray(), selected)
        };
        foreach (var shape in shapes)
            foreach (var action in new[] { StageAction.PutRemaining, StageAction.ReturnSelected })
            {
                int index = action == StageAction.PutRemaining ? 1 : -1;
                Assert.Equal(Previous(shape.Rows, shape.Ids, 2, action, index).ToArray(),
                    StageBatchPlanner.Plan(shape.Rows, shape.Ids, 2, action, index).ToArray());
            }
        Assert.Equal(new[] { 2m, 3m }, rows[0].PerStage);
    }

    [Fact]
    public void FailedAlignmentRetainsLegacyFailuresAndExceptionOrder()
    {
        var row = Row(1, 5m, 0m);
        var second = Row(2, 5m, 0m);
        var cases = new (Snapshot[] Rows, long[] Ids, int Stages, StageAction Action, int Target)[]
        {
            (null!, [1], 1, StageAction.PutRemaining, 0),
            ([row], null!, 1, StageAction.PutRemaining, 0),
            ([row], [1], -1, StageAction.PutRemaining, 0),
            ([row], [1], 1001, StageAction.PutRemaining, 0),
            ([row], [], 1, StageAction.PutRemaining, 0),
            ([row, row], [1, 1], 1, StageAction.PutRemaining, 0),
            ([row with { PositionId = 0 }], [0], 1, StageAction.PutRemaining, 0),
            ([row with { PositionId = -1 }], [-1], 1, StageAction.PutRemaining, 0),
            ([row], Enumerable.Range(1, StageBatchPlanner.MaxPositions + 1).Select(i => (long)i).ToArray(), 1, StageAction.PutRemaining, 0),
            ([row], [2], 1, StageAction.PutRemaining, 0),
            ([row, second, second], [1], 1, StageAction.PutRemaining, 0), // duplicate unselected row still rejects
            ([null!], [1], 1, StageAction.PutRemaining, 0),
            ([row], [1], 1, (StageAction)99, 0),
            ([row], [1], 1, StageAction.PutRemaining, -1),
            ([row], [1], 1, StageAction.PutRemaining, 1),
            ([row with { PerStage = Array.Empty<decimal>() }], [1], 1, StageAction.PutRemaining, 0),
            ([row with { PerStage = null! }], [1], 1, StageAction.PutRemaining, 0),
            ([row with { FullQty = -1m }], [1], 1, StageAction.PutRemaining, 0),
            ([row with { PerStage = new decimal[] { -1m } }], [1], 1, StageAction.ReturnSelected, -1),
            ([row with { FullQty = decimal.MaxValue, Remaining = decimal.MaxValue, PerStage = new decimal[] { 1m } }], [1], 1, StageAction.PutRemaining, 0),
            ([row with { Remaining = GmcSmeta.Core.NumberText.MaxNumber + 1m }], [1], 1, StageAction.PutRemaining, 0)
        };
        foreach (var item in cases)
        {
            var before = Record.Exception(() => Previous(item.Rows, item.Ids, item.Stages, item.Action, item.Target));
            var after = Record.Exception(() => StageBatchPlanner.Plan(item.Rows, item.Ids, item.Stages, item.Action, item.Target));
            Assert.NotNull(before);
            Assert.NotNull(after);
            Assert.Equal(before.GetType(), after.GetType());
            Assert.Equal(before.Message, after.Message);
        }
    }

    [Fact]
    public void NativeBudgetCallbackKeepsExistingAdmissionOrderAndRefusal()
    {
        var rows = new[] { Row(1, 10m, 2m, 3m), Row(2, 5m, 1m, 3m), Row(3, 4m, 4m, 0m) };
        long[] ids = [1, 2, 3];
        var seenBefore = new List<long>();
        var seenAfter = new List<long>();
        Assert.Equal(Previous(rows, ids, 2, StageAction.ReturnSelected, -1, seenBefore.Add).ToArray(),
            StageBatchPlanner.Plan(rows, ids, 2, StageAction.ReturnSelected, -1, seenAfter.Add).ToArray());
        Assert.Equal(seenBefore, seenAfter);
        var failure = new InvalidOperationException("Budget sentinel");
        seenBefore.Clear(); seenAfter.Clear();
        void FailAtThird(List<long> seen, long id)
        {
            seen.Add(id);
            if (seen.Count == 3) throw failure;
        }
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => Previous(rows, ids, 2, StageAction.ReturnSelected, -1, id => FailAtThird(seenBefore, id))));
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => StageBatchPlanner.Plan(rows, ids, 2, StageAction.ReturnSelected, -1, id => FailAtThird(seenAfter, id))));
        Assert.Equal(new long[] { 1, 1, 2 }, seenBefore);
        Assert.Equal(seenBefore, seenAfter);
    }

    [Theory]
    [InlineData(300, false)]
    [InlineData(2500, false)]
    [InlineData(10000, false)]
    [InlineData(300, true)]
    [InlineData(2500, true)]
    [InlineData(10000, true)]
    public void WarmAlignedPreviewAvoidsRedundantMembershipAndSort(int count, bool noOp)
    {
        var rows = Enumerable.Range(1, count).Select(i => Row(i, noOp ? 5m : 10m, 2m, 3m, 0m)).ToArray();
        var ids = rows.Select(r => r.PositionId).ToArray();
        Assert.Equal(Previous(rows, ids, 3, StageAction.PutRemaining, 1).ToArray(),
            StageBatchPlanner.Plan(rows, ids, 3, StageAction.PutRemaining, 1).ToArray());
        var repeats = count > 9000 ? 4 : count > 1000 ? 8 : 16;
        (long Bytes, int Changes) Measure(bool previous, int iterations)
        {
            int changes = 0;
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < iterations; i++)
                changes += (previous ? Previous(rows, ids, 3, StageAction.PutRemaining, 1)
                    : StageBatchPlanner.Plan(rows, ids, 3, StageAction.PutRemaining, 1)).Count;
            return (GC.GetAllocatedBytesForCurrentThread() - start, changes);
        }
        _ = Measure(true, 1);
        _ = Measure(false, 1);
        var before = Measure(true, repeats);
        var after = Measure(false, repeats);
        Assert.Equal(noOp ? 0 : count * repeats, before.Changes);
        Assert.Equal(before.Changes, after.Changes);
        output.WriteLine($"{count} aligned rows, {(noOp ? "no-op" : "accepted")}, {repeats} repetitions, allocation {before.Bytes / repeats} -> {after.Bytes / repeats} bytes/preview");
        Assert.True(after.Bytes < before.Bytes, $"Expected less allocation: {before.Bytes} -> {after.Bytes} bytes.");
    }

    // Exact planner at the pre-change pin for parity and allocation comparison.
    private static IReadOnlyList<Change> Previous(
        IReadOnlyCollection<Snapshot> rows, IReadOnlyCollection<long> selected,
        int stageCount, StageAction action, int targetIndex, System.Action<long>? beforeChange = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(selected);
        if (stageCount < 0 || stageCount > 1000)
            throw new ArgumentOutOfRangeException(nameof(stageCount));
        if (selected.Count == 0 || selected.Count > StageBatchPlanner.MaxPositions ||
            selected.Any(x => x <= 0) || selected.Distinct().Count() != selected.Count)
            throw new ArgumentException("╨Т╤Л╨▒╨╡╤А╨╕ ╤А╨╡╨░╨╗╤М╨╜╤Л╨╡ ╨┐╨╛╨╖╨╕╤Ж╨╕╨╕ ╨▒╨╡╨╖ ╨┐╨╛╨▓╤В╨╛╤А╨╡╨╜╨╕╨╣ (╨╜╨╡ ╨▒╨╛╨╗╤М╤И╨╡ 10 000).",
                nameof(selected));
        if (action is not (StageAction.PutRemaining or StageAction.ReturnSelected))
            throw new ArgumentOutOfRangeException(nameof(action));
        if (action == StageAction.PutRemaining && (targetIndex < 0 || targetIndex >= stageCount))
            throw new ArgumentOutOfRangeException(nameof(targetIndex));

        var all = rows.ToDictionary(r => r.PositionId);
        if (selected.Any(id => !all.ContainsKey(id)))
            throw new InvalidOperationException("╨б╨╛╤Б╤В╨░╨▓ ╨▓╤Л╨┤╨╡╨╗╨╡╨╜╨╜╤Л╤Е ╤Б╤В╤А╨╛╨║ ╨╕╨╖╨╝╨╡╨╜╨╕╨╗╤Б╤П. ╨Ю╨▒╨╜╨╛╨▓╨╕ ╤Б╨╝╨╡╤В╤Г.");

        var changes = new List<Change>();
        void AddChange(long id, int index, decimal before, decimal after)
        {
            beforeChange?.Invoke(id);
            changes.Add(new Change(id, index, before, after));
        }
        foreach (var id in selected.OrderBy(x => x))
        {
            var row = all[id];
            if (row.PerStage is null || row.PerStage.Count != stageCount ||
                row.FullQty < 0 || row.PerStage.Any(q => q < 0))
                throw new InvalidOperationException("╨Ю╤И╨╕╨▒╨║╨░ ╨║╨╛╨╗╨╕╤З╨╡╤Б╤В╨▓╨░ ╨╕╨╗╨╕ ╤Б╨╛╤Б╤В╨░╨▓╨░ ╤Н╤В╨░╨┐╨╛╨▓.");

            if (action == StageAction.PutRemaining)
            {
                if (row.Remaining <= StageAllocationPresentation.Epsilon) continue;
                var current = row.PerStage[targetIndex];
                var updated = decimal.Round(current + row.Remaining, 6,
                    MidpointRounding.ToEven);
                if (updated > NumberText.MaxNumber)
                    throw new InvalidOperationException("╨Ъ╨╛╨╗╨╕╤З╨╡╤Б╤В╨▓╨╛ ╨▓╤Л╤Е╨╛╨┤╨╕╤В ╨╖╨░ ╨┤╨╛╨┐╤Г╤Б╤В╨╕╨╝╤Л╨╣ ╨┐╤А╨╡╨┤╨╡╨╗.");
                if (updated - current > StageAllocationPresentation.Epsilon)
                    AddChange(id, targetIndex, current, updated);
            }
            else
            {
                for (var i = 0; i < stageCount; i++)
                {
                    var current = row.PerStage[i];
                    if (current > StageAllocationPresentation.Epsilon)
                        AddChange(id, i, current, 0m);
                }
            }
        }
        return changes;
    }

}
