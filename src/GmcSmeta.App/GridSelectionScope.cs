using GmcSmeta.Core.Domain;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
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
        // FullRow already exposes the ordered models. For small selections
        // keep the same exact live-row checks without making a second array.
        if (grid.SelectionUnit == DataGridSelectionUnit.FullRow && expected.Count <= 32)
        {
            var selected = grid.SelectedItems;
            if (selected.Count != expected.Count) return false;
            for (var i = 0; i < expected.Count; i++)
            {
                var row = expected[i];
                if (!ReferenceEquals(selected[i], row) || !IsCurrentRow(grid, row)) return false;
            }
            return true;
        }
        var current = Rows(grid);
        return current.Length == expected.Count &&
            current.SequenceEqual(expected, ReferenceEqualityComparer.Instance);
    }

    // Equality is not enough: a value-equal row from a previous projection must
    // never become the target of a command. Keep the bounded small-selection path.
    internal static bool IsCurrentRow(DataGrid grid, object item)
    {
        var items = grid.Items;
        int index = items.CurrentPosition;
        if ((uint)index < (uint)items.Count && ReferenceEquals(items[index], item)) return true;
        index = items.IndexOf(item);
        return index >= 0 && ReferenceEquals(items[index], item);
    }

    internal static bool IsSelectedRow(DataGrid grid, object item)
    {
        int index = grid.SelectedItems.IndexOf(item);
        return index >= 0 && ReferenceEquals(grid.SelectedItems[index], item);
    }

    private static bool AllCurrentRows(DataGrid grid, IReadOnlyCollection<object> rows)
    {
        if (rows.Count <= 32) return rows.All(row => IsCurrentRow(grid, row));
        return GridRowSequence.MissingReferences(grid.Items.Cast<object>(), rows) is null;
    }

    private static HashSet<object>? MissingCurrentRows(DataGrid grid, IReadOnlyCollection<object> rows) =>
        rows.Count <= 32 && rows.All(row => IsCurrentRow(grid, row)) ? null :
            GridRowSequence.MissingReferences(grid.Items.Cast<object>(), rows);

    internal static bool ContainsCell(DataGrid grid, DataGridCellInfo cell) =>
        IsCurrentVisibleCell(grid, cell) && grid.SelectedCells.Contains(cell);

    internal static bool IsCurrentVisibleCell(DataGrid grid, DataGridCellInfo cell)
    {
        if (!cell.IsValid || cell.Column is not { Visibility: Visibility.Visible } ||
            !grid.Columns.Contains(cell.Column)) return false;
        return IsCurrentRow(grid, cell.Item);
    }

    internal static bool SelectSingleRow(DataGrid grid, object item)
    {
        if (!IsCurrentRow(grid, item)) return false;
        if (IsSelectedRow(grid, item)) return true;

        // UnselectAll and SelectedItem notify synchronously. A new source,
        // refresh, edit or explicit selection from those events owns the grid.
        using var fence = new CellRestoreFence(grid, () => grid.IsLoaded && grid.IsVisible && grid.IsEnabled);
        if (!fence.IsCurrent) return false;
        grid.UnselectAll();
        if (!fence.IsCurrent || grid.SelectedItems.Count != 0 || !IsCurrentRow(grid, item)) return false;
        grid.SelectedItem = item;
        return fence.IsCurrent && grid.SelectedItems.Count == 1 &&
            IsCurrentRow(grid, item) && IsSelectedRow(grid, item);
    }

    internal static bool SelectSingleCell(DataGrid grid, DataGridCellInfo cell)
    {
        if (!IsCurrentVisibleCell(grid, cell)) return false;
        // Fence the original target before commit: synchronous edit callbacks
        // may reorder the same source while retaining the current row reference.
        using var fence = new CellRestoreFence(grid);
        // Never discard an active, uncommittable editor to retarget a command.
        if (!GridEditInteraction.TryCommitEditor(grid)) return false;
        if (!IsCurrentVisibleCell(grid, cell)) return false;
        if (!fence.IsCurrent) return false;
        grid.UnselectAllCells();
        if (!fence.IsCurrent || !IsCurrentVisibleCell(grid, cell)) return false;
        grid.CurrentCell = cell;
        if (!fence.IsCurrent || !IsCurrentVisibleCell(grid, cell)) return false;
        if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
        return fence.IsCurrent && ContainsCell(grid, cell);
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
        var missing = MissingCurrentRows(grid, wanted);
        return missing is null ? candidates : candidates.Where(cell => !missing.Contains(cell.Item)).ToArray();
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
        long? currentId, DataGridColumn? currentColumn, bool currentFirst = false) where T : class =>
        RestoreKeyedCellsAndCurrent(grid, visible, cells, identity,
            currentId.HasValue && currentColumn is not null ? (currentId.Value, currentColumn) : null,
            currentFirst);

    // Composite and string keys use exactly the same selection transaction as
    // numeric position IDs. The adapter can additionally fence its document.
    internal static T? RestoreKeyedCellsAndCurrent<T, TKey>(DataGrid grid, IEnumerable<T> visible,
        (TKey Id, DataGridColumn Column)[] cells, Func<T, TKey> identity,
        (TKey Id, DataGridColumn Column)? current, bool currentFirst = false,
        Func<bool>? isCurrent = null) where T : class where TKey : notnull =>
        RestoreKeyedCore(grid, visible, cells, identity, current, currentFirst, isCurrent);

    // With no external candidates, unique keys can only resolve to rows of this
    // exact ItemCollection. Its change fence remains active through selection.
    internal static T? RestoreKeyedCellsAndCurrent<T, TKey>(DataGrid grid,
        (TKey Id, DataGridColumn Column)[] cells, Func<T, TKey> identity,
        (TKey Id, DataGridColumn Column)? current, bool currentFirst = false,
        Func<bool>? isCurrent = null) where T : class where TKey : notnull =>
        RestoreKeyedCore(grid, null, cells, identity, current, currentFirst, isCurrent);

    private static T? RestoreKeyedCore<T, TKey>(DataGrid grid, IEnumerable<T>? visible,
        (TKey Id, DataGridColumn Column)[] cells, Func<T, TKey> identity,
        (TKey Id, DataGridColumn Column)? current, bool currentFirst, Func<bool>? isCurrent)
        where T : class where TKey : notnull
    {
        using var fence = new CellRestoreFence(grid, isCurrent);
        if (!fence.IsCurrent) return null;
        var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToHashSet();
        var wanted = cells.Where(cell => columns.Contains(cell.Column)).Select(cell => cell.Id).ToHashSet();
        if (current is { } active && columns.Contains(active.Column)) wanted.Add(active.Id);
        // FindUnique does not enumerate visible when no identities are requested.
        var rows = GridRestoreIdentity.FindUnique(visible ?? grid.Items.OfType<T>(), wanted, identity);
        T? RestoreAnchor() =>
            fence.IsCurrent && current is { } target && columns.Contains(target.Column) &&
            rows.TryGetValue(target.Id, out var row) &&
            RestoreCurrentCell(grid, row, target.Column) && fence.IsCurrent ? row : null;
        var anchor = currentFirst ? RestoreAnchor() : null;
        if (!ReplaceCells(grid, cells.Where(cell => rows.ContainsKey(cell.Id) && columns.Contains(cell.Column))
            .Select(cell => new DataGridCellInfo(rows[cell.Id], cell.Column)), fence, targetsValidated: visible is null)) return null;
        return currentFirst ? anchor : RestoreAnchor();
    }

    internal static bool SelectRows<T>(DataGrid grid, IEnumerable<T> selection) where T : class
    {
        var rows = selection.Distinct(ReferenceEqualityComparer.Instance).ToArray();
        if (rows.Length == 0 || !GridEditInteraction.TryCommitEditor(grid)) return false;
        using var fence = new CellRestoreFence(grid);
        var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToArray();
        if (columns.Length == 0 || MissingCurrentRows(grid, rows) is not null) return false;
        return ReplaceCells(grid, rows.SelectMany(row => columns.Select(column => new DataGridCellInfo(row, column))),
            fence, targetsValidated: true);
    }

    // Detached paste already knows the exact row instances. Use the same
    // fence for its keyboard anchor and selection diff instead of clearing a
    // newer view's selection from an abandoned callback.
    internal static void ReplaceResolvedCellsAndCurrent(DataGrid grid, IEnumerable<DataGridCellInfo> cells,
        DataGridCellInfo current, Func<bool> isCurrent) =>
        TryReplaceResolvedCellsAndCurrent(grid, cells, current, isCurrent);

    // Semantic-key tables may already have the unique live targets for both
    // selection and viewport. Preserve the same exact selection replacement
    // as RestoreKeyedCore, without resolving those keys a second time.
    internal static bool TryReplaceResolvedCellsAndCurrent(DataGrid grid, IEnumerable<DataGridCellInfo> cells,
        DataGridCellInfo? current, Func<bool> isCurrent, DataGridCellInfo? rejectedCurrent = null)
    {
        using var fence = new CellRestoreFence(grid, isCurrent);
        if (!fence.IsCurrent) return false;
        if (current is { } anchor && !RestoreCurrentCell(grid, anchor.Item, anchor.Column)) return false;
        if (current is not null || rejectedCurrent is not { } rejected) return ReplaceCells(grid, cells, fence);

        // WPF can retain a valid-looking CurrentCell pointing at a retired
        // nonmember after replacing ItemsSource. Only the exact rejected old
        // cell is eligible for retirement. A newer current or a retained row
        // must keep its selection and viewport, even if its key was ambiguous.
        bool IsRejected(DataGridCellInfo cell) => cell.IsValid &&
            ReferenceEquals(cell.Item, rejected.Item) && ReferenceEquals(cell.Column, rejected.Column);
        bool RetainedItem() => grid.Items.Cast<object>().Any(item => ReferenceEquals(item, rejected.Item));
        bool rejectedAbsent = !RetainedItem();
        bool MutationCurrent() => !grid.CurrentCell.IsValid || rejectedAbsent && IsRejected(grid.CurrentCell);
        var before = grid.CurrentCell;
        if (before.IsValid && (!IsRejected(before) || !rejectedAbsent)) return false;
        if (!fence.IsCurrent) return false;
        if (before.IsValid != grid.CurrentCell.IsValid || before.IsValid && !IsRejected(grid.CurrentCell)) return false;
        // A same-source selection callback can choose a newer current after
        // the first removal. The source fence is still valid, but the next
        // removal would overwrite that new selection. Check the rare old
        // anchor permission at each mutation, after the owner callback.
        if (!ReplaceCells(grid, cells, fence, mutationCurrent: MutationCurrent) || !fence.IsCurrent || !MutationCurrent()) return false;

        // Selection callbacks can establish a different current cell. Do not
        // clear it or resume the retired viewport. Scan by reference (not
        // IndexOf/equality, or column visibility) only on this rare path.
        if (!grid.CurrentCell.IsValid) return true;
        if (!IsRejected(grid.CurrentCell) || RetainedItem() || !fence.IsCurrent) return false;
        if (!grid.CurrentCell.IsValid) return true;
        if (!IsRejected(grid.CurrentCell)) return false;
        grid.CurrentCell = default;
        return fence.IsCurrent && !grid.CurrentCell.IsValid;
    }

    private sealed class CellReferenceComparer : IEqualityComparer<DataGridCellInfo>
    {
        internal static readonly CellReferenceComparer Instance = new();
        public bool Equals(DataGridCellInfo a, DataGridCellInfo b) =>
            ReferenceEquals(a.Item, b.Item) && ReferenceEquals(a.Column, b.Column);
        public int GetHashCode(DataGridCellInfo cell) => HashCode.Combine(
            cell.Item is { } row ? RuntimeHelpers.GetHashCode(row) : 0,
            cell.Column is { } column ? RuntimeHelpers.GetHashCode(column) : 0);
    }

    // SelectedCellsChanged is synchronous and may rebind, refresh or replace
    // columns. An exact-source check alone does not detect a same-source reset.
    private sealed class CellRestoreFence : IDisposable
    {
        private readonly DataGrid _grid;
        private readonly object? _source;
        private readonly INotifyCollectionChanged _items;
        private readonly Func<bool>? _isCurrent;
        private bool _changed;

        internal CellRestoreFence(DataGrid grid, Func<bool>? isCurrent = null)
        {
            _grid = grid;
            _isCurrent = isCurrent;
            _source = grid.ItemsSource;
            _items = (INotifyCollectionChanged)grid.Items;
            _items.CollectionChanged += Changed;
            grid.Columns.CollectionChanged += Changed;
        }

        // A caller's ownership check can run UI callbacks itself. Do not let
        // a result sampled before that check authorize mutation of its new view.
        internal bool IsCurrent => OwnsSource && _isCurrent?.Invoke() != false &&
            OwnsSource && !GridEditInteraction.HasLayoutBlockingEdit(_grid) && OwnsSource;

        private bool OwnsSource => !_changed && ReferenceEquals(_grid.ItemsSource, _source);
        private void Changed(object? sender, NotifyCollectionChangedEventArgs e) => _changed = true;
        public void Dispose()
        {
            _items.CollectionChanged -= Changed;
            _grid.Columns.CollectionChanged -= Changed;
        }
    }

    private static bool ReplaceCells(DataGrid grid, IEnumerable<DataGridCellInfo> cells,
        CellRestoreFence fence, bool targetsValidated = false, Func<bool>? mutationCurrent = null)
    {
        if (!fence.IsCurrent) return false;
        if (mutationCurrent?.Invoke() == false) return false;
        var columns = grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToHashSet();
        var desired = cells.Where(cell => cell.IsValid && columns.Contains(cell.Column))
            .ToHashSet(CellReferenceComparer.Instance);
        if (!targetsValidated)
        {
            // Validate distinct row instances once, not once per cell.
            var wanted = desired.Select(cell => cell.Item).ToHashSet(ReferenceEqualityComparer.Instance);
            if (MissingCurrentRows(grid, wanted) is { } missing)
                desired.RemoveWhere(cell => missing.Contains(cell.Item));
        }
        if (!fence.IsCurrent) return false;
        if (mutationCurrent?.Invoke() == false) return false;
        var before = grid.SelectedCells.ToHashSet(CellReferenceComparer.Instance);
        foreach (var cell in before)
        {
            if (!fence.IsCurrent) return false;
            if (mutationCurrent?.Invoke() == false) return false;
            if (!desired.Contains(cell)) grid.SelectedCells.Remove(cell);
        }
        foreach (var cell in desired)
        {
            if (!fence.IsCurrent) return false;
            if (mutationCurrent?.Invoke() == false) return false;
            if (cell.Column.Visibility == Visibility.Visible && !before.Contains(cell))
                grid.SelectedCells.Add(cell);
        }
        return fence.IsCurrent && mutationCurrent?.Invoke() != false;
    }

    // CurrentCellChanged and SelectionChanged are synchronous. Keep both
    // phases under the same fence, even if the collection instance is reused.
    // An abandoned restore must not authorize the caller's later scroll.
    internal static bool RestoreResolvedCells(DataGrid grid, IEnumerable<DataGridCellInfo> cells,
        Func<bool> isCurrent, DataGridCellInfo? current = null, bool currentFirst = false)
    {
        using var fence = new CellRestoreFence(grid, isCurrent);
        if (!fence.IsCurrent) return false;
        void RestoreAnchor()
        {
            if (current is { } anchor &&
                (!ReferenceEquals(grid.CurrentCell.Item, anchor.Item) ||
                    !ReferenceEquals(grid.CurrentCell.Column, anchor.Column)))
                RestoreCurrentCell(grid, anchor.Item, anchor.Column);
        }
        if (currentFirst) RestoreAnchor();
        if (!fence.IsCurrent) return false;
        var columns = grid.Columns.Where(column => column.Visibility == Visibility.Visible).ToHashSet();
        var candidates = cells.Where(cell => cell.IsValid && columns.Contains(cell.Column)).ToArray();
        // Validate distinct row references once. A large rectangular selection
        // must not call Items.IndexOf for every cell of the same row.
        var wanted = candidates.Select(cell => cell.Item).ToHashSet(ReferenceEqualityComparer.Instance);
        var missing = MissingCurrentRows(grid, wanted);
        foreach (var cell in candidates)
        {
            if (!fence.IsCurrent) return false;
            if (missing?.Contains(cell.Item) == true || cell.Column.Visibility != Visibility.Visible) continue;
            // A cell enumerated from SelectedCells remembers its old WPF row index.
            // Re-resolve the exact item after a filter/reset before querying or adding it.
            var live = new DataGridCellInfo(cell.Item, cell.Column);
            if (!grid.SelectedCells.Contains(live)) grid.SelectedCells.Add(live);
        }
        if (!fence.IsCurrent) return false;
        if (!currentFirst) RestoreAnchor();
        return fence.IsCurrent;
    }

    // Full-row tables already resolve semantic identities before rebind.
    // Reuse the same synchronous collection/column/owner fence and validate
    // live row references once, including large selected blocks.
    internal static bool RestoreResolvedRows<T>(DataGrid grid, IReadOnlyList<T> selected,
        T? primary, T? current, DataGridColumn? column, Func<bool> isCurrent) where T : class
    {
        using var fence = new CellRestoreFence(grid, isCurrent);
        if (!fence.IsCurrent) return false;
        var wanted = selected.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance);
        if (primary is not null) wanted.Add(primary);
        if (current is not null) wanted.Add(current);
        // This set belongs solely to the restore; preserve the small fast
        // path, then consume it rather than allocate a second reference set.
        var missing = wanted.Count <= 32 && wanted.All(row => IsCurrentRow(grid, row)) ? null :
            GridRowSequence.RemovePresentReferences(grid.Items.Cast<object>(), wanted);
        if (!fence.IsCurrent) return false;
        if (primary is not null && missing?.Contains(primary) != true &&
            !ReferenceEquals(grid.SelectedItem, primary))
            grid.SelectedItem = primary;
        foreach (var row in selected)
        {
            if (!fence.IsCurrent) return false;
            if (missing?.Contains(row) != true && !IsSelectedRow(grid, row))
                grid.SelectedItems.Add(row);
        }
        if (!fence.IsCurrent) return false;
        if (current is not null && missing?.Contains(current) != true &&
            (!ReferenceEquals(grid.CurrentCell.Item, current) || !ReferenceEquals(grid.CurrentCell.Column, column)))
            RestoreCurrentCell(grid, current, column);
        return fence.IsCurrent;
    }

    internal static bool RestoreCell(DataGrid grid, object item, DataGridColumn column)
    {
        var cell = new DataGridCellInfo(item, column);
        if (!IsCurrentVisibleCell(grid, cell)) return false;
        if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
        return true;
    }
}
