using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private readonly record struct ViewportKey(string Connection, int Document, long Act);
    private readonly record struct RowKey(bool Section, long Id);
    private sealed record CellKey(RowKey Row, DataGridColumn Column);
    private sealed record ActViewport(double Vertical, double Horizontal, CellKey? Current, CellKey[] Selected,
        string Search, bool OnlyAct, bool OnlyRest);
    private readonly Dictionary<ViewportKey, ActViewport> _actViewports = new();
    private const int ViewportCapacity = 8;
    private const int SelectionCapacity = 4096;

    private static RowKey? ViewRowKey(object? item) => item switch
    {
        KsRowVm { IsSection: true, SystemId: > 0 } section => new(true, section.SystemId),
        KsRowVm { IsSection: false, PositionId: > 0 } position => new(false, position.PositionId),
        _ => null
    };

    private ScrollViewer? ActScroll() => GridViewportOffsets.FindScrollViewer(ActGrid);

    private void ClearActViewports() => _actViewports.Clear();

    private void RememberActViewport()
    {
        if (_loadingAct || _building || _sheet is null || _rows is null ||
            !ReferenceEquals(ActGrid.ItemsSource, _rows) || _actId <= 0 ||
            _publishedActId != _actId || _contractId <= 0 || !ActGrid.IsVisible) return;
        var key = new ViewportKey(_connectionString, _contractId, _actId);
        CellKey? Cell(DataGridCellInfo cell) => cell.IsValid &&
            cell.Column is { Visibility: Visibility.Visible } column &&
            ViewRowKey(cell.Item) is { } row ? new CellKey(row, column) : null;
        var current = GridSelectionScope.IsCurrentVisibleCell(ActGrid, ActGrid.CurrentCell)
            ? Cell(ActGrid.CurrentCell) : null;
        var selected = ActGrid.SelectedCells.Count <= SelectionCapacity
            ? GridSelectionScope.CaptureVisibleCells<KsRowVm>(ActGrid).Select(Cell).OfType<CellKey>().ToArray()
            : Array.Empty<CellKey>();
        var scroll = ActScroll();
        _actViewports.Remove(key);
        if (_actViewports.Count >= ViewportCapacity)
            _actViewports.Remove(_actViewports.Keys.First());
        _actViewports[key] = new ActViewport(scroll?.VerticalOffset ?? 0,
            scroll?.HorizontalOffset ?? 0, current, selected, SearchBox.Text,
            OnlyActToggle.IsChecked == true, OnlyRestToggle.IsChecked == true);
    }

    private void RestoreActViewport(long generation)
    {
        var key = new ViewportKey(_connectionString, _contractId, _actId);
        if (_rows is not { } source || !_actViewports.TryGetValue(key, out var saved)) return;
        var sheet = _sheet;
        bool SameFilter() => SearchBox.Text == saved.Search && (OnlyActToggle.IsChecked == true) == saved.OnlyAct &&
            (OnlyRestToggle.IsChecked == true) == saved.OnlyRest;
        bool IsCurrent() => generation == _actLoadGeneration && IsLoaded && ActGrid.IsVisible && SameFilter() &&
            _connectionString == key.Connection && _contractId == key.Document && _actId == key.Act &&
            _publishedActId == key.Act && ReferenceEquals(_sheet, sheet) && ReferenceEquals(_rows, source) &&
            ReferenceEquals(ActGrid.ItemsSource, source) && !GridEditInteraction.HasPendingEdit(ActGrid) &&
            GridEditInteraction.EditingCellContent(ActGrid) is null;
        if (!IsCurrent()) return;
        // Composite section/position IDs must remain separate even when equal
        // numerically. Share the guarded restoration used by other tables.
        GridSelectionScope.RestoreKeyedCellsAndCurrent(ActGrid,
            ActGrid.Items.OfType<KsRowVm>().Where(item => ViewRowKey(item).HasValue),
            saved.Selected.Select(cell => (cell.Row, cell.Column)).ToArray(),
            item => ViewRowKey(item)!.Value,
            saved.Current is { } active ? (active.Row, active.Column) : null,
            currentFirst: true, isCurrent: IsCurrent);

        if (IsCurrent())
            new GridViewportOffsets(saved.Vertical, saved.Horizontal).RestoreDeferred(ActGrid, IsCurrent);
    }
}
