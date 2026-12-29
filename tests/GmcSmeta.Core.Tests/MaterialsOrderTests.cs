using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsOrderTests
{
    private static readonly (string Name, string Hex)[] Colors =
        { ("Жёлтый", "#FFF1A8"), ("Зелёный", "#D4F0C8") };

    private static CostMaterialsPosition Row(long id, string name, decimal? cost,
        decimal price = 100m, decimal qty = 1m, string color = "", decimal? fact = null) =>
        new(id, 1, null, name, "шт", qty, price, cost, fact, "", color, "", false);

    private static long[] Ids(IEnumerable<CostMaterialsPosition> rows) =>
        rows.Select(p => p.Id).ToArray();

    [Fact]
    public void CommonColorsPreserveNormalizedEqualityAndShortCircuit()
    {
        static string Previous(IEnumerable<string> colors)
        {
            using var e = colors.GetEnumerator();
            if (!e.MoveNext()) return "";
            var first = RowColorPalette.Normalize(e.Current);
            if (first.Length == 0) return "";
            while (e.MoveNext())
                if (RowColorPalette.Normalize(e.Current) != first) return "";
            return first;
        }

        string[] cases = [null!, "", " ", "　", "#", "#abc", "#abcdef", "#ABCDEF", "#AbCdEf",
            "#000000", "#FFFFFF", "#123456", "#f0a1b2", "#F0A1B2", "#Gfffff", " #ABCDEF",
            "#ＡBCDEF", "#ABCDEF ", "abcdef", "#abcde", "#1234567", "#12ä456", "#00000\t"];
        Assert.Equal("", RowColorPalette.Common([]));
        foreach (var a in cases)
            foreach (var b in cases)
                foreach (var c in cases)
                {
                    string[] colors = [a, b, c];
                    Assert.Equal(Previous(colors), RowColorPalette.Common(colors));
                }
        Assert.Equal("#ABCDEF", RowColorPalette.Common(Enumerable.Range(0, 10000)
            .Select(i => i % 2 == 0 ? "#abcdef" : "#ABCDEF")));

        static IEnumerable<string> StopAfter(params string[] values)
        {
            foreach (var value in values) yield return value;
            throw new InvalidOperationException("Mixed or invalid first color must stop enumeration.");
        }
        Assert.Equal("", RowColorPalette.Common(StopAfter((string)null!)));
        Assert.Equal("", RowColorPalette.Common(StopAfter("#abcdef", "#ABCDEF", "#000000")));
    }

    [Fact]
    public void EditedPriceDoesNotMoveRowUntilExplicitReset()
    {
        var order = new MaterialsOrder();
        var rows = new[] { Row(1, "A", 10), Row(2, "B", 20) };
        Assert.Equal(new long[] { 1, 2 }, Ids(order.Order(7, "kp", "cost_up", rows, Colors)));
        rows[0] = rows[0] with { Plan = 30 };
        var frozen = order.Order(7, "kp", "cost_up", rows, Colors);
        Assert.Equal(new long[] { 1, 2 }, Ids(frozen));
        Assert.Equal(30m, frozen[0].Plan);
        order.Reset();
        Assert.Equal(new long[] { 2, 1 }, Ids(order.Order(7, "kp", "cost_up", rows, Colors)));
    }

    [Fact]
    public void ForkPreservesFrozenRanksButCannotChangeLiveOrder()
    {
        var original = new MaterialsOrder();
        var rows = new[] { Row(1, "A", 10), Row(2, "B", 20) };
        original.Order(7, "sup", "cost_up", rows, Colors);
        rows[0] = rows[0] with { Plan = 30 };
        var worker = original.Fork();
        Assert.Equal(new long[] { 1, 2 }, Ids(worker.Order(7, "sup", "cost_up", rows, Colors)));
        worker.Reset();
        Assert.Equal(new long[] { 2, 1 }, Ids(worker.Order(7, "sup", "cost_up", rows, Colors)));
        Assert.Equal(new long[] { 1, 2 }, Ids(original.Order(7, "sup", "cost_up", rows, Colors)));
        original.Reset();
        rows[0] = rows[0] with { Plan = 1 };
        Assert.Equal(new long[] { 1, 2 }, Ids(original.Order(7, "sup", "cost_up", rows, Colors)));
        Assert.Equal(new long[] { 2, 1 }, Ids(worker.Order(7, "sup", "cost_up", rows, Colors)));
    }

    [Fact]
    public void ChangingDocumentModeOrSortResetsFrozenKeys()
    {
        var order = new MaterialsOrder();
        var rows = new[] { Row(1, "A", 10), Row(2, "B", 20) };
        order.Order(7, "kp", "cost_up", rows, Colors);
        rows[0] = rows[0] with { Plan = 30 };
        Assert.Equal(new long[] { 2, 1 }, Ids(order.Order(8, "kp", "cost_up", rows, Colors)));
        rows[0] = rows[0] with { Plan = 1 };
        Assert.Equal(new long[] { 1, 2 }, Ids(order.Order(8, "group", "cost_up", rows, Colors)));
        Assert.Equal(new long[] { 2, 1 }, Ids(order.Order(8, "group", "cost_down", rows, Colors)));
    }

    [Theory]
    [InlineData("cost_up")]
    [InlineData("cost_down")]
    [InlineData("costsum")]
    [InlineData("markup")]
    public void NullCostIsLastAndActualCostWins(string sort)
    {
        var order = new MaterialsOrder();
        var rows = new[] { Row(1, "A", null), Row(2, "B", 1, fact: 30),
            Row(3, "C", 10, qty: 2) };
        var expected = sort == "cost_up" ? new long[] { 3, 2, 1 } : new long[] { 2, 3, 1 };
        Assert.Equal(expected, Ids(order.Order(7, "kp", sort, rows, Colors)));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("cost_up")]
    [InlineData("cost_down")]
    [InlineData("costsum")]
    [InlineData("color")]
    public void UnrelatedSortDoesNotCalculateOversizedMarkup(string sort)
    {
        var rows = new[] { Row(1, "A", 0.0000000000000000000000000001m, price: 100m),
            Row(2, "B", 10m) };
        var order = new MaterialsOrder();
        var sorted = order.Order(7, "group", sort, rows, Colors);
        Assert.Equal(2, sorted.Count);
        Assert.Equal(new long[] { 1, 2 }, sorted.Select(r => r.Id).OrderBy(id => id));
        Assert.Equal(100m, rows[0].Price);
    }

    [Fact]
    public void ColorRankUsesPaletteOrderAndUnknownColorLast()
    {
        var rows = new[] { Row(1, "A", 5, color: "#d4f0c8"),
            Row(2, "B", 5, color: "#111111"), Row(3, "C", 5, color: "#FFF1A8") };
        Assert.Equal(new long[] { 3, 1, 2 }, Ids(new MaterialsOrder().Order(7, "kp", "color", rows, Colors)));
    }

    [Fact]
    public void EqualKeysKeepOriginalOrderAndKpReturnsCurrentOrder()
    {
        var order = new MaterialsOrder();
        var rows = new[] { Row(2, "A", 5), Row(1, "a", 5) };
        Assert.Equal(new long[] { 2, 1 }, Ids(order.Order(7, "kp", "name", rows, Colors)));
        Array.Reverse(rows);
        Assert.Equal(new long[] { 2, 1 }, Ids(order.Order(7, "kp", "name", rows, Colors)));
        Assert.Equal(new long[] { 1, 2 }, Ids(order.Order(7, "kp", "kp", rows, Colors)));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("cost_up")]
    [InlineData("cost_down")]
    [InlineData("costsum")]
    [InlineData("markup")]
    [InlineData("color")]
    [InlineData("kp")]
    public void StablePermutationReturnsCurrentRecordsAndMatchesFullFrozenSort(string sort)
    {
        var rows = Enumerable.Range(1, 2501).Select(i =>
            Row(i, "Позиция " + (i % 7), i % 11 == 0 ? null : i % 13 + 1,
                color: i % 2 == 0 ? "#FFF1A8" : "#D4F0C8")).ToArray();
        var order = new MaterialsOrder();
        var before = order.Order(7, "sup", sort, rows, Colors);
        var independent = order.Fork();
        var changed = rows.Select(r => r with { Name = "Новая", Plan = 55m, Price = 1000m }).ToArray();
        var actual = order.Order(7, "sup", sort, changed, Colors);
        Assert.Equal(Ids(before), Ids(actual));
        // Invalidate only the permutation (not the frozen keys) in the fork.
        independent.Order(7, "sup", sort, changed.Reverse().ToArray(), Colors);
        Assert.Equal(actual, independent.Order(7, "sup", sort, changed, Colors));
        var byId = changed.ToDictionary(r => r.Id);
        Assert.All(actual, r => Assert.Same(byId[r.Id], r));
        // Explicit reset must discard the cache, even with the same IDs.
        independent.Reset();
        Assert.Equal(new MaterialsOrder().Order(7, "sup", sort, changed, Colors),
            independent.Order(7, "sup", sort, changed, Colors));
        Assert.Equal(actual, order.Order(7, "sup", sort, changed, Colors));
    }

    [Fact]
    public void DuplicateIdsKeepStableTieOrderAndUseCurrentRecords()
    {
        var rows = new[] { Row(1, "A", 10), Row(2, "B", 5), Row(1, "C", 15) };
        var order = new MaterialsOrder();
        order.Order(7, "sup", "cost_up", rows, Colors);
        var swapped = new[] { rows[2], rows[1], rows[0] };
        var result = order.Order(7, "sup", "cost_up", swapped, Colors);
        Assert.Same(rows[1], result[0]);
        Assert.Same(rows[2], result[1]);
        Assert.Same(rows[0], result[2]);
    }

    [Fact]
    public void NewAndRemovedPositionsUseCurrentRowsWithoutLosingFrozenOrder()
    {
        var order = new MaterialsOrder();
        var rows = new[] { Row(1, "A", 10), Row(2, "B", 20) };
        order.Order(7, "kp", "cost_up", rows, Colors);
        var changed = new[] { rows[1] with { Plan = 1 }, Row(3, "C", 15) };
        Assert.Equal(new long[] { 3, 2 }, Ids(order.Order(7, "kp", "cost_up", changed, Colors)));
    }
}
