using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelScheduleParityTests
{
    [Fact]
    public void HeaderedScheduleUsesQuantitiesReaderAndPreservesSourceNames()
    {
        IReadOnlyList<object?>[] rows = [
            new object?[] { "Спецификация материалов и оборудования" },
            new object?[] { "Поз.", "Наименование", "Тип, марка", "Код", "Завод", "Ед.", "Кол-во" },
            new object?[] { "-", "Заглушка прямоугольная", "450x900", "", "Завод", "шт.", 1 },
            new object?[] { "П1" },
            new object?[] { "-", "Труба", "Ø160", "", "Завод", "м.п.", 2 },
            new object?[] { "-", "Отвод", "90° 450x900", "", "Завод", "шт", 3 } ];
        var result = ExcelImportParser.ParseWorkbook("Спецификация ОВ.xlsx", [("Спецификация", rows)]);
        var block = Assert.Single(result.Blocks);
        Assert.True(block.VolumesOnly);
        Assert.True(block.Ok);
        Assert.Equal(3, block.PositionCount);
        Assert.Equal(2, block.Sections.Count);
        Assert.Equal("Заглушка прямоугольная 450x900", block.Sections[0].Positions[0].Name);
        Assert.Equal("м", block.Sections[1].Positions[0].Unit);
        Assert.Equal(3, block.FirstRow);
        Assert.Equal(6, block.LastRow);
        Assert.Empty(result.Notes);
    }

    [Fact]
    public void HeaderWithoutTitleAcceptsSystemNamesInColumnB()
    {
        IReadOnlyList<object?>[] rows = [
            new object?[] { "Поз.", "Наименование и техническая характеристика", "Тип, марка", "Код", "Завод изготовитель", "Ед. измерения", "Кол-во" },
            new object?[] { null, "Заглушка прямоугольная 450x900", null, null, null, "шт.", 1 },
            new object?[] { null, "П1" },
            new object?[] { 1, "Воздуховод", "200x100", null, null, "м", 2 },
            new object?[] { 2, "Отвод", "90° 200x100", null, null, "шт", 3 } ];
        var block = Assert.Single(ExcelImportParser.ParseWorkbook("Спецификация ОВ.xlsx", [("Спецификация", rows)]).Blocks);
        Assert.True(block.VolumesOnly && block.Ok);
        Assert.Equal(2, block.Sections.Count);
        Assert.Equal("Без названия", block.Sections[0].Name);
        Assert.Equal("П1", block.Sections[1].Name);
        Assert.Equal("Воздуховод 200x100", block.Sections[1].Positions[0].Name);
        Assert.Equal(2, block.FirstRow);
        Assert.Equal(5, block.LastRow);
    }

    [Fact]
    public void HeaderedFinancialEstimateStillRequiresMoneyChecks()
    {
        IReadOnlyList<object?>[] rows = [
            new object?[] { "Спецификация" },
            new object?[] { "№", "Наименование", "Ед.", "Кол-во", "Цена", "Сумма" },
            new object?[] { 1, "Воздуховод 200x100", "м", 1, 100, 100 },
            new object?[] { 2, "Отвод 200x100", "шт", 1, 200, 200 },
            new object?[] { 3, "Заглушка 200x100", "шт", 1, 50, 50 } ];
        var block = Assert.Single(ExcelImportParser.ParseWorkbook("КП.xlsx", [("КП", rows)]).Blocks);
        Assert.False(block.VolumesOnly);
        Assert.False(block.Ok);
        Assert.Equal(350m, block.MaterialSum);
    }

    [Theory]
    [InlineData("")]
    [InlineData("комплект")]
    public void HeaderedSchedulePreservesPositionsWithEmptyOrUnusualUnits(string unit)
    {
        IReadOnlyList<object?>[] rows = [
            new object?[] { "Поз.", "Наименование", "Тип, марка", "Код", "Завод", "Ед.", "Кол-во" },
            new object?[] { 1, "Установка", "М1", null, null, unit, 1 },
            new object?[] { 2, "Виброизолятор", "ДО-44", null, null, unit, 2 },
            new object?[] { 3, "Оборудование", "М3", null, null, unit, 3 } ];
        var block = Assert.Single(ExcelImportParser.ParseWorkbook("Спецификация.xlsx", [("Лист1", rows)]).Blocks);
        Assert.True(block.VolumesOnly && block.Ok);
        Assert.Equal(3, block.PositionCount);
        Assert.All(Assert.Single(block.Sections).Positions, position => Assert.Equal(unit, position.Unit));
        if (unit.Length == 0) Assert.Contains(block.Warnings, warning => warning.Contains("не указана единица"));
    }

    [Theory]
    [InlineData("company_id", "contracts")]
    [InlineData("catalog_item_id", "positions")]
    [InlineData("supplier_id", "positions")]
    public void DirectoryReferencesAreAllowedButMalformedIdsAreRejected(string column, string section)
    {
        foreach (var value in new[] { "7", "0", "-1", "1.5", "\"7\"" })
        {
            var contractLink = section == "contracts" ? $",\"{column}\":{value}" : "";
            var positionLink = section == "positions" ? $",\"{column}\":{value}" : "";
            using var json = JsonDocument.Parse("{\"contracts\":[{\"id\":1,\"object_id\":5,\"kind\":\"kp\",\"locked\":false" +
                contractLink + "}],\"systems\":[{\"id\":10,\"contract_id\":1}],\"positions\":[{\"id\":20,\"system_id\":10" + positionLink + "}]}");
            if (value == "7") TrashRestoreSafety.ValidateSnapshot(json.RootElement, "contract");
            else Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateSnapshot(json.RootElement, "contract"));
        }
    }

    [Fact]
    public void AreaCalculationsMatchActualPythonReference()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GmcSmeta.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var oracle = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName,
            "tests/GmcSmeta.Core.Tests/Fixtures/python-area-reference.json")));
        var cases = oracle.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        Assert.Equal(102, cases.Length);
        foreach (var item in cases)
        {
            var name = item.GetProperty("name").GetString()!;
            var unit = item.GetProperty("unit").GetString()!;
            var (actual, _) = Area.AutoArea(name, unit);
            var expected = item.GetProperty("area");
            if (expected.ValueKind == JsonValueKind.Null) Assert.Null(actual);
            else
            {
                Assert.NotNull(actual);
                Assert.True(Math.Abs(expected.GetDouble() - actual.Value) < 1e-10, name + ": area");
                Assert.Equal(expected.GetDouble() * 2.5, Area.RowArea(name, unit, 2.5, null)!.Value, 10);
            }
            Assert.Equal(3.125, Area.RowArea(name, unit, 2.5, 1.25));
            Assert.Equal(item.GetProperty("thickness").GetDouble(), Area.SteelThickness(name), 10);
            var material = item.GetProperty("material");
            if (material.ValueKind == JsonValueKind.Null) Assert.Null(Area.Material(name, unit));
            else
            {
                Assert.Equal(material[0].GetString(), Area.Material(name, unit)!.Value.Key);
                Assert.Equal(material[1].GetString(), Area.Material(name, unit)!.Value.Title);
            }
        }
    }
}
