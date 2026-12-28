using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CostSummarySearchIndexTests
{
    private static CostSummaryRow Row(int i) =>
        new(i / 2, i % 4 + 1, i % 3 == 0 ? "Клапан ДУ" : "Воздуховод ЁЖ", "шт", 2m,
            i % 2 == 0 ? "Поставщик Север" : "Юг",
            10.01m, 20.02m, 30.03m, 40.04m,
            (i & 2) != 0, (i & 1) != 0, (i & 8) != 0, (i & 4) != 0,
            null, 0m, null, null, false, null, false, false);

    [Fact]
    public void EquivalentSearchTextReturnsTheSameOrderedNativeMembersAcrossMissingAndSystemFilters()
    {
        var rows = Enumerable.Range(1, 1000).Select(Row).ToArray();
        var index = new CostSummarySearchIndex(rows, new Dictionary<long, string>{{ 1, "Система" }});
        var systems = new HashSet<long>{1, 3};
        IEnumerable<CostSummaryRow> Match(string q) => index.Filter(q, systems, true, CostMissingPrice.MaterialCost);
        const string query = "воздуховод север";
        var expected = Match(query).ToArray();
        Assert.NotEmpty(expected);
        foreach (var equal in new[]{ "ВОЗДУХОВОД север  ", "север\tвоздуховод", "Север север ВОЗДУХОВОД" })
        {
            Assert.True(GridSearchQuery.EquivalentQueries(query, equal));
            var actual = Match(equal).ToArray();
            Assert.Equal(expected.Length, actual.Length);
            for (var i = 0; i < actual.Length; i++) Assert.Same(expected[i], actual[i]);
        }
        Assert.False(GridSearchQuery.EquivalentQueries(query, "воздуховод юг"));
        Assert.Empty(Match("воздуховод юг"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ВОЗДУХОВОД   север ")]
    [InlineData("группа п1")]
    [InlineData("юг клапан")]
    [InlineData("ёж")]
    [InlineData("нет совпадений")]
    [InlineData("клапан\tду")]
    public void FilterPreservesOrderRowsAndAllMissingCombinations(string query)
    {
        var rows = Enumerable.Range(1, 25000).Select(Row).ToArray();
        var labels = new Dictionary<long, string> { [1] = "Группа › П1", [2] = "П2", [3] = "Группа › П3" };
        var index = new CostSummarySearchIndex(rows, labels);
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        // The text predicate is independent of system selection and missing
        // flags. Evaluate the original expression once per query, not 96 times.
        var textMatches = rows.Where(row => words.All(w =>
            new[] { row.Name, labels.GetValueOrDefault(row.SystemId, ""), row.Supplier }
                .Any(field => field.Contains(w, StringComparison.OrdinalIgnoreCase)))).ToArray();
        IReadOnlySet<long>?[] selections = { null, new HashSet<long> { 1, 3 }, new HashSet<long>() };
        foreach (var systems in selections)
        foreach (var missingOnly in new[] { false, true })
        for (var mask = 0; mask < 16; mask++)
        {
            bool Original(CostSummaryRow row) =>
                (systems is null || systems.Contains(row.SystemId)) &&
                (!missingOnly || ((mask & 1) != 0 && row.NoPrice) ||
                    ((mask & 2) != 0 && row.NoCost) || ((mask & 4) != 0 && row.NowSell) ||
                    ((mask & 8) != 0 && row.NowCost));
            var expected = textMatches.Where(Original).ToArray();
            var actual = index.Filter(query, systems, missingOnly, (CostMissingPrice)mask).ToArray();
            Assert.Equal(expected.Length, actual.Length);
            for (var i = 0; i < expected.Length; i++) Assert.Same(expected[i], actual[i]);
        }
    }

    [Fact]
    public void ReplacementSnapshotUsesNewNamesSuppliersAndLabels()
    {
        var old = Row(1);
        var updated = old with { Name = "Новая позиция", Supplier = "Другой" };
        var before = new CostSummarySearchIndex(new[] { old },
            new Dictionary<long, string> { [old.SystemId] = "Старая система" });
        var after = new CostSummarySearchIndex(new[] { updated },
            new Dictionary<long, string> { [updated.SystemId] = "Новая система" });
        Assert.Single(before.Filter("старая система", null, false, CostMissingPrice.None));
        Assert.Empty(after.Filter("старая система", null, false, CostMissingPrice.None));
        Assert.Same(updated, Assert.Single(after.Filter("новая другой", null, false, CostMissingPrice.None)));
        Assert.Empty(after.Filter("новая другой", new HashSet<long>(), false, CostMissingPrice.None));
        Assert.Empty(after.Filter("новая другой", null, true, CostMissingPrice.None));
        // A zero mask does not restrict results unless missingOnly is set.
        Assert.Same(updated, Assert.Single(after.Filter("новая другой",
            new HashSet<long> { updated.SystemId }, false, CostMissingPrice.None)));
    }

    [Fact]
    public void RefreshReusesUnchangedSnapshotAndPreservesPreviousSearch()
    {
        var rows = Enumerable.Range(1, 2500).Select(Row).ToArray();
        var labels = new Dictionary<long, string> { [1] = "П1", [2] = "П2" };
        var original = new CostSummarySearchIndex(rows, labels);
        Assert.Same(original, original.Refresh(rows.ToArray(), labels, out var same));
        Assert.True(same);

        var next = rows.ToArray();
        next[15] = next[15] with { MCost = 321.45m };
        var updated = original.Refresh(next, labels, out same);
        Assert.True(same);
        Assert.NotSame(original, updated);
        Assert.Same(rows[15], original.Filter("", null, false, CostMissingPrice.None).ElementAt(15));
        Assert.Same(next[15], updated.Filter("", null, false, CostMissingPrice.None).ElementAt(15));
        Assert.Same(updated, updated.Refresh(next, labels, out same));
        Assert.True(same);
    }

    [Fact]
    public void RefreshMatchesFreshIndexForFlagsDuplicateIdsLabelsAndReordering()
    {
        var rows = Enumerable.Range(1, 2500).Select(Row).ToArray();
        var labels = new Dictionary<long, string> { [1] = "Старая", [2] = "П2" };
        var original = new CostSummarySearchIndex(rows, labels);
        var previousMissing = new CostMissingPriceIndex(rows);
        var next = rows.ToArray();
        next[0] = next[0] with { Name = "Новый клапан", Supplier = "Запад" };
        next[1] = next[1] with { NoCost = !next[1].NoCost };
        (next[2], next[3]) = (next[3], next[2]);
        var newLabels = new Dictionary<long, string>(labels) { [1] = "Новая" };
        var updated = original.Refresh(next, newLabels, out var same);
        Assert.False(same);
        var expected = new CostSummarySearchIndex(next, newLabels);
        foreach (var query in new[] { "", "новый запад", "новая", "старая", "север" })
        for (var mask = 0; mask < 16; mask++)
        {
            var flags = (CostMissingPrice)mask;
            var a = expected.Filter(query, null, true, flags).ToArray();
            var b = updated.Filter(query, null, true, flags).ToArray();
            Assert.Equal(a.Length, b.Length);
            for (var i = 0; i < a.Length; i++) Assert.Same(a[i], b[i]);
        }
        Assert.NotEqual(previousMissing.CountAny(CostMissingPrice.MaterialCost),
            new CostMissingPriceIndex(next).CountAny(CostMissingPrice.MaterialCost));
        Assert.Empty(updated.Filter("старая", null, false, CostMissingPrice.None));
        Assert.NotEmpty(original.Filter("старая", null, false, CostMissingPrice.None));

        var shorter = next.Skip(1).ToArray();
        var resized = updated.Refresh(shorter, newLabels, out same);
        Assert.False(same);
        Assert.Equal(shorter, resized.Filter("", null, false, CostMissingPrice.None).ToArray());
        var renamedOnly = rows.ToArray();
        renamedOnly[0] = renamedOnly[0] with { Name = "Другая строка", Supplier = "Восток" };
        original.Refresh(renamedOnly, newLabels, out same);
        Assert.True(same); // names and labels do not change per-ID missing flags
    }

    [Fact]
    public void OwnedSparseRefreshMatchesFullIndexAndMutableLabelsForceFullComparison()
    {
        var source = Enumerable.Range(1, 2500).Select(Row).ToArray();
        var first = CostRowPreview.MapSelected(source, new HashSet<long> { 2 },
            r => r.Id, r => r with { Supplier = "Первый" });
        var labels = new Dictionary<long, string> { [1] = "Старая", [2] = "П2" };
        var index = new CostSummarySearchIndex(first, labels);
        var next = CostRowPreview.MapSelected(first, new HashSet<long> { 1000 },
            r => r.Id, r => r with { NoCost = !r.NoCost, Name = "Новая позиция" });
        var updated = index.Refresh(next, labels, out var same);
        Assert.False(same);
        var full = new CostSummarySearchIndex(next, labels);
        foreach (var query in new[] { "", "новая", "первый", "старая" })
        for (var mask = 0; mask < 16; mask++)
            Assert.Equal(full.Filter(query, null, true, (CostMissingPrice)mask).ToArray(),
                updated.Filter(query, null, true, (CostMissingPrice)mask).ToArray());
        Assert.Empty(index.Filter("новая позиция", null, false, CostMissingPrice.None));
        labels[1] = "Изменённая система";
        var renamed = updated.Refresh(next, labels, out same);
        Assert.True(same);
        Assert.Empty(renamed.Filter("старая", null, false, CostMissingPrice.None));
        Assert.NotEmpty(renamed.Filter("изменённая система", null, false, CostMissingPrice.None));
        Assert.NotEmpty(updated.Filter("старая", null, false, CostMissingPrice.None));
    }

    [Fact]
    public void RefreshAcrossPageBoundariesKeepsPriorIndexAndMissingFlagProof()
    {
        var rows = Enumerable.Range(1, 5000).Select(Row).ToArray();
        var labels = new Dictionary<long, string> { [1] = "П1" };
        var first = CostRowPreview.MapSelected(rows, new HashSet<long> { 1 },
            r => r.Id, r => r with { Supplier = "Первый" });
        var before = new CostSummarySearchIndex(first, labels);
        var next = CostRowPreview.MapSelected(first, new HashSet<long> { 128, 2500 },
            r => r.Id, r => r with { Name = "Новый", NoPrice = !r.NoPrice });
        var after = before.Refresh(next, labels, out var same);
        Assert.False(same);
        Assert.Empty(before.Filter("новый", null, false, CostMissingPrice.None));
        Assert.Equal(next.Where(r => r.Name == "Новый"),
            after.Filter("новый", null, false, CostMissingPrice.None));
        var full = new CostSummarySearchIndex(next, labels);
        foreach (var mask in Enumerable.Range(0, 16))
            Assert.Equal(full.Filter("", null, true, (CostMissingPrice)mask).ToArray(),
                after.Filter("", null, true, (CostMissingPrice)mask).ToArray());
    }

    private sealed class CountedRows(CostSummaryRow[] rows,Action<int>? onVisit=null)
        : IReadOnlyList<CostSummaryRow>
    {
        public int Count=>rows.Length;
        public CostSummaryRow this[int index]=>rows[index];
        internal int Enumerations {get;private set;}
        internal int Visits {get;private set;}
        public IEnumerator<CostSummaryRow> GetEnumerator()
        {
            Enumerations++;
            foreach(var row in rows){Visits++;onVisit?.Invoke(Visits);yield return row;}
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
    }

    [Fact]
    public void CombinedOpeningIndexesVisit2500RowsOnceAndMatchIndependentDuplicateFlagsAndSearch()
    {
        var rows=Enumerable.Range(1,2500).Select(Row).ToArray(); // duplicate native IDs and distinct flags
        var labels=new Dictionary<long,string>{{1,"System A"},{2,"System B"}};
        var baseline=new CountedRows(rows);
        var originalSearch=new CostSummarySearchIndex(baseline,labels);
        var originalMissing=new CostMissingPriceIndex(baseline);
        Assert.Equal(2,baseline.Enumerations);
        Assert.Equal(5000,baseline.Visits);
        var source=new CountedRows(rows);
        var (search,missing)=CostSummarySearchIndex.PrepareWithMissing(source,labels);
        Assert.Equal(1,source.Enumerations);
        Assert.Equal(2500,source.Visits);
        foreach(var mask in Enumerable.Range(0,16).Select(m=>(CostMissingPrice)m))
        {
            Assert.Equal(originalMissing.Count(mask),missing.Count(mask));
            Assert.Equal(originalMissing.CountAny(mask),missing.CountAny(mask));
            foreach(var id in rows.Select(r=>r.Id).Distinct().Append(-1).Append(long.MaxValue))
                Assert.Equal(originalMissing.Includes(id,mask),missing.Includes(id,mask));
            foreach(var query in new[]{"","System A","System B"})
            {
                var expected=originalSearch.Filter(query,new HashSet<long>{1,2,3},true,mask).ToArray();
                var actual=search.Filter(query,new HashSet<long>{1,2,3},true,mask).ToArray();
                Assert.Equal(expected.Length,actual.Length);
                Assert.All(actual.Zip(expected),pair=>Assert.Same(pair.Second,pair.First));
            }
        }
        Assert.Equal(1,source.Enumerations);
        Assert.Equal(2500,source.Visits);
        var empty=CostSummarySearchIndex.PrepareWithMissing(Array.Empty<CostSummaryRow>(),labels);
        Assert.Empty(empty.Search.Filter("",null,false,CostMissingPrice.None));
        Assert.Equal(0,empty.Missing.Count(CostMissingPrice.None));
    }

    [Fact]
    public void CombinedOpeningCancellationNeverPublishesPartialIndexes()
    {
        using var cancellation=new System.Threading.CancellationTokenSource();
        var source=new CountedRows(Enumerable.Range(1,20).Select(Row).ToArray(),
            visit=>{if(visit==3)cancellation.Cancel();});
        Assert.Throws<OperationCanceledException>(()=>
            CostSummarySearchIndex.PrepareWithMissing(source,new Dictionary<long,string>(),cancellation.Token));
        Assert.Equal(1,source.Enumerations);
        Assert.Equal(3,source.Visits);
        Assert.Throws<OperationCanceledException>(()=>
            CostSummarySearchIndex.PrepareWithMissing(source,new Dictionary<long,string>(),cancellation.Token));
        Assert.Equal(1,source.Enumerations); // already cancelled before enumeration
        Assert.Equal(3,source.Visits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeOpeningProofRequiresExactRowsOwnerAndLabelSnapshot(bool combined)
    {
        var rows = Enumerable.Range(1, 24).Select(Row).OrderBy(row => row.SystemId).ToList();
        var raw = new CostSummaryData([], rows, [], [], 0m);
        var data = SqlServerCostSummary.FinalizePrivateSummaryRows(rows, default, openingBounds: true)!.Attach(raw);
        var labels = new Dictionary<long, string> { [1] = "Старая", [2] = "П2" };
        var before = combined?CostSummarySearchIndex.PrepareWithMissing(data.Rows,labels).Search:
            new CostSummarySearchIndex(data.Rows, labels);
        Assert.True(before.OwnsOpening(data, labels, default));
        Assert.False(before.OwnsOpening(data with { Rows = data.Rows }, labels, default));
        Assert.False(new CostSummarySearchIndex(data.Rows.ToArray(), labels).OwnsOpening(data, labels, default));
        labels[1] = "Новая";
        Assert.False(before.OwnsOpening(data, labels, default));
        var after = before.Refresh(data.Rows, labels, out var same);
        Assert.True(same);
        Assert.True(after.OwnsOpening(data, labels, default));
        Assert.NotEmpty(after.Filter("новая", null, false, CostMissingPrice.None));
        Assert.NotEmpty(before.Filter("старая", null, false, CostMissingPrice.None));
        // Rebase equal row objects to a new native container without allowing
        // the old native owner to authorize its first frame.
        var next = data.Rows.ToList();
        var native = (SqlServerCostSummary.OpeningRows)data.Rows;
        var bounds = next.Select(row => row.SystemId).Distinct().ToDictionary(id => id, id => native.For(id));
        var newOwner = new SqlServerCostSummary.OpeningRows(next, bounds).Attach(raw with { Rows = next });
        var rebased = after.Refresh(newOwner.Rows, labels, out same);
        Assert.True(same);
        Assert.True(rebased.OwnsOpening(newOwner, labels, default));
        Assert.False(rebased.OwnsOpening(data, labels, default));
        Assert.True(after.OwnsOpening(data, labels, default));
    }

    [Fact]
    public void CancelledRefreshDoesNotReplacePreviousIndex()
    {
        var rows = new[] { Row(1) };
        var labels = new Dictionary<long, string>();
        var index = new CostSummarySearchIndex(rows, labels);
        using var cancellation = new System.Threading.CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => index.Refresh(rows, labels, out _, cancellation.Token));
        Assert.Same(rows[0], Assert.Single(index.Filter("", null, false, CostMissingPrice.None)));
    }

    [Fact]
    public void CancelledSearchDoesNotEnumerate()
    {
        var index = new CostSummarySearchIndex(Array.Empty<CostSummaryRow>(), new Dictionary<long, string>());
        using var cancellation = new System.Threading.CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            index.Filter("труба", null, false, CostMissingPrice.None, cancellation.Token).ToArray());
    }
}
