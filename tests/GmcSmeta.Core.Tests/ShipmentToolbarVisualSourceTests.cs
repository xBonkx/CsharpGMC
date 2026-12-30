using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentToolbarVisualSourceTests
{
    [Fact]
    public void SearchAndActionIconsPreserveShipmentWorkflow()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ShipmentsPane.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var view = XDocument.Load(Path.Combine(app, "ShipmentsPane.xaml"));
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => Assert.Single(view.Descendants()
            .Where(e => (string?)e.Attribute(x + "Name") == name));
        var date = Named("DateBox");
        Assert.Equal("{StaticResource UiDateField}", (string?)date.Attribute("Style"));
        Assert.Equal("142", (string?)date.Attribute("Width"));
        Assert.Equal("32", (string?)date.Attribute("Height"));
        Assert.Equal("Short", (string?)date.Attribute("SelectedDateFormat"));
        Assert.DoesNotContain(view.Descendants(p + "Style"), e => (string?)e.Attribute("TargetType") == "DatePicker");
        // Both actual consumers use the single explicit resource reachable
        // from App.xaml, not a local clone or a global implicit DatePicker.
        var resources = AppResourceSource.Load(Path.Combine(app, "App.xaml"));
        var dateStyle = Assert.Single(resources.Descendants(p + "Style")
            .Where(e => (string?)e.Attribute("TargetType") == "DatePicker"));
        Assert.Equal("UiDateField", (string?)dateStyle.Attribute(x + "Key"));
        foreach (var (part, type) in new[] { ("PART_TextBox", "DatePickerTextBox"), ("PART_Button", "Button"),
                     ("PART_Popup", "Popup"), ("PART_ContentHost", "ScrollViewer"), ("PART_Watermark", "ContentControl") })
            Assert.Equal(p + type, Assert.Single(dateStyle.Descendants().Where(e => (string?)e.Attribute(x + "Name") == part)).Name);
        var popup = Assert.Single(dateStyle.Descendants(p + "Popup"));
        Assert.Equal("{Binding ElementName=PART_TextBox}", (string?)popup.Attribute("PlacementTarget"));
        Assert.Contains(dateStyle.Descendants(p + "Border"), e => (string?)e.Attribute("CornerRadius") == "8");
        Assert.Contains(dateStyle.Descendants(p + "Trigger"), e => (string?)e.Attribute("Property") == "IsKeyboardFocusWithin");
        var search = Named("RowSearch");
        Assert.Equal("{StaticResource PythonIconSearch}", (string?)search.Attribute("Style"));
        Assert.Equal("190", (string?)search.Parent!.Attribute("Width"));
        Assert.Null(search.Attribute("Height"));
        Assert.Null(search.Attribute("Padding"));
        Assert.Equal("RowSearch_Changed", (string?)search.Attribute("TextChanged"));
        var clear = Assert.Single(search.Parent!.Descendants(p + "Button"));
        Assert.Equal("ClearShipmentSearch_Click", (string?)clear.Attribute("Click"));
        Assert.Equal("{StaticResource IconOnlyX}", (string?)clear.Attribute("ContentTemplate"));
        Assert.Contains(clear.Descendants(p + "DataTrigger"), e => (string?)e.Attribute("Value") == "");
        foreach (var (name, glyph, handler) in new[]
        {
            ("EditFixedButton", "IconLabelEdit", "EditFixed_Click"),
            ("FinishFixedButton", "IconLabelCheck", "FinishFixed_Click"),
            ("RemoveRowsButton", "IconLabelX", "RemoveRows_Click"),
            ("StockRowsButton", "IconLabelCheck", "StockRows_Click"),
            ("AddRowsButton", "IconLabelUpload", "AddRows_Click")
        })
        {
            Assert.Equal("{StaticResource " + glyph + "}", (string?)Named(name).Attribute("ContentTemplate"));
            Assert.Equal(handler, (string?)Named(name).Attribute("Click"));
        }
        Assert.Equal("Весь остаток", (string?)Named("AddRowsButton").Attribute("Content"));
        Assert.Equal("Отметить всё, что на складе", (string?)Named("StockRowsButton").Attribute("Content"));
        var code = File.ReadAllText(Path.Combine(app, "ShipmentsPane.xaml.cs"));
        Assert.DoesNotContain("AddRowsButton.Content=", code);
        Assert.Contains("GridSearchDebounce.ClearAndFocus(RowSearch);", code);
        Assert.Contains("GridSearchDebounce.ClearAndFocus(RowSearch);", code);
        Assert.Contains("var filter = EffectiveShipmentFilter;", code);
    }
}
