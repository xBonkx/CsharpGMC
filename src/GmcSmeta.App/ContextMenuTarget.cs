using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace GmcSmeta.App;

/// <summary>Resolve the actual row of a context-menu invocation, not a stale selection.
/// Full-row grids preserve a multi-selection only when the clicked row belongs to it.</summary>
internal static class ContextMenuTarget
{
    /// <summary>The exact cell targeted by the invocation; no fallback for mouse clicks.</summary>
    internal static DataGridCellInfo TargetCell(DataGrid grid, ContextMenuEventArgs e)
    {
        if (e.CursorLeft < 0 && e.CursorTop < 0)
        {
            var cell = grid.CurrentCell;
            return grid.IsEnabled && grid.IsKeyboardFocusWithin && cell.IsValid &&
                cell.Column is { Visibility: Visibility.Visible } &&
                ReferenceEquals(cell.Item, grid.CurrentItem) &&
                grid.Items.Contains(cell.Item) && (grid.SelectionUnit == DataGridSelectionUnit.Cell
                    ? GridSelectionScope.ContainsCell(grid, cell) : grid.SelectedItems.Contains(cell.Item)) &&
                grid.Columns.Contains(cell.Column) ? cell : default;
        }
        for (DependencyObject? node = grid.InputHitTest(Mouse.GetPosition(grid)) as DependencyObject;
             node is not null && node != grid;)
        {
            if (node is DataGridCell cell)
            {
                for (DependencyObject? owner = cell; owner is not null;)
                {
                    if (owner is DataGrid owningGrid)
                        return ReferenceEquals(owningGrid, grid) && cell.Column is { Visibility: Visibility.Visible }
                            ? new DataGridCellInfo(cell) : default;
                    owner = owner is Visual || owner is Visual3D
                        ? VisualTreeHelper.GetParent(owner) : LogicalTreeHelper.GetParent(owner);
                }
                return default;
            }
            node = node is Visual || node is Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return default;
    }

    // Cell grids preserve the exact selected rectangle on right-click within
    // it; a different cell becomes the sole target. Keyboard invocation may
    // only use the selected current cell.
    internal static T? SelectCellRow<T>(DataGrid grid, ContextMenuEventArgs e) where T : class
    {
        if (!grid.IsEnabled || grid.SelectionUnit != DataGridSelectionUnit.Cell) return null;
        if (e.CursorLeft < 0 && e.CursorTop < 0)
        {
            var current = TargetCell(grid, e);
            return current.IsValid ? current.Item as T : null;
        }
        var cell = TargetCell(grid, e);
        if (!cell.IsValid || cell.Item is not T item) return null;
        if (!GridSelectionScope.ContainsCell(grid, cell) && !GridSelectionScope.SelectSingleCell(grid, cell))
            return null;
        return item;
    }

    internal static T? SelectRow<T>(DataGrid grid, ContextMenuEventArgs e) where T : class
    {
        if (e.CursorLeft < 0 && e.CursorTop < 0)
            return grid.IsEnabled && grid.IsKeyboardFocusWithin &&
                grid.CurrentItem is T current && grid.Items.Contains(current) &&
                grid.SelectedItems.Contains(current) ? current : null;

        var point = Mouse.GetPosition(grid);
        for (DependencyObject? node = grid.InputHitTest(point) as DependencyObject;
             node is not null && node != grid;)
        {
            if (node is DataGridRow row)
            {
                if (ItemsControl.ItemsControlFromItemContainer(row) != grid ||
                    row.Item is not T item || !grid.Items.Contains(item)) return null;
                if (!grid.SelectedItems.Contains(item))
                {
                    grid.UnselectAll();
                    grid.SelectedItem = item;
                }
                return grid.SelectedItems.Contains(item) ? item : null;
            }
            node = node is Visual || node is Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        // Headers, scrollbar and empty background have no row target.
        return null;
    }
}
