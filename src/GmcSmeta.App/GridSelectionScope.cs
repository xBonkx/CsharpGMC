using GmcSmeta.Core.Domain;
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
        {
            var selected = grid.SelectedItems.Cast<object>().ToArray();
            return AllCurrentRows(grid, selected) ? selected : [];
        }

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
        return AllCurrentRows(grid, rows) ? rows.ToArray() : [];
    }

    // A captured command scope is ordered and reference-exact. A rejected
    // or mixed selection must not masquerade as an intentionally empty scope.
    internal static bool MatchesRows<T>(DataGrid grid, IReadOnlyList<T> expected) where T : class
    {
        if (expected.Count == 0) return !HasSelection(grid);
        var current = Rows(grid);
        return current.Length == expected.Count &&
            current.SequenceEqual(expected, ReferenceEqualityComparer.Instance);
    }

    // Equality is not enough: a value-equal row from a previous projection must
    // never become the target of a command. Keep the bounded small-selection path.
    internal static bool IsCurrentRow(DataGrid grid, object item)
    {
        int index = grid.Items.IndexOf(item);
        return index >= 0 && ReferenceEquals(grid.Items[index], item);
    }

    internal static bool IsSelectedRow(DataGrid grid, object item)
    {
        int index = grid.SelectedItems.IndexOf(item);
        return index >= 0 && ReferenceEquals(grid.SelectedItems[index], item);
    }

    private static bool AllCurrentRows(DataGrid grid, IReadOnlyCollection<object> rows)
    {
        if (rows.Count <= 32) return rows.All(row => IsCurrentRow(grid, row));
        var current = grid.Items.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance);
        return rows.All(current.Contains);
    }

    internal static bool ContainsCell(DataGrid grid, DataGridCellInfo cell) =>
        IsCurrentVisibleCell(grid, cell) && grid.SelectedCells.Contains(cell);

    internal static bool IsCurrentVisibleCell(DataGrid grid, DataGridCellInfo cell)
    {
        if (!cell.IsValid || cell.Column is not { Visibility: Visibility.Visible } ||
            !grid.Columns.Contains(cell.Column)) return false;
        return IsCurrentRow(grid, cell.Item);
    }

    internal static bool SelectSingleCell(DataGrid grid, DataGridCellInfo cell)
    {
        if (!IsCurrentVisibleCell(grid, cell)) return false;
        // Never discard an active, uncommittable editor to retarget a command.
        if (!GridEditInteraction.TryCommitEditor(grid)) return false;
        if (!IsCurrentVisibleCell(grid, cell)) return false;
        grid.UnselectAllCells();
        grid.CurrentCell = cell;
        if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
        return ContainsCell(grid, cell);
    }

    internal static object? Primary(DataGrid grid)
    {
        var rows = Rows(grid);
        return rows.FirstOrDefault(row => ReferenceEquals(row, grid.CurrentCell.Item)) ?? rows.FirstOrDefault();
    }

    internal static DataGridCellInfo[] CaptureVisibleCells<T>(DataGrid grid) where T : class
    {
        if (grid.SelectedCells.Count == 0) return [];
        var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToHashSet();
        var candidates = grid.SelectedCells.Where(cell => cell.IsValid && cell.Item is T &&
            columns.Contains(cell.Column)).ToArray();
        if (candidates.Length == 0) return candidates;

        // A rebind must never promote an old row into a new snapshot merely
        // because its semantic key is equal. Check each distinct row once;
        // for large rectangles scan the current rows once, not once per cell.
        var wanted = candidates.Select(cell => cell.Item).ToHashSet(ReferenceEqualityComparer.Instance);
        if (AllCurrentRows(grid, wanted)) return candidates;
        var current = grid.Items.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance);
        return candidates.Where(cell => current.Contains(cell.Item)).ToArray();
    }

    internal static (long Id, DataGridColumn Column)[] CaptureCells<T>(DataGrid grid, Func<T, long> identity)
        where T : class =>
        CaptureVisibleCells<T>(grid).Select(cell => (identity((T)cell.Item), cell.Column)).ToArray();

    // Preserve independent keyboard anchor and selected cells. Do not turn
    // an invalid/hidden/foreign current cell into a stable ID on rebind.
    internal sealed record CellState((long Id, DataGridColumn Column)[] Cells,
        long? CurrentId, DataGridColumn? Column);

    internal static CellState CaptureState<T>(DataGrid grid, Func<T, long> identity) where T : class
    {
        var cells = CaptureCells(grid, identity);
        var current = grid.CurrentCell;
        return current.Item is T row && IsCurrentVisibleCell(grid, current)
            ? new(cells, identity(row), current.Column) : new(cells, null, null);
    }

    internal static bool RestoreCurrentCell(DataGrid grid, object item, DataGridColumn? column)
    {
        if (column is null || !grid.Columns.Contains(column) || column.Visibility != Visibility.Visible ||
            !IsCurrentRow(grid, item)) return false;
        grid.CurrentCell = new DataGridCellInfo(item, column);
        return true;
    }

    // Match only unique identities in the new visible view. Preserve each
    // selected column, not just row IDs; never restore a hidden column.
    internal static void RestoreCells<T>(DataGrid grid, IEnumerable<T> visible,
        (long Id, DataGridColumn Column)[] cells, Func<T, long> identity) where T : class
    {
        RestoreCellsAndCurrent(grid, visible, cells, identity, null, null);
    }

    // One identity scan for both the selected cells and the keyboard anchor.
    // The adapter retains its existing current-before/after-selection order.
    internal static T? RestoreCellsAndCurrent<T>(DataGrid grid, IEnumerable<T> visible,
        (long Id, DataGridColumn Column)[] cells, Func<T, long> identity,
        long? currentId, DataGridColumn? currentColumn, bool currentFirst = false) where T : class
    {
        var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToHashSet();
        var restoreCurrent = currentId.HasValue && currentColumn is not null && columns.Contains(currentColumn);
        var wanted = cells.Where(cell => columns.Contains(cell.Column)).Select(cell => cell.Id).ToHashSet();
        if (restoreCurrent) wanted.Add(currentId!.Value);
        // FindUnique does not enumerate visible when no identities are requested.
        var rows = GridRestoreIdentity.FindUnique(visible, wanted, identity);
        T? RestoreAnchor() =>
            restoreCurrent && rows.TryGetValue(currentId!.Value, out var row) &&
            RestoreCurrentCell(grid, row, currentColumn) ? row : null;
        var anchor = currentFirst ? RestoreAnchor() : null;
        ReplaceCells(grid, cells.Where(cell => rows.ContainsKey(cell.Id) && columns.Contains(cell.Column))
            .Select(cell => new DataGridCellInfo(rows[cell.Id], cell.Column)));
        return currentFirst ? anchor : RestoreAnchor();
    }

    internal static bool SelectRows<T>(DataGrid grid, IEnumerable<T> selection) where T : class
    {
        var rows = selection.Distinct(ReferenceEqualityComparer.Instance).ToArray();
        if (rows.Length == 0 || !GridEditInteraction.TryCommitEditor(grid)) return false;
        var current = grid.Items.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance);
        var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToArray();
        if (columns.Length == 0 || rows.Any(row => !current.Contains(row))) return false;
        ReplaceCells(grid, rows.SelectMany(row => columns.Select(column => new DataGridCellInfo(row, column))));
        return true;
    }

    private static void ReplaceCells(DataGrid grid, IEnumerable<DataGridCellInfo> cells)
    {
        var desired = cells.ToHashSet();
        var before = grid.SelectedCells.ToHashSet();
        foreach (var cell in before)
            if (!desired.Contains(cell)) grid.SelectedCells.Remove(cell);
        foreach (var cell in desired)
            if (!before.Contains(cell)) grid.SelectedCells.Add(cell);
    }

    // Restore only the resolved live cells, without clearing other selection.
    // SelectionChanged can synchronously publish a new view or start an edit.
    // Recheck the caller's ownership before every cell and after the final one.
    internal static bool RestoreResolvedCells(DataGrid grid, IEnumerable<DataGridCellInfo> cells,
        Func<bool> isCurrent)
    {
        foreach (var cell in cells)
        {
            if (!isCurrent()) return false;
            if (cell.IsValid && cell.Column is not null)
                RestoreCell(grid, cell.Item, cell.Column);
        }
        return isCurrent();
    }

    internal static bool RestoreCell(DataGrid grid, object item, DataGridColumn column)
    {
        var cell = new DataGridCellInfo(item, column);
        if (!IsCurrentVisibleCell(grid, cell)) return false;
        if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
        return true;
    }
}
