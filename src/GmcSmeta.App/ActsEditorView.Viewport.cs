using System.Collections.ObjectModel;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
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

    private sealed class ActGridOpening(long generation, SqlServerActs.ActSheetData sheet, SqlWriteFeedCursor cursor)
    {
        internal readonly long Generation = generation;
        internal readonly SqlServerActs.ActSheetData Sheet = sheet;
        internal readonly SqlWriteFeedCursor Cursor = cursor;
        internal readonly Stack<Action> Undo = new();
        internal ObservableCollection<KsRowVm>? Source;
        internal bool Retain, Closing;
    }

    private ActGridOpening? _openingGrid;

    private void ClearOpeningActRows()
    {
        if (_openingGrid is not { Closing: false } opening) return;
        opening.Closing = true;
        try
        {
            if (!opening.Retain && _sheet is null)
            {
                EditorRoot.Visibility = Visibility.Collapsed;
                EditorRoot.IsEnabled = false;
                if (_loadingAct) ActLoadingPanel.Visibility = Visibility.Visible;
            }
            while (opening.Undo.TryPop(out var release)) release();
        }
        finally { _openingGrid = null; }
    }

    internal void CompleteOpeningActRows(long generation, SqlServerActs.ActSheetData? sheet, SqlWriteFeedCursor? cursor,
        ObservableCollection<KsRowVm>? source)
    {
        if (_openingGrid is not { } opening || opening.Generation != generation) return;
        opening.Retain = ReferenceEquals(opening.Sheet, sheet) && ReferenceEquals(opening.Cursor, cursor) &&
            source is not null && ReferenceEquals(opening.Source, source) && ReferenceEquals(source, ActGrid.ItemsSource);
        ClearOpeningActRows();
    }

    internal async Task<ObservableCollection<KsRowVm>?> OfferActGridAsync(long generation,
        SqlServerActs.ActSheetData sheet, SqlWriteFeedCursor cursor, KsRowVm[] prefix,
        Func<bool> current, Func<bool> visitCurrent, Func<Task<IReadOnlyList<KsRowVm>>> complete)
    {
        if (prefix.Length == 0 || !current() || ActGrid.ItemsSource is not null || _openingGrid is not null) return null;
        // Only the real table is interactive. The chrome still represents an unpublished
        // act: neither display old labels/tiles nor allow commands through the parent.
        var chrome = EditorRoot.Children.Cast<UIElement>().Where(child => !ReferenceEquals(child, ActGrid)).ToArray();
        if (chrome.Any(child => child.ReadLocalValue(IsEnabledProperty) != DependencyProperty.UnsetValue)) return null;
        var opening = _openingGrid = new ActGridOpening(generation, sheet, cursor);
        bool Active() => ReferenceEquals(opening, _openingGrid) && !opening.Closing;
        try
        {
            foreach (var child in chrome)
            {
                if (!Active()) return null;
                var wasVisible = child.Visibility == Visibility.Visible;
                opening.Undo.Push(() =>
                {
                    if (wasVisible && child.Visibility == Visibility.Hidden) child.SetCurrentValue(VisibilityProperty, Visibility.Visible);
                    child.ClearValue(IsEnabledProperty);
                });
                child.SetCurrentValue(IsEnabledProperty, false);
                if (!Active()) return null;
                if (wasVisible) child.SetCurrentValue(VisibilityProperty, Visibility.Hidden);
            }
            if (!Active()) return null;
            var readOnly = ActGrid.IsReadOnly;
            var sort = ActGrid.CanUserSortColumns;
            opening.Undo.Push(() =>
            {
                ActGrid.SetCurrentValue(DataGrid.IsReadOnlyProperty, readOnly);
                ActGrid.SetCurrentValue(DataGrid.CanUserSortColumnsProperty, sort);
            });
            ActGrid.SetCurrentValue(DataGrid.IsReadOnlyProperty, true);
            if (!Active()) return null;
            ActGrid.SetCurrentValue(DataGrid.CanUserSortColumnsProperty, false);
            if (!Active()) return null;
            EditorRoot.IsEnabled = true;
            async Task<IReadOnlyList<KsRowVm>> Complete()
            {
                opening.Source = (ObservableCollection<KsRowVm>)ActGrid.ItemsSource;
                if (Active() && current())
                {
                    EditorRoot.Visibility = Visibility.Visible;
                    if (!Active()) return await complete();
                    ActLoadingPanel.Visibility = Visibility.Collapsed;
                    if (!Active()) return await complete();
                    ActGrid.UpdateLayout();
                    // Before the first render, trim the cold upper bound to actual visible
                    // containers + four (including wrapped names / partial bottom row).
                    int shown = GridViewportOffsets.VisibleItems(ActGrid).Count();
                    if (!Active()) return await complete();
                    if (shown == 0 || !current() || ActScroll()?.VerticalOffset != 0) ClearOpeningActRows();
                    else while (Active() && opening.Source.Count > shown + 4)
                        opening.Source.RemoveAt(opening.Source.Count - 1);
                }
                return await complete();
            }
            if (await OpeningGridRows.Bind(ActGrid, prefix, () => Active() && current(), opening.Undo,
                Complete, () => opening.Retain, stillOwned: () => Active() && visitCurrent()))
                return opening.Source;
        }
        catch
        {
            if (Active()) ClearOpeningActRows();
            throw;
        }
        if (Active()) ClearOpeningActRows();
        return null;
    }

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
