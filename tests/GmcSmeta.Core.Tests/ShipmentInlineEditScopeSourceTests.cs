namespace GmcSmeta.Core.Tests;

public sealed class ShipmentInlineEditScopeSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void QuantityEditRequiresOriginalShipmentRowAndRevision()
    {
        var source = Source("ShipmentsPane.xaml.cs");
        Assert.Contains("_quantityEditSnapshot = new(row, current.Id, _revision, _attachmentGeneration", source);
        Assert.Contains("!ReferenceEquals(original.Row, row)", source);
        Assert.Contains("original.ShipmentId != current.Id || original.Revision != _revision", source);
        Assert.Contains("original.Attachment != _attachmentGeneration || original.Generation != _loadGeneration", source);
        Assert.Contains("original.EditingFixedId != _editingFixedId", source);
        Assert.Contains("qty == original.RecordedQty", source);
        Assert.Contains("RowVisible(row) && GridRowSequence.ContainsIndexedReference(_rows,", source);
        Assert.Contains("GridSelectionScope.IsCurrentRow(LinesGrid, row)", source);
        Assert.Contains("selected.Count > 0 && GridSelectionScope.MatchesRows(LinesGrid, selected)", source);
        Assert.Contains("selected.All(CurrentShipmentSourceRow)", source);
    }

    [Fact]
    public void ShipmentQuantityAndBatchWritesUseDisplayedEvidenceAndFullReadbackAfterMerge()
    {
        var source = Source("ShipmentsPane.xaml.cs");
        Assert.Contains("WriteEvidence = new(row, line)", source);
        Assert.Contains("CaptureShipmentRowScope(current, selected)", source);
        Assert.Contains("CaptureShipmentRowScope(current, candidates.Where", source);
        Assert.Equal(2, source.Split("CaptureShipmentRowScope(current, new[] { row })").Length - 1);
        Assert.Contains("changedPositions is not null && !saved.MergedConcurrentChanges", source);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerShipments.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerShipments.cs"));
        Assert.Equal(3, db.Split("scope is not null && !MatchesRowWriteScope(").Length - 1);
        Assert.Contains("original.Candidate != candidate || original.Line != byId.GetValueOrDefault", db);
        Assert.Contains("positionIds.Chunk(MaxIncrementalRows)", db);
        Assert.Contains("ShipmentsOf(conn, scope.ObjectId, shipmentId, transaction: tx)", db);
        Assert.Contains("current with { Lines = 0 }", db);
    }

    [Fact]
    public void DetailEditorRespectsReadOnlySnapshot()
    {
        Assert.Contains("_snapshotCanWrite && _buyCellSession is null && row is not null && CurrentBuyingRow(row)", Source("ProcurementPane.xaml.cs"));
        Assert.Contains("SaveDetailButton.IsEnabled = _snapshotCanWrite && SelectedHistoryRow() is { } selected && CurrentDetailTarget(selected)", Source("ProcurementPane.Navigation.cs"));
    }
}
