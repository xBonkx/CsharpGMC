using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GridRestoreIdentityTests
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
}
