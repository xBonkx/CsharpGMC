using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryWideProjectionGroupsTests
{
    private static CostSummaryRow Row(int i) => new(i, i % 113 == 0 ? 99 : i % 3 + 1,
        (i % 5 == 0 ? "Другой" : "Широкий") + (i % 7), "шт", 2m, (i % 4) switch
        { 0 => "", 1 => "Снаб", 2 => "снаб", _ => "Абв" },
        i % 3, 5m, 1m, 4m, false, false, false, false, 1m, 3m, 2m, 4m, false, null, false, false);

    [Fact]
    public void MaterialsAndSummaryShareSupplierOrderAndNativeMembers()
    {
        string[] names = ["", "снаб", "Снаб", " Завод", "А", "а", "снаб", ""];
        var rows = names.Select((name, i) => Row(i + 1) with { Supplier = name }).ToArray();
        var materials = MaterialsProjection.SupplierGroups(rows.Select(r =>
            new CostMaterialsPosition(r.Id, r.SystemId, null, r.Name, r.Unit, r.Qty, 5m, 3m, null, r.Supplier, "", "", false))).ToArray();
        var summary = SummaryProjectionGroups.InViewOrder(rows, [], new Dictionary<long, string>(), true, r => r, default).ToArray();
        Assert.Equal(new[] { " Завод", "А", "а", "снаб", "Снаб", "" }, materials.Select(g => g.Supplier));
        Assert.Equal(materials.Select(g => g.Supplier), summary.Select(g => g.SupplierKey));
        for (var i = 0; i < materials.Length; i++)
            Assert.Equal(materials[i].Members.Select(r => r.Id), summary[i].Items.Select(r => r.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneMatchPassAndOnlyCurrentGroupIsProjectedEvenForBroadActiveSearch(bool supplier)
    {
        var rows = Enumerable.Range(1, 12000).Select(Row).ToArray();
        (long Id, string Label, bool IsSub)[] systems = [(3, "Б", false), (8, "Пустая", false),
            (1, "Подсекция", true), (2, "А", false)];
        var labels = new Dictionary<long, string> { [1] = "Б › Подсекция" };
        var index = new CostSummarySearchIndex(rows, labels);
        var matched = index.Filter("широкий", null, false, CostMissingPrice.None).ToArray();
        var passes = 0;
        var seen = 0;
        IEnumerable<CostSummaryRow> Source()
        {
            Assert.Equal(1, ++passes);
            foreach (var row in index.Filter("широкий", null, false, CostMissingPrice.None)) { seen++; yield return row; }
        }
        var expected = new List<(string Title, long Id, string? Supplier, CostSummaryRow[] Rows)>();
        if (supplier)
        {
            foreach (var g in matched.GroupBy(r => r.Supplier).OrderBy(g => g.Key.Length == 0 ? 1 : 0)
                         .ThenBy(g => g.Key.ToLowerInvariant(), StringComparer.Ordinal))
                expected.Add((g.Key == "" ? "Поставщик не указан" : $"Поставщик: {g.Key}", 0, g.Key, g.ToArray()));
        }
        else
        {
            foreach (var (id, label, _) in systems)
            {
                var group = matched.Where(r => r.SystemId == id).ToArray();
                if (group.Length > 0) expected.Add((labels.GetValueOrDefault(id, label), id, null, group));
            }
        }
        var projected = 0;
        using var iter = SummaryProjectionGroups.InViewOrder(Source(), systems, labels, supplier,
            r => { projected++; return r; }, default).GetEnumerator();
        foreach (var reference in expected)
        {
            var before = projected;
            Assert.True(iter.MoveNext());
            Assert.Equal(matched.Length, seen); // full membership, including metadata orphans
            Assert.Equal(before, projected);   // no financial record for any upcoming group
            var g = iter.Current;
            Assert.Equal((reference.Title, reference.Id, reference.Supplier), (g.Title, g.SystemId, g.SupplierKey));
            var group = g.Items.ToArray();
            Assert.Equal(before + reference.Rows.Length, projected);
            Assert.Equal(reference.Rows.Length, group.Length);
            for (var i = 0; i < group.Length; i++) Assert.Same(reference.Rows[i], group[i]);
        }
        Assert.False(iter.MoveNext());
        Assert.Equal(1, passes);
    }

    [Fact]
    public void CancellationBeforeFirstGroupMemberDoesNotConstructAnyFinancialRow()
    {
        using var cancel = new CancellationTokenSource();
        var projected = 0;
        using var groups = SummaryProjectionGroups.InViewOrder(Enumerable.Range(1, 3000).Select(Row),
            [(1L, "A", false)], new Dictionary<long, string>(), false,
            r => { projected++; return r; }, cancel.Token).GetEnumerator();
        Assert.True(groups.MoveNext());
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => groups.Current.Items.ToArray());
        Assert.Equal(0, projected);
    }
}
