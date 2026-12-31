using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Allocation = GmcSmeta.Core.Db.SqlStageAllocationCommand.Allocation;

namespace GmcSmeta.Core.Tests;

public sealed class StageQuantityPreviewTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static SqlServerStages.StageTableRow Row(long id = 1) =>
        new(1, "Раздел", id, "Материал", "шт", 10m, 100m, new[] { 2m, 3m }, 5m)
        { StageFormulas = new[] { "=1+1", "" } };

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(2, 1, 1)]
    [InlineData(20, 0, 23)]
    [InlineData(20, 10, 4)]
    [InlineData(200, 199, 200)]
    public void FusedProjectionMatchesCloneThenSumIncludingMissingFormulas(int count, int index, int formulaCount)
    {
        var prior = Enumerable.Range(0, count).Select(i => i % 3 * 0.123456m).ToArray();
        var priorFormulas = Enumerable.Range(0, formulaCount)
            .Select(i => i % 3 == 1 ? null! : (i % 3 == 0 ? "=1+1" : "")).ToArray();
        var source = Row() with
        {
            Qty = 50m, PerStage = prior, StageFormulas = priorFormulas,
            Rest = StageAllocationPresentation.Remaining(50m, prior)
        };
        var originalValues = prior.ToArray();
        var originalFormulas = priorFormulas.ToArray();
        foreach (var requested in new[] { 0m, 0.000001m, 0.000002m, 4m, 4.123456m, 70m })
        {
            var formula = requested == 4m ? "=2+2" : null;
            var stored = requested <= StageAllocationPresentation.Epsilon ? 0m : Money.FromDouble((double)requested);
            // The former three-pass projection is the parity oracle.
            var expectedValues = (decimal[])prior.Clone();
            var expectedFormulas = Enumerable.Range(0, count)
                .Select(i => priorFormulas.ElementAtOrDefault(i) ?? "").ToArray();
            expectedValues[index] = stored;
            expectedFormulas[index] = stored == 0m ? "" : formula ?? "";
            var change = Assert.IsType<StageQuantityPreview.Change>(StageQuantityPreview.TryApply(source, index, 100, requested, formula));
            Assert.Equal(expectedValues, change.Row.PerStage);
            Assert.Equal(expectedFormulas, change.Row.StageFormulas);
            Assert.Equal(StageAllocationPresentation.Remaining(source.Qty, expectedValues), change.Row.Rest);
            Assert.Equal(prior[index], change.PreviousQuantity);
            Assert.Equal(source.Rest, change.PreviousRest);
            Assert.Equal(requested, change.Quantity);
            Assert.Equal(formula, change.Formula);
            Assert.NotSame(prior, change.Row.PerStage);
            Assert.NotSame(priorFormulas, change.Row.StageFormulas);
            Assert.Equal(originalValues, prior);
            Assert.Equal(originalFormulas, priorFormulas);
        }
    }

    [Fact]
    public void FusedOrderedSumPreservesLargeDecimalRoundingAndRejectsOverflow()
    {
        var large = new[] { decimal.MaxValue - 10m, 0.4m, 0.4m };
        var source = Row() with { Qty = decimal.MaxValue, PerStage = large,
            Rest = StageAllocationPresentation.Remaining(decimal.MaxValue, large) };
        var change = Assert.IsType<StageQuantityPreview.Change>(StageQuantityPreview.TryApply(source, 1, 100, 0.6m, null));
        var expected = (decimal[])large.Clone();
        expected[1] = Money.FromDouble(0.6);
        Assert.Equal(StageAllocationPresentation.Remaining(source.Qty, expected), change.Row.Rest);
        Assert.Equal(expected, change.Row.PerStage);
        Assert.Equal(0.4m, large[1]);

        var max = Row() with { Qty = decimal.MaxValue, PerStage = [decimal.MaxValue, 0m], Rest = 0m };
        Assert.Null(StageQuantityPreview.TryApply(max, 1, 100, 1m, null)); // projected sum overflows
        Assert.Null(StageQuantityPreview.TryApply(max with { PerStage = [decimal.MaxValue, 1m] }, 1, 100, 0m, null)); // old sum overflows
        Assert.Null(StageQuantityPreview.TryApply(max with { PerStage = [decimal.MaxValue, -1m] }, 1, 100, 0m, null)); // invalid prior remains invalid
        Assert.Equal(new[] { decimal.MaxValue, 0m }, max.PerStage);
    }

    [Fact]
    public void SequentialEditsUseProjectedPredecessorsAndDoNotModifySource()
    {
        var source = Row();
        var a = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(source, 0, 100, 4m, "=2+2"));
        Assert.Equal(2m, a.PreviousQuantity);
        Assert.Equal(5m, a.PreviousRest);
        Assert.Equal(3m, a.Row.Rest);
        Assert.Equal("=2+2", a.Row.StageFormulas[0]);
        Assert.True(StageAllocationPresentation.NeedsOverrunConfirmation(a.Row.Qty, a.Row.PerStage, 1, 7m));
        var b = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(a.Row, 1, 101, 7m, null));
        Assert.Equal(3m, b.PreviousQuantity);
        Assert.Equal(3m, b.PreviousRest);
        Assert.Equal(-1m, b.Row.Rest);
        var c = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(b.Row, 0, 100, 0m, null));
        Assert.Equal(4m, c.PreviousQuantity);
        Assert.Equal(-1m, c.PreviousRest);
        Assert.Equal(3m, c.Row.Rest);
        Assert.Equal("", c.Row.StageFormulas[0]);
        Assert.Equal(new[] { 2m, 3m }, source.PerStage);
        Assert.Equal(5m, source.Rest);
        Assert.Equal("=1+1", source.StageFormulas[0]);
    }

    [Fact]
    public void HundredEditsAcrossRowsKeepExactQuantitiesAndAllocationAmounts()
    {
        var rows = Enumerable.Range(1, 100).Select(i => Row(i)).ToArray();
        var projected = rows.Select(row =>
            Assert.IsType<StageQuantityPreview.Change>(
                StageQuantityPreview.TryApply(row, 0, 100, 6m, null)).Row).ToArray();
        Assert.All(projected, row => Assert.Equal(1m, row.Rest));
        Assert.Equal(new[] { 60000m, 30000m }, StageQuantityPreview.AllocationAmounts(2, projected));
        Assert.Equal(new[] { 20000m, 30000m }, StageQuantityPreview.AllocationAmounts(2, rows));
        var metrics = StageAllocationPresentation.Summarize(2,
            projected.Select(r => (r.Price, r.Rest, (IReadOnlyList<decimal>)r.PerStage)));
        Assert.Equal(100, metrics.UnassignedCount);
        Assert.Equal(10000m, metrics.RemainingAmount);
        Assert.Equal(0, metrics.OverrunCount);
    }

    [Fact]
    public void TinyQuantitiesMatchSqlDeletionAndInvalidInputIsRejected()
    {
        var source = Row();
        var tiny = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(source, 0, 100, 0.000001m, null));
        Assert.Equal(0m, tiny.Row.PerStage[0]);
        Assert.Equal(7m, tiny.Row.Rest);
        Assert.Null(StageQuantityPreview.TryApply(source, 0, 100, 0m, "=1-1"));
        Assert.Null(StageQuantityPreview.TryApply(source, 0, 100, 3m, "=2+2"));
        Assert.Null(StageQuantityPreview.TryApply(source, 0, 100, -1m, null));
        Assert.Null(StageQuantityPreview.TryApply(source, 2, 100, 1m, null));
        Assert.Null(StageQuantityPreview.TryApply(source, 0, 0, 1m, null));
        Assert.Null(StageQuantityPreview.TryApply(source with { Rest = 8m }, 0, 100, 1m, null));

        var numericSource = source with { StageFormulas = ["", ""] };
        var singleUnit = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(numericSource, 0, 100, 2.000001m, null));
        Assert.Equal(2.000001m, singleUnit.Row.PerStage[0]);
        Assert.Equal(4.999999m, singleUnit.Row.Rest);
        Assert.NotEqual(singleUnit.PreviousQuantity, singleUnit.Row.PerStage[0]);
        Assert.Equal(numericSource.StageFormulas[0], singleUnit.Row.StageFormulas[0]);
        var formulaOnly = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(source, 0, 100, 2m, "=4/2"));
        Assert.Equal(formulaOnly.PreviousQuantity, formulaOnly.Row.PerStage[0]);
        Assert.Equal("=4/2", formulaOnly.Row.StageFormulas[0]);
        Assert.Equal("=1+1", source.StageFormulas[0]);
        var minimum = source with { PerStage = [0.000001m, 3m], Rest = 6.999999m,
            StageFormulas = ["", ""] };
        var delete = Assert.IsType<StageQuantityPreview.Change>(
            StageQuantityPreview.TryApply(minimum, 0, 100, 0m, null));
        Assert.NotEqual(delete.PreviousQuantity, delete.Row.PerStage[0]);
        Assert.Equal(7m, delete.Row.Rest);
    }
    [Fact]
    public void GroupPreviewUpdatesOneStageAndRestAgainstFullOrderedAggregation()
    {
        const int stages = 20;
        var rows = Enumerable.Range(1, 2500).Select(id =>
        {
            var values = Enumerable.Range(0, stages).Select(i => (id + i) % 4 * 0.123456m).ToArray();
            return Row(id) with { PerStage = values, Rest = 10m - values.Sum(),
                StageFormulas = Array.Empty<string>() };
        }).ToArray();
        var original = rows.ToArray();
        var projection = new StageQuantityPreview.GroupProjection(stages);
        foreach (var row in rows) projection.Add(row);
        var labels = projection.Labels();
        void Verify()
        {
            var values = new decimal[stages];
            decimal rest = 0m;
            // Independent oracle mirrors the former member-order scan.
            foreach (var row in rows)
            {
                for (var i = 0; i < stages; i++) values[i] += row.PerStage[i];
                rest += row.Rest;
            }
            Assert.Equal(StageAllocationPresentation.CellLabels(values, rest), labels);
            Assert.Equal(rest < -StageAllocationPresentation.Epsilon, projection.Overrun);
        }
        Verify();
        for (var step = 0; step < 30; step++)
        {
            var row = step * 79;
            int index = step % stages;
            var change = Assert.IsType<StageQuantityPreview.Change>(
                StageQuantityPreview.TryApply(rows[row], index, index + 10, 1000m + step / 10m, null));
            Assert.True(projection.TryAdvance(index, change));
            rows[row] = change.Row;
            labels = projection.Labels(index, labels);
            Verify();
        }
        for (var step = 29; step >= 0; step--)
        {
            var row = step * 79;
            int index = step % stages;
            var change = Assert.IsType<StageQuantityPreview.Change>(
                StageQuantityPreview.TryApply(rows[row], index, index + 10, original[row].PerStage[index], null));
            Assert.True(projection.TryAdvance(index, change));
            rows[row] = change.Row;
            labels = projection.Labels(index, labels);
            Verify();
        }
    }

    [Fact]
    public void GroupPreviewFallsBackWithoutModifyingAggregateOutsideExactDecimalBounds()
    {
        foreach (var row in new[] {
            Row() with { PerStage = [0.0000001m, 2m], Rest = 7.9999999m },
            Row() with { PerStage = [2_000_000_000_000_000_000_000m, 0m], Rest = -2_000_000_000_000_000_000_000m }
        })
        {
            var projection = new StageQuantityPreview.GroupProjection(2);
            projection.Add(row);
            var prior = projection.Labels();
            var change = new StageQuantityPreview.Change(Row(), row.PerStage[0], row.Rest, 2m, null);
            Assert.False(projection.TryAdvance(0, change));
            Assert.Equal(prior, projection.Labels());
        }
        var exact = new StageQuantityPreview.GroupProjection(2);
        exact.Add(Row());
        var before = exact.Labels();
        var unsupported = Row() with { PerStage = [0.0000001m, 2m], Rest = 7.9999999m };
        Assert.False(exact.TryAdvance(0, new(unsupported, 2m, 5m, 0.0000001m, null)));
        Assert.Equal(before, exact.Labels());
    }

    private static Dictionary<long, decimal> PreviousAllocationMap(IReadOnlyList<Allocation> allocations) =>
        allocations.ToDictionary(q => q.Stage,
            q => q.Quantity.Value is double value ? Money.FromDouble(value) : 0m);

    private static Allocation NativeAllocation(long stage, object? quantity) =>
        new(stage, 100, SqlWriteValue.From(quantity));

    private static void AssertAllocationParity(IReadOnlyList<Allocation> allocations)
    {
        var before = PreviousAllocationMap(allocations);
        var after = new StageQuantityPreview.DisplayAllocationValues(allocations);
        foreach (var stage in new long[] { long.MinValue, -1, 0, 1, 3, 5, 17, 100, long.MaxValue }.Concat(before.Keys))
            Assert.Equal(before.GetValueOrDefault(stage), after.GetValueOrDefault(stage));
    }

    [Fact]
    public void ScalarAllocationDisplayExactlyMatchesNativeReadOnlyListsAndArrays()
    {
        AssertAllocationParity(new List<Allocation>().AsReadOnly());
        AssertAllocationParity(Array.Empty<Allocation>());
        foreach (var value in new object?[] { null, 0d, -0d, 1.2345675d, -1.2345675d, 0.0000005d,
                     37m, 37, 37L, 3.5f, "37", true })
            foreach (var stage in new[] { long.MinValue, 0L, 3L, long.MaxValue })
            {
                Allocation[] row = [NativeAllocation(stage, value)];
                AssertAllocationParity(row);
                AssertAllocationParity(row.ToList().AsReadOnly()); // actual native producer shape
            }
        var multi = new[] { NativeAllocation(17, 3.1234567d), NativeAllocation(1, null), NativeAllocation(5, -2d) };
        AssertAllocationParity(multi);
        AssertAllocationParity(multi.ToList().AsReadOnly());
        AssertAllocationParity(new EnumeratedAllocations(multi));
        // Missing and NULL quantities both remain display zero; neither is a
        // native write witness. The caller still compares formula and Rest.
        var singleton = new StageQuantityPreview.DisplayAllocationValues(new[] { NativeAllocation(3, null) }.ToList().AsReadOnly());
        Assert.Equal(0m, singleton.GetValueOrDefault(3));
        Assert.Equal(0m, singleton.GetValueOrDefault(17));
    }

    [Fact]
    public void AllocationDisplayPreservesDuplicateNullAndConversionFailures()
    {
        var one = NativeAllocation(3, 2d);
        var duplicate = NativeAllocation(3, 7d);
        var overflow = NativeAllocation(17, double.MaxValue); // finite native value can still overflow decimal
        IReadOnlyList<Allocation>[] cases =
        [
            null!, new Allocation[] { null! }, new[] { new Allocation(3, 100, null!) },
            new[] { overflow }.ToList().AsReadOnly(), new[] { one, duplicate }.ToList().AsReadOnly(),
            new[] { one, duplicate, overflow }.ToList().AsReadOnly(), // duplicate is first failure
            new[] { one, overflow, duplicate }.ToList().AsReadOnly(), // conversion is first failure
            new EnumeratedAllocations([one, duplicate]), new EnumeratedAllocations([overflow]),
            new System.Collections.ObjectModel.ReadOnlyCollection<Allocation>(new MiscountedAllocations([one, duplicate]))
        ];
        foreach (var allocations in cases)
        {
            var before = Record.Exception(() => PreviousAllocationMap(allocations));
            var after = Record.Exception(() => new StageQuantityPreview.DisplayAllocationValues(allocations));
            Assert.NotNull(before);
            Assert.NotNull(after);
            Assert.Equal(before.GetType(), after.GetType());
            Assert.Equal(before.Message, after.Message);
        }
        // Native evidence itself rejects non-finite quantities, before either
        // display projection can be constructed.
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlWriteValue.From(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlWriteValue.From(double.PositiveInfinity));
        AssertAllocationParity(new System.Collections.ObjectModel.ReadOnlyCollection<Allocation>(
            new MiscountedAllocations([one, NativeAllocation(17, 4d)])));
    }

    private sealed class EnumeratedAllocations(Allocation[] values) : IReadOnlyList<Allocation>
    {
        public int Count => values.Length;
        public Allocation this[int index] => throw new InvalidOperationException("Preserve enumeration, not indexing.");
        public IEnumerator<Allocation> GetEnumerator() => ((IEnumerable<Allocation>)values).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // Deliberately unusual wrapper: Count claims one, enumeration exposes more.
    // The optimized path must still consume all entries and enforce duplicate checks.
    private sealed class MiscountedAllocations(Allocation[] values) : IList<Allocation>
    {
        public int Count => 1;
        public bool IsReadOnly => true;
        public Allocation this[int index] { get => throw new InvalidOperationException("Use enumeration."); set => throw new NotSupportedException(); }
        public IEnumerator<Allocation> GetEnumerator() => ((IEnumerable<Allocation>)values).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public int IndexOf(Allocation item) => throw new NotSupportedException();
        public bool Contains(Allocation item) => throw new NotSupportedException();
        public void CopyTo(Allocation[] array, int index) => throw new NotSupportedException();
        public void Add(Allocation item) => throw new NotSupportedException();
        public void Insert(int index, Allocation item) => throw new NotSupportedException();
        public bool Remove(Allocation item) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
    }

    [Fact]
    public void ActualStageAdmissionRetainsNativeMembershipFormulaAndRemainderChecks()
    {
        var app = AppResourceSource.AppDirectory();
        var file = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedStages.cs"));
        Assert.Contains("!MatchesScopedAllocation(session.Snapshot, original, [edit.Before.SrcId], edit.Before)", file);
        Assert.Contains("!MatchesFrozenStageSource(edit, original)", file);
        Assert.Contains("!MatchesScopedStageMembers(snapshot, original.Group)", file);
        Assert.Contains("new StageQuantityPreview.DisplayAllocationValues(row.Allocations)", file);
        Assert.Contains("if (shown.PerStage[i] != quantity) return false;", file);
        Assert.Contains("if (formula != shown.StageFormulas[i]) return false;", file);
        Assert.Contains("if (remaining != shown.Rest) return false;", file);
        Assert.Contains("!prior.Matches(original, requireNativeIdentity: true)", file);
        var native = File.ReadAllText(Path.Combine(app, "..", "GmcSmeta.Core", "Db", "SqlStageAllocationCommand.cs"));
        Assert.Contains("quantities.Select(q => q.Stage).Distinct().Count() != quantities.Count", native);
        Assert.Contains("quantities.AsReadOnly()", native);
    }

    [Theory]
    [InlineData(300)]
    [InlineData(2500)]
    [InlineData(10000)]
    public void WarmNativeSmallAllocationLookupAvoidsTemporaryMaps(int count)
    {
        const int stages = 20;
        var rows = new IReadOnlyList<Allocation>[count];
        for (int i = 0; i < count; i++)
        {
            var owned = new List<Allocation>();
            if (i % 2 == 0) owned.Add(NativeAllocation(i % stages + 1, i % 3 == 0 ? null : (object)2.1234567d));
            rows[i] = owned.AsReadOnly();
            AssertAllocationParity(rows[i]);
        }
        int repeats = count > 9000 ? 4 : count > 1000 ? 8 : 16;
        (long Bytes, decimal Remaining) Measure(bool previous, int iterations)
        {
            decimal total = 0m;
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < iterations; i++)
                foreach (var row in rows)
                {
                    var rest = 10m;
                    if (previous)
                    {
                        var values = PreviousAllocationMap(row);
                        for (long stage = 1; stage <= stages; stage++) rest -= values.GetValueOrDefault(stage);
                    }
                    else
                    {
                        var values = new StageQuantityPreview.DisplayAllocationValues(row);
                        for (long stage = 1; stage <= stages; stage++) rest -= values.GetValueOrDefault(stage);
                    }
                    total += rest;
                }
            return (GC.GetAllocatedBytesForCurrentThread() - start, total);
        }
        _ = Measure(true, 1);
        _ = Measure(false, 1);
        var before = Measure(true, repeats);
        var after = Measure(false, repeats);
        Assert.Equal(before.Remaining, after.Remaining);
        output.WriteLine($"{count} native 0/1-stage rows x {stages} stages, {repeats} repetitions, allocation {before.Bytes / repeats} -> {after.Bytes / repeats} bytes/check");
        Assert.True(after.Bytes < before.Bytes, $"Expected less allocation: {before.Bytes} -> {after.Bytes} bytes.");
    }
}
