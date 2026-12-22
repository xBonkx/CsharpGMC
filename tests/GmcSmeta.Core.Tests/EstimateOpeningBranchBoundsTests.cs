using System.Collections;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateOpeningBranchBoundsTests
{
    private sealed class Folds(params int[] ids) : IReadOnlySet<int>
    {
        private readonly HashSet<int> _values = [.. ids];
        public int Reads { get; private set; }
        public bool Contains(int id) { Reads++; return _values.Contains(id); }
        public int Count => _values.Count;
        public IEnumerator<int> GetEnumerator() => _values.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public bool IsProperSubsetOf(IEnumerable<int> other) => _values.IsProperSubsetOf(other);
        public bool IsProperSupersetOf(IEnumerable<int> other) => _values.IsProperSupersetOf(other);
        public bool IsSubsetOf(IEnumerable<int> other) => _values.IsSubsetOf(other);
        public bool IsSupersetOf(IEnumerable<int> other) => _values.IsSupersetOf(other);
        public bool Overlaps(IEnumerable<int> other) => _values.Overlaps(other);
        public bool SetEquals(IEnumerable<int> other) => _values.SetEquals(other);
    }

    [Fact]
    public void ShortRunsKeepOriginalSourceAndLongRunsDoNotCoverLaterSiblings()
    {
        var row = new EstimateRow(RowKind.Position, 1, 0, 1, false, "1", "P", "", 0, 0, 0, null, false, "");
        var shortRows = Enumerable.Repeat(row, 16).ToList();
        var small = new EstimateReader.OpeningRows.Builder(shortRows);
        small.FinishBranch(0);
        Assert.Same(shortRows, small.Seal());

        var rows = new List<EstimateRow>(shortRows) { row };
        var builder = new EstimateReader.OpeningRows.Builder(rows);
        builder.FinishBranch(0);
        rows.Add(row);
        var known = Assert.IsType<EstimateReader.OpeningRows>(builder.Seal());
        Assert.True(known.TryLastInBranch(0, out var end));
        Assert.Equal(16, end);
        Assert.False(known.TryLastInBranch(17, out _));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void ConfirmedBoundsSkipHiddenRowsButGiveTheCanonicalViewport(bool area, bool expand)
    {
        var source = new List<EstimateRow>();
        var bounds = new EstimateReader.OpeningRows.Builder(source);
        void Add(bool section, int level, int system, int id = 0, int? parent = null, bool m2 = false) =>
            source.Add(new EstimateRow(section ? RowKind.System : RowKind.Position, level, source.Count,
                id, parent.HasValue, "N", $"R{source.Count}", "м", 1, 2, 2, null, false, "")
                { SystemId = system, ParentPositionId = parent, IsAreaSummary = m2 });

        Add(true, 0, 1);
        for (var i = 0; i < 2048; i++) { Add(true, 1, 9000+i); Add(false, 2, 9000+i, 20000+i); }
        bounds.FinishBranch(0);
        Add(true, 0, 2);
        var parentIndex = source.Count;
        Add(false, 1, 2, 3, m2: area);
        for (var i = 0; i < 2048; i++) Add(false, 2, 2, 30000+i, 3);
        bounds.FinishBranch(parentIndex);
        for (var i = 0; i < 30; i++) Add(false, 1, 2, 40000+i);

        var owned = Assert.IsType<EstimateReader.OpeningRows>(bounds.Seal());
        var folded = new Folds(1);
        var expanded = expand ? new Folds(3) : new Folds();
        var canonical = EstimateRowViewIndex.PrepareInitialViewport(source, folded, expanded, true, 12, default);
        Assert.True(folded.Reads > 2000);
        folded = new Folds(1);
        expanded = expand ? new Folds(3) : new Folds();
        var fast = EstimateRowViewIndex.PrepareInitialViewport(owned, folded, expanded, true, 12, default);
        Assert.Equal(canonical.ToArray(), fast.ToArray());
        Assert.Equal(12, fast.Count);
        Assert.Equal(2, folded.Reads);
        Assert.InRange(expanded.Reads, 0, 12);
        Assert.Throws<OperationCanceledException>(() =>
            EstimateRowViewIndex.PrepareInitialViewport(owned, folded, expanded, true, 12, new(true)));

        // A replaced/sparse list cannot borrow older offsets, even with the same length.
        var changed = owned.ToArray();
        changed[1] = changed[1] with { Kind = RowKind.Position, IsSub = true, ParentPositionId = -1 };
        Assert.Empty(EstimateRowViewIndex.PrepareInitialViewport(changed, folded, expanded, true, 12, default));
    }
}
