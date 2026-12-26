using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace GmcSmeta.App;

/// <summary>Resolve the actual row of a context-menu invocation, not a stale selection.
/// Full-row grids preserve a multi-selection only when the clicked row belongs to it.</summary>
internal static class ContextMenuTarget
{
    internal static bool IsKeyboardInvocation(ContextMenuEventArgs e) =>
        e.CursorLeft < 0 && e.CursorTop < 0;

    internal static void OpenRowMenu(FrameworkElement anchor, ContextMenuEventArgs e, ContextMenu menu)
    {
        e.Handled = true;
        if (!anchor.IsLoaded || !anchor.IsVisible || !anchor.IsEnabled || menu.Items.Count == 0) return;
        menu.PlacementTarget = anchor;
        menu.Placement = IsKeyboardInvocation(e)
            ? System.Windows.Controls.Primitives.PlacementMode.Bottom
            : System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    // Navigation uses explicit containers; data-bound trees select the header's model.
    // An inner control, another tree, or a stale selected item is not a keyboard target.
    internal static TreeViewItem? KeyboardTreeNode(TreeView tree)
    {
        if (!tree.IsKeyboardFocusWithin ||
            Keyboard.FocusedElement is not TreeViewItem { IsSelected: true, IsEnabled: true, IsVisible: true } item ||
            !(ReferenceEquals(tree.SelectedItem, item) || ReferenceEquals(tree.SelectedItem, item.Header)))
            return null;
        ItemsControl? owner = ItemsControl.ItemsControlFromItemContainer(item);
        while (owner is TreeViewItem parent)
            owner = ItemsControl.ItemsControlFromItemContainer(parent);
        return ReferenceEquals(owner, tree) ? item : null;
    }

    internal static bool MenuScopeCurrent<T>(DataGrid grid, IReadOnlyList<T> selection, T? hit)
        where T : class =>
        grid.IsLoaded && grid.IsVisible && grid.IsEnabled &&
        (hit is null || GridSelectionScope.IsCurrentRow(grid, hit)) &&
        GridSelectionScope.MatchesRows(grid, selection);

    /// <summary>The exact cell targeted by the invocation; no fallback for mouse clicks.</summary>
    internal static DataGridCellInfo TargetCell(DataGrid grid, ContextMenuEventArgs e)
    {
        if (!grid.IsEnabled) return default;
        if (IsKeyboardInvocation(e))
            return KeyboardCell(grid);
        return MouseCellAt(grid, Mouse.GetPosition(grid));
    }

    internal static DataGridCellInfo MouseCellAt(DataGrid grid, Point position)
    {
        if (!grid.IsEnabled) return default;
        for (DependencyObject? node = grid.InputHitTest(position) as DependencyObject;
             node is not null && node != grid;)
        {
            if (node is DataGridCell cell)
            {
                for (DependencyObject? owner = cell; owner is not null;)
                {
                    if (owner is DataGrid owningGrid)
                    {
                        if (!ReferenceEquals(owningGrid, grid)) return default;
                        var target = new DataGridCellInfo(cell);
                        return GridSelectionScope.IsCurrentVisibleCell(grid, target) ? target : default;
                    }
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

    // Only the focused row/cell or the grid itself can open a row menu.
    // Header, scrollbar, nested grid and editor focus must never reuse a stale
    // selected/current row. Compare container identity, not display text.
    private static bool OwnsKeyboardFocus(DataGrid grid)
    {
        if (!grid.IsKeyboardFocusWithin || GridEditInteraction.HasActiveCellEditor(grid)) return false;
        var focused = Keyboard.FocusedElement as DependencyObject;
        DataGridCell? focusedCell = null;
        DataGridRow? focusedRow = null;
        for (var node = focused; node is not null;)
        {
            if (node is DataGridCell cell) focusedCell ??= cell;
            if (node is DataGridRow row) focusedRow ??= row;
            if (node is DataGrid owner)
            {
                if (!ReferenceEquals(owner, grid)) return false;
                if (ReferenceEquals(focused, grid)) return true;
                if (focusedRow is null ||
                    ItemsControl.ItemsControlFromItemContainer(focusedRow) != grid ||
                    !ReferenceEquals(focusedRow.Item, grid.CurrentItem)) return false;
                return focusedCell is null ||
                    (!focusedCell.IsEditing &&
                     ReferenceEquals(focusedCell.Column, grid.CurrentCell.Column));
            }
            // In particular, focus on the section expander is not focus on its
            // number cell. Apply the same control boundary as typing/double-click.
            if (node is not DataGridRowHeader && GridEditInteraction.IsInteractiveCellPart(node)) return false;
            node = node is Visual || node is Visual3D
                ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    internal static DataGridCellInfo KeyboardCell(DataGrid grid)
    {
        var cell = grid.CurrentCell;
        return grid.IsEnabled && grid.IsKeyboardFocusWithin && OwnsKeyboardFocus(grid) && GridSelectionScope.IsCurrentVisibleCell(grid, cell) &&
            ReferenceEquals(cell.Item, grid.CurrentItem) &&
            (grid.SelectionUnit == DataGridSelectionUnit.Cell
                ? grid.SelectedCells.Contains(cell) : GridSelectionScope.IsSelectedRow(grid, cell.Item))
            ? cell : default;
    }

    internal static T? KeyboardRow<T>(DataGrid grid) where T : class =>
        grid.IsEnabled && grid.IsKeyboardFocusWithin && OwnsKeyboardFocus(grid) &&
        grid.CurrentItem is T current && GridSelectionScope.IsCurrentRow(grid, current) &&
        GridSelectionScope.IsSelectedRow(grid, current) ? current : null;

    // Cell grids preserve the exact selected rectangle on right-click within
    // it; a different cell becomes the sole target. Keyboard invocation may
    // only use the selected current cell.
    internal static T? SelectCellRow<T>(DataGrid grid, ContextMenuEventArgs e,
        DataGridCellInfo? captured = null) where T : class
    {
        if (!grid.IsEnabled || grid.SelectionUnit != DataGridSelectionUnit.Cell) return null;
        if (IsKeyboardInvocation(e))
        {
            var current = KeyboardCell(grid); // includes exact live row, column, focus and selection checks
            return current.IsValid && (captured is not { } expected ||
                ReferenceEquals(current.Item, expected.Item) && current.Equals(expected)) ? current.Item as T : null;
        }
        // A fresh hit is already checked by MouseCellAt. A supplied hit must
        // still belong to this projection; do not hit-test a second location.
        var cell = captured ?? MouseCellAt(grid, Mouse.GetPosition(grid));
        if (!cell.IsValid || cell.Item is not T item ||
            captured.HasValue && !GridSelectionScope.IsCurrentVisibleCell(grid, cell)) return null;
        return grid.SelectedCells.Contains(cell) || GridSelectionScope.SelectSingleCell(grid, cell) ? item : null;
    }

    internal static T? SelectRow<T>(DataGrid grid, ContextMenuEventArgs e) where T : class
    {
        if (!grid.IsEnabled) return null;
        if (IsKeyboardInvocation(e))
            return KeyboardRow<T>(grid);

        var point = Mouse.GetPosition(grid);
        for (DependencyObject? node = grid.InputHitTest(point) as DependencyObject;
             node is not null && node != grid;)
        {
            if (node is DataGridRow row)
            {
                if (ItemsControl.ItemsControlFromItemContainer(row) != grid || row.Item is not T item) return null;
                return GridSelectionScope.SelectSingleRow(grid, item) ? item : null;
            }
            node = node is Visual || node is Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        // Headers, scrollbar and empty background have no row target.
        return null;
    }
}
