using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class CostSummaryPane
{
    // Group legacy IDs are identical. Use the complete membership and label,
    // never select a changed group or an ambiguous duplicate.
    private static string? CostViewKey(object? item) => item switch
    {
        CostSummaryPreviewRow { IsGroup: true } group => "g:" +
            group.Name.Length.ToString(CultureInfo.InvariantCulture) + ":" + group.Name + ":" +
            string.Join(",", group.MemberIds.OrderBy(id => id).Select(id => id.ToString(CultureInfo.InvariantCulture))),
        CostSummaryPreviewRow { Id: > 0 } row => "p:" + row.Id.ToString(CultureInfo.InvariantCulture),
        CostSummaryPreviewRow row => "x:" + row.Id.ToString(CultureInfo.InvariantCulture) + ":" + row.Name,
        SmrExpensePreviewRow row => "e:" + row.Id.ToString(CultureInfo.InvariantCulture),
        CostTotalsPreviewRow row => "t:" + row.Key,
        _ => null
    };

    // Preserve identities rather than indices. Never reselect an unrelated row
    // after deletion, filtering or group rebuild. Offscreen rows stay virtual.
    private void ReplaceCostRows(DataGrid grid, IEnumerable source)
    {
        if (ReferenceEquals(grid.ItemsSource, source)) return;
        var generation = _loadGeneration;
        var hadSource = grid.ItemsSource is not null;
        var selected = grid.SelectionUnit != DataGridSelectionUnit.Cell
            ? grid.SelectedItems.Cast<object>().Select(CostViewKey).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var selectedCells = grid.SelectionUnit == DataGridSelectionUnit.Cell
            ? GridSelectionScope.CaptureVisibleCells<object>(grid)
                .Select(cell => (Key: CostViewKey(cell.Item), Column: cell.Column))
                .Where(cell => cell.Key is not null).ToArray()
            : [];
        var wanted = selectedCells.Select(cell => cell.Key!).ToHashSet(StringComparer.Ordinal);
        wanted.UnionWith(selected);
        var current = grid.CurrentCell;
        var currentKey = GridSelectionScope.IsCurrentVisibleCell(grid, current) ? CostViewKey(current.Item) : null;
        var scroll = GridViewportOffsets.FindScrollViewer(grid);
        var vertical = scroll?.VerticalOffset ?? 0;
        var horizontal = scroll?.HorizontalOffset ?? 0;
        SummaryViewportAnchor.Row? top = null, active = null;
        if (scroll is not null && (!scroll.CanContentScroll ||
            VirtualizingPanel.GetScrollUnit(grid) == ScrollUnit.Pixel) &&
            GridViewportOffsets.FindViewport(scroll) is { } viewport)
        {
            foreach (var row in GridViewportOffsets.RealizedRows(viewport))
            {
                if (CostViewKey(row.Item) is not { } key || GridViewportOffsets.RowY(row, viewport, requireIntersection: true) is not { } y) continue;
                var anchor = new SummaryViewportAnchor.Row(key, y);
                if (top is null || y < top.Value.Y) top = anchor;
                if (key == currentKey && ReferenceEquals(row.Item, current.Item)) active = anchor;
            }
        }
        if (currentKey is not null) wanted.Add(currentKey);
        if (top is { } topRow) wanted.Add(topRow.Key);
        if (active is { } activeRow) wanted.Add(activeRow.Key);
        grid.ItemsSource = source;
        if (!hadSource || !IsCurrent()) return;

        bool IsCurrent()
        {
            if (!_attached || generation != _loadGeneration || !ReferenceEquals(grid.ItemsSource, source)) return false;
            return !GridEditInteraction.HasPendingEdit(grid) && !GridEditInteraction.HasActiveCellEditor(grid);
        }
        bool CanScroll() => grid.IsVisible && IsCurrent();
        // The same unique identities serve selection, current cell and pixel anchors.
        // In particular, expensive group keys need only one pass after rebind.
        var candidates = GridRestoreIdentity.FindUnique(grid.Items.Cast<object>(), wanted, item => CostViewKey(item)!);
        var anchorToRestore = SummaryViewportAnchor.Choose(active, top,
            candidates.Keys.ToHashSet(StringComparer.Ordinal));

        if (selected.Count > 0 || selectedCells.Length > 0 || currentKey is not null)
        {
            foreach (var (key, item) in candidates)
            {
                if (!IsCurrent()) return;
                if (selected.Contains(key) && !grid.SelectedItems.Contains(item)) grid.SelectedItems.Add(item);
            }
            foreach (var (key, selectedColumn) in selectedCells)
            {
                if (!IsCurrent()) return;
                if (key is null || !candidates.TryGetValue(key, out var item) ||
                    selectedColumn.Visibility != Visibility.Visible || !grid.Columns.Contains(selectedColumn)) continue;
                GridSelectionScope.RestoreCell(grid, item, selectedColumn);
            }
            if (!IsCurrent()) return;
            if (currentKey is not null && candidates.TryGetValue(currentKey, out var restored) &&
                current.Column is { Visibility: Visibility.Visible } column && grid.Columns.Contains(column))
            {
                GridSelectionScope.RestoreCurrentCell(grid, restored, column);
                // A former current cell alone is not consent to reselect a row.
                // Restore only the cells explicitly captured before replacement.
            }
        }

        // Guard delayed restoration against another reload, filter, or detach.
        if (CanScroll())
            grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!CanScroll() || GridViewportOffsets.FindScrollViewer(grid) is not { } target) return;
                target.ScrollToHorizontalOffset(horizontal);
                if (!CanScroll() || !ReferenceEquals(GridViewportOffsets.FindScrollViewer(grid), target)) return;
                target.ScrollToVerticalOffset(vertical);
                if (!CanScroll() || !ReferenceEquals(GridViewportOffsets.FindScrollViewer(grid), target)) return;
                if (anchorToRestore is not { } anchor ||
                    !candidates.TryGetValue(anchor.Key, out var item)) return;
                // ScrollIntoView realizes just the anchor, then correct its pixel
                // position. Recheck the source/generation after the layout pass.
                grid.ScrollIntoView(item);
                if (!CanScroll()) return;
                grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    if (!CanScroll() || GridViewportOffsets.FindScrollViewer(grid) is not { } updated ||
                        GridViewportOffsets.FindViewport(updated) is not { } updatedViewport ||
                        grid.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row ||
                        !ReferenceEquals(row.Item, item) || GridViewportOffsets.RowY(row, updatedViewport, requireIntersection: true) is not { } actualY)
                        return;
                    updated.ScrollToVerticalOffset(SummaryViewportAnchor.Offset(
                        updated.VerticalOffset, actualY, anchor.Y, updated.ScrollableHeight));
                    if (!CanScroll() || !ReferenceEquals(GridViewportOffsets.FindScrollViewer(grid), updated)) return;
                    updated.ScrollToHorizontalOffset(horizontal);
                }));
            }));
    }
}
