using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummarySystemSelectionTests
{
    private static string? OldRowKey(string kind, long systemId, string? supplierKey, IEnumerable<long> members)
    {
        if (kind == "total") return "total";
        if (kind is not ("pos" or "system")) return null;
        var ids = members.Distinct().OrderBy(id => id).ToArray();
        if (ids.Length == 0) return null;
        var suffix = string.Join(",", ids);
        if (kind == "pos") return "pos:" + suffix;
        return supplierKey is null ? $"sys:{systemId}:{suffix}" :
            $"supplier:{supplierKey.Length}:{supplierKey}:{suffix}";
    }

    private static Dictionary<long, long> Parents() => new() { [2] = 1, [3] = 1, [4] = 5 };

    [Fact]
    public void NoSelectionMeansAll() => Assert.Null(SummarySystemSelection.Expand([], Parents()));

    [Fact]
    public void MultipleParentsIncludeChildrenWithoutDuplicates()
    {
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 },
            SummarySystemSelection.Expand([1, 2, 5], Parents())!.OrderBy(id => id).ToArray());
    }

    [Fact]
    public void SelectingChildDoesNotSelectParentOrSiblings()
    {
        Assert.Equal(new long[] { 2 }, SummarySystemSelection.Expand([2], Parents())!.ToArray());
    }

    [Fact]
    public void PickerReconcilesMissingAndEmptySyntheticIdsBeforeExpandingChildren()
    {
        var rows = new List<CostSummaryRow>
        {
            new(1, 0, "Позиция", "шт", 2m, "", 0m, 0m, 0m, 0m,
                false, false, false, false, null, 2m, null, null, false, null, false, false),
        };
        var raw = new CostSummaryData([(1, "Родитель", false), (2, "Раздел", true),
            (0, "Без системы", false), (8, "Без системы", false), (9, "Пустой", false)], rows, [], [], 0m)
            { SystemParents = new Dictionary<long, long> { [2] = 1 } };
        var data = SqlServerCostSummary.FinalizePrivateSummaryRows(rows, default, openingBounds: true)!.Attach(raw);
        foreach (var source in new[] { data, data with { Rows = rows.ToArray() } })
        {
            Assert.Equal(new long[] { 1, 2, 0, 9 }, SummarySystemSelection.PickerSystems(source).Select(s => s.Id));
            var selected = new HashSet<long> { 1, 8, 999 };
            var reconciled = SummarySystemSelection.ReconcilePicker(source, selected);
            Assert.Equal(new long[] { 1 }, reconciled);
            Assert.Equal(new long[] { 1, 2 }, SummarySystemSelection.Expand(reconciled, source.SystemParents)!.Order());
            Assert.Equal(3, selected.Count); // do not mutate the captured Dispatcher options
            Assert.Null(SummarySystemSelection.Expand(
                SummarySystemSelection.ReconcilePicker(source, [8, 999]), source.SystemParents));
            var valid = new HashSet<long> { 0, 9 };
            Assert.Same(valid, SummarySystemSelection.ReconcilePicker(source, valid));
        }
    }

    [Theory]
    [InlineData("ВЕ12", "ВЕ")]
    [InlineData("В1.4 (с/у)", "В1")]
    [InlineData("ДП1.2 лш", "ДП1")]
    [InlineData("ве12", "ВЕ")]
    [InlineData("123", "")]
    public void FamilyMatchesPython(string label, string family) =>
        Assert.Equal(family, SummarySystemSelection.Family(label));

    [Fact]
    public void SearchMatchesAllWordsIgnoringCaseAndWhitespace()
    {
        Assert.True(SummarySystemSelection.MatchesSearch("В1 › Санузел", "санУЗЕЛ\tВ1"));
        Assert.False(SummarySystemSelection.MatchesSearch("В1 › Санузел", "В1 кухня"));
        Assert.True(SummarySystemSelection.MatchesSearch("В1", " "));
    }

    [Fact]
    public void RowIdentityIgnoresSortButRejectsChangedGroupMembership()
    {
        var key = SummarySystemSelection.RowKey("system", 1, null, [5, 7]);
        Assert.Equal(key, SummarySystemSelection.RowKey("system", 1, null, [7, 5]));
        Assert.NotEqual(key, SummarySystemSelection.RowKey("system", 1, null, [5]));
        Assert.NotEqual(key, SummarySystemSelection.RowKey("system", 0, "1", [5, 7]));
        Assert.NotEqual(SummarySystemSelection.RowKey("pos", 1, null, [5]),
            SummarySystemSelection.RowKey("pos", 1, null, [5, 7]));
        Assert.Null(SummarySystemSelection.RowKey("extra", 0, null, []));
    }

    [Theory]
    [InlineData("pos", null)]
    [InlineData("system", null)]
    [InlineData("system", "Поставщик:А")]
    [InlineData("total", null)]
    [InlineData("extra", null)]
    public void SingleIdArrayUsesSameIdentityAsGeneralEnumerable(string kind, string? supplier)
    {
        foreach (var id in new long[] { 0, 1, -1, long.MaxValue })
        {
            var expected = SummarySystemSelection.RowKey(kind, 25, supplier, new List<long> { id });
            Assert.Equal(expected, SummarySystemSelection.RowKey(kind, 25, supplier, new[] { id }));
        }
    }

    [Fact]
    public void EmptyCollectionsMatchOldAlgorithmForEveryKind()
    {
        foreach (var kind in new[] { "pos", "system", "total", "extra" })
        foreach (var supplier in new string?[] { null, "Поставщик:А" })
        {
            Assert.Equal(OldRowKey(kind, 9, supplier, Array.Empty<long>()),
                SummarySystemSelection.RowKey(kind, 9, supplier, Array.Empty<long>()));
            Assert.Equal(OldRowKey(kind, 9, supplier, new List<long>()),
                SummarySystemSelection.RowKey(kind, 9, supplier, new List<long>()));
            Assert.Equal(OldRowKey(kind, 9, supplier, Enumerable.Empty<long>()),
                SummarySystemSelection.RowKey(kind, 9, supplier, Enumerable.Empty<long>()));
        }
    }

    [Fact]
    public void SortedUniqueArraysMatchOldAlgorithmWithoutChangingSource()
    {
        var members = new long[] { 1, 2, 5, 9, 25 };
        var copy = members.ToArray();
        foreach (var kind in new[] { "pos", "system" })
        foreach (var supplier in new string?[] { null, "Поставщик:А" })
        {
            Assert.Equal(OldRowKey(kind, 4, supplier, members),
                SummarySystemSelection.RowKey(kind, 4, supplier, members));
            Assert.Equal(copy, members);
        }
        Assert.Equal("pos:1,2,5,9,25", SummarySystemSelection.RowKey("pos", 4, null, members));
        Assert.Equal("sys:4:1,2,5,9,25", SummarySystemSelection.RowKey("system", 4, null, members));
        const string supplierName = "Поставщик:А";
        Assert.Equal($"supplier:{supplierName.Length}:{supplierName}:1,2,5,9,25",
            SummarySystemSelection.RowKey("system", 4, supplierName, members));
    }

    [Theory]
    [InlineData(new long[] { 9, 5, 2, 1 }, "pos:1,2,5,9")]
    [InlineData(new long[] { 7, 2, 9, 1 }, "pos:1,2,7,9")]
    [InlineData(new long[] { 3, 1, 3, 2, 1 }, "pos:1,2,3")]
    [InlineData(new long[] { 5, 5, 5 }, "pos:5")]
    [InlineData(new long[] { 0, -1, 0, 4 }, "pos:-1,0,4")]
    public void UnsortedOrDuplicateArraysMatchOldAlgorithm(long[] members, string expected)
    {
        var copy = members.ToArray();
        foreach (var kind in new[] { "pos", "system" })
        foreach (var supplier in new string?[] { null, "Поставщик:А" })
            Assert.Equal(OldRowKey(kind, 12, supplier, members),
                SummarySystemSelection.RowKey(kind, 12, supplier, members));
        Assert.Equal(expected, SummarySystemSelection.RowKey("pos", 12, null, members));
        Assert.Equal(copy, members);
    }

    [Fact]
    public void SupplierGroupsAndOrdinaryPositionsKeepExactFormat()
    {
        var supplier = "Поставщик:А";
        var sorted = new long[] { 10, 20 };
        Assert.Equal($"supplier:{supplier.Length}:{supplier}:10,20",
            SummarySystemSelection.RowKey("system", 3, supplier, sorted));
        Assert.Equal("pos:10,20", SummarySystemSelection.RowKey("pos", 3, supplier, sorted));
        Assert.Equal("sys:3:10,20", SummarySystemSelection.RowKey("system", 3, null, sorted));
    }

    [Fact]
    public void TenThousandSortedIdsAreReusedAndMatchOldAlgorithm()
    {
        var members = Enumerable.Range(1, 10_000).Select(i => (long)i).ToArray();
        var expected = OldRowKey("system", 7, null, members);
        var actual = SummarySystemSelection.RowKey("system", 7, null, members);
        Assert.Equal(expected, actual);
        Assert.Equal(members, Enumerable.Range(1, 10_000).Select(i => (long)i));
    }

    [Fact]
    public void GeneralEnumerableIsEnumeratedOnceAndMatchesOldAlgorithm()
    {
        foreach (var values in new[]
        {
            new long[] { 1, 2, 3 },
            new long[] { 30, 10, 20, 10 }
        })
        {
            var enumerations = 0;
            IEnumerable<long> Source()
            {
                enumerations++;
                foreach (var id in values) yield return id;
            }

            var expected = OldRowKey("system", 5, "Поставщик:А", values);
            Assert.Equal(expected, SummarySystemSelection.RowKey("system", 5, "Поставщик:А", Source()));
            Assert.Equal(1, enumerations);
        }
    }

    [Fact]
    public void RowKeySourceKeepsSingleFastPathAndStrictOrderCheck()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName,
            "src", "GmcSmeta.Core", "Domain", "SummarySystemSelection.cs"));
        Assert.Contains("members is long[] { Length: 1 } single", source);
        Assert.Contains("array.Length > 1 && IsStrictlyIncreasing(array)", source);
        Assert.Contains("members.Distinct().OrderBy(id => id).ToArray()", source);
        Assert.Contains("if (ids[i] <= ids[i - 1]) return false;", source);
    }

    [Fact]
    public void LabelsUseActualParentNotAdjacentSystem()
    {
        var labels = SummarySystemSelection.Labels([(1L, "П1"), (5L, "В1"), (2L, "Раздел")], Parents());
        Assert.Equal("П1 › Раздел", labels[2]);
        Assert.Equal("В1", labels[5]);
    }

    [Fact]
    public void MaterialAndSummaryOpeningLabelsKeepDirectParentRawEvenInCycle()
    {
        var systems = new (long Id, string Name, bool IsSub, long? ParentId)[]
            { (6, "C", true, 4), (4, "A", true, 5), (5, "B", true, 4), (1, "X", false, 5), (9, "?", true, 99) };
        var materials = MaterialsProjection.SystemLabels(systems);
        var summary = SummarySystemSelection.Labels(systems.Select(s => (s.Id, s.Name)),
            systems.ToDictionary(s => s.Id, s => s.ParentId!.Value));
        Assert.Equal(new[] { "A > C", "B > A", "A > B", "X", "?" }, materials.Values);
        Assert.Equal(new[] { "A › C", "B › A", "A › B", "B › X", "?" }, summary.Values);
        Assert.Throws<ArgumentException>(() => SummarySystemSelection.Labels([(1L, "A"), (1L, "B")], Parents()));
    }
}
