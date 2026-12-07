namespace GmcSmeta.Core.Tests;

public sealed class ProcurementShipmentFinalTargetSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void DetailsCannotWritePreviousRowValuesDuringDeferredSelection()
    {
        var ui = Source("ProcurementPane.xaml.cs");
        Assert.Contains("_detailTarget = null;", ui);
        Assert.Contains("_detailTarget = row;", ui);
        var queued = ui.IndexOf("_buySelectionQueued = true;", StringComparison.Ordinal);
        var disabled = ui.IndexOf("SaveDetailButton.IsEnabled = false;", queued, StringComparison.Ordinal);
        var callback = ui.IndexOf("Dispatcher.BeginInvoke", queued, StringComparison.Ordinal);
        Assert.True(queued >= 0 && disabled > queued && callback > disabled);
        var scope = Source("ProcurementPane.CommandScope.cs");
        Assert.Contains("!_buySelectionQueued && ReferenceEquals(_detailTarget, row)", scope);
        Assert.Contains("ReferenceEquals(SelectedHistoryRow(), row) && CurrentBuyingRow(row)", scope);
        var command = Source("ProcurementPane.Navigation.cs");
        var start = command.IndexOf("private async void ProcurementSaveDetails_Click", StringComparison.Ordinal);
        var initial = command.IndexOf("!CurrentDetailTarget(row)", start, StringComparison.Ordinal);
        var capture = command.IndexOf("ReplacementDetail.Text.Trim()", start, StringComparison.Ordinal);
        var recheck = command.IndexOf("!CurrentDetailTarget(row)", capture, StringComparison.Ordinal);
        var write = command.IndexOf("operation.BeginWrite()", capture, StringComparison.Ordinal);
        Assert.True(start >= 0 && initial > start && capture > initial && recheck > capture && write > recheck);
    }

    [Fact]
    public void ProcurementSelectionWriteButtonsRequireWritableMaterialSelection()
    {
        var ui = Source("ProcurementPane.xaml.cs");
        Assert.Contains("_snapshotCanWrite && _buyCellSession is null && CurrentBuyingSelection(selected)", ui);
        Assert.Contains("ProcurementSupplierButton.IsEnabled = canChangeSelection", ui);
        Assert.Contains("ProcurementStatusButton.IsEnabled = canChangeSelection", ui);
    }

    [Fact]
    public void ShipmentSelectedRowMustBelongToActualFilteredView()
    {
        var ui = Source("ShipmentsPane.xaml.cs");
        Assert.Contains("RowVisible(row) && _rows.Contains(row) && LinesGrid.Items.Contains(row)", ui);
        Assert.Contains("LinesGrid.Items.OfType<ShipmentPreviewRow>().ToHashSet(ReferenceEqualityComparer.Instance)", ui);
        Assert.Contains("rows.Contains(row) && visible.Contains(row) && RowVisible(row)", ui);
    }

    [Fact]
    public void FixedEditModeCannotOpenForSupersededGeneration()
    {
        var ui = Source("ShipmentsPane.xaml.cs");
        var start = ui.IndexOf("private async void EditFixed_Click", StringComparison.Ordinal);
        var capture = ui.IndexOf("var generation = _loadGeneration;", start, StringComparison.Ordinal);
        var guard = ui.IndexOf("generation != _loadGeneration", capture, StringComparison.Ordinal);
        var enter = ui.IndexOf("_editingFixedId = current.Id;", capture, StringComparison.Ordinal);
        Assert.True(start >= 0 && capture > start && guard > capture && enter > guard);
    }
}
