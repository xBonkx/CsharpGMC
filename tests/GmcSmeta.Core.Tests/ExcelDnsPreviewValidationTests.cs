using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelDnsPreviewValidationTests
{
    private static ExcelImportBlock Parse(object? work, object? material, decimal selectedPrice)
    {
        static IReadOnlyList<object?> Row(params object?[] values) => values;
        var rows = new[]
        {
            Row("Сметный расчёт"),
            Row("№ п/п", "Обоснование", "Наименование работ и затрат", "Ед.", "Количество", "Стоимость работ", "Стоимость материала"),
            Row(null, null, null, null, null, "Работы за ед", "Материал за ед"),
            Row(1, "ТЕСТ", "Позиция", "шт", 1, work, material),
            // These deliberately match the currently selected single price.
            Row("НДС 22%", null, null, null, null, null, selectedPrice * .22m),
            Row("Итого", null, null, null, null, null, selectedPrice * 1.22m)
        };
        return Assert.Single(ExcelImportParser.ParseWorkbook("dns.xlsx", [("Проверка", rows)]).Blocks);
    }

    [Theory]
    [InlineData("10,25", "80,00", 80, "material")]
    [InlineData("-10,25", "80,00", 80, "material")]
    [InlineData("10,00", "-80,00", 10, "work")]
    public void MixedNonzeroPrices_RequireReview_EvenWhenDisplayedTotalsMatch(
        string work, string material, double selectedPrice, string kind)
    {
        var b = Parse(work, material, (decimal)selectedPrice);
        Assert.Equal("dns", b.Form);
        // Keep the existing preview calculation and source selection. A row
        // is not safe to auto-select simply because this reduced total agrees.
        var position = Assert.Single(Assert.Single(b.Sections).Positions);
        Assert.Equal(4, position.SourceRow);
        Assert.Equal((decimal)selectedPrice, position.Price);
        Assert.Equal(kind, position.Extra["kind"]);
        Assert.Equal(b.DeclaredTotal, b.CalculatedTotal);
        var rejected = Assert.Single(b.Checks.Where(check => !check.Passed));
        Assert.False(b.Ok);
        Assert.Contains("Стр. 4", rejected.Description);
        Assert.Contains($"Работы за ед: {work}", rejected.Description);
        Assert.Contains($"Материал за ед: {material}", rejected.Description);
        Assert.Contains(rejected.Description, b.Warnings);
    }

    [Theory]
    [InlineData("0", "80", 80, "material")]
    [InlineData("10", "0", 10, "work")]
    [InlineData(null, "80", 80, "material")]
    [InlineData("10", null, 10, "work")]
    public void SeparatePricesOrExplicitZero_DoNotCreateMixedPriceWarnings(
        string? work, string? material, int selectedPrice, string kind)
    {
        var b = Parse(work, material, selectedPrice);
        Assert.True(b.Ok);
        Assert.All(b.Checks, check => Assert.True(check.Passed));
        Assert.Empty(b.Warnings);
        var position = Assert.Single(Assert.Single(b.Sections).Positions);
        Assert.Equal(kind, position.Extra["kind"]);
        Assert.Equal((decimal)selectedPrice, position.Price);
    }
}
