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
    private sealed record KeyedAnchor(RowKey Row, double Y);
    private sealed record ActViewport(double Vertical, double Horizontal, CellKey? Current, CellKey[] Selected,
        string Search, bool OnlyAct, bool OnlyRest, KeyedAnchor? CurrentAnchor, KeyedAnchor? TopAnchor);
    private readonly Dictionary<ViewportKey, ActViewport> _actViewports = new();
    private const int ViewportCapacity = 8;
    private const int SelectionCapacity = 4096;

    private static RowKey? ViewRowKey(object? item) => item switch
    {
        KsRowVm { IsSection: true, SystemId: > 0 } section => new(true, section.SystemId),
        KsRowVm { IsSection: false, PositionId: > 0 } position => new(false, position.PositionId),
        _ => null
    };

    private sealed class ActGridOpening(long generation, SqlServerActs.ActSheetData sheet, SqlWriteFeedCursor cursor,
        Func<bool> visitCurrent)
    {
        internal readonly long Generation = generation;
        internal readonly SqlServerActs.ActSheetData Sheet = sheet;
        internal readonly SqlWriteFeedCursor Cursor = cursor;
        internal readonly Func<bool> VisitCurrent = visitCurrent;
        internal readonly Stack<Action> Undo = new();
        internal ObservableCollection<KsRowVm>? Source;
        internal bool Retain, Closing, Interacted;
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

    internal bool CompleteOpeningActRows(long generation, SqlServerActs.ActSheetData? sheet, SqlWriteFeedCursor? cursor,
        ObservableCollection<KsRowVm>? source)
    {
        if (_openingGrid is not { } opening || opening.Generation != generation) return false;
        opening.Retain = ReferenceEquals(opening.Sheet, sheet) && ReferenceEquals(opening.Cursor, cursor) &&
            source is not null && ReferenceEquals(opening.Source, source) && ReferenceEquals(source, ActGrid.ItemsSource);
        var keepLiveView = opening.Retain && opening.Interacted;
        ClearOpeningActRows();
        return keepLiveView;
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
        var opening = _openingGrid = new ActGridOpening(generation, sheet, cursor, visitCurrent);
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
                var source = opening.Source!;
                if (Active() && current())
                {
                    EditorRoot.Visibility = Visibility.Visible;
                    if (!Active()) return await complete();
                    ActLoadingPanel.Visibility = Visibility.Collapsed;
                    if (!Active()) return await complete();
                    if (!OpeningGridRows.TryTrimToViewport(ActGrid, source, () => Active() && current()) && Active())
                        ClearOpeningActRows();
                }
                return await complete();
            }
            if (await OpeningGridRows.Bind(ActGrid, prefix, () => Active() && current(), opening.Undo,
                Complete, () => opening.Retain, stillOwned: () => Active() && visitCurrent(),
                mounted: source => opening.Source = source, interacted: () => opening.Interacted = true))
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
        if (_building || _contractId <= 0 || !ActGrid.IsVisible || GridEditInteraction.HasLayoutBlockingEdit(ActGrid)) return;
        long act;
        // Switching away during a checked first frame must remember the
        // actual native act ID, not an earlier published/requested selection.
        if (_loadingAct && _sheet is null && _openingGrid is { Closing: false, Source: not null } opening &&
            opening.Generation == _actLoadGeneration && !opening.Cursor.IsPartial && opening.VisitCurrent() &&
            ReferenceEquals(ActGrid.ItemsSource, opening.Source) && ActGrid.IsReadOnly &&
            opening.Sheet.NativeOwner is { } native && native.Contract == _contractId && native.Act > 0)
            act = native.Act;
        else
        {
            if (_loadingAct || _sheet is null || _rows is null || !ReferenceEquals(ActGrid.ItemsSource, _rows) ||
                _actId <= 0 || _publishedActId != _actId) return;
            act = _actId;
        }
        var key = new ViewportKey(_connectionString, _contractId, act);
        CellKey? Cell(DataGridCellInfo cell) => cell.IsValid &&
            cell.Column is { Visibility: Visibility.Visible } column &&
            ViewRowKey(cell.Item) is { } row ? new CellKey(row, column) : null;
        var current = GridSelectionScope.IsCurrentVisibleCell(ActGrid, ActGrid.CurrentCell)
            ? Cell(ActGrid.CurrentCell) : null;
        var selected = ActGrid.SelectedCells.Count <= SelectionCapacity
            ? GridSelectionScope.CaptureVisibleCells<KsRowVm>(ActGrid).Select(Cell).OfType<CellKey>().ToArray()
            : Array.Empty<CellKey>();
        var offsets = GridViewportOffsets.Capture(ActGrid);
        var anchors = GridViewportOffsets.CaptureReferenceAnchors(ActGrid,
            current is not null ? ActGrid.CurrentCell.Item : null, item => ViewRowKey(item) is not null);
        static KeyedAnchor? Keyed(GridViewportOffsets.ReferenceAnchor? anchor) =>
            anchor is { } a && ViewRowKey(a.Item) is { } row ? new(row, a.Y) : null;
        _actViewports.Remove(key);
        if (_actViewports.Count >= ViewportCapacity)
            _actViewports.Remove(_actViewports.Keys.First());
        _actViewports[key] = new ActViewport(offsets?.Vertical ?? 0,
            offsets?.Horizontal ?? 0, current, selected, SearchBox.Text,
            OnlyActToggle.IsChecked == true, OnlyRestToggle.IsChecked == true,
            Keyed(anchors?.Current), Keyed(anchors?.Top));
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
        // Composite section/position IDs remain separate even when equal
        // numerically. One unique-key lookup serves selection and both anchors.
        var wanted = saved.Selected.Select(cell => cell.Row).ToHashSet();
        if (saved.Current is { } active) wanted.Add(active.Row);
        if (saved.CurrentAnchor is { } currentAnchor) wanted.Add(currentAnchor.Row);
        if (saved.TopAnchor is { } topAnchor) wanted.Add(topAnchor.Row);
        var byKey = GridRestoreIdentity.FindUnique(ActGrid.Items.OfType<KsRowVm>(), wanted,
            row => ViewRowKey(row) ?? default);
        DataGridCellInfo? current = saved.Current is { } cell && byKey.TryGetValue(cell.Row, out var item) &&
            cell.Column.Visibility == Visibility.Visible && ActGrid.Columns.Contains(cell.Column)
            ? new DataGridCellInfo(item, cell.Column) : null;
        if (!GridSelectionScope.TryReplaceResolvedCellsAndCurrent(ActGrid,
            saved.Selected.Where(selected => byKey.ContainsKey(selected.Row))
                .Select(selected => new DataGridCellInfo(byKey[selected.Row], selected.Column)),
            current, IsCurrent)) return;

        GridViewportOffsets.ReferenceAnchor? Resolve(KeyedAnchor? anchor) =>
            anchor is { } a && byKey.TryGetValue(a.Row, out var row) ? new(row, a.Y) : null;
        if (IsCurrent())
            new GridViewportOffsets(saved.Vertical, saved.Horizontal).RestoreReferenceAnchorDeferred(ActGrid,
                new(Resolve(saved.CurrentAnchor), Resolve(saved.TopAnchor)), IsCurrent);
    }
}
