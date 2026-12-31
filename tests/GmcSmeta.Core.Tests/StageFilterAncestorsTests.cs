using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class StageFilterAncestorsTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static bool[] Previous(int[] depth, bool[] header, bool[] matches)
    {
        var keep = new bool[depth.Length];
        for (int i = 0; i < depth.Length; i++)
        {
            if (!matches[i]) continue;
            keep[i] = true;
            var d = depth[i];
            for (int j = i - 1; j >= 0 && d > 0; j--)
            {
                if (depth[j] >= d || !header[j]) continue;
                keep[j] = true;
                d = depth[j];
            }
        }
        return keep;
    }

    [Fact]
    public void RandomIrregularHierarchiesMatchFormerReverseScan()
    {
        var random = new Random(284);
        for (int sample = 0; sample < 100; sample++)
        {
            var depths = Enumerable.Range(0, 500).Select(_ => random.Next(-1, 7)).ToArray();
            var headers = depths.Select(_ => random.Next(4) == 0).ToArray();
            var matches = depths.Select(_ => random.Next(3) == 0).ToArray();
            Assert.Equal(Previous(depths, headers, matches),
                StageFilterAncestors.Mark(depths.Length, i => depths[i], i => headers[i], i => matches[i]));
        }
    }

    [Fact]
    public void LargeSingleSystemKeepsHeaderAndAllMatchedPositions()
    {
        const int count = 25001;
        int reads = 0;
        var keep = StageFilterAncestors.Mark(count, i => { reads++; return i == 0 ? 0 : 1; },
            i => i == 0, i => i > 0 && i % 2 == 0);
        Assert.True(keep[0]);
        Assert.Equal(12501, keep.Count(x => x));
        Assert.Equal(count, reads);
        Assert.Empty(StageFilterAncestors.Mark(0, _ => 0, _ => false, _ => false));
    }

    [Fact]
    public void IrregularDepthsStopAtNonPositiveAncestorAndIgnoreOrdinaryRows()
    {
        int[] depth = [-3, -2, 0, 1, 2, -1, 3, 0, int.MinValue, int.MaxValue, 0, 1];
        bool[] header = [true, true, true, true, false, false, false, false, true, false, true, false];
        bool[] matches = [false, false, false, false, false, false, true, true, false, true, false, true];
        var keep = StageFilterAncestors.Mark(depth.Length, i => depth[i], i => header[i], i => matches[i]);
        Assert.Equal(Previous(depth, header, matches), keep);
        Assert.Equal(new[] { false, false, true, true, false, false, true, true, true, true, true, true }, keep);
    }

    [Fact]
    public void MatchedDeepPrefixCanBeReusedAfterHeaderReplacement()
    {
        const int chain = 1000, positions = 1000;
        int[] depth = Enumerable.Range(0, chain).Select(i => i - 3)
            .Concat(Enumerable.Repeat(chain, positions))
            .Concat(new[] { 10, 11, 0, 3 }).ToArray();
        bool[] header = depth.Select((_, i) => i < chain || i == chain + positions || i == chain + positions + 2).ToArray();
        bool[] matches = depth.Select((_, i) => i == chain - 1 || i >= chain).ToArray();
        var keep = StageFilterAncestors.Mark(depth.Length, i => depth[i], i => header[i], i => matches[i]);
        Assert.Equal(Previous(depth, header, matches), keep);
        Assert.Equal(Enumerable.Range(0, depth.Length).Select(i => i >= 3), keep);
    }

    [Theory]
    [InlineData("depth")]
    [InlineData("matches")]
    [InlineData("header")]
    [InlineData(null)]
    public void CallbackOrderAndExceptionIdentityMatchPrevious(string? failurePhase)
    {
        var calls = new List<string>();
        var expectedException = new InvalidOperationException("callback sentinel");
        T Record<T>(string phase, int i, T result)
        {
            calls.Add($"{phase}:{i}");
            if (i == 2 && phase == failurePhase) throw expectedException;
            return result;
        }
        var phases = new[] { "depth", "matches", "header" };
        var expectedCalls = Enumerable.Range(0, 4).SelectMany(i => phases.Select(p => $"{p}:{i}")).ToArray();
        if (failurePhase is not null)
        {
            int last = Array.IndexOf(expectedCalls, $"{failurePhase}:2");
            expectedCalls = expectedCalls[..(last + 1)];
        }

        foreach (var mark in new Func<int, Func<int, int>, Func<int, bool>, Func<int, bool>, bool[]>[]
                 { ParentVectorBaseline, StageFilterAncestors.Mark })
        {
            calls.Clear();
            bool[] Run() => mark(4, i => Record("depth", i, i), i => Record("header", i, i < 2),
                i => Record("matches", i, i == 2));
            if (failurePhase is null)
                Assert.Equal(new[] { true, true, true, false }, Run());
            else
                Assert.Same(expectedException, Assert.Throws<InvalidOperationException>(() => Run()));
            Assert.Equal(expectedCalls, calls);
        }
    }

    [Theory]
    [InlineData(300)]
    [InlineData(2500)]
    [InlineData(25000)]
    public void WarmFilterAvoidsParentVectorAllocation(int count)
    {
        // Pre-create delegates so the measurement covers only filter allocations.
        Func<int, int> depth = i => i % 20 == 0 ? 0 : i % 20 == 1 ? 1 : 2;
        Func<int, bool> header = i => i % 20 < 2;
        Func<int, bool> matches = i => i % 3 == 2;
        var baseline = ParentVectorBaseline(count, depth, header, matches);
        Assert.Equal(baseline, StageFilterAncestors.Mark(count, depth, header, matches));
        const int repeats = 32;
        (long Bytes, int Kept) Measure(bool previous)
        {
            int kept = 0;
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < repeats; i++)
            {
                var result = previous ? ParentVectorBaseline(count, depth, header, matches)
                    : StageFilterAncestors.Mark(count, depth, header, matches);
                foreach (bool value in result) if (value) kept++;
            }
            return (GC.GetAllocatedBytesForCurrentThread() - start, kept);
        }
        _ = Measure(true);
        _ = Measure(false);
        var before = Measure(true);
        var after = Measure(false);
        Assert.Equal(baseline.Count(v => v) * repeats, before.Kept);
        Assert.Equal(before.Kept, after.Kept);
        output.WriteLine($"{count} rows, {repeats} repetitions, allocation {before.Bytes / repeats} -> {after.Bytes / repeats} bytes/call");
        Assert.True(before.Bytes - after.Bytes >= (long)count * sizeof(int) * repeats,
            $"Expected parent vector removal: {before.Bytes} -> {after.Bytes} bytes.");
    }

    // Exact parent-vector implementation at the pre-change pin for allocation comparison.
    private static bool[] ParentVectorBaseline(int count, Func<int, int> depthOf,
        Func<int, bool> isHeader, Func<int, bool> matches)
    {
        var keep = new bool[count];
        var parents = new int[count];
        var headers = new List<(int Index, int Depth)>();
        for (int i = 0; i < count; i++)
        {
            var depth = depthOf(i);
            // Find the last preceding eligible header with smaller depth.
            // Header stack is strictly increasing in depth. Non-headers do
            // not prune it: this also preserves the old irregular-depth rule.
            int lo = 0, hi = headers.Count;
            while (lo < hi)
            {
                var mid = lo + (hi - lo) / 2;
                if (headers[mid].Depth < depth) lo = mid + 1;
                else hi = mid;
            }
            parents[i] = depth > 0 && lo > 0 ? headers[lo - 1].Index : -1;
            keep[i] = matches(i);
            if (isHeader(i))
            {
                if (lo < headers.Count) headers.RemoveRange(lo, headers.Count - lo);
                headers.Add((i, depth));
            }
        }
        // Every parent precedes its child; propagate once instead of
        // rewalking the same long prefix for each matched position.
        for (int i = count - 1; i >= 0; i--)
            if (keep[i] && parents[i] >= 0) keep[parents[i]] = true;
        return keep;
    }
}
