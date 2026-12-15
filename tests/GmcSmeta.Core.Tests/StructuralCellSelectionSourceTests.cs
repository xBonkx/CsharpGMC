using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class StructuralCellSelectionSourceTests
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static string App()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "src", "GmcSmeta.App");
    }

    [Theory]
    [InlineData("ProcurementPane.xaml", "BuyGrid")]
    [InlineData("ShipmentsPane.xaml", "LinesGrid")]
    [InlineData("ActsEditorView.xaml", "ActGrid")]
    [InlineData("StagesDialog.xaml", "StagesGrid")]
    [InlineData("StageSystemsMoneyDialog.xaml", "SystemsGrid")]
    [InlineData("StageLinksDialog.xaml", "LinksGrid")]
    public void StructuralGridSupportsNativeRangesAndKeepsRowDeleteDisabled(string file, string name)
    {
        var grid = XDocument.Load(Path.Combine(App(), file)).Descendants(W + "DataGrid")
            .Single(e => (string?)e.Attribute(X + "Name") == name);
        Assert.Equal("Cell", (string?)grid.Attribute("SelectionUnit"));
        Assert.Equal("Extended", (string?)grid.Attribute("SelectionMode"));
        Assert.Equal("ExcludeHeader", (string?)grid.Attribute("ClipboardCopyMode"));
        Assert.Equal("False", (string?)grid.Attribute("CanUserDeleteRows"));
        Assert.Equal("False", (string?)grid.Attribute("CanUserAddRows"));
        Assert.Equal("True", (string?)grid.Attribute("EnableRowVirtualization"));
    }

    [Fact]
    public void CommandsDoNotReadRowOnlySelectionFromCellGrids()
    {
        var app = App();
        foreach (var (prefix, grid) in new[]
        {
            ("ProcurementPane", "BuyGrid"),
            ("ShipmentsPane", "LinesGrid"),
            ("ActsEditorView", "ActGrid"),
            ("StagesDialog", "StagesGrid")
        })
        {
            foreach (var file in Directory.EnumerateFiles(app, prefix + "*.cs", SearchOption.TopDirectoryOnly))
            {
                var source = File.ReadAllText(file);
                Assert.DoesNotContain(grid + ".SelectedItem", source);
            }
        }
        var buy = File.ReadAllText(Path.Combine(app, "ProcurementPane.xaml.cs"));
        Assert.Contains("_hadSelection == GridSelectionScope.HasSelection(_owner.BuyGrid)", buy);
        Assert.Contains("(!_hadSelection || _selection.Length > 0)", buy);
        Assert.Contains("GridSelectionScope.ContainsCell(BuyGrid, BuyGrid.CurrentCell)", buy);
        var shipment = File.ReadAllText(Path.Combine(app, "ShipmentsPane.xaml.cs"));
        Assert.Contains("GridSelectionScope.HasSelection(LinesGrid) && !CurrentShipmentSelection(selected)", shipment);
        Assert.Contains("!GridSelectionScope.HasSelection(LinesGrid) && CurrentShipmentFilterEntries", shipment);
        var acts = File.ReadAllText(Path.Combine(app, "ActsEditorView.xaml.cs"));
        Assert.Contains("GridSelectionScope.CaptureState<KsRowVm>(ActGrid, Identity)", acts);
        var reload = acts[acts.IndexOf("private async Task ReloadActAfterSave()", StringComparison.Ordinal)..
            acts.IndexOf("private async void DeleteAct_Click", StringComparison.Ordinal)];
        Assert.Contains("GridSelectionScope.RestoreKeyedCellsAndCurrent(ActGrid,", reload);
        Assert.Contains("var generation = _actLoadGeneration + 1;", reload);
        Assert.Contains("generation == _actLoadGeneration", reload);
        Assert.Contains("_publishedActRevision == _revision", reload);
        Assert.Contains("ReferenceEquals(ActGrid.ItemsSource, source)", reload);
        Assert.Contains("GridEditInteraction.EditingCellContent(ActGrid) is null", reload);
        Assert.Contains("isCurrent: CurrentView", reload);
        Assert.Contains("if (restored is not null && CurrentView()) ActGrid.ScrollIntoView(restored);", reload);
        Assert.Contains("ContextMenuTarget.SelectCellRow<KsRowVm>", acts);
        var stages = File.ReadAllText(Path.Combine(app, "StagesDialog.xaml.cs"));
        Assert.Contains("ContextMenuTarget.SelectCellRow<DataRowView>", stages);
        Assert.Contains("ReferenceEquals(_table, table)", stages);
    }
}
