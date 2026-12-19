using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentFilterVisualSourceTests
{
    [Fact]
    public void SegmentsReuseExistingFilterAndRespectFixedShipment()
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
        var track = Named("RowFilter");
        Assert.Equal(p + "Border", track.Name);
        Assert.Equal("330", (string?)track.Attribute("MinWidth"));
        var radios = track.Descendants(p + "RadioButton").ToArray();
        Assert.Equal(3, radios.Length);
        Assert.Equal(new[] { "Все строки", "Можно выдать", "В ведомости" },
            radios.Select(e => (string?)e.Attribute("Content")).ToArray());
        Assert.All(radios, radio =>
        {
            Assert.Equal("{StaticResource Segment}", (string?)radio.Attribute("Style"));
            Assert.Equal("ShipmentSegment_Click", (string?)radio.Attribute("Click"));
            Assert.Null(radio.Attribute("GroupName"));
            Assert.Same(radios[0].Parent, radio.Parent);
        });
        Assert.Equal("RowFilter_Changed", (string?)Named("DocumentFilter").Attribute("SelectionChanged"));
        var code = File.ReadAllText(Path.Combine(app, "ShipmentsPane.xaml.cs"));
        Assert.Contains("var filter = EffectiveShipmentFilter;", code);
        Assert.Contains("if (filter == 2 && !row.InShipment) return false;", code);
        Assert.Contains("if (filter != 2 && DocumentFilter.SelectedItem", code);
        Assert.Contains("if (filter == 1 && !row.InShipment", code);
        Assert.Contains("return ShipmentSearchMatches(row);", code);
        Assert.Contains("_shipmentRowIndex ??= GridRowSequence.UniqueIndices(_rows, row => row.PositionId)", code);
        Assert.Equal(2, code.Split("_shipmentRowIndex = null;").Length - 1);
        Assert.Contains("GridSelectionScope.CaptureState<ShipmentPreviewRow>", code);
        var restore = code[code.IndexOf("private void RestoreGridState", StringComparison.Ordinal)..
            code.IndexOf("private void ApplyGroupState", StringComparison.Ordinal)];
        Assert.Contains("GridSelectionScope.RestoreKeyedCellsAndCurrent", restore);
        Assert.Contains("selection.Cells, row => row.PositionId,", restore);
        Assert.Contains("expectedView is not null && !ReferenceEquals(expectedView, view)", restore);
        Assert.Contains("attachment == _attachmentGeneration && shipmentId == _shipmentId", restore);
        Assert.Contains("ReferenceEquals(LinesGrid.ItemsSource, view) && ReadAdmissionCurrent", restore);
        Assert.Contains("!HasShipmentGridEdit()", restore);
        Assert.Contains("var selectionGeneration = _shipmentSelectionGeneration;", restore);
        Assert.Contains("selectionGeneration == _shipmentSelectionGeneration", restore);
        Assert.Contains("isCurrent: () => (scopedBindCurrent?.Invoke() ?? true) && CurrentView()", restore);
        Assert.Contains("if (!(scopedBindCurrent?.Invoke() ?? true) || !CurrentView()) return;\n        state.Viewport.RestoreDeferred(LinesGrid, CurrentView);", restore.Replace("\r\n", "\n"));
        Assert.True(restore.IndexOf("var generation = ++_viewportGeneration", StringComparison.Ordinal) <
            restore.IndexOf("GridSelectionScope.RestoreKeyedCellsAndCurrent", StringComparison.Ordinal));
        Assert.Contains("RestoreGridState(gridState, view, scopedBindCurrent);", code);
        Assert.Contains("RestoreGridState(state, view);", code);
        Assert.Contains("SystemGroup => _systemGroup ??=", code);
        Assert.Contains("!existingDocuments.SequenceEqual(documentOptions)", code);
        Assert.Contains("SyncShipmentFilter(hasShipment: false, canBrowse: false);", code);
        Assert.Contains("SyncShipmentFilter(hasShipment: true, canBrowse: CanBrowseShipmentRows);", code);
        var filters = File.ReadAllText(Path.Combine(app, "ShipmentsPane.Filters.cs"));
        Assert.Contains("Current?.Fixed == true && !IsEditingFixed ? 2 : _requestedRowFilter", filters);
        Assert.Contains("RowFilter.IsEnabled = hasShipment && canBrowse;", filters);
        Assert.Contains("RowFilterList.IsChecked = filter == 2;", filters);
        Assert.Contains("RefreshRowFilter();", filters);
        Assert.Contains("Current is { Fixed: false } draft && draft.Id == _shipmentId && ReadAdmissionCurrent", filters);
        Assert.Contains("!CanBrowseShipmentRows || !FilterOwnerCurrent", filters);
        Assert.Contains("CanStartRead && Current?.Id == _shipmentId", filters);
        Assert.Contains("ReferenceEquals(_objectSnapshot?.Cursor, _scopedShipmentCursor)", filters);
        Assert.Contains("DocumentFilter.Visibility = CanBrowseShipmentRows && documents.Count > 1", code);
        Assert.Contains("if (!FilterOwnerCurrent) return;", code);
        Assert.Contains("QtyColumn.IsReadOnly = !editable;", code);
        Assert.Contains("CanStartWrite => LegacyAdmissionCurrent", code);
        Assert.Contains("!_building && !_quantityBusy && !HasShipmentGridEdit()", code);
        Assert.Contains("if (HasShipmentGridEdit() || !ReferenceEquals(LinesGrid.ItemsSource, view)) return;", code);
        Assert.Contains("_shipmentSearch.Matches(RowSearch?.Text, row.Name, row.SystemLabel)", filters);
    }
}
