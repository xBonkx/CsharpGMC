using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelEquipmentTotalsTests
{
    private static IReadOnlyList<object?> R(params object?[] values) => values;
    private static ExcelImportResult Parse(params IReadOnlyList<object?>[] rows) =>
        ExcelImportParser.ParseWorkbook("synthetic.xlsx", [("Вариант 1", rows)]);

    [Theory]
    [InlineData("ИТОГО за оборудование:")]
    [InlineData("ИТОГО ПО ОБОРУДОВАНИЮ:")]
    [InlineData("Итого оборудование")]
    public void EquipmentSubtotalDoesNotCloseDocumentBeforeTransportAndWork(string caption)
    {
        var result = Parse(
            R("Поз.", "Наименование", "Ед.", "Количество", "Цена", "Всего", "Цена", "Всего"),
            R(1, "П1", "*", "*", "*", "*", "*", "*"),
            R(2, "Вентилятор", "шт", 2, 60, 120, 100, 200),
            R(3, caption, null, null, null, 120, null, 200),
            R(4, "Транспортные расходы:", null, null, null, 10, null, 20),
            R(5, "СМР:", null, null, null, 30, null, 40),
            R(6, "Всего:", null, null, null, 160, null, 260));
        var block = Assert.Single(result.Blocks);
        Assert.True(block.Ok, string.Join("; ", block.Checks));
        Assert.Equal(200m, block.DeclaredMaterial);
        Assert.Equal(20m, block.Transport);
        Assert.Equal(40m, block.Smr);
        Assert.Equal(260m, block.DeclaredTotal);
        Assert.Equal(260m, block.CalculatedTotal);
        Assert.Equal(7, block.LastRow);
        var position = Assert.Single(Assert.Single(block.Sections).Positions);
        Assert.Equal(100m, position.Price);
        Assert.Equal(60m, position.PurchasePrice);
        Assert.Empty(result.Notes);
    }

    [Theory]
    [InlineData(260, 260, true)]
    [InlineData(261, 260, true)] // Existing Python tolerance: one rouble.
    [InlineData(270, 260, false)]
    public void FinalTotalIsCheckedAgainstAllMoney(int declared, int calculated, bool ok)
    {
        var block = Assert.Single(Parse(
            R("Поз.", "Наименование", "Ед.", "Количество", "Цена", "Всего"),
            R(1, "Оборудование", "шт", 2, 100, 200),
            R(null, "ИТОГО за оборудование:", null, null, null, 200),
            R(null, "Транспорт:", null, null, null, 20),
            R(null, "СМР:", null, null, null, 40),
            R(null, "Всего:", null, null, null, declared)).Blocks);
        Assert.Equal(calculated, block.CalculatedTotal);
        Assert.Equal(ok, block.Ok);
    }

    [Fact]
    public void CancellingRowErrorsStillRequireConfirmationEvenWhenGrandTotalMatches()
    {
        var block = Assert.Single(Parse(
            R("Поз.", "Наименование", "Ед.", "Количество", "Цена", "Всего"),
            R(1, "Позиция А", "шт", 1, 100, 110),
            R(2, "Позиция Б", "шт", 1, 100, 90),
            R(null, "Всего:", null, null, null, 200)).Blocks);
        Assert.Equal(block.DeclaredTotal, block.CalculatedTotal);
        Assert.False(block.Ok);
        Assert.Equal(2, block.Checks.Count(c => !c.Passed));
    }

    [Fact]
    public void PurchaseAmountMismatchRequiresConfirmationWithoutReplacingEitherPrice()
    {
        var block = Assert.Single(Parse(
            R("Поз.", "Наименование", "Ед.", "Количество", "Цена", "Всего", "Цена", "Всего"),
            R(1, "Вентилятор", "шт", 2, 60, 130, 100, 200),
            R(null, "Всего:", null, null, null, 130, null, 200)).Blocks);
        Assert.Equal(200m, block.CalculatedTotal);
        Assert.False(block.Ok);
        Assert.Contains(block.Checks, c => !c.Passed && c.Description.Contains("закупочная"));
        var position = Assert.Single(Assert.Single(block.Sections).Positions);
        Assert.Equal(100m, position.Price);
        Assert.Equal(60m, position.PurchasePrice);
    }

    [Fact]
    public void MaterialAndWorkRowMismatchesRequireConfirmation()
    {
        var block = Assert.Single(Parse(
            R("Поз.", "Наименование", "Ед.", "Количество", "Стоимость материалов", null, "Стоимость работ", null),
            R(null, null, null, null, "за ед. изм", "Всего", "за ед. изм", "Всего"),
            R(1, "Монтаж А", "шт", 1, 100, 110, 30, 40),
            R(2, "Монтаж Б", "шт", 1, 100, 90, 30, 20),
            R(null, "Всего:", null, null, null, 260)).Blocks);
        Assert.Equal(260m, block.CalculatedTotal);
        Assert.False(block.Ok);
        Assert.Equal(4, block.Checks.Count(c => !c.Passed));
    }

    [Fact]
    public void RowMismatchesSurviveVatRevalidation()
    {
        var block = Assert.Single(Parse(
            R("Поз.", "Наименование", "Ед.", "Количество", "Цена", "Всего"),
            R(1, "Позиция А", "шт", 1, 100, 110),
            R(2, "Позиция Б", "шт", 1, 100, 90),
            R(null, "Итого без НДС:", null, null, null, 200),
            R(null, "НДС 22%", null, null, null, 44),
            R(null, "Итого с НДС:", null, null, null, 244)).Blocks);
        Assert.Equal("dns", block.Form);
        Assert.Equal(244m, block.CalculatedTotal);
        Assert.False(block.Ok);
        Assert.Equal(2, block.Checks.Count(c => !c.Passed));
        Assert.Contains(block.Checks, c => c.Passed && c.Description.StartsWith("Итого"));
    }

    [Fact]
    public void SeparateKpsAndPricedSmrPositionRemainSeparate()
    {
        var result = Parse(
            R("Поз.", "Наименование", "Ед.", "Количество", "Цена", "Всего"),
            R(1, "СМР", "усл", 1, 50, 50),
            R(null, "Итого:", null, null, null, 50),
            R(1, "Другое КП", "шт", 1, 100, 100),
            R(null, "Итого:", null, null, null, 100));
        Assert.Equal(2, result.Blocks.Count);
        Assert.All(result.Blocks, b => Assert.True(b.Ok));
        Assert.Null(result.Blocks[0].Smr);
        Assert.Equal(50m, result.Blocks[0].CalculatedTotal);
    }
}
