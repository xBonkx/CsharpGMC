using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class MainMenuPopupIconParitySourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return AppResourceSource.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    // Python reference: 90df9b265950ff52bb49a04ec3f3c50343ee99a7, smeta/ui/main_window.py:1244+, theme.py:305-360.
    [Fact]
    public void PairedCommandsUseOnlyTheirPythonGlyphAndUnpairedCommandsHaveNone()
    {
        var nav = Source("MainWindow.Navigation.cs");
        var menu = nav[nav.IndexOf("var top = MainMenuItem", StringComparison.Ordinal)..
                       nav.IndexOf("PreviewKeyDown += WorkspaceNavigationKeyDown;", StringComparison.Ordinal)];
        foreach (var expected in new[]
        {
            "Item(\"Найти везде…\", OpenGlobalSearch, \"Search\", \"Ctrl+P\")",
            "Item(\"Карточка выбранного договора / группы\", () =>",
            "}, \"Building\"));",
            "Item(\"Себестоимость и маржа (сводка)\", ShowHome, \"Building\")",
            "new CatalogWindow(_sqlConnectionString!) { Owner = this }.ShowDialog(), \"Book\", writes: true)",
            "new CompanyWindow(_sqlConnectionString!) { Owner = this }.ShowDialog(), \"File\", writes: true)",
            "new TagsWindow(_sqlConnectionString!) { Owner = this }.ShowDialog(), \"Layers\", writes: true)",
            "Item(\"Люди и автомобили (для допуска)…\", OpenPeopleWorkspace, \"Users\", writes: true)",
            "Item(\"Журнал изменений…\", () => OpenHistory(null), \"History\")",
            "Item(\"Корзина (удалённые карточки и документы)…\", OpenTrash, \"Trash\", writes: true)",
            "Item(\"Как работать\", OpenWorkspaceHelp, \"Book\", \"F1\", local: true)",
            "ContextMenuIcons.Set(PtoMenuItem, \"File\")",
            "new[] { LettersMenuItem, MetalWarehouseMenuItem, MetalRegisterMenuItem }",
            "if (ReferenceEquals(tool, MetalRegisterMenuItem)) tool.Icon = null;",
            "else ContextMenuIcons.Set(tool, \"File\");",
            "ContextMenuIcons.Create(\"Настройки\", \"Settings\")",
            "Item(\"Обновить\", RefreshWorkspaceNavigation, \"Refresh\", \"F5\")",
            "Item(\"Журнал ошибок (для разработчика)\", OpenWorkspaceErrorLog, \"File\", local: true)",
            "Item(\"Сведения о подключении SQL Server\", ShowConnectionDetails, local: true)",
            "Item(\"Резервные копии SQL Server\", ShowServerBackupInfo, local: true)",
            "Item(\"Показать подсказки снова\", ShowHintsAgain, local: true)",
            "Item(\"О программе\", ShowAbout, local: true)",
            "settings.Items.Add(PtoModeToggle);",
            "settings.Items.Add(fontMenu);",
            "MessageBoxImage.Information), local: true)",
        })
            Assert.Contains(expected, menu);
        Assert.DoesNotContain("ShowConnectionDetails, \"Database\"", menu);
        Assert.DoesNotContain("ShowServerBackupInfo, \"Download\"", menu);
    }

    [Fact]
    public void MainAndNestedPopupsHaveExplicitAnchorsAndCorrectPreferredDirections()
    {
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var main = XDocument.Parse(Source("MainWindow.xaml"));
        var header = Assert.Single(main.Descendants(wpf + "Style")
            .Where(s => (string?)s.Attribute(x + "Key") == "SidebarMenuHeader"));
        var rootPopup = Assert.Single(header.Descendants(wpf + "Popup"));
        var shared = XDocument.Parse(Source("App.xaml"));
        var menuStyle = Assert.Single(shared.Descendants(wpf + "Style")
            .Where(s => (string?)s.Attribute("TargetType") == "MenuItem" && s.Attribute(x + "Key") is null));
        var submenu = Assert.Single(menuStyle.Descendants(wpf + "Popup"));
        Assert.Equal("Bottom", (string?)rootPopup.Attribute("Placement"));
        Assert.Equal("Right", (string?)submenu.Attribute("Placement"));
        foreach (var popup in new[] { rootPopup, submenu })
        {
            Assert.Equal("{Binding RelativeSource={RelativeSource TemplatedParent}}", (string?)popup.Attribute("PlacementTarget"));
            Assert.Equal("{TemplateBinding IsSubmenuOpen}", (string?)popup.Attribute("IsOpen"));
            Assert.Equal("PART_Popup", (string?)popup.Attribute(x + "Name"));
            Assert.Single(popup.Descendants(wpf + "ScrollViewer"));
        }
    }

    [Fact]
    public void MainMenuGlyphGeometriesRetainPinnedSvgPathsAndCanvas()
    {
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var resources = XDocument.Parse(Source("Theme/ToolbarIcons.xaml"));
        foreach (var (key, figures) in new (string, string)[]
        {
            ("GlyphSearch", "M18 11A7 7 0 1 0 4 11A7 7 0 1 0 18 11 M20 20l-3.5-3.5"),
            ("GlyphBuilding", "M5.5 3H18.5A1.5 1.5 0 0 1 20 4.5V19.5A1.5 1.5 0 0 1 18.5 21H5.5A1.5 1.5 0 0 1 4 19.5V4.5A1.5 1.5 0 0 1 5.5 3Z M9 7h1M14 7h1M9 11h1M14 11h1M9 15h1M14 15h1M10.5 21v-3h3v3"),
            ("GlyphUsers", "M12.2 8A3.2 3.2 0 1 0 5.8 8A3.2 3.2 0 1 0 12.2 8 M3 20c0-3.3 2.7-6 6-6s6 2.7 6 6 M16 4.6a3.2 3.2 0 0 1 0 6.3M18 14.3c1.8.8 3 2.6 3 4.7"),
            ("GlyphLayers", "M12 3 3 8l9 5 9-5z M3 13l9 5 9-5"),
            ("GlyphBook", "M5 4.5A1.5 1.5 0 0 1 6.5 3H19v15H6.5A1.5 1.5 0 0 0 5 19.5z M5 19.5A1.5 1.5 0 0 0 6.5 21H19v-3 M9 7h6"),
            ("GlyphFile", "M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z M14 3v5h5 M9 13h6M9 17h4"),
            ("GlyphHistory", "M3 12a9 9 0 1 0 3-6.7L3 8 M3 3v5h5 M12 7v5l3 2"),
            ("GlyphTrash", "M4 7h16M10 11v6M14 11v6 M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12 M9 7V4h6v3"),
            ("GlyphRefresh", "M20 11a8 8 0 0 0-14.3-4.9L4 8 M4 3v5h5 M4 13a8 8 0 0 0 14.3 4.9L20 16 M20 21v-5h-5"),
            ("GlyphMenu", "M4 6h16M4 12h16M4 18h16"),
            ("GlyphSettings", "M15 12A3 3 0 1 0 9 12A3 3 0 1 0 15 12 M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z"),
        })
        {
            var glyph = Assert.Single(resources.Descendants(wpf + "PathGeometry")
                .Where(e => (string?)e.Attribute(x + "Key") == key));
            Assert.Equal(figures, (string?)glyph.Attribute("Figures"));
        }
        var stroke = Assert.Single(resources.Descendants(wpf + "Style")
            .Where(e => (string?)e.Attribute(x + "Key") == "SvgGlyphPath"));
        foreach (var (property, value) in new[] { ("StrokeThickness", "1.9"),
            ("StrokeStartLineCap", "Round"), ("StrokeEndLineCap", "Round"), ("StrokeLineJoin", "Round") })
            Assert.Contains(stroke.Elements(wpf + "Setter"), s =>
                (string?)s.Attribute("Property") == property && (string?)s.Attribute("Value") == value);
        Assert.Contains("double size = 18", Source("VectorGlyph.cs"));
        Assert.Contains("Width = 24, Height = 24", Source("VectorGlyph.cs"));
        Assert.Contains("FrozenStroke(0x64, 0x74, 0x8B)", Source("ContextMenuIcons.cs"));
        var main = XDocument.Parse(Source("MainWindow.xaml"));
        var button = Assert.Single(main.Descendants(wpf + "MenuItem")
            .Where(e => (string?)e.Attribute(x + "Name") == "MainMenuItem"));
        var view = Assert.Single(button.Descendants(wpf + "Viewbox"));
        Assert.Equal("20", (string?)view.Attribute("Width"));
        Assert.Equal("20", (string?)view.Attribute("Height"));
        var path = Assert.Single(view.Descendants(wpf + "Path"));
        Assert.Equal("{StaticResource GlyphMenu}", (string?)path.Attribute("Data"));
    }
}
