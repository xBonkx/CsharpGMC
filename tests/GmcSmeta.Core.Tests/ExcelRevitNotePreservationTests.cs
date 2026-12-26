using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelRevitNotePreservationTests
{
    [Theory]
    [InlineData(7, false, false, "Завод; Примечание H")]
    [InlineData(9, false, false, "Завод; Примечание J")]
    [InlineData(7, true, false, "Завод")]
    [InlineData(9, true, false, "Завод")]
    [InlineData(-1, false, false, "Завод; Старое примечание I")]
    [InlineData(-2, false, false, "Завод; Старое примечание I")]
    [InlineData(9, false, true, "Завод; Примечание J")]
    public void RevitNotes_UseDeclaredHeaderColumn_OrExistingPositionalFallback(
        int declaredNote, bool blank, bool duplicate, string expectedNote)
    {
        static IReadOnlyList<object?> Row(params object?[] values) => values;
        var rows = new List<IReadOnlyList<object?>>
        {
            Row("Спецификация материалов и оборудования")
        };
        if (declaredNote != -1)
        {
            object?[] headings = ["Поз.", "Наименование", "Тип, марка", "Код", "Завод", "Ед.", "Кол-во",
                "Техническое поле", "Склад", "Дополнительное поле"];
            if (declaredNote >= 0) headings[declaredNote] = "Примечание";
            // DetectHeader's existing duplicate rule is last recognized note;
            // this path must not reinterpret or concatenate two columns.
            if (duplicate) headings[7] = "Примечание";
            rows.Add(headings);
        }
        rows.Add(Row("П1"));
        for (int i = 1; i <= 3; i++)
        {
            object?[] position = ["-", $"Позиция {i}", "ДР", "", "Завод", "шт", i,
                "Примечание H", "Старое примечание I", "Примечание J"];
            if (blank) position[declaredNote] = null;
            rows.Add(position);
        }
        var preview = Assert.Single(ExcelImportParser.ParseWorkbook("schedule.xlsx", [("Проверка", rows)]).Blocks);
        Assert.True(preview.VolumesOnly);
        Assert.True(preview.Ok);
        Assert.Equal(3, preview.PositionCount);
        var positions = Assert.Single(preview.Sections).Positions;
        Assert.All(positions, position => Assert.Equal(expectedNote, position.Note));
        Assert.Equal(new decimal[] {1, 2, 3}, positions.Select(p => p.Quantity));
        Assert.Equal(new[] {"Позиция 1 ДР", "Позиция 2 ДР", "Позиция 3 ДР"}, positions.Select(p => p.Name));
        int first = declaredNote == -1 ? 3 : 4;
        Assert.Equal(new[] {first, first + 1, first + 2}, positions.Select(p => p.SourceRow));
    }
}
