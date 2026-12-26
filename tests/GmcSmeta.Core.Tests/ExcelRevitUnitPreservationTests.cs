using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelRevitUnitPreservationTests
{
    private static IReadOnlyList<object?> Row(params object?[] values) => values;
    private static ExcelImportBlock Parse(List<IReadOnlyList<object?>> rows) =>
        Assert.Single(ExcelImportParser.ParseWorkbook("schedule.xlsx", [("Проверка", rows)]).Blocks);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FullUnitName_PreservesSourceIdentityAndQuantity_InHeaderedAndHeaderlessSchedules(bool header)
    {
        var rows = new List<IReadOnlyList<object?>>
        {
            Row("Спецификация материалов и оборудования")
        };
        if (header)
            rows.Add(Row("Поз.", "Наименование", "Тип, марка", "Код", "Завод", "Ед.", "Кол-во"));
        rows.Add(Row("П1"));
        rows.Add(Row("-", "Позиция А", "", "", "", "шт", 2));
        rows.Add(Row("-", "Позиция Б", "", "", "", "компл.", 0));
        rows.Add(Row("-", "Позиция В", "", "", "", "к-т", 3));
        rows.Add(Row("-", "Комплект а", "", "", "", "комплект", 1.25m));
        rows.Add(Row("-", "Комплект б", "", "", "", "Комплект", 2));
        rows.Add(Row("-", "Прочее", "", "", "", "комплектующие", 7));

        var b = Parse(rows);
        Assert.True(b.VolumesOnly);
        Assert.True(b.Ok);
        var positions = Assert.Single(b.Sections).Positions;
        // The explicit-header route already preserves unknown units; the
        // headerless route must not guess that "комплектующие" is a unit.
        Assert.Equal(header ? 6 : 5, positions.Count);
        Assert.Equal(new[] {"шт", "компл", "компл", "комплект", "Комплект"}, positions.Take(5).Select(p => p.Unit));
        Assert.Equal(new decimal[] {2, 0, 3, 1.25m, 2}, positions.Take(5).Select(p => p.Quantity));
        Assert.Equal(new[] {"Позиция А", "Позиция Б", "Позиция В", "Комплект а", "Комплект б"},
            positions.Take(5).Select(p => p.Name));
        Assert.Equal(Enumerable.Range(header ? 4 : 3, 5), positions.Take(5).Select(p => p.SourceRow));
        if (header)
            Assert.Equal("комплектующие", positions[5].Unit);
        else
            Assert.DoesNotContain(positions, p => p.Name == "Прочее");
    }

    [Fact]
    public void HeaderlessFullUnitOnly_IsRecognizedBySameHitAndExtractionPath()
    {
        var b = Parse([
            Row("Спецификация материалов и оборудования"),
            Row("П1"),
            Row("-", "Позиция 1", "", "", "", "комплект", 1),
            Row("-", "Позиция 2", "", "", "", "Комплект", 2),
            Row("-", "Позиция 3", "", "", "", "КОМПЛЕКТ", 3),
        ]);
        Assert.True(b.VolumesOnly);
        Assert.True(b.Ok);
        Assert.Equal(3, b.PositionCount);
        var positions = Assert.Single(b.Sections).Positions;
        Assert.Equal(new[] {"комплект", "Комплект", "КОМПЛЕКТ"}, positions.Select(p => p.Unit));
        Assert.Equal(new decimal[] {1, 2, 3}, positions.Select(p => p.Quantity));
    }
}
