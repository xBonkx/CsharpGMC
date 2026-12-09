using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

/// <summary>Optional textual hints must use the common null-on-blank converter.</summary>
public sealed class OptionalToolTipBindingTests
{
    [Fact]
    public void OptionalTextHintsUseSharedConverter()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var cases = new Dictionary<string, string[]>
        {
            ["EstimateMaterialsPanel.xaml"] = ["NameTooltip", "PriceTooltip", "CostTooltip", "MarkupTooltip", "NoteTooltip"],
            ["ProcurementPane.xaml"] = ["NameTooltip", "SupplierTooltip", "OrderCaption", "NoteCaption"],
            ["DirectorView.xaml"] = ["WarningTip", "Text"],
            ["EstimateTotalsPanel.xaml"] = ["NameTip", "SellTip"],
            ["PeopleWindow.xaml"] = ["SelectedItem.Label", "SelectedItem.Name"],
            ["PassportsWindow.xaml"] = ["Text"],
            ["PtoWindow.xaml"] = ["Text"],
            ["PtoEditorWindow.xaml"] = ["Text"],
        };
        foreach (var (file, paths) in cases)
        {
            var doc = XDocument.Load(Path.Combine(app, file));
            var bindings = doc.Descendants().SelectMany(e =>
                e.Attributes().Where(a => a.Name.LocalName == "ToolTip" ||
                    a.Name.LocalName == "Value" && (string?)e.Attribute("Property") == "ToolTip"))
                .Select(a => a.Value).ToArray();
            foreach (var path in paths)
            {
                var matching = bindings.Where(b => b.StartsWith("{Binding " + path + ",", StringComparison.Ordinal) ||
                    b == "{Binding " + path + "}").ToArray();
                Assert.NotEmpty(matching);
                Assert.All(matching, b => Assert.Contains("Converter={StaticResource NonBlankToolTip}", b));
            }
        }
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var converter = Assert.Single(AppResourceSource.Load(Path.Combine(app, "App.xaml")).Descendants()
            .Where(e => (string?)e.Attribute(x + "Key") == "NonBlankToolTip"));
        Assert.Equal("NonBlankToolTipConverter", converter.Name.LocalName);
    }
}
