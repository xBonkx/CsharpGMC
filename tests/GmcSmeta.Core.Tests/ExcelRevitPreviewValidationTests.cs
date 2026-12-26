using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelRevitPreviewValidationTests
{
    private static ExcelImportBlock Parse(bool header, bool malformedRows)
    {
        static IReadOnlyList<object?> Row(params object?[] values) => values;
        var rows = new List<IReadOnlyList<object?>>
        {
            Row("Спецификация материалов и оборудования"),
            header ? Row("Поз.", "Наименование", "Тип, марка", "Код", "Завод", "Ед.", "Кол-во") : Row(),
            header ? Row(null, "П1") : Row("П1"),
            Row("-", "Воздуховод", "Оц 0,7", "", "Завод", "шт", 2),
        };
        if (malformedRows)
        {
            rows.Add(Row("-", "Проблемная решётка", "ДР", "", "Завод", "шт.", "не число"));
            rows.Add(Row("-", "Нет количества", "", "", "Завод", "м", null));
        }
        // Zero is a genuine saved number, unlike a missing or invalid quantity.
        rows.Add(Row("-", "Отвод", "90°", "", "Завод", "шт", 0));
        rows.Add(header ? Row(null, "В1") : Row("В1"));
        rows.Add(Row("-", "Клапан", "К", "", "Завод", "шт", 3));
        // Not a row with an independently recognized unit. This narrow check
        // does not infer a position from arbitrary text in an unknown unit cell.
        rows.Add(Row("-", "Служебное поле", "", "", "", "неизвестно", "справочно"));
        return Assert.Single(ExcelImportParser.ParseWorkbook("schedule.xlsx", [("Проверка", rows)]).Blocks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecognizedFormat_MalformedAndBlankQuantityRowsRequireReview_WithoutInventingZero(bool header)
    {
        var b = Parse(header, true);
        Assert.True(b.VolumesOnly);
        Assert.False(b.Ok);
        Assert.Equal(3, b.PositionCount);
        Assert.Equal(new[] {"П1", "В1"}, b.Sections.Select(s => s.Name));
        var accepted = b.Sections.SelectMany(s => s.Positions).ToArray();
        Assert.Equal(new decimal[] {2, 0, 3}, accepted.Select(p => p.Quantity));
        Assert.Equal(new[] {4, 7, 9}, accepted.Select(p => p.SourceRow));
        var failures = b.Checks.Where(check => !check.Passed).Select(check => check.Description).ToArray();
        Assert.Equal(2, failures.Length);
        Assert.Contains("Стр. 5", failures[0]);
        Assert.Contains("Проблемная решётка", failures[0]);
        Assert.Contains("шт.", failures[0]);
        Assert.Contains("не число", failures[0]);
        Assert.Contains("Стр. 6", failures[1]);
        Assert.Contains("Нет количества", failures[1]);
        Assert.Contains("м", failures[1]);
        Assert.Contains("пусто", failures[1]);
        Assert.All(failures, warning => Assert.Contains(warning, b.Warnings));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeaderSystemUnknownUnitAndExplicitZero_DoNotCreateNewWarnings(bool header)
    {
        var b = Parse(header, false);
        Assert.True(b.VolumesOnly);
        Assert.True(b.Ok);
        Assert.Equal(3, b.PositionCount);
        Assert.Single(b.Warnings); // existing Revit information, not a row error
        Assert.All(b.Checks, check => Assert.True(check.Passed));
        Assert.Equal(new decimal[] {2, 0, 3}, b.Sections.SelectMany(s => s.Positions).Select(p => p.Quantity));
    }
}
