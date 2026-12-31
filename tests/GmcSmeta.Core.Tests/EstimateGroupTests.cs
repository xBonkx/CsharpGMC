using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateGroupTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static EstimateRow Sy(int sort, int id, string name) =>
        new(RowKind.System, 0, sort, 0, false, "", name, "", 0, 0, 0, null, false, "")
        { SystemId = id };

    private static EstimateRow Pos(int sort, int id, int system, string name,
        string unit, decimal qty, decimal price, decimal? purchase = null,
        int? parent = null, bool extra = false) =>
        new(RowKind.Position, parent is null ? 1 : 2, sort, id, parent is not null,
            "", name, unit, qty, price, qty * price, purchase, extra, "")
        { SystemId = system, ParentPositionId = parent };

    private static EstimateRow[] Rows() =>
    [
        Sy(0, 1, "П1"),
        Pos(1, 101, 1, "Вентилятор Ø200", "шт.", 2, 300, 200),
        Pos(2, 111, 1, "Комплектующая", "шт", 1, 0, parent: 101),
        Pos(3, 103, 1, "Клапан", "шт", 1, 100),
        Sy(4, 2, "В1"),
        Pos(5, 201, 2, " вентилятор  Ø200 ", "ШТ", 3, 0, 200),
        Pos(6, 202, 2, "Воздуховод", "м.", 10, 5),
        Pos(7, 203, 2, "За пределами", "шт", 1, 99, extra: true)
    ];

    [Fact]
    public void RepeatedGroupKeysPreserveSeparateRulesAndFollowRenames()
    {
        var name = new string("  Ёж  А ".ToCharArray());
        var unit = " М². ";
        var first = MaterialsMerge.IdentityKey(name, unit);
        Assert.Equal(("ёж  а", "м²."), first);
        Assert.Equal(EstimateGroups.Key("еж а", "м2"), EstimateGroups.Key(name, unit));
        Assert.Same(first.Name, MaterialsMerge.IdentityKey(name, unit).Name);
        Assert.NotEqual(first, MaterialsMerge.IdentityKey("Ёж Б", unit));
        Assert.NotEqual(EstimateGroups.Key(name, unit), EstimateGroups.Key("Ёж Б", unit));
        Assert.Equal(("", ""), MaterialsMerge.IdentityKey(null, ""));
        Assert.Equal(EstimateGroups.Key("", ""), EstimateGroups.Key(null, null));
    }

    [Fact]
    public void SameGroups_MergeNormalizedNameAndUnit_AggregateWithoutMutating()
    {
        var source = Rows();
        var result = EstimateGroups.Build(source, EstimateGroups.Same);
        var groups = Assert.Single(result).Groups;
        var fan = Assert.Single(groups.Where(g => g.Name.Contains("Вентилятор")));
        Assert.Equal(new[] { 101, 201 }, fan.PositionIds);
        Assert.Equal(5m, fan.Quantity);
        Assert.Equal(600m, fan.Amount);
        Assert.Null(fan.CommonPrice);
        Assert.Equal(200m, fan.CommonPurchase);
        Assert.True(fan.MissingPrice);
        Assert.Equal(111, Assert.Single(fan.Components).Id);
        Assert.DoesNotContain(groups.SelectMany(g => g.Members), x => x.OutOfKp);
        Assert.Equal(8, source.Length);
        Assert.Equal(300m, source[1].Price);
    }

    [Fact]
    public void CompletePreparedGroupPriceUsesRoundedMemberAmountsNotRoundedGroupQuantity()
    {
        EstimateRow[] rows = [Pos(1, 101, 1, "x", "шт", 0.5m, 2m), Pos(2, 102, 2, "x", "шт", 0.5m, 2m)];
        var doc = new EstimateDocument(1, "", "", "", "", "", 22m, false, false, "", 2, rows.Length, rows, rows,
            new ContractTotals(1, "kp", "", 22m, 2m, 0m, 2m, 2m, 0m, rows.Length));
        var changes = rows.Select(r => new SqlWriteChange(new(SqlWriteEntity.Position, r.Id, "price"),
            SqlWriteValue.From((double)r.Price), SqlWriteValue.From(2.00999951d))).ToArray();
        long[] members = [101, 102];
        Assert.Equal(2.02m, EstimateGroups.PreviewPreparedPriceAmount(doc, members, 2m, changes));
        Assert.Null(EstimateGroups.PreviewPreparedPriceAmount(doc, members, 2m, changes[..1]));
        Assert.Null(EstimateGroups.PreviewPreparedPriceAmount(doc, members, 3m, changes));
        Assert.Null(EstimateGroups.PreviewPreparedPriceAmount(doc with { Locked = true }, members, 2m, changes));
        Assert.Equal(2m, rows.Sum(r => r.Amount));
    }

    [Fact]
    public void PreparedPriceVectorOnePassMatchesLegacyAdmissionAndNativeEvidence()
    {
        static SqlWriteChange Change(long id, string field = "price", object? before = null,
            object? after = null, SqlWriteEntity entity = SqlWriteEntity.Position) =>
            new(new(entity, id, field), SqlWriteValue.From(before), SqlWriteValue.From(after));
        var a = Pos(1, 101, 1, "x", "unit", 1m, 2m)
            .CaptureNativeSaleInputs(Totals.NativeClientValues.Read(1d, 2d, null));
        var b = Pos(2, 102, 2, "x", "unit", 1m, 0m)
            .CaptureNativeSaleInputs(Totals.NativeClientValues.Read(1d, null, null));
        var p = Change(101, before: 2d, after: 3d);
        var q = Change(102, after: 4d);
        var f = Change(101, "formula_price", null, "1+2");
        var g = Change(102, "formula_price", "2+3", null);
        EstimateRow[] rows = [a, b];
        long[] members = [101, 102];
        void Check(decimal? expected, IReadOnlyList<EstimateRow> rs, IReadOnlyList<long> ids,
            IReadOnlyList<SqlWriteChange> cs, decimal displayed = 2m)
        {
            Assert.Equal(expected, LegacyPreparedPriceAmount(rs, ids, displayed, cs));
            Assert.Equal(expected, EstimateGroups.PreviewPreparedPriceAmount(rs, ids, displayed, cs));
        }
        Check(7m, rows, members, [f, q, p, g]);
        Check(7m, rows, members, [p, q, f, f, g]); // formula multiplicity is not a price duplicate
        Check(7m, [b, a, Pos(3, 103, 1, "other", "unit", 1m, 20m)], members, [q, p]);
        Check(null, rows, [101, 101], [p, q]);
        Check(null, rows, [101], [p]);
        Check(null, rows, members, [p, f, g]);
        Check(null, rows, members, [p, q, p]);
        Check(null, rows, members, [p, p]);
        Check(null, rows, members, [p, q, Change(103, "formula_price", null, "x")]);
        Check(null, rows, members, [p, q, Change(103, before: 2d, after: 4d)]);
        Check(null, rows, members, [p, q, Change(102, "qty", 1d, 2d)]);
        Check(null, rows, members, [p, q, Change(102, "formula_price", entity: SqlWriteEntity.System)]);
        Check(null, rows, members, [p, q, p, Change(102, "qty", 1d, 2d)]);
        Check(null, [a], members, [p, q]);
        Check(null, [a, b, b], members, [p, q]);
        Check(null, rows, members, [p, q], displayed: 3m);
        Check(null, [a, b with { OutOfKp = true }], members, [p, q]);
        Check(null, [a, b with { ParentPositionId = 101 }], members, [p, q]);
        Check(null, [a, b with { IsAreaSummary = true }], members, [p, q]);
        Check(null, [a, b with { Amount = 1m }], members, [p, q]);
        Check(null, rows, members, [Change(101, before: 2.0000000000000004d, after: 3d), q]);
        Check(null, rows, members, [p, Change(102, before: 0d, after: 4d)]);
        Check(null, [a, b with { Note = "uncaptured" }], members, [p, q]);
        Check(null, rows, members, [p, Change(102, after: -1d)]);
        Check(null, rows, members, [p, Change(102, after: 4m)]);
        Check(null, rows, members, [p, Change(102, after: 1e30d)]);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(32)]
    [InlineData(128)]
    public void PreparedPriceVectorAllocatesLessThanLegacyPasses(int count)
    {
        var rows = Enumerable.Range(1, count).Select(i => Pos(i, i, 1, "x", "unit", 1m, 2m)).ToArray();
        var ids = rows.Select(r => (long)r.Id).ToArray();
        var changes = rows.SelectMany(r => new[]
        {
            new SqlWriteChange(new(SqlWriteEntity.Position, r.Id, "formula_price"),
                SqlWriteValue.From(null), SqlWriteValue.From("1+2")),
            new SqlWriteChange(new(SqlWriteEntity.Position, r.Id, "price"),
                SqlWriteValue.From(2d), SqlWriteValue.From(3d))
        }).ToArray();
        (long Bytes, decimal? Sum) Measure(bool legacy, int n)
        {
            decimal? sum = 0;
            var start = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < n; i++)
                sum += legacy ? LegacyPreparedPriceAmount(rows, ids, 2m * count, changes) :
                    EstimateGroups.PreviewPreparedPriceAmount(rows, ids, 2m * count, changes);
            return (GC.GetAllocatedBytesForCurrentThread() - start, sum);
        }
        const int repeats = 1000;
        _ = Measure(true, repeats);
        _ = Measure(false, repeats);
        var before = Measure(true, repeats);
        var after = Measure(false, repeats);
        Assert.Equal(3m * count * repeats, before.Sum);
        Assert.Equal(before.Sum, after.Sum);
        output.WriteLine($"{count} members, {repeats} repetitions: {before.Bytes} -> {after.Bytes} bytes");
        Assert.True(after.Bytes < before.Bytes, $"Expected less allocation: {before.Bytes} -> {after.Bytes} bytes");
    }

    // Exact previous implementation, used only for behavior and allocation parity.
    private static decimal? LegacyPreparedPriceAmount(IReadOnlyList<EstimateRow> rows,
        IReadOnlyList<long> members, decimal displayed, IReadOnlyList<SqlWriteChange> changes)
    {
        if (members.Count < 2) return null;
        var ids = members.ToHashSet();
        if (ids.Count != members.Count || changes.Any(c => c.Target.Entity != SqlWriteEntity.Position ||
                !ids.Contains(c.Target.Id) || c.Target.Field is not ("price" or "formula_price"))) return null;
        var prices = changes.Where(c => c.Target.Field == "price").ToArray();
        if (prices.Length != ids.Count || prices.Select(c => c.Target.Id).Distinct().Count() != ids.Count) return null;
        var byId = prices.ToDictionary(c => c.Target.Id);
        try
        {
            decimal before = 0, after = 0;
            foreach (var row in rows)
            {
                if (!ids.Contains(row.Id)) continue;
                if (!byId.Remove(row.Id, out var change) || row.IsSystem || row.IsSub || row.IsAreaSummary || row.OutOfKp || row.ParentPositionId.HasValue ||
                    change.Expected.Value is not (null or double) || change.Desired.Value is not double next ||
                    !double.IsFinite(next) || next < 0 ||
                    (change.Expected.Value is double old ? !double.IsFinite(old) || Money.FromDouble(old)!=row.Price :
                        row.Price!=0m || row.NativeReadValues?.MatchesSaleBefore("price",change.Expected)!=true) ||
                    row.Amount != Money.Amount(row.Qty, row.Price) ||
                    row.NativeReadValues is {} native && !native.MatchesSaleBefore("price",change.Expected))
                    return null;
                before += row.Amount;
                after += Money.Amount(row.Qty, Money.FromDouble(next));
            }
            return byId.Count == 0 && before == displayed ? after : null;
        }
        catch (OverflowException) { return null; }
    }

    [Fact]
    public void PreparedGroupingReusesAggregatesAcrossSearchSortAndMode()
    {
        var rows = Rows();
        var prepared = EstimateGroups.Prepare(rows);
        Assert.Same(rows, prepared.Rows);
        var original = EstimateGroups.BuildPrepared(prepared, EstimateGroups.Same)[0].Groups;
        var fan = original.Single(g => g.Members.Count == 2);
        var matched = EstimateGroups.BuildPrepared(prepared, EstimateGroups.Same,
            EstimateViewProjection.ByAmount, "комплектующая", missingOnly: true)[0].Groups;
        Assert.Same(fan, Assert.Single(matched));
        var types = EstimateGroups.BuildPrepared(prepared, EstimateGroups.Type);
        Assert.Same(fan, types.SelectMany(section => section.Groups).Single(g => g.Members.Count == 2));
        var edited = rows.Select(row => row.Id == 201 ? row with { Qty = 7, Price = 100, Amount = 700 } : row).ToArray();
        var newFan = EstimateGroups.BuildPrepared(EstimateGroups.Prepare(edited), EstimateGroups.Same)[0]
            .Groups.Single(g => g.Members.Count == 2);
        Assert.Equal(5m, fan.Quantity);
        Assert.Equal(9m, newFan.Quantity);
        Assert.Equal(1300m, newFan.Amount);
        Assert.False(newFan.MissingPrice);
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(null, 5, true)]
    [InlineData(5, null, true)]
    [InlineData(5, 5, false)]
    [InlineData(5, 6, true)]
    public void MixedOptionalPricesPreserveDisplayMeaning(int? first, int? second, bool mixed)
    {
        var rows = new[] {
            Pos(0, 1, 10, "Клапан", "шт", 1, 10, first) with { WorkPrice = first },
            Pos(1, 2, 10, "Клапан", "шт", 1, 10, second) with { WorkPrice = second }
        };
        var group = Assert.Single(EstimateGroups.Build(rows, EstimateGroups.Same)[0].Groups);
        Assert.Equal(mixed, group.MixedPurchase);
        Assert.Equal(mixed, group.MixedWork);
        Assert.Equal(mixed ? (decimal?)null : first, group.CommonPurchase);
        Assert.Equal(mixed ? (decimal?)null : first, group.CommonWork);
    }

    [Fact]
    public void PreparedGroupingLargeSnapshotKeepsEveryMemberAndComponent()
    {
        var rows = Enumerable.Range(1, 12500).SelectMany(id => new[]
        {
            Pos(id * 2, id, 1, "Клапан " + (id % 100), "шт", 1, 10),
            Pos(id * 2 + 1, 12500 + id, 1, "Датчик", "шт", 1, 0, parent: id)
        }).ToArray();
        var prepared = EstimateGroups.Prepare(rows);
        var all = EstimateGroups.BuildPrepared(prepared, EstimateGroups.Same)[0].Groups;
        Assert.Equal(100, all.Count);
        Assert.Equal(12500, all.Sum(g => g.Members.Count));
        Assert.Equal(12500, all.Sum(g => g.Components.Count));
        Assert.Equal(125000m, all.Sum(g => g.Amount));
        var search = EstimateGroups.BuildPrepared(prepared, EstimateGroups.Same, query: "Датчик")[0].Groups;
        Assert.Equal(all.Select(g => g.Key), search.Select(g => g.Key));
    }

    [Fact]
    public void TypeGroups_UseFirstWordAndAmounts()
    {
        var types = EstimateGroups.Build(Rows(), EstimateGroups.Type);
        Assert.Contains(types, x => x.TypeKey == "вентилятор" && x.Amount == 600m);
        Assert.Contains(types, x => x.TypeKey == "клапан");
        Assert.Contains(types, x => x.TypeKey == "воздуховод");
        Assert.Equal(3, types.Count);
    }

    [Fact]
    public void MissingPriceOnly_ShowsWholeMixedGroupButNotOtherGroups()
    {
        var sections = EstimateGroups.Build(Rows(), EstimateGroups.Same, missingOnly: true);
        var fan = Assert.Single(Assert.Single(sections).Groups);
        Assert.Equal(2, fan.Members.Count);
        Assert.Contains(fan.Members, x => x.Price > 0);
        Assert.Contains(fan.Members, x => x.Price == 0);
    }

    [Fact]
    public void SearchMatchingOneMember_StillShowsEntireGroup()
    {
        var sections = EstimateGroups.Build(Rows(), EstimateGroups.Same, query: "вентилятор");
        var group = Assert.Single(Assert.Single(sections).Groups);
        Assert.Equal(2, group.Members.Count);
    }

    [Fact]
    public void NaturalSortAndFrozenGroups_PreserveOrder()
    {
        var rows = new[]
        {
            Sy(0, 1, "П1"),
            Pos(1, 11, 1, "В10", "шт", 1, 10),
            Pos(2, 12, 1, "В2", "шт", 1, 100),
        };
        var first = Assert.Single(EstimateGroups.Build(rows, EstimateGroups.Same,
            sort: EstimateViewProjection.ByName)).Groups;
        Assert.Equal(new[] { 12, 11 }, first.Select(x => x.Members[0].Id));
        var frozen = first.Select((x, rank) => (x.Key, rank))
            .ToDictionary(x => x.Key, x => x.rank);
        var edited = rows.Select(x => x.Id == 11
            ? x with { Price = 1000, Amount = 1000 } : x).ToArray();
        // Without frozen ranks the expensive row would jump in front.
        var sortedFresh = Assert.Single(EstimateGroups.Build(edited, EstimateGroups.Same,
            sort: EstimateViewProjection.ByAmount)).Groups;
        Assert.Equal(new[] { 11, 12 }, sortedFresh.Select(x => x.Members[0].Id));
        var stable = Assert.Single(EstimateGroups.Build(edited, EstimateGroups.Same,
            sort: EstimateViewProjection.ByAmount, frozen: frozen)).Groups;
        Assert.Equal(new[] { 12, 11 }, stable.Select(x => x.Members[0].Id));
        Assert.Equal(10, rows[1].Amount);
    }

    [Fact]
    public void GroupColorOrderUsesOnlyCommonTopLevelColorAndKeepsStableTies()
    {
        var rows = new[]
        {
            Pos(1, 11, 1, "Без цвета", "шт", 1, 10),
            Pos(2, 12, 1, "Зелёный", "шт", 1, 10) with { CostColor = "#d4f0c8" },
            Pos(3, 13, 1, "Зелёный", "шт", 1, 10) with { CostColor = "#D4F0C8" },
            Pos(4, 14, 1, "Деталь", "шт", 1, 0, parent: 12) with { CostColor = "#F9D0D0" },
            Pos(5, 15, 1, "Разные", "шт", 1, 10) with { CostColor = "#FFF1A8" },
            Pos(6, 16, 1, "Разные", "шт", 1, 10),
            Pos(7, 17, 1, "Жёлтый", "шт", 1, 10) with { CostColor = "#FFF1A8" },
            Pos(8, 18, 1, "Другой цвет", "шт", 1, 10) with { CostColor = "#123456" }
        };
        var prepared = EstimateGroups.Prepare(rows);
        var sorted = EstimateGroups.BuildPrepared(prepared, EstimateGroups.Same,
            EstimateViewProjection.ByColor)[0].Groups;
        Assert.Equal(new[] { 17, 12, 11, 15, 18 }, sorted.Select(g => g.Members[0].Id));
        Assert.Equal(14, Assert.Single(sorted[1].Components).Id);
        var reverse = EstimateGroups.BuildPrepared(prepared, EstimateGroups.Same,
            EstimateViewProjection.WithDirection(EstimateViewProjection.ByColor, true))[0].Groups;
        Assert.Equal(new[] { 11, 15, 18, 12, 17 }, reverse.Select(g => g.Members[0].Id));
        Assert.Equal(70m, sorted.Sum(g => g.Amount));
        Assert.Equal("#d4f0c8", rows[1].CostColor);
        var changed = rows.Select(r => r.Id == 13 ? r with { CostColor = "" } : r).ToArray();
        var refreshed = EstimateGroups.Build(changed, EstimateGroups.Same, EstimateViewProjection.ByColor)[0].Groups;
        Assert.Equal(new[] { 17, 11, 12, 15, 18 }, refreshed.Select(g => g.Members[0].Id));
    }

    [Fact]
    public void MixedNullablePricesDoNotBecomeCommonAgain()
    {
        var rows = new[]
        {
            Pos(1, 11, 1, "Труба", "шт", 1, 10, 5) with { WorkPrice = 3 },
            Pos(2, 12, 1, "Труба", "шт", 2, 20, null) with { WorkPrice = null },
            Pos(3, 13, 1, "Труба", "шт", 3, 10, 5) with { WorkPrice = 3 }
        };
        var group = Assert.Single(Assert.Single(EstimateGroups.Build(rows, EstimateGroups.Same)).Groups);
        Assert.Null(group.CommonPrice);
        Assert.Null(group.CommonPurchase);
        Assert.Null(group.CommonWork);
        Assert.Equal(6m, group.Quantity);
        Assert.Equal(80m, group.Amount);
    }

    [Fact]
    public void TypeQuantityAndPriceSortRetainTieOrder()
    {
        var rows = new[]
        {
            Pos(1, 11, 1, "Клапан 1", "шт", 3, 20),
            Pos(2, 12, 1, "Труба 1", "шт", 4, 10),
            Pos(3, 13, 1, "Клапан 2", "шт", 1, 20),
            Pos(4, 14, 1, "Фильтр", "шт", 2, 50)
        };
        Assert.Equal(new[] { "клапан", "труба", "фильтр" },
            EstimateGroups.Build(rows, EstimateGroups.Type, EstimateViewProjection.ByQuantity).Select(s => s.TypeKey));
        Assert.Equal(new[] { "фильтр", "клапан", "труба" },
            EstimateGroups.Build(rows, EstimateGroups.Type, EstimateViewProjection.ByPrice).Select(s => s.TypeKey));
    }

    [Fact]
    public void MatchingGroupIds_MustCoverWholeCurrentGroup()
    {
        var rows = new (long, string, string, bool, bool)[]
        {
            (101, "Вентилятор", "шт.", true, false),
            (201, " вентилятор ", "ШТ", true, false),
            (301, "Вентилятор", "шт", false, false),
            (401, "Вентилятор", "шт", true, true),
            (501, "Клапан", "шт", true, false)
        };
        var key = EstimateGroups.Key("ВЕНТИЛЯТОР", "шт");
        Assert.True(EstimateGroups.SameMembers(rows, key, new long[] { 201, 101 }));
        Assert.False(EstimateGroups.SameMembers(rows, key, new long[] { 101 }));
        Assert.False(EstimateGroups.SameMembers(rows, key, new long[] { 201, 201 }));
        Assert.False(EstimateGroups.SameMembers(rows, key, new long[] { 201, 501 }));
    }

    [Theory]
    [InlineData("Ёмкость  100", "емкость 100", "шт.", "ШТ")]
    [InlineData("Воздуховод", "ВОЗДУХОВОД", "м²", "м2")]
    [InlineData("Решётка", "Решетка", "м³.", "м3")]
    public void Key_FollowsPythonItemKey(string a, string b, string unitA, string unitB) =>
        Assert.Equal(EstimateGroups.Key(a, unitA), EstimateGroups.Key(b, unitB));

    [Fact]
    public void M2AndYoVariants_MergeIntoOneGroup()
    {
        var rows = new[]
        {
            Sy(0, 1, "П1"),
            Pos(1, 11, 1, "Решётка", "м²", 1, 100),
            Pos(2, 12, 1, "решетка", "м2", 2, 200)
        };
        var group = Assert.Single(Assert.Single(
            EstimateGroups.Build(rows, EstimateGroups.Same)).Groups);
        Assert.Equal(new[] { 11, 12 }, group.PositionIds);
        Assert.Equal(3m, group.Quantity);
    }

    [Theory]
    [InlineData("", "прочее")]
    [InlineData(" 123 вентиль", "прочее")]
    [InlineData("Ёмкость 80", "емкость")]
    [InlineData("Air duct", "air")]
    public void TypeOf_MatchesPythonFirstWord(string input, string expected) =>
        Assert.Equal(expected, EstimateGroups.TypeOf(input));
}
