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
        // A live filter hit is insufficient by itself: both the source slot and
        // attached DataGrid view must still contain the exact row instance.
        Assert.Contains("RowVisible(row) && GridRowSequence.ContainsIndexedReference(_rows,", ui);
        Assert.Contains("GridRowSequence.UniqueIndices(_rows, item => item.PositionId)", ui);
        Assert.Contains("CurrentShipmentSourceRow(row) && GridSelectionScope.IsCurrentRow(LinesGrid, row)", ui);
        Assert.Contains("selected.Count > 0 && GridSelectionScope.MatchesRows(LinesGrid, selected)", ui);
        Assert.Contains("selected.All(CurrentShipmentSourceRow)", ui);

        var selection = Source("GridSelectionScope.cs");
        var currentRow = selection[selection.IndexOf("internal static bool IsCurrentRow", StringComparison.Ordinal)..
            selection.IndexOf("internal static bool IsSelectedRow", StringComparison.Ordinal)];
        Assert.Contains("var items = grid.Items;", currentRow);
        Assert.Contains("int index = items.CurrentPosition;", currentRow);
        Assert.Contains("(uint)index < (uint)items.Count && ReferenceEquals(items[index], item)", currentRow);
        Assert.Contains("index = items.IndexOf(item);", currentRow);
        Assert.Contains("index >= 0 && ReferenceEquals(items[index], item)", currentRow);
        Assert.Contains("if (expected.Count == 0) return !HasSelection(grid);", selection);
        Assert.Contains("if (selected.Count != expected.Count) return false;", selection);
        Assert.Contains("!ReferenceEquals(selected[i], row) || !IsCurrentRow(grid, row)", selection);
        Assert.Contains("return AllCurrentRows(grid, selected) ? selected : [];", selection);
        Assert.Contains("return AllCurrentRows(grid, rows) ? rows.ToArray() : [];", selection);
        Assert.Contains("rows.All(row => IsCurrentRow(grid, row))", selection);
        Assert.Contains("GridRowSequence.MissingReferences(grid.Items.Cast<object>(), rows) is null", selection);
        Assert.Contains("var current = Rows(grid);", selection);
        Assert.Contains("current.Length == expected.Count &&", selection);
        Assert.Contains("current.SequenceEqual(expected, ReferenceEqualityComparer.Instance)", selection);

        var sequence = Source("GridRowSequence.cs");
        Assert.Contains("new HashSet<object>(wanted, ReferenceEqualityComparer.Instance)", sequence);
        Assert.Contains("if (missing.Remove(row) && missing.Count == 0) return null;", sequence);
        Assert.Contains("index is not null && index.Count == rows.Count &&", sequence);
        Assert.Contains("index.TryGetValue(identity(row), out var slot) &&", sequence);
        Assert.Contains("(uint)slot < (uint)rows.Count && ReferenceEquals(rows[slot], row)", sequence);

        Assert.Contains("targetCurrent: () => CurrentShipmentSelection(selected)", ui);
        Assert.Contains("targetCurrent: () => selected.Length > 0 ? CurrentShipmentSelection(selected)", ui);
        Assert.Contains("targetCurrent: () => CurrentShipmentRow(row)", ui);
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
