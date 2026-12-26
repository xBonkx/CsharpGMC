using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

/// <summary>Source-level parity with Python cost_view.py at aa6b34dcf0314df93086a297f01d549ff58cf705.</summary>
public sealed class MaterialsPaletteSourceTests
{
    [Fact]
    public void PaletteAndMenuGlyphsMatchPython()
    {
        var code = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        // Compare the actual public palette, not its formatting in C#.
        var pairs = RowColorPalette.Colors.ToArray();
        Assert.Equal(new[]
        {
            ("Жёлтый", "#FFF1A8"),
            ("Зелёный", "#D4F0C8"),
            ("Красный", "#F9D0D0"),
            ("Голубой", "#D2E6FF"),
            ("Оранжевый", "#FFDDB3"),
            ("Сиреневый", "#E6DAFA"),
            ("Серый", "#E3E6EA"),
        }, pairs);
        var estimate = AppResourceSource.ReadSource("EstimateView.TemporaryView.cs");
        Assert.Contains("MatRowColors = RowColorPalette.Colors;", code);
        Assert.Contains("FillRowColorItems(items, MaterialsSetColor, canExecute)", code);
        Assert.Contains("FillRowColorItems(items, async color =>", estimate);
        Assert.Contains("SqlServerCostOperations.SetCostFormatting(connection, contract, ids,", estimate);
        Assert.Contains("Width = 16, Height = 16, CornerRadius = new CornerRadius(0)", code);
        Assert.Contains("MaterialsMarkup_Click, \"List\");", code);
        Assert.Contains("MaterialsSupplier_Click, \"Building\");", code);
        Assert.Contains("ContextMenuIcons.Create(\"Цвет строки\", \"Edit\")", code);
        Assert.Contains("ContextMenuIcons.Create(\"Без цвета\", \"X\")", code);
        Assert.Contains("FillMaterialsColorItems(menu.Items, CanExecute);", code);
        Assert.Contains("FillMaterialsColorItems(colors.Items, () => CanExecute() && MaterialsColorIds().SequenceEqual(colorIds) &&", code);
        Assert.Contains("(!scoped || ReferenceEquals(originalPalette, _scopedMaterialsPalette) && MaterialsColorSelectionReady(colorIds))",code);
    }
}
