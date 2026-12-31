using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GridRestoreIdentityTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void ReuseRejectsOldAndNewDuplicatesButKeepsUniqueRows()
    {
        var one = new MatchRow(1);
        var two = new MatchRow(2);
        var three = new MatchRow(3);
        var current = new[] { one, two, new MatchRow(2), new MatchRow(2), three };
        var next = new[] { new MatchRow(3), new MatchRow(1), new MatchRow(2), new MatchRow(3) };
        var matches = GridRestoreIdentity.MatchUniqueRows(current, next, row => row.Id);
        Assert.Null(matches[0]);
        Assert.Same(one, matches[1]);
        Assert.Null(matches[2]);
        Assert.Null(matches[3]);
        Assert.Empty(GridRestoreIdentity.MatchUniqueRows(current, Array.Empty<MatchRow>(), row => row.Id));
    }

    private sealed record MatchRow(int Id);

    [Fact]
    public void LateDuplicateAndThirdOccurrenceNeverRestoreWrongTarget()
    {
        var selected = new HashSet<int> { 1, 2, 4 };
        var rows = new[] { (Id: 1, Name: "old"), (Id: 2, Name: "unique"),
            (Id: 3, Name: "unselected"), (Id: 1, Name: "new"), (Id: 1, Name: "third") };
        var result = GridRestoreIdentity.FindUnique(rows, selected, row => row.Id);
        Assert.Equal("unique", Assert.Single(result).Value.Name);
        Assert.Equal(3, selected.Count);
    }

    [Fact]
    public void ComparerIsPreservedAndNullKeysIgnored()
    {
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a", "b" };
        var result = GridRestoreIdentity.FindUnique(new string?[] { null, "A", "B", "a" },
            wanted, row => row!);
        Assert.Equal("B", result["b"]);
        Assert.False(result.ContainsKey("a"));
    }

    [Fact]
    public void EmptyCaptureDoesNotEnumerateRows()
    {
        var rows = Enumerable.Range(0, 1).Select<int, int>(_ => throw new InvalidOperationException());
        Assert.Empty(GridRestoreIdentity.FindUnique(rows, new HashSet<int>(), row => row));
    }

    [Fact]
    public void StableUniqueOrderMatchesExactRestoreForSmallShapes()
    {
        var shapes = new List<int[]> { Array.Empty<int>() };
        for (var length = 1; length <= 4; length++)
            shapes.AddRange(shapes.Where(shape => shape.Length == length - 1)
                .SelectMany(shape => Enumerable.Range(1, 3).Select(id => shape.Append(id).ToArray())).ToArray());
        foreach (var oldKeys in shapes)
        foreach (var newKeys in shapes)
        {
            var current = oldKeys.Select(id => new MatchRow(id)).ToArray();
            var next = newKeys.Select(id => new MatchRow(id)).ToArray();
            var matches = GridRestoreIdentity.MatchUniqueRows(current, next, row => row.Id);
            var expected = current.Length == next.Length &&
                matches.Select((row, i) => row is not null && ReferenceEquals(row, current[i])).All(value => value);
            Assert.Equal(expected, GridRestoreIdentity.HasStableUniqueOrder(current, next, row => row.Id));
        }
    }

    [Fact]
    public void StableProofSharesRawIdentityAndReferenceWitnessButRejectsNullOrAmbiguity()
    {
        var current = new[] { new KeyRow(""), new KeyRow("a"), new KeyRow("B") };
        var next = current.Select(row => new KeyRow(row.Key)).ToArray();
        var identityReads = 0;
        string Key(KeyRow row) { identityReads++; return row.Key!; }
        Assert.True(GridRestoreIdentity.HasStableUniqueOrder(current, next, Key,
            StringComparer.Ordinal, (a, b) => a.Key == b.Key));
        Assert.Equal(current.Length, identityReads);
        identityReads = 0;
        Assert.True(GridRestoreIdentity.HasStableUniqueOrder(current, current, Key, StringComparer.Ordinal,
            (_, _) => throw new InvalidOperationException("Reference identity already proved.")));
        Assert.Equal(current.Length, identityReads);
        // Canonical equality remains necessary when a raw witness is absent.
        var aliased = new[] { new KeyRow(""), new KeyRow("A"), new KeyRow("b") };
        Assert.False(GridRestoreIdentity.HasStableUniqueOrder(current, aliased, Key, StringComparer.Ordinal));
        Assert.True(GridRestoreIdentity.HasStableUniqueOrder(current, aliased, Key, StringComparer.OrdinalIgnoreCase));
        var duplicate = new[] { new KeyRow("a"), new KeyRow("A"), new KeyRow("a") };
        Assert.False(GridRestoreIdentity.HasStableUniqueOrder(duplicate, duplicate, Key, StringComparer.OrdinalIgnoreCase));
        Assert.False(GridRestoreIdentity.HasStableUniqueOrder(current, new[] { new KeyRow(null), next[1], next[2] }, Key));
        var missingKey = new[] { new KeyRow(null) };
        Assert.False(GridRestoreIdentity.HasStableUniqueOrder(missingKey, missingKey, Key));
    }

    // Previous algorithm used as a differential oracle and allocation baseline.
    private static T?[] OriginalMatches<T, TKey>(IReadOnlyList<T> current, IReadOnlyList<T> next,
        Func<T, TKey> identity, IEqualityComparer<TKey>? comparer = null) where T : class where TKey : notnull
    {
        var old = new Dictionary<TKey, T?>(current.Count, comparer);
        foreach (var row in current)
        {
            var key = identity(row);
            if (!old.TryAdd(key, row)) old[key] = null;
        }
        var keys = new TKey[next.Count];
        var seen = new HashSet<TKey>(comparer);
        var duplicates = new HashSet<TKey>(comparer);
        for (var i = 0; i < next.Count; i++)
        {
            var key = keys[i] = identity(next[i]);
            if (!seen.Add(key)) duplicates.Add(key);
        }
        var result = new T?[next.Count];
        for (var i = 0; i < result.Length; i++)
            if (!duplicates.Contains(keys[i]) && old.TryGetValue(keys[i], out var prior))
                result[i] = prior;
        return result;
    }

    private sealed class NullOrEmptyComparer : IEqualityComparer<string>
    {
        public bool Equals(string? left, string? right) => (left ?? "") == (right ?? "");
        public int GetHashCode(string value) => string.IsNullOrEmpty(value) ? 0 : StringComparer.Ordinal.GetHashCode(value);
    }

    [Fact]
    public void StructuralMatchPreservesExactInstancesAndInvalidInputOrdering()
    {
        string?[][] shapes = [[], ["unique"], ["a", "B", "a", "a"], ["b", "A", "B"], [null],
            ["a", null, "B"], [null, null], ["", null, "a"], ["", "a", "a", null, "A"]];
        foreach (var comparer in new IEqualityComparer<string>?[] { null, StringComparer.Ordinal, StringComparer.OrdinalIgnoreCase, new NullOrEmptyComparer() })
        foreach (var a in shapes)
        foreach (var b in shapes)
        {
            var before = a.Select(k => new KeyRow(k)).ToArray();
            var after = b.Select(k => new KeyRow(k)).ToArray();
            var expectedReads = new List<KeyRow>();
            var actualReads = new List<KeyRow>();
            KeyRow?[]? expected = null, actual = null;
            var expectedError = Record.Exception(() => { expected = OriginalMatches(before, after, row => { expectedReads.Add(row); return row.Key!; }, comparer); });
            var actualError = Record.Exception(() => { actual = GridRestoreIdentity.MatchUniqueRows(before, after, row => { actualReads.Add(row); return row.Key!; }, comparer); });
            Assert.Equal(expectedError?.GetType(), actualError?.GetType());
            Assert.Equal((expectedError as ArgumentException)?.ParamName, (actualError as ArgumentException)?.ParamName);
            Assert.Equal(expectedReads.Count, actualReads.Count);
            for (var i = 0; i < actualReads.Count; i++) Assert.Same(expectedReads[i], actualReads[i]);
            if (expected is null) { Assert.Null(actual); continue; }
            Assert.Equal(expected.Length, actual!.Length);
            for (var i = 0; i < expected.Length; i++) Assert.Same(expected[i], actual[i]);
        }
    }

    [Theory]
    [InlineData(300)]
    [InlineData(2500)]
    [InlineData(10000)]
    public void StructuralReorderAllocatesLessThanWholeNextKeyIndexes(int count)
    {
        var before = Enumerable.Range(0, count).Select(i => new MatchRow(i)).ToArray();
        var after = before.Reverse().Select(row => new MatchRow(row.Id)).ToArray();
        static (int, long, string) Key(MatchRow row) => (row.Id, 0, "");
        MatchRow?[] Original() => OriginalMatches(before, after, Key);
        MatchRow?[] Updated() => GridRestoreIdentity.MatchUniqueRows(before, after, Key);
        var expected = Original(); var actual = Updated();
        for (var i = 0; i < count; i++) Assert.Same(expected[i], actual[i]);
        static long Measure(Func<MatchRow?[]> run)
        {
            var start = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 3; i++) GC.KeepAlive(run());
            return (GC.GetAllocatedBytesForCurrentThread() - start) / 3;
        }
        var oldBytes = Measure(Original); var newBytes = Measure(Updated);
        output.WriteLine($"{count} reordered rows (tuple key), allocated bytes/call: {oldBytes} -> {newBytes}");
        Assert.True(newBytes < oldBytes);
    }

    private sealed record KeyRow(string? Key);
}
