using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class StageAllocationPresentationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData("0", 0)]
    [InlineData("", 0)]
    [InlineData("2,5", 2.5)]
    [InlineData("=2*3", 6)]
    [InlineData("0,000001", 0.000001)]
    public void QuantityParsesPythonNumericSyntax(string text, double expected)
    {
        Assert.True(StageAllocationPresentation.TryParseNonnegative(text, out var value));
        Assert.Equal((decimal)expected, value);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("-0,00001")]
    [InlineData("2/0")]
    [InlineData("abc")]
    [InlineData("10^2")]
    public void InvalidQuantityCannotSilentlyBecomeZero(string text) =>
        Assert.False(StageAllocationPresentation.TryParseNonnegative(text, out _));

    [Fact]
    public void FiltersMatchPythonStageMode()
    {
        decimal[] none = [0m, 0m];
        decimal[] some = [1m, 2m];
        Assert.True(StageAllocationPresentation.Matches(0m, some, StageAllocationPresentation.All));
        Assert.True(StageAllocationPresentation.Matches(1m, none, StageAllocationPresentation.Undistributed));
        Assert.True(StageAllocationPresentation.Matches(-1m, some, StageAllocationPresentation.Undistributed));
        Assert.False(StageAllocationPresentation.Matches(0m, none, StageAllocationPresentation.Undistributed));
        Assert.True(StageAllocationPresentation.Matches(0m, some, StageAllocationPresentation.Assigned));
        Assert.False(StageAllocationPresentation.Matches(1m, none, StageAllocationPresentation.Assigned));
        Assert.True(StageAllocationPresentation.Matches(-1m, some, StageAllocationPresentation.Overrun));
        Assert.False(StageAllocationPresentation.Matches(0m, some, StageAllocationPresentation.Overrun));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StageAllocationPresentation.Matches(0m, none, "sql"));
    }

    [Fact]
    public void OverrunIsComparedWithAvailableIgnoringOwnPreviousQuantity()
    {
        decimal[] stages = [2m, 3m, 0m];
        Assert.False(StageAllocationPresentation.NeedsOverrunConfirmation(10m, stages, 1, 8m));
        Assert.True(StageAllocationPresentation.NeedsOverrunConfirmation(10m, stages, 1, 8.00001m));
        Assert.Equal(5m, StageAllocationPresentation.Remaining(10m, stages));
    }

    // Independent copy of the exact former LINQ implementation. Compare both
    // result and exception/parameter behavior before measuring managed bytes.
    private static bool LegacyOverrun(decimal full, IReadOnlyList<decimal> current,
        int stageIndex, decimal requested)
    {
        if (stageIndex < 0 || stageIndex >= current.Count)
            throw new ArgumentOutOfRangeException(nameof(stageIndex));
        return requested - (full - current.Where((_, index) => index != stageIndex).Sum())
            > StageAllocationPresentation.Epsilon;
    }

    private static (bool? Result, Type? ExceptionType, string? ParamName) Outcome(Func<bool> operation)
    {
        try { return (operation(), null, null); }
        catch (Exception ex) { return (null, ex.GetType(), (ex as ArgumentException)?.ParamName); }
    }

    [Fact]
    public void OverrunPreservesExactFormerArithmeticAndExceptionsAcrossArrays()
    {
        decimal[][] vectors =
        [
            [], [99m], [2m, 3m, 0m], [0.000001m, 0.0000001m, 1.2345678901234567890123456789m],
            [decimal.MaxValue, 1m, -1m, 0m], [1m, -1m, decimal.MaxValue, 0m],
            [decimal.MinValue, -1m, 1m, 0m], [0m, decimal.MaxValue, 0.1m, -0.1m],
            [7.9228162514264337593543950335m, 0.0000000000000000000000000001m, -7m, 0m],
        ];
        decimal[] fullValues = [0m, 10m, decimal.MaxValue, decimal.MinValue];
        decimal[] requestedValues = [0m, 8m, 8.000001m, 8.000001000000000000000000001m,
            decimal.MaxValue, decimal.MinValue];
        foreach (var values in vectors)
        {
            var before = values.ToArray();
            foreach (var full in fullValues)
            foreach (var requested in requestedValues)
            for (var selected = -1; selected <= values.Length; selected++)
                Assert.Equal(Outcome(() => LegacyOverrun(full, values, selected, requested)),
                    Outcome(() => StageAllocationPresentation.NeedsOverrunConfirmation(full, values, selected, requested)));
            Assert.Equal(before, values);
        }
        Assert.False(StageAllocationPresentation.NeedsOverrunConfirmation(10m, new[] { 2m, 99m, 0m }, 1, 8.000001m));
        Assert.True(StageAllocationPresentation.NeedsOverrunConfirmation(10m, new[] { 2m, 99m, 0m }, 1,
            8.000001000000000000000000001m));
        Assert.Throws<OverflowException>(() => StageAllocationPresentation.NeedsOverrunConfirmation(0m,
            new[] { decimal.MaxValue, 1m, -1m, 0m }, 3, 0m));
        Assert.False(StageAllocationPresentation.NeedsOverrunConfirmation(decimal.MaxValue,
            new[] { 1m, -1m, decimal.MaxValue, 0m }, 3, 0m));
        Assert.Equal(Outcome(() => LegacyOverrun(0m, null!, -1, 0m)),
            Outcome(() => StageAllocationPresentation.NeedsOverrunConfirmation(0m, null!, -1, 0m)));
        Assert.Equal(Outcome(() => LegacyOverrun(0m, null!, 0, 0m)),
            Outcome(() => StageAllocationPresentation.NeedsOverrunConfirmation(0m, null!, 0, 0m)));
    }

    private sealed class EnumerationOnlyStages(decimal[] values) : IReadOnlyList<decimal>
    {
        public int Count => values.Length;
        public decimal this[int index] => throw new InvalidOperationException("Preserve prior enumeration");
        public IEnumerator<decimal> GetEnumerator() => ((IEnumerable<decimal>)values).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void OverrunKeepsEnumerationForGenericReadOnlyList()
    {
        IReadOnlyList<decimal> sequence = new EnumerationOnlyStages([2m, 50m, 3m]);
        Assert.Equal(LegacyOverrun(10m, sequence, 1, 5m),
            StageAllocationPresentation.NeedsOverrunConfirmation(10m, sequence, 1, 5m));
        Assert.False(StageAllocationPresentation.NeedsOverrunConfirmation(10m, sequence, 1, 5m));
        Assert.True(StageAllocationPresentation.NeedsOverrunConfirmation(10m, sequence, 1, 5.000002m));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(20)]
    [InlineData(100)]
    public void OverrunArrayFastPathAllocatesLessThanFormerLinq(int stages)
    {
        const int repeats = 2000;
        decimal[] values = Enumerable.Range(1, stages).Select(i => (decimal)i).ToArray();
        decimal full = values.Sum();
        int selected = stages / 2;
        decimal requested = values[selected] + 1m;

        static (long Bytes, int Confirmations) Measure(
            Func<decimal, IReadOnlyList<decimal>, int, decimal, bool> needsConfirmation,
            decimal full, decimal[] values, int selected, decimal requested, int repeats)
        {
            for (int i = 0; i < 1000; i++) _ = needsConfirmation(full, values, selected, requested);
            long before = GC.GetAllocatedBytesForCurrentThread();
            int confirmations = 0;
            for (int i = 0; i < repeats; i++)
                if (needsConfirmation(full, values, selected, requested)) confirmations++;
            return (GC.GetAllocatedBytesForCurrentThread() - before, confirmations);
        }

        var legacy = Measure(LegacyOverrun, full, values, selected, requested, repeats);
        var candidate = Measure(StageAllocationPresentation.NeedsOverrunConfirmation, full,
            values, selected, requested, repeats);
        Assert.Equal(repeats, legacy.Confirmations);
        Assert.Equal(legacy.Confirmations, candidate.Confirmations);
        Assert.True(candidate.Bytes < legacy.Bytes, $"legacy={legacy.Bytes}, candidate={candidate.Bytes}");
        output.WriteLine($"STAGE_OVERRUN_ALLOC stages={stages} repeats={repeats} legacy_bytes={legacy.Bytes} candidate_bytes={candidate.Bytes}");
    }

    [Fact]
    public void RemainingDisplayShowsCheckOnlyAtZero()
    {
        Assert.Equal("✓", StageAllocationPresentation.RemainingText(0m));
        Assert.Equal("✓", StageAllocationPresentation.RemainingText(0.0000001m));
        Assert.Equal("-1", StageAllocationPresentation.RemainingText(-1m));
        Assert.Equal("1,5", StageAllocationPresentation.RemainingText(1.5m));
    }

    [Fact]
    public void UnassignedAmountIsCalculatedFromPositiveRestOnly()
    {
        var rows = new[] { (Price: 10m, Remaining: 2m),
            (Price: 50m, Remaining: -3m), (Price: 25m, Remaining: 0.5m) };
        Assert.Equal(32.5m, StageAllocationPresentation.AmountOfRemaining(rows));
    }

    [Fact]
    public void CellLabelsPreserveRemainderAndRussianQuantityFormatting()
    {
        Assert.Equal(new[] { "", "1,25", "-2", "✓" },
            StageAllocationPresentation.CellLabels(new decimal[] { 0m, 1.25m, -2m }, 0m));
        Assert.Equal(new[] { "-0,5" }, StageAllocationPresentation.CellLabels(Array.Empty<decimal>(), -0.5m));
    }

    [Fact]
    public void LargeCardMetricsMatchIndependentFormerScans()
    {
        var rows = Enumerable.Range(0, 25000).Select(i =>
            (Price: (decimal)(i % 17), Remaining: i % 7 - 3m,
             PerStage: (IReadOnlyList<decimal>)new decimal[] { i % 3, i % 5 - 2, 0.000001m })).ToArray();
        var metrics = StageAllocationPresentation.Summarize(3, rows);
        Assert.Equal(Enumerable.Range(0, 3).Select(i =>
            rows.Count(r => r.PerStage[i] > StageAllocationPresentation.Epsilon)), metrics.AssignedCounts);
        Assert.Equal(rows.Count(r => Math.Abs(r.Remaining) > StageAllocationPresentation.Epsilon), metrics.UnassignedCount);
        Assert.Equal(rows.Count(r => r.Remaining < -StageAllocationPresentation.Epsilon), metrics.OverrunCount);
        Assert.Equal(StageAllocationPresentation.AmountOfRemaining(rows.Select(r => (r.Price, r.Remaining))),
            metrics.RemainingAmount);
        var empty = StageAllocationPresentation.Summarize(0, Array.Empty<(decimal, decimal, IReadOnlyList<decimal>)>());
        Assert.Empty(empty.AssignedCounts);
        Assert.Equal(0m, empty.RemainingAmount);
    }
}
