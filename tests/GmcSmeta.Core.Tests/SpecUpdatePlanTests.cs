using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SpecUpdatePlanTests
{
    private static SpecExistingPosition P(long id, long system, string name, decimal qty,
        decimal price = 100, bool fromSpec = true, bool linked = false) =>
        new(id, system, null, name, "шт.", qty, price, 50, "ручная цена",
            fromSpec, name, linked, (int)id, false);

    private static SpecIncomingPosition N(string name, decimal qty, int order = 1) =>
        new(name, "шт", qty, "", order);

    [Fact]
    public void DuplicateSpecRowsAggregateButNeverModifyManualRows()
    {
        var prior = new[] { new SpecExistingSystem(1, " П1 ", 0, null) };
        var positions = new[] { P(10, 1, "Клапан", 2), P(11, 1, "Клапан", 1),
            P(12, 1, "Вручную", 5, fromSpec: false) };
        var incoming = new[]
        {
            new SpecIncomingSystem("п1", new[] { N("Клапан", 6), N(" Клапан ", 2), N("Новый", 3) })
        };
        var diff = SpecUpdatePlan.Compare(prior, positions, incoming);
        var qty = Assert.Single(diff.Changes.Where(x => x.Kind == "qty"));
        Assert.Equal(3, qty.OldQuantity);
        Assert.Equal(8, qty.NewQuantity);
        Assert.Equal(100, qty.Price);
        Assert.Equal(new long[] { 10, 11 }, qty.MatchingIds);
        Assert.Single(diff.Changes.Where(x => x.Kind == "add"));
        Assert.DoesNotContain(diff.Changes, x => x.Name == "Вручную");
    }

    [Fact]
    public void RenameAndMoveAreDistinctFromDeletingAndAdding()
    {
        var systems = new[]
        {
            new SpecExistingSystem(1, "Система старая", 0, null),
            new SpecExistingSystem(2, "Система Б", 1, null)
        };
        var positions = new[] { P(1, 1, "A", 1), P(2, 1, "Б", 2),
            P(3, 2, "В", 3) };
        var incoming = new[]
        {
            new SpecIncomingSystem("Система новая", new[] { N("A", 1), N("Б", 2) }),
            new SpecIncomingSystem("Система Б", new[] { N("В", 3) })
        };
        var diff = SpecUpdatePlan.Compare(systems, positions, incoming);
        Assert.Single(diff.Changes);
        var rename = diff.Changes[0];
        Assert.Equal("sys_rename", rename.Kind);
        Assert.Equal("Система старая", rename.OldSystem);
        Assert.Equal("Система новая", rename.System);
        Assert.Equal(3, diff.Unchanged.Values.Sum());
    }

    [Fact]
    public void MovingReferencedItemWarnsRatherThanDroppingItsIdentifier()
    {
        var systems = new[]
        {
            new SpecExistingSystem(1, "П1", 0, null),
            new SpecExistingSystem(2, "В1", 1, null)
        };
        var diff = SpecUpdatePlan.Compare(systems, new[] { P(8, 1, "Клапан", 2, linked: true) },
            new[] { new SpecIncomingSystem("П1", Array.Empty<SpecIncomingPosition>()),
                new SpecIncomingSystem("В1", new[] { N("Клапан", 4) }) });
        var leave = Assert.Single(diff.Changes.Where(x => x.Kind == "move_out"));
        var arrive = Assert.Single(diff.Changes.Where(x => x.Kind == "move_in"));
        Assert.Equal(8, leave.PositionId);
        Assert.Contains("удаление запрещено", leave.Warning);
        Assert.Equal(100, arrive.Price);
        Assert.Null(arrive.PositionId); // historical move_in pos_id remains unset
        Assert.Equal(leave.MatchingIds.ToArray(), arrive.MatchingIds.ToArray());
        Assert.Equal("В1", leave.OldSystem);
        Assert.Equal("П1", arrive.OldSystem);
    }

    [Fact]
    public void NameNormalizationMatchesPythonIncludingYoNbspAndSuperscripts()
    {
        Assert.Equal(SpecUpdatePlan.ItemKey("Воздуховод\u00a0Ёж", "м²."),
            SpecUpdatePlan.ItemKey("воздуховод ЕЖ", "м2"));
    }

    [Fact]
    public void TenThousandScheduleRowsGenerateOnlyChangedRecords()
    {
        const int count = 10_000;
        var systems = new[] { new SpecExistingSystem(1, "П1", 0, null) };
        var old = Enumerable.Range(1, count).Select(i => P(i, 1, "Позиция " + i, i)).ToArray();
        var latest = Enumerable.Range(1, count)
            .Select(i => N("Позиция " + i, i == 9_999 ? i + 2 : i, i)).ToArray();
        var diff = SpecUpdatePlan.Compare(systems, old,
            new[] { new SpecIncomingSystem("П1", latest) });
        var changed = Assert.Single(diff.Changes);
        Assert.Equal("qty", changed.Kind);
        Assert.Equal(9_999, changed.PositionId);
        Assert.Equal(count - 1, diff.Unchanged["П1"]);
    }

    [Fact]
    public void DuplicateSystemNamesAreBlockedNotSilentlyMerged()
    {
        Assert.Throws<InvalidOperationException>(() => SpecUpdatePlan.Compare(
            new[] { new SpecExistingSystem(1, "П1", 0, null),
                new SpecExistingSystem(2, "п1", 1, null) },
            Array.Empty<SpecExistingPosition>(),
            new[] { new SpecIncomingSystem("П1", Array.Empty<SpecIncomingPosition>()) }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReservedRenamedSystemCannotSupplyPriceToOtherSystem(bool reverse)
    {
        var systems = new[] { new SpecExistingSystem(1, "Старая", 0, null),
            new SpecExistingSystem(2, "Другая", 1, null) };
        var old = new[] { P(10, 1, "Клапан", 2, price: 99),
            P(11, 1, "Фильтр", 1), P(12, 1, "Датчик", 1) };
        var latest = new[] { new SpecIncomingSystem("Новая", new[] {
                N("Клапан", 2), N("Фильтр", 1), N("Датчик", 1) }),
            new SpecIncomingSystem("Другая", new[] { N("Клапан", 1) }) };
        if (reverse) Array.Reverse(latest);
        var diff = SpecUpdatePlan.Compare(systems, old, latest);
        Assert.Single(diff.Changes.Where(c => c.Kind == "sys_rename"));
        var add = Assert.Single(diff.Changes.Where(c => c.Kind == "add"));
        Assert.Equal("Другая", add.System);
        Assert.Null(add.PositionId);
        Assert.Equal(0m, add.Price);
        Assert.DoesNotContain(diff.Changes, c => c.Kind is "move_in" or "move_out");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AmbiguousMoveDoesNotPickFirstSourceOrReuseSource(bool manySources)
    {
        var systems = new[] { new SpecExistingSystem(1, "А", 0, null),
            new SpecExistingSystem(2, "Б", 1, null),
            new SpecExistingSystem(3, "В", 2, null) };
        var old = manySources ? new[] { P(1, 1, "Клапан", 1, price: 100),
            P(2, 2, "Клапан", 1, price: 200) } : new[] { P(1, 1, "Клапан", 1) };
        var latest = new[] { new SpecIncomingSystem("А", Array.Empty<SpecIncomingPosition>()),
            new SpecIncomingSystem("Б", manySources ? Array.Empty<SpecIncomingPosition>() : new[] { N("Клапан", 1) }),
            new SpecIncomingSystem("В", new[] { N("Клапан", 1) }) };
        Assert.Contains("Неоднозначный перенос", Assert.Throws<InvalidOperationException>(
            () => SpecUpdatePlan.Compare(systems, old, latest)).Message);
        Array.Reverse(latest);
        Assert.Throws<InvalidOperationException>(() => SpecUpdatePlan.Compare(systems, old, latest));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AmbiguousRenameDoesNotChooseOrReuseFirstSystem(bool manySources)
    {
        var systems = manySources ? new[] { new SpecExistingSystem(1, "Старая 1", 0, null),
            new SpecExistingSystem(2, "Старая 2", 1, null) } :
            new[] { new SpecExistingSystem(1, "Старая 1", 0, null) };
        var old = manySources ? new[] { P(1, 1, "Клапан", 1), P(2, 2, "Клапан", 1) } :
            new[] { P(1, 1, "Клапан", 1) };
        var latest = manySources ? new[] { new SpecIncomingSystem("Новая 1", new[] { N("Клапан", 1) }) } :
            new[] { new SpecIncomingSystem("Новая 1", new[] { N("Клапан", 1) }),
                new SpecIncomingSystem("Новая 2", new[] { N("Клапан", 1) }) };
        Assert.Throws<InvalidOperationException>(() => SpecUpdatePlan.Compare(systems, old, latest));
        Array.Reverse(latest);
        Assert.Throws<InvalidOperationException>(() => SpecUpdatePlan.Compare(systems, old, latest));
    }

    [Fact]
    public void MoveSourceUsesExactEligibleRootAndFallbackSourceName()
    {
        var systems = new[] { new SpecExistingSystem(1, "П1", 0, null),
            new SpecExistingSystem(2, "В1", 1, null) };
        var old = new[] { P(10, 1, "Клапан", 2, price: 10, fromSpec: false),
            P(11, 1, "Клапан", 3, price: 11) with { ParentId = 12 },
            P(13, 1, "Клапан", 4, price: 13) with { OutOfKp = true },
            P(12, 1, "Клапан", 5, price: 123) with { SourceName = "" } };
        var diff = SpecUpdatePlan.Compare(systems, old, new[] {
            new SpecIncomingSystem("П1", Array.Empty<SpecIncomingPosition>()),
            new SpecIncomingSystem("В1", new[] { N("Клапан", 5) }) });
        var move = Assert.Single(diff.Changes.Where(c => c.Kind == "move_in"));
        var leave = Assert.Single(diff.Changes.Where(c => c.Kind == "move_out"));
        Assert.Null(move.PositionId);
        Assert.Equal(123m, move.Price);
        Assert.Equal(new long[] { 12 }, move.MatchingIds);
        Assert.Equal(move.MatchingIds.ToArray(), leave.MatchingIds.ToArray());
    }

    [Fact]
    public void RepeatedPhysicalIdsAndCompoundKeySeparatorsAreRejected()
    {
        var systems = new[] { new SpecExistingSystem(1, "П1", 0, null) };
        var old = new[] { P(10, 1, "Клапан", 1), P(10, 1, "Датчик", 2) };
        var latest = new[] { new SpecIncomingSystem("П1", new[] { N("Клапан", 2) }) };
        Assert.Throws<InvalidOperationException>(() => SpecUpdatePlan.Compare(systems, old, latest));
        Assert.Throws<InvalidOperationException>(() => SpecUpdatePlan.Compare(systems,
            Array.Empty<SpecExistingPosition>(), new[] { new SpecIncomingSystem("П1",
                new[] { N("Клапан\u001fшт", 2) }) }));
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameNameInRetainedSystemDoesNotAffectUniqueMove(bool reverse)
    {
        var systems = new[] { new SpecExistingSystem(1, "А", 0, null),
            new SpecExistingSystem(2, "Б", 1, null), new SpecExistingSystem(3, "В", 2, null) };
        var old = new[] { P(1, 1, "Клапан", 1, price: 100), P(2, 2, "Клапан", 2, price: 200) };
        var latest = new[] { new SpecIncomingSystem("А", new[] { N("Клапан", 1) }),
            new SpecIncomingSystem("Б", Array.Empty<SpecIncomingPosition>()),
            new SpecIncomingSystem("В", new[] { N("Клапан", 2) }) };
        if (reverse) Array.Reverse(latest);
        var diff = SpecUpdatePlan.Compare(systems, old, latest);
        var move = Assert.Single(diff.Changes.Where(c => c.Kind == "move_in"));
        var leave = Assert.Single(diff.Changes.Where(c => c.Kind == "move_out"));
        Assert.Equal("Б", move.OldSystem);
        Assert.Equal("В", leave.OldSystem);
        Assert.Equal(new long[] { 2 }, move.MatchingIds);
        Assert.Equal(200m, move.Price);
        Assert.Equal(2, diff.Changes.Count);
    }

    [Fact]
    public void MultipleUnpairedAddsAndDeletesRemainIndependentChanges()
    {
        var systems = new[] { new SpecExistingSystem(1, "А", 0, null),
            new SpecExistingSystem(2, "Б", 1, null) };
        var diff = SpecUpdatePlan.Compare(systems, new[] { P(1, 1, "Старый", 1),
            P(2, 2, "Старый", 2) }, new[] {
            new SpecIncomingSystem("А", new[] { N("Новый", 1) }),
            new SpecIncomingSystem("Б", new[] { N("Новый", 2) }) });
        Assert.Equal(2, diff.Count("add"));
        Assert.Equal(2, diff.Count("del"));
        Assert.Equal(0, diff.Count("move_in", "move_out"));
    }

}
