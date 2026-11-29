using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>
/// Publish small authoritative replacements without resetting a normal estimate
/// grid. Only same-identity, same-order projections qualify; never mutate Source.
/// </summary>
internal static class EstimateGridRowUpdates
{
    private const int MaxReplacements = 32;

    internal static ObservableCollection<EditableEstimateRow> CreateSource(
        IEnumerable<EditableEstimateRow> rows) => new EstimateBatchRowCollection(rows);

    // WPF ListCollectionView does not support arbitrary range Remove/Replace
    // notifications. For large changes use one Reset on the existing source,
    // rather than thousands of events or a new ItemsSource/CollectionView.
    private sealed class EstimateBatchRowCollection(IEnumerable<EditableEstimateRow> rows)
        : ObservableCollection<EditableEstimateRow>(rows)
    {
        internal void ReplaceSnapshot(IReadOnlyList<EditableEstimateRow> next)
        {
            CheckReentrancy();
            var countChanged = Count != next.Count;
            Items.Clear();
            foreach (var row in next) Items.Add(row);
            if (countChanged) OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    internal static bool TryReplace(DataGrid grid, IReadOnlyList<EditableEstimateRow> next, bool allowSortKeyChange = false)
    {
        if (grid.ItemsSource is not ObservableCollection<EditableEstimateRow> existing ||
            existing.Count != next.Count || grid.Items.SortDescriptions.Count != 0 ||
            grid.Items.GroupDescriptions?.Count > 0 ||
            grid.Items is IEditableCollectionView { IsEditingItem: true } ||
            grid.SelectedItems.Count > MaxReplacements)
            return false;

        // Validate the entire sequence before touching the collection. A
        // change in membership, order, hierarchy or a large batch falls back
        // to the existing full rebind path.
        List<int>? changed = null;
        for (var i = 0; i < next.Count; i++)
        {
            var old = existing[i];
            var row = next[i];
            if (ReferenceEquals(old, row)) continue;
            if (!SameIdentity(old, row, allowSortKeyChange)) return false;
            changed ??= new List<int>();
            changed.Add(i);
            if (changed.Count > MaxReplacements) return false;
        }
        if (changed is null) return true;

        var replacements = changed.ToDictionary(i => existing[i], i => next[i]);
        EditableEstimateRow Map(EditableEstimateRow row) =>
            replacements.TryGetValue(row, out var updated) ? updated : row;

        var selection = grid.SelectedItems.OfType<EditableEstimateRow>().Select(Map).ToArray();
        var current = grid.CurrentCell;
        var currentRow = current.IsValid && current.Item is EditableEstimateRow item ? Map(item) : null;
        foreach (var i in changed)
            existing[i] = next[i]; // NotifyCollectionChangedAction.Replace, never Reset.

        // WPF may drop selected/current items when their model is replaced.
        // Restore only the lost selection and retain the original column.
        foreach (var row in selection)
            if (!grid.SelectedItems.Contains(row)) grid.SelectedItems.Add(row);
        if (currentRow is not null && current.Column is not null &&
            (!ReferenceEquals(grid.CurrentCell.Item, currentRow) ||
             !ReferenceEquals(grid.CurrentCell.Column, current.Column)))
            grid.CurrentCell = new DataGridCellInfo(currentRow, current.Column);
        return true;
    }

    // A small optimistic deletion is a collection delta, not an ItemsSource reset.
    // Validate the entire target sequence before emitting any WPF notifications.
    internal static bool TryRemove(DataGrid grid, IReadOnlyList<EditableEstimateRow> next)
    {
        if (grid.ItemsSource is not ObservableCollection<EditableEstimateRow> existing ||
            existing.Count <= next.Count || existing.Count - next.Count > MaxReplacements ||
            grid.Items.SortDescriptions.Count != 0 || grid.Items.GroupDescriptions?.Count > 0 ||
            grid.Items is IEditableCollectionView { IsEditingItem: true }) return false;
        var remove = new List<int>();
        var replace = new List<(int Index, EditableEstimateRow Row)>();
        var j = 0;
        for (var i = 0; i < existing.Count; i++)
        {
            var row = existing[i];
            if (j < next.Count && (ReferenceEquals(row, next[j]) || SameIdentity(row, next[j])))
            {
                if (!ReferenceEquals(row, next[j])) replace.Add((i, next[j]));
                j++;
            }
            else remove.Add(i);
            if (remove.Count + replace.Count > MaxReplacements) return false;
        }
        if (j != next.Count) return false;
        var primary = grid.SelectedItem as EditableEstimateRow;
        var primaryIndex = primary is null ? -1 : existing.IndexOf(primary);
        var current = grid.CurrentCell;
        var selection = grid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        var targets = EstimateSelectionRestore.Find(next, selection, primary,
            current.IsValid ? current.Item as EditableEstimateRow : null);
        var neighbor = primaryIndex >= 0 && targets.Primary is null && targets.Selected.Length == 0
            ? NeighborAfterRemoval(existing, next, primaryIndex) : null;
        foreach (var (index, row) in replace) existing[index] = row;
        for (var i = remove.Count - 1; i >= 0; i--) existing.RemoveAt(remove[i]);
        RestoreDeleteSelection(grid, targets, neighbor, current.Column);
        return true;
    }

    /// <summary>Restore stable identities on full rebind, not temporary
    /// sort keys or recycled virtual row numbers. Bound restoration work
    /// for very large selections to the primary row.</summary>
    internal static void PublishFull(DataGrid grid, List<EditableEstimateRow> next, bool observable = true,
        bool preserveViewport = false, bool selectNeighbor = false, bool reuseSource = false,
        bool preserveAllSelection = false)
    {
        var scroll = preserveViewport ? FindScrollViewer(grid) : null;
        var vertical = scroll?.VerticalOffset ?? 0;
        var horizontal = scroll?.HorizontalOffset ?? 0;
        var primary = grid.SelectedItem as EditableEstimateRow;
        var previousCell = grid.CurrentCell;
        var current = previousCell.IsValid ? previousCell.Item as EditableEstimateRow : null;
        var selection = grid.SelectedItems.Count <= (preserveAllSelection ? 10_000 : MaxReplacements)
            ? grid.SelectedItems.OfType<EditableEstimateRow>().ToArray()
            : primary is null ? Array.Empty<EditableEstimateRow>() : new[] { primary };

        var targets = EstimateSelectionRestore.Find(next, selection, primary, current);
        var oldRows = selectNeighbor ? grid.ItemsSource as IReadOnlyList<EditableEstimateRow> : null;
        var primaryIndex = selectNeighbor && primary is not null ? grid.Items.IndexOf(primary) : -1;
        var neighbor = oldRows is not null && primaryIndex >= 0 && targets.Primary is null && targets.Selected.Length == 0
            ? NeighborAfterRemoval(oldRows, next, primaryIndex) : null;
        if (reuseSource && grid.ItemsSource is EstimateBatchRowCollection batch &&
            grid.Items.SortDescriptions.Count == 0 && grid.Items.GroupDescriptions?.Count is not > 0 &&
            grid.Items.Filter is null &&
            grid.Items is not IEditableCollectionView { IsEditingItem: true } &&
            grid.Items is not IEditableCollectionView { IsAddingNew: true })
        {
            if (batch.SequenceEqual(next, ReferenceEqualityComparer.Instance)) return;
            batch.ReplaceSnapshot(next);
        }
        else
            grid.ItemsSource = observable ? CreateSource(next) : next;
        RestoreDeleteSelection(grid, targets, neighbor, previousCell.Column);
        if (scroll is not null)
        {
            scroll.ScrollToVerticalOffset(vertical);
            scroll.ScrollToHorizontalOffset(horizontal);
        }
    }

    // Prefer the next surviving row in the old visual order, then the
    // previous one. Never jump to the beginning of a large section.
    private static EditableEstimateRow? NeighborAfterRemoval(IReadOnlyList<EditableEstimateRow> previous,
        IReadOnlyList<EditableEstimateRow> next, int index)
    {
        var remaining = next.ToHashSet(ReferenceEqualityComparer.Instance);
        for (var i = index + 1; i < previous.Count; i++)
            if (remaining.Contains(previous[i])) return previous[i];
        for (var i = index - 1; i >= 0; i--)
            if (remaining.Contains(previous[i])) return previous[i];
        return next.Count == 0 ? null : next[Math.Min(index, next.Count - 1)];
    }

    private static void RestoreDeleteSelection(DataGrid grid, EstimateSelectionRestore.Result targets,
        EditableEstimateRow? neighbor, DataGridColumn? column)
    {
        if ((targets.Primary ?? neighbor) is { } primary && !ReferenceEquals(grid.SelectedItem, primary))
            grid.SelectedItem = primary;
        foreach (var row in targets.Selected)
            if (!grid.SelectedItems.Contains(row)) grid.SelectedItems.Add(row);
        if ((targets.Current ?? neighbor) is { } current && column is not null &&
            grid.Columns.Contains(column) && column.Visibility == Visibility.Visible)
            grid.CurrentCell = new DataGridCellInfo(current, column);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer scroll) return scroll;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }

    private static bool SameIdentity(EditableEstimateRow a, EditableEstimateRow b, bool allowSortKeyChange = false) =>
        !a.IsVirtual && !b.IsVirtual && a.Id == b.Id && (allowSortKeyChange || a.SortKey == b.SortKey) &&
        a.Kind == b.Kind && a.IsSub == b.IsSub && a.Level == b.Level && a.ParentSystemId == b.ParentSystemId &&
        a.Source.SystemId == b.Source.SystemId &&
        a.Source.ParentPositionId == b.Source.ParentPositionId &&
        a.IsAreaSummary == b.IsAreaSummary;
}
