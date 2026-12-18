using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

/// <summary>Optional textual hints must use the common null-on-blank converter.</summary>
public sealed class OptionalToolTipBindingTests
{
    [Fact]
    public void MissingRootPlanWithAnExistingProcurementDoesNotPromiseAnEditor()
    {
        var source = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "EstimateView.Materials.cs"));
        var getter = source.Split("public string CostTooltip => ", StringSplitOptions.None)[1]
            .Split("public string MarkupTooltip", StringSplitOptions.None)[0];
        var neutral = getter.IndexOf("CostMissing && Source is { ParentId: null, IsAreaSummary: false, NativeProcurementId: > 0 }", StringComparison.Ordinal);
        Assert.True(neutral > 0, "A displayed blank is not permission to edit an existing procurement row.");
        Assert.Contains("HasFact", getter[..neutral]); // includes a real zero invoice
        Assert.Contains("CostWork", getter[..neutral]);
        Assert.Contains("? \"Плановая закупочная цена не указана\"", getter[neutral..]);
        Assert.Contains(": CostMissing ? \"Закупочная цена не указана — двойной щелчок, чтобы вписать\"", getter[neutral..]);
    }

    [Fact]
    public void OptionalTextHintsUseSharedConverter()
    {
        var app = AppResourceSource.AppDirectory();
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
