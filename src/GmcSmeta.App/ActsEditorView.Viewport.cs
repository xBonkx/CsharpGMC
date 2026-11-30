using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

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

    private ScrollViewer? ActScroll() => ActGrid.Template?.FindName("DG_ScrollViewer", ActGrid) as ScrollViewer;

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
        var current = Cell(ActGrid.CurrentCell);
        var selected = ActGrid.SelectedCells.Count <= SelectionCapacity
            ? ActGrid.SelectedCells.Select(Cell).OfType<CellKey>().ToArray() : Array.Empty<CellKey>();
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
        bool SameFilter() => SearchBox.Text == saved.Search && (OnlyActToggle.IsChecked == true) == saved.OnlyAct &&
            (OnlyRestToggle.IsChecked == true) == saved.OnlyRest;
        if (!SameFilter()) return;
        // Restore only unique, still-visible identities. No selection is
        // inherited by a different act or a different position after deletion.
        var candidates = new Dictionary<RowKey, object>();
        var duplicates = new HashSet<RowKey>();
        var requested = saved.Selected.Select(c => c.Row).ToHashSet();
        if (saved.Current is { } current) requested.Add(current.Row);
        foreach (var item in ActGrid.Items)
        {
            if (ViewRowKey(item) is not { } row || !requested.Contains(row)) continue;
            if (!candidates.TryAdd(row, item)) duplicates.Add(row);
        }
        foreach (var row in duplicates) candidates.Remove(row);
        DataGridCellInfo? Resolve(CellKey cell) => candidates.TryGetValue(cell.Row, out var item) &&
            ActGrid.Columns.Contains(cell.Column) && cell.Column.Visibility == Visibility.Visible
            ? new DataGridCellInfo(item, cell.Column) : null;
        if (saved.Current is { } active && Resolve(active) is { } activeCell)
            ActGrid.CurrentCell = activeCell;
        ActGrid.SelectedCells.Clear();
        foreach (var cell in saved.Selected)
            if (Resolve(cell) is { } selected && !ActGrid.SelectedCells.Contains(selected))
                ActGrid.SelectedCells.Add(selected);

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (generation != _actLoadGeneration || !IsLoaded || !ActGrid.IsVisible || !SameFilter() ||
                _connectionString != key.Connection || _contractId != key.Document || _actId != key.Act ||
                !ReferenceEquals(ActGrid.ItemsSource, source) || ActScroll() is not { } scroll) return;
            scroll.ScrollToHorizontalOffset(saved.Horizontal);
            scroll.ScrollToVerticalOffset(saved.Vertical);
        }));
    }
}
