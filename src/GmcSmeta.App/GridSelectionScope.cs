using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

/// <summary>Project a cell selection to its distinct model rows without
/// converting an invalid/partial selection into permission to operate on all rows.
/// Native DataGrid owns rectangular selection, navigation and clipboard.</summary>
internal static class GridSelectionScope
{
    internal static bool HasSelection(DataGrid grid) =>
        grid.SelectedItems.Count != 0 || grid.SelectedCells.Count != 0;

    internal static object[] Rows(DataGrid grid, DataGridColumn? onlyColumn = null)
    {
        if (grid.SelectionUnit == DataGridSelectionUnit.FullRow && onlyColumn is null)
            return grid.SelectedItems.Cast<object>().ToArray();

        var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToHashSet();
        var rows = new List<object>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var cell in grid.SelectedCells)
        {
            if (!cell.IsValid || cell.Column is null || !columns.Contains(cell.Column))
                return [];
            if (onlyColumn is not null && cell.Column != onlyColumn) continue;
            if (seen.Add(cell.Item)) rows.Add(cell.Item);
        }
        // Validate current membership once per distinct row, not once per cell.
        if (rows.Count <= 32)
            return rows.All(grid.Items.Contains) ? rows.ToArray() : [];
        var current = grid.Items.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance);
        return rows.All(current.Contains) ? rows.ToArray() : [];
    }

    internal static bool ContainsCell(DataGrid grid, DataGridCellInfo cell) =>
        cell.IsValid && cell.Column is { Visibility: Visibility.Visible } &&
        grid.Columns.Contains(cell.Column) && grid.Items.Contains(cell.Item) &&
        grid.SelectedCells.Contains(cell);

    internal static bool SelectSingleCell(DataGrid grid, DataGridCellInfo cell)
    {
        if (!cell.IsValid || cell.Column is not { Visibility: Visibility.Visible } ||
            !grid.Columns.Contains(cell.Column) || !grid.Items.Contains(cell.Item)) return false;
        // Never discard an active, uncommittable editor to retarget a command.
        if (!grid.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !grid.CommitEdit(DataGridEditingUnit.Row, true)) return false;
        if (!grid.Items.Contains(cell.Item) || !grid.Columns.Contains(cell.Column)) return false;
        grid.UnselectAllCells();
        grid.CurrentCell = cell;
        if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
        return ContainsCell(grid, cell);
    }

    internal static bool RestoreCell(DataGrid grid, object item, DataGridColumn column)
    {
        if (column.Visibility != Visibility.Visible || !grid.Columns.Contains(column)) return false;
        var cell = new DataGridCellInfo(item, column);
        if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
        return true;
    }
}
