using System.Collections;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummarySelectedSystemSearchTests
{
    private sealed class Picked(params long[] ids) : IReadOnlySet<long>
    {
        private readonly HashSet<long> _ids = new(ids);
        public int Probes { get; set; }
        public bool Contains(long id) { Probes++; return _ids.Contains(id); }
        public int Count => _ids.Count;
        public IEnumerator<long> GetEnumerator() => _ids.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public bool IsProperSubsetOf(IEnumerable<long> other) => _ids.IsProperSubsetOf(other);
        public bool IsProperSupersetOf(IEnumerable<long> other) => _ids.IsProperSupersetOf(other);
        public bool IsSubsetOf(IEnumerable<long> other) => _ids.IsSubsetOf(other);
        public bool IsSupersetOf(IEnumerable<long> other) => _ids.IsSupersetOf(other);
        public bool Overlaps(IEnumerable<long> other) => _ids.Overlaps(other);
        public bool SetEquals(IEnumerable<long> other) => _ids.SetEquals(other);
    }

    private static (CostSummaryData Owner, Dictionary<long, string> Labels) Open()
    {
        CostSummaryRow Row(int i) => new(i, i <= 6000 ? 50 : i <= 6003 ? 9 : i <= 12003 ? 60 : 4,
            i % 2 == 0 ? "Клапан" : "Труба", "м", 1, i % 3 == 0 ? "Север" : "Юг",
            0, 0, 0, 0, false, false, false, false, i % 2 == 0 ? null : 5m,
            i % 3 == 0 ? 0m : 3m, null, null, false, null, false, false);
        var rows = Enumerable.Range(1, 12008).Select(Row).ToList();
        var data = new CostSummaryData([(50, "Первый", false), (9, "Малая", true),
            (60, "Средний", false), (4, "Малая", false), (7, "Пустая", false)], rows, [], [], 0m)
            { SystemParents = new Dictionary<long, long> { [9] = 50 } };
        var labels = SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
        return (SqlServerCostSummary.FinalizePrivateSummaryRows(rows, default, openingBounds: true)!.Attach(data), labels);
    }

    [Fact]
    public void EightSelectedRowsNotTwelveThousandInExactSourceOrderForEveryFilter()
    {
        var (owner, labels) = Open();
        var index = new CostSummarySearchIndex(owner.Rows, labels);
        var ids = new HashSet<long> { 4, 7, 9 };
        var selected = new Picked(4, 7, 9);
        foreach (var query in new[] { "", "клапан север", "первый малая", "труба юг" })
        for (var mask = 0; mask < 16; mask++)
        {
            var missing = mask != 0;
            var expected = index.Filter(query, ids, missing, (CostMissingPrice)mask).ToArray();
            selected.Probes = 0;
            var actual = index.Filter(query, selected, missing, (CostMissingPrice)mask, default, owner).ToArray();
            Assert.Equal(8, selected.Probes);
            Assert.Equal(expected.Length, actual.Length);
            for (var i = 0; i < actual.Length; i++) Assert.Same(expected[i], actual[i]);
        }
        var absent = new Picked(7, 999);
        Assert.Empty(index.Filter("", absent, false, CostMissingPrice.None, default, owner));
        Assert.Equal(0, absent.Probes);
    }

    [Fact]
    public void WrongOwnerReorderedSourcesAndBroadSelectionsUseTheFullIndex()
    {
        var (owner, labels) = Open();
        var index = new CostSummarySearchIndex(owner.Rows, labels);
        var selected = new Picked(9, 4);
        void Full(CostSummarySearchIndex search, CostSummaryData snapshot, Picked pick)
        {
            var expected = search.Filter("", new HashSet<long>(pick), false, CostMissingPrice.None).ToArray();
            pick.Probes = 0;
            var actual = search.Filter("", pick, false, CostMissingPrice.None, default, snapshot).ToArray();
            Assert.Equal(snapshot.Rows.Count, pick.Probes);
            Assert.Equal(expected, actual);
        }
        Full(index, owner with { }, selected); // even an equal record doesn't own the ranges
        var changed = owner with { Rows = owner.Rows.Reverse().ToArray() };
        var refreshed = index.Refresh(changed.Rows, labels, out _);
        Full(refreshed, changed, selected);
        Full(refreshed, owner, selected); // no using one list's ranges on another list's index
        Full(index, owner, new Picked(50, 60));
        Full(index, owner, new Picked(Enumerable.Range(77, 65).Select(i => (long)i).ToArray()));
        using var cancel = new CancellationTokenSource();
        using var iter = index.Filter("", selected, false, CostMissingPrice.None, cancel.Token, owner).GetEnumerator();
        Assert.True(iter.MoveNext());
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => iter.MoveNext());
    }
}
