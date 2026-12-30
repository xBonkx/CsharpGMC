using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class DocumentColumnFitSourceTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace L = "clr-namespace:GmcSmeta.App";

    private static string App()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "src", "GmcSmeta.App");
    }

    [Fact]
    public void ConfirmedDirtyRowsReuseOnlyValidatedMeasuredHeaderMinima()
    {
        var source = File.ReadAllText(Path.Combine(App(), "DocumentColumnFit.cs"));
        Assert.Contains("knownMinimums?.ToArray() ?? inputs.Select(c => Math.Max(c.Preferred, measure.Header(c.Header))).ToArray()", source);
        var dirty = source[source.IndexOf("private void MeasureDirtyRows(", StringComparison.Ordinal)..source.IndexOf("private void ApplyWidths(", StringComparison.Ordinal)];
        var gate = dirty.IndexOf("if(!ScalarCurrent(inputs) || _minimums is not {} minima || _measure is not {} measure)", StringComparison.Ordinal);
        var reuse = dirty.IndexOf("ReadWidths(_grid,inputs,rows,measure,knownMinimums:minima)", StringComparison.Ordinal);
        Assert.True(gate >= 0 && reuse > gate);
        Assert.Contains("if(needed[i]<=minima[i])continue;", dirty);
    }

    [Theory]
    [InlineData("ActsEditorView.xaml", 9)]
    [InlineData("ProcurementPane.xaml", 12)]
    [InlineData("ShipmentsPane.xaml", 6)]
    [InlineData("EstimateMaterialsPanel.xaml", 10)]
    [InlineData("EstimateTotalsPanel.xaml", 4)]
    [InlineData("KsGroupReportWindow.xaml", 9)]
    [InlineData("CompareDialog.xaml", 6)]
    [InlineData("StageSystemsMoneyDialog.xaml", 1)]
    [InlineData("TrashWindow.xaml", 3)]
    [InlineData("PtoWindow.xaml", 3)]
    [InlineData("PassportsWindow.xaml", 2)]
    [InlineData("LettersWindow.xaml", 3)]
    [InlineData("HistoryWindow.xaml", 1)]
    [InlineData("MetalWarehouseWindow.xaml", 29)]
    [InlineData("ContractActsWorkspace.xaml", 6)]
    public void OptInColumnsReferToTheirActualDisplayBinding(string file, int count)
    {
        var doc = XDocument.Load(Path.Combine(App(), file));
        var columns = doc.Descendants().Where(e => e.Attribute(L + "TableColumnMenu.FitDisplayPath") is not null).ToArray();
        Assert.Equal(count, columns.Length);
        foreach (var column in columns)
        {
            var path = (string)column.Attribute(L + "TableColumnMenu.FitDisplayPath")!;
            var grid = column.Ancestors(W + "DataGrid").First();
            Assert.NotNull(grid.Attribute(L + "TableColumnMenu.Key"));
            var width = (string?)column.Attribute("Width");
            Assert.NotNull(width);
            // The common fitter measures confirmed cell values, not speculative
            // overlays while an edit is pending. Only explicitly audited aliases
            // of the same column can be used as the displayed binding.
            var alias = (file, path) switch
            {
                ("ActsEditorView.xaml", "Now") => ("DisplayNow", "KsRowVm.cs", "_quantityPreview?.Text ?? Now"),
                ("ActsEditorView.xaml", "Amount") => ("DisplayAmount", "KsRowVm.cs", "_previewAmount ?? Amount : Amount"),
                ("EstimateTotalsPanel.xaml", "CostText") => ("CostDisplay", "EstimateView.CostTotals.Queue.cs", "(_pendingFigures ?? this).CostText"),
                ("EstimateTotalsPanel.xaml", "SellText") => ("SellDisplay", "EstimateView.CostTotals.Queue.cs", "(_pendingFigures ?? this).SellText"),
                ("EstimateMaterialsPanel.xaml", "Unit") => ("PreviewIdentityUnit", "EstimateView.CostTabIdentity.Preview.cs", "slot.Text ?? Unit : Unit"),
                ("EstimateMaterialsPanel.xaml", "QtyText") => ("PreviewQtyText", "EstimateView.CostTabIdentity.Preview.cs", "_linkedMoney?.QtyText ?? QtyText"),
                ("EstimateMaterialsPanel.xaml", "PriceText") => ("PendingSaleText", "EstimateView.Materials.PricePreview.cs", "VisibleMoney?.PriceText ?? Display(MaterialDisplayCell.Sale, PriceText)"),
                ("EstimateMaterialsPanel.xaml", "AmountText") => ("PendingAmountText", "EstimateView.Materials.PricePreview.cs", "MatMoney(ordinary.Amount) : AmountText"),
                ("EstimateMaterialsPanel.xaml", "CostText") => ("PendingCostText", "EstimateView.Materials.PricePreview.cs", "VisibleMoney?.CostText ?? Display(MaterialDisplayCell.Cost, CostText)"),
                ("EstimateMaterialsPanel.xaml", "CostSumText") => ("PendingPurchaseAmount", "EstimateView.Materials.PricePreview.cs", "VisibleMoney?.CostSumText ?? CostSumText"),
                ("EstimateMaterialsPanel.xaml", "MarkupText") => ("PendingMarkupText", "EstimateView.Materials.PricePreview.cs", "VisibleMoney?.MarkupText ?? Display(MaterialDisplayCell.Markup, MarkupText)"),
                ("EstimateMaterialsPanel.xaml", "MarginText") => ("PendingMarginText", "EstimateView.Materials.PricePreview.cs", "VisibleMoney?.MarginText ?? MarginText"),
                ("EstimateMaterialsPanel.xaml", "FactText") => ("PendingFactText", "EstimateView.Materials.PricePreview.cs", "VisibleMoney?.FactText ?? Display(MaterialDisplayCell.Fact, FactText)"),
                _ => (path, "", "")
            };
            if (alias.Item2.Length > 0)
            {
                var preview = File.ReadAllText(Path.Combine(App(), alias.Item2));
                Assert.Contains("public string " + alias.Item1 + " =>", preview);
                Assert.Contains(alias.Item3, preview);
            }
            var expected = "{Binding " + alias.Item1;
            bool IsBinding(string? value) => value == expected + "}" ||
                value?.StartsWith(expected + ",", StringComparison.Ordinal) == true;
            if (column.Name == W + "DataGridTextColumn")
            {
                var binding = (string?)column.Attribute("Binding");
                Assert.True(IsBinding(binding), file + ": " + path + " does not match the text binding");
                if (binding!.Contains("Converter=", StringComparison.Ordinal))
                {
                    Assert.Equal("MetalWarehouseWindow.xaml", file);
                    Assert.True(binding.Contains("{StaticResource Area}") || binding.Contains("{StaticResource MetalPaidText}"));
                }
            }
            else
            {
                Assert.Equal(W + "DataGridTemplateColumn", column.Name);
                var template = column.Element(W + "DataGridTemplateColumn.CellTemplate");
                Assert.NotNull(template);
                Assert.Contains(template!.Descendants(W + "TextBlock"), e => IsBinding((string?)e.Attribute("Text")));
            }
        }
    }

    [Fact]
    public void SharedFitterPreservesManualWidthsAndInvalidatesAfterEditOrSourceChange()
    {
        var app = App();
        var menu = File.ReadAllText(Path.Combine(app, "TableColumnMenu.cs"));
        Assert.Contains("!entry.Width.IsAbsolute", menu);
        Assert.Contains("_prefs.Widths.TryGetValue(entry.Id, out var manual)", menu);
        Assert.Contains("manual is >= 36 and <= 2000 ? null", menu);
        Assert.Contains("_documentFit.Suspended = true", menu);
        Assert.Contains("_documentFit.Suspended = false", menu);
        Assert.Contains("_documentFit?.Invalidate()", menu);
        Assert.Contains("_documentFit?.ReleaseMinWidths()", menu);
        var fit = File.ReadAllText(Path.Combine(app, "DocumentColumnFit.cs"));
        var lifecycle = File.ReadAllText(Path.Combine(app, "GridColumnFitSchedule.cs"));
        var editing = File.ReadAllText(Path.Combine(app, "GridEditInteraction.cs"));
        Assert.Contains("CollectionChangedEventManager.AddHandler(grid.Items", lifecycle);
        Assert.Contains("DataGridEditAction.Commit", lifecycle);
        Assert.Contains("!GridEditInteraction.HasPendingEdit(_grid)", lifecycle);
        Assert.Contains("IsEditingItem: true", editing);
        Assert.Contains("invalidateOnLoad: true", fit);
        Assert.Contains("binding.Converter is not null", fit);
        Assert.Contains("DefaultDisplayPath(candidate)", fit);
        Assert.Contains("converter is MetalAreaConverter or MetalPaidTextConverter or KsActValueConverter", fit);
        Assert.Contains("item is DataRowView row", fit);
        Assert.Contains("IsScalarDisplayColumn", fit);
        Assert.Contains("column.MinWidth = contentMin", fit);
        Assert.Contains("ReleaseMinWidths", fit);
        Assert.Contains("Math.Clamp(widths[i], original, max)", fit);
        Assert.Contains("TableColumnMenu.RefreshDynamic(SummaryGrid", File.ReadAllText(Path.Combine(app, "ContractActsWorkspace.SummaryPresentation.cs")));
        Assert.Contains("row.StageDisplay[index]", File.ReadAllText(Path.Combine(app, "EstimateView.ColumnLayout.cs")));
        Assert.Contains("ReferenceEquals(prior, source)", fit);
        Assert.DoesNotContain("ScrollIntoView", fit);
        Assert.DoesNotContain("UpdateSource(", fit);
    }
}
