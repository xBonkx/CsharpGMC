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

    [Theory]
    [InlineData("WorkspaceQueryWindows.cs", "ToolTipProperty,new Binding(\"Display\")")]
    [InlineData("SectionPickerDialog.cs", "ToolTipProperty, new System.Windows.Data.Binding(\"SelectedItem.Label\")")]
    [InlineData("MainWindow.ContractTransfer.cs", "ToolTipProperty, new System.Windows.Data.Binding(\"SelectedItem.Name\")")]
    [InlineData("ExcelPreviewUi.cs", "ToolTipProperty,")]
    [InlineData("EstimateView.InlineStages.Visual.cs", "ToolTipProperty, new Binding")]
    public void ProgrammaticTextToolTipBindingsUseTheSameConverter(string file, string marker)
    {
        var source = AppResourceSource.ReadSource(file);
        var start = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf(';', start);
        Assert.True(end > start);
        Assert.Contains("Converter = new NonBlankToolTipConverter()", source[start..end]);
    }

    [Fact]
    public void OptionalTextHintsUseSharedConverter()
    {
        var app = AppResourceSource.AppDirectory();
        var cases = new Dictionary<string, string[]>
        {
            ["EstimateView.xaml"] = ["Text", "ToolTip", "Name", "PreviewPriceStatus", "DisplayNote", "AreaUnitTip"],
            ["EstimateSummaryPanel.xaml"] = ["PreviewIdentityName"],
            ["MainWindow.xaml"] = ["", "TagName", "Title", "Meta", "Hint", "DisplayName", "Document.NavigationTip", "Document.NavigationDate", "Text", "EarnedNotes"],
            ["DeletePositionsDialog.xaml"] = [""],
            ["HistoryWindow.xaml"] = ["Details"],
            ["LetterEditorWindow.xaml"] = ["Text"],
            ["Theme/ActionStyles.xaml"] = ["Path=(local:GridSearchChrome.ClearToolTip)"],
            ["Theme/TileAndFilterStyles.xaml"] = ["Text"],
            ["Theme/ReportTableStyles.xaml"] = ["Text"],
            ["EstimateMaterialsPanel.xaml"] = ["NameTooltip", "PriceTooltip", "PendingCostTooltip", "MarkupTooltip", "NoteTooltip"],
            ["ProcurementPane.xaml"] = ["NameTooltip", "SupplierTooltip", "OrderCaption", "NoteCaption", "Name", "StatusLabel", "DueTooltip"],
            ["ShipmentsPane.xaml"] = ["QtyHint", "Details", "Title", "RecipientCaption", "Text", "Name.Label"],
            ["DirectorView.xaml"] = ["WarningTip", "Text", "DisplayObject"],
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
                var matching = bindings.Where(b => path.Length == 0
                    ? b == "{Binding}" || b.StartsWith("{Binding Converter=", StringComparison.Ordinal)
                    : b.StartsWith("{Binding " + path + ",", StringComparison.Ordinal) || b == "{Binding " + path + "}").ToArray();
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
