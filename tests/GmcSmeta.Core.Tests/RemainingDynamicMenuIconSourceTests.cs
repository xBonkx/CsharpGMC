using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class RemainingDynamicMenuIconSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    // Python ref 90df9b265950ff52bb49a04ec3f3c50343ee99a7: attach_dialog.py:164–181, object_view.py:148–152,
    // kp_editor.py:270, common.py:763–784, 940–974, cost_view.py:1341–1368,
    // cost_summary_view.py:250–273,459–472, people_dialog.py:545–555, ship_view.py:242–243.
    [Theory]
    [InlineData("AttachmentWindow.cs", "ContextMenuIcons.Create(\"Открыть файл\", \"Open\", _grid.SelectedItems.Count == 1)")]
    [InlineData("AttachmentWindow.cs", "RoleAction(\"Отметить как подписанный PDF\", \"Check\"")]
    [InlineData("AttachmentWindow.cs", "RoleAction(\"Сделать основным PDF\", \"File\"")]
    [InlineData("AttachmentWindow.cs", "RoleAction(\"Снять отметку\", \"X\"")]
    [InlineData("AttachmentWindow.cs", "ContextMenuIcons.Create(\"Удалить из списка…\", \"Trash\", CanWrite, danger: true)")]
    [InlineData("MainWindow.xaml.cs", "ContextMenuIcons.Create(\"Подписанный PDF\", \"Check\")")]
    [InlineData("MainWindow.xaml.cs", "new MenuItem { Header = \"Добавить / выбрать PDF документа…\" }")]
    [InlineData("MainWindow.xaml.cs", "ContextMenuIcons.Create(\"Файлы документа…\", \"Clip\")")]
    [InlineData("MainWindow.xaml.cs", "new MenuItem { Header = \"Письма документа…\", IsEnabled = writableFiles }")]
    [InlineData("MainWindow.xaml.cs", "new MenuItem { Header = \"АОСР документа…\", IsEnabled = writableFiles }")]
    [InlineData("EstimateView.Materials.cs", "Add(\"Наценка для выделенных…\", MaterialsMarkup_Click, \"List\")")]
    [InlineData("EstimateView.Materials.cs", "Add(\"Подставить закуп из справочника (где пусто)\", MaterialsCatalog_Click, \"Book\")")]
    [InlineData("EstimateView.Materials.cs", "MaterialsSupplier_Click, \"Building\"")]
    [InlineData("EstimateView.Materials.cs", "Add(\"Заявка поставщику…\", MaterialsRequest_Click, \"File\")")]
    [InlineData("EstimateView.Materials.cs", "ContextMenuIcons.Create(\"Очистить \" + clear.Label, \"X\"")]
    [InlineData("EstimateView.Materials.cs", "ContextMenuIcons.Create(\"Цвет строки\", \"Edit\")")]
    [InlineData("EstimateView.Materials.cs", "ContextMenuIcons.Create(\"Без цвета\", \"X\")")]
    [InlineData("EstimateView.Materials.cs", "ContextMenuIcons.Create(\"Вернуть как в КП\", \"X\")")]
    [InlineData("EstimateView.Materials.cs", "ContextMenuIcons.Create(\"Свернуть все вложенные строки (м², комплектующие)\", \"Outdent\")")]
    [InlineData("EstimateView.Materials.cs", "ContextMenuIcons.Create(\"Развернуть всё\", \"Indent\")")]
    [InlineData("EstimateView.TemporaryView.cs", "AddViewCommand(menu, \"Вернуть как в КП\", \"X\", ResetView)")]
    [InlineData("EstimateView.TemporaryView.cs", "AddViewCommand(menu, \"Свернуть все вложенные строки (м², комплектующие)\", \"Outdent\", CollapseNestedRows)")]
    [InlineData("EstimateView.TemporaryView.cs", "AddViewCommand(menu, \"Развернуть всё\", \"Indent\", ExpandAllRows)")]
    [InlineData("PeopleWindow.xaml.cs", "Add(\"Не работает у нас (скрыть из новых списков)\", \"X\"")]
    [InlineData("PeopleWindow.xaml.cs", "Add(\"Снова работает\", \"Check\"")]
    [InlineData("PeopleWindow.xaml.cs", "Add(\"Удалить из базы…\", \"Trash\", () => DeleteEntries(person, entries, revision), danger: true)")]
    [InlineData("ShipmentsPane.xaml.cs", "ContextMenuIcons.Create(\"Удалить ведомость…\", \"Trash\", canDelete, danger: true)")]
    [InlineData("EstimateView.CostSummary.cs", "new MenuItem { Header = \"Наценка на СМР…\", IsEnabled = _estimate?.Locked == false }")]
    [InlineData("SummaryRoundTripUi.cs", "var item = new MenuItem { Header = text, IsEnabled = enabled }")]
    [InlineData("TableColumnMenu.cs", "LayoutCommand.ShowAll => \"Показать все столбцы\"")]
    public void RemainingMenuRoutesKeepPairedGlyphsOrExplicitTextOnlyItems(string file, string expected)
        => Assert.Contains(expected, Source(file));

    [Theory]
    [InlineData("GlyphOpen", "M14 4h6v6M20 4l-9 9 M18 14v4a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4")]
    [InlineData("GlyphClip", "M20 11.5l-8.2 8.2a5 5 0 0 1-7.1-7.1l8.5-8.5a3.3 3.3 0 0 1 4.7 4.7l-8.5 8.5a1.7 1.7 0 0 1-2.4-2.4l7.8-7.8")]
    [InlineData("GlyphCheck", "M5 12.5 10 17l9-10")]
    [InlineData("GlyphFile", "M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z M14 3v5h5 M9 13h6M9 17h4")]
    [InlineData("GlyphTrash", "M4 7h16M10 11v6M14 11v6 M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12 M9 7V4h6v3")]
    [InlineData("GlyphX", "M6 6l12 12M18 6 6 18")]
    [InlineData("GlyphList", "M9 6h11M9 12h11M9 18h11M4 6h.01M4 12h.01M4 18h.01")]
    [InlineData("GlyphBook", "M5 4.5A1.5 1.5 0 0 1 6.5 3H19v15H6.5A1.5 1.5 0 0 0 5 19.5z M5 19.5A1.5 1.5 0 0 0 6.5 21H19v-3 M9 7h6")]
    [InlineData("GlyphBuilding", "M5.5 3H18.5A1.5 1.5 0 0 1 20 4.5V19.5A1.5 1.5 0 0 1 18.5 21H5.5A1.5 1.5 0 0 1 4 19.5V4.5A1.5 1.5 0 0 1 5.5 3Z M9 7h1M14 7h1M9 11h1M14 11h1M9 15h1M14 15h1M10.5 21v-3h3v3")]
    [InlineData("GlyphEdit", "M4 20h4L19 9l-4-4L4 16z M13.5 6.5l4 4")]
    [InlineData("GlyphIndent", "M4 6h16M10 12h10M10 18h10 M4 10l3 2-3 2")]
    [InlineData("GlyphOutdent", "M4 6h16M10 12h10M10 18h10 M7 10l-3 2 3 2")]
    public void MenuGlyphGeometryMatchesPinnedPythonSvg(string key, string figures)
    {
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var glyph = Assert.Single(XDocument.Parse(Source("Theme/ToolbarIcons.xaml"))
            .Descendants(wpf + "PathGeometry").Where(e => (string?)e.Attribute(x + "Key") == key));
        Assert.Equal(figures, (string?)glyph.Attribute("Figures"));
    }

    [Fact]
    public void MaterialsSwatchesKeepOriginalPaletteAndSquareGeometry()
    {
        var source = Source("EstimateView.Materials.cs");
        Assert.Contains("MatRowColors = RowColorPalette.Colors", source);
        Assert.Contains("foreach (var (name, hex) in RowColorPalette.Colors)", source);
        var palette = Source("../GmcSmeta.Core/Domain/MaterialsOrder.cs");
        foreach (var pair in new[]
        {
            "(\"Жёлтый\", \"#FFF1A8\")",
            "(\"Зелёный\", \"#D4F0C8\")",
            "(\"Красный\", \"#F9D0D0\")",
            "(\"Голубой\", \"#D2E6FF\")",
            "(\"Оранжевый\", \"#FFDDB3\")",
            "(\"Сиреневый\", \"#E6DAFA\")",
            "(\"Серый\", \"#E3E6EA\")",
        })
            Assert.Contains(pair, palette);
        Assert.Contains("Width = 16, Height = 16, CornerRadius = new CornerRadius(0)", source);
    }
}
