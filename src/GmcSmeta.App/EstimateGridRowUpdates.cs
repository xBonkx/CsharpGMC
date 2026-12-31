using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows;
using GmcSmeta.Core;

namespace GmcSmeta.App;

/// <summary>
/// Publish small authoritative replacements without resetting a normal estimate
/// grid. Only same-identity, same-order projections qualify; never mutate Source.
/// </summary>
internal static class EstimateGridRowUpdates
{
    private const int MaxReplacements = 32;
    private sealed class PublicationVersion { internal long Value; }
    private static readonly ConditionalWeakTable<DataGrid, PublicationVersion> PublicationVersions = new();
    internal static long PublicationVersionFor(DataGrid grid) => PublicationVersions.GetValue(grid, static _ => new PublicationVersion()).Value;

    // A nested refresh can reuse the same collection, so its reference alone
    // is not sufficient. The weak per-grid version has no document lifetime.
    private static Func<bool> BeginSelectionPublication(DataGrid grid, object source)
    {
        var version = PublicationVersions.GetValue(grid, static _ => new PublicationVersion());
        var generation = ++version.Value;
        var loaded = grid.IsLoaded;
        var visible = grid.IsVisible;
        return () => version.Value == generation && ReferenceEquals(grid.ItemsSource, source) &&
            grid.IsLoaded == loaded && grid.IsVisible == visible &&
            !GridEditInteraction.HasLayoutBlockingEdit(grid);
    }

    internal static ObservableCollection<EditableEstimateRow> CreateSource(
        IEnumerable<EditableEstimateRow> rows) => new BatchRows<EditableEstimateRow>(rows);

    // WPF ListCollectionView does not support arbitrary range Remove/Replace
    // notifications. For large changes use one Reset on the existing source,
    // rather than thousands of events or a new ItemsSource/CollectionView.
    internal sealed class BatchRows<T>(IEnumerable<T> rows) : ObservableCollection<T>(rows)
    {
        internal void ReplaceSnapshot(IReadOnlyList<T> next)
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

    internal static bool TryReplace(DataGrid grid, IReadOnlyList<EditableEstimateRow> next, bool allowSortKeyChange = false) =>
        TryReplace(grid, next, out _, allowSortKeyChange);

    internal static bool TryReplace(DataGrid grid, IReadOnlyList<EditableEstimateRow> next,
        out bool attempted, bool allowSortKeyChange = false,bool allowSameGroupHeaders=false,
        (EditableEstimateRow Draft, EditableEstimateRow Native)? confirmedInsert=null)
    {
        attempted = false;
        if (grid.ItemsSource is not ObservableCollection<EditableEstimateRow> existing ||
            existing.Count != next.Count || grid.Items.SortDescriptions.Count != 0 ||
            grid.Items.GroupDescriptions?.Count > 0 || allowSameGroupHeaders && grid.Items.Filter is not null ||
            GridEditInteraction.HasLayoutBlockingEdit(grid))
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
            if (!(confirmedInsert is {} pair && ReferenceEquals(old,pair.Draft) && ReferenceEquals(row,pair.Native) &&
                old.IsPendingInsert && !row.IsVirtual && old.IsSystem==row.IsSystem) &&
                !SameIdentity(old, row, allowSortKeyChange) && !(allowSameGroupHeaders && SameGroupHeaderIdentity(old,row))) return false;
            changed ??= new List<int>();
            changed.Add(i);
            if (changed.Count > MaxReplacements) return false;
        }
        if (changed is null) return true;

        var retainUnchanged = grid.SelectionUnit == DataGridSelectionUnit.FullRow &&
            changed.All(i => i < grid.Items.Count && ReferenceEquals(grid.Items[i], existing[i]));
        if (!retainUnchanged && grid.SelectedItems.Count > MaxReplacements) return false;
        var replacements = new Dictionary<EditableEstimateRow, EditableEstimateRow>(changed.Count, ReferenceEqualityComparer.Instance);
        foreach (var i in changed) replacements.Add(existing[i], next[i]);
        EditableEstimateRow Map(EditableEstimateRow row) =>
            replacements.TryGetValue(row, out var updated) ? updated : row;

        // A Replace notification can drop only its old row from a native
        // FullRow selection. Leave every other row selected, even in a large
        // Shift/Ctrl range. Only exact old instances proved above can be mapped.
        var selection = retainUnchanged
            ? grid.SelectedItems.OfType<EditableEstimateRow>().Select(row => replacements.GetValueOrDefault(row))
                .OfType<EditableEstimateRow>().ToArray()
            : GridSelectionScope.Rows(grid).OfType<EditableEstimateRow>().Select(Map).ToArray();
        var current = grid.CurrentCell;
        var currentOriginal = GridSelectionScope.IsCurrentVisibleCell(grid, current) ? current.Item as EditableEstimateRow : null;
        var currentRow = currentOriginal is not null ? Map(currentOriginal) : null;
        var viewport = GridViewportOffsets.Capture(grid);
        var anchors = GridViewportOffsets.CaptureReferenceAnchors(grid, currentOriginal);
        GridViewportOffsets.ReferenceAnchor? Remap(GridViewportOffsets.ReferenceAnchor? anchor) =>
            anchor is { } a && a.Item is EditableEstimateRow row ? new(Map(row), a.Y) : null;
        // Distinguish an ineligible delta from an interrupted publication.
        // Another editor/source can appear in any CollectionChanged callback.
        attempted = true;
        if (!ReferenceEquals(grid.ItemsSource, existing) || GridEditInteraction.HasLayoutBlockingEdit(grid)) return false;
        var canRestore = BeginSelectionPublication(grid, existing);
        foreach (var i in changed)
        {
            if (!canRestore()) return false;
            existing[i] = next[i]; // NotifyCollectionChangedAction.Replace, never Reset.
        }

        // WPF may drop selected/current items when their model is replaced.
        // Restore only the lost selection and retain the original column.
        if (!GridSelectionScope.RestoreResolvedRows(grid, selection, null, currentRow, current.Column, canRestore)) return false;
        if (anchors is not null) viewport?.RestoreReferenceAnchorDeferred(grid, new(Remap(anchors.Current), Remap(anchors.Top)), canRestore);
        return canRestore();
    }

    // A small optimistic deletion is a collection delta, not an ItemsSource reset.
    // Validate the entire target sequence before emitting any WPF notifications.
    internal static bool TryRestoreOne(DataGrid grid,IReadOnlyList<EditableEstimateRow> next,out bool attempted)
    {
        attempted=false;
        if (grid.ItemsSource is not ObservableCollection<EditableEstimateRow> rows || rows.Count+1!=next.Count ||
            grid.Items.SortDescriptions.Count!=0 || grid.Items.GroupDescriptions?.Count>0 ||
            GridEditInteraction.HasLayoutBlockingEdit(grid)) return false;
        int at=0;
        while (at<rows.Count && ReferenceEquals(rows[at],next[at])) at++;
        for (int i=at;i<rows.Count;i++) if (!ReferenceEquals(rows[i],next[i+1])) return false;
        var viewport=GridViewportOffsets.Capture(grid);
        var anchors=GridViewportOffsets.CaptureReferenceAnchors(grid,grid.CurrentItem as EditableEstimateRow);
        var current=BeginSelectionPublication(grid,rows);
        attempted=true;
        rows.Insert(at,next[at]);
        if (anchors is not null) viewport?.RestoreReferenceAnchorDeferred(grid,anchors,current);
        return current();
    }

    internal static bool TryRemove(DataGrid grid, IReadOnlyList<EditableEstimateRow> next) =>
        TryRemove(grid, next, out _);

    internal static bool TryRemove(DataGrid grid, IReadOnlyList<EditableEstimateRow> next, out bool attempted)
    {
        attempted = false;
        if (grid.ItemsSource is not ObservableCollection<EditableEstimateRow> existing ||
            existing.Count <= next.Count || existing.Count - next.Count > MaxReplacements ||
            grid.Items.SortDescriptions.Count != 0 || grid.Items.GroupDescriptions?.Count > 0 ||
            GridEditInteraction.HasLayoutBlockingEdit(grid)) return false;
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
        var primary = grid.SelectedItem is EditableEstimateRow selectedPrimary &&
            GridSelectionScope.IsCurrentRow(grid, selectedPrimary) ? selectedPrimary : null;
        var primaryIndex = primary is null ? -1 : existing.IndexOf(primary);
        var current = grid.CurrentCell;
        var selection = GridSelectionScope.Rows(grid).OfType<EditableEstimateRow>().ToArray();
        var currentRow = GridSelectionScope.IsCurrentVisibleCell(grid, current) ? current.Item as EditableEstimateRow : null;
        var viewport = GridViewportOffsets.Capture(grid);
        var anchors = GridViewportOffsets.CaptureReferenceAnchors(grid, currentRow);
        var targets = EstimateSelectionRestore.Find(next, selection, primary, currentRow,
            anchors?.Current?.Item as EditableEstimateRow, anchors?.Top?.Item as EditableEstimateRow);
        var neighbor = primaryIndex >= 0 && targets.Primary is null && targets.Selected.Length == 0
            ? NeighborAfterRemoval(existing, next, primaryIndex) : null;
        attempted = true;
        if (!ReferenceEquals(grid.ItemsSource, existing) || GridEditInteraction.HasLayoutBlockingEdit(grid)) return false;
        var canRestore = BeginSelectionPublication(grid, existing);
        foreach (var (index, row) in replace)
        {
            if (!canRestore()) return false;
            existing[index] = row;
        }
        for (var i = remove.Count - 1; i >= 0; i--)
        {
            if (!canRestore()) return false;
            existing.RemoveAt(remove[i]);
        }
        if (!RestoreDeleteSelection(grid, targets, neighbor, current.Column, canRestore)) return false;
        if (anchors is not null) viewport?.RestoreReferenceAnchorDeferred(grid, RemapAnchors(anchors, targets), canRestore);
        return canRestore();
    }

    /// <summary>Restore stable identities on full rebind, not temporary
    /// sort keys or recycled virtual row numbers. Bound restoration work
    /// for very large selections to the primary row.</summary>
    internal static bool PublishFull(DataGrid grid, List<EditableEstimateRow> next, bool observable = true,
        bool preserveViewport = false, bool selectNeighbor = false, bool reuseSource = false,
        bool preserveAllSelection = false, bool preserveReferenceAnchor = false)
    {
        // A refused delta is not permission to reset a live editor.
        if (GridEditInteraction.HasLayoutBlockingEdit(grid)) return false;
        var previousSource = grid.ItemsSource;
        var version = PublicationVersions.GetValue(grid, static _ => new PublicationVersion());
        var generation = version.Value;
        // A truly unchanged source has no state to restore. Test the exact
        // live references before allocating identity maps or reading the viewport.
        var reusable = reuseSource && grid.ItemsSource is BatchRows<EditableEstimateRow> &&
            grid.Items.SortDescriptions.Count == 0 && grid.Items.GroupDescriptions?.Count is not > 0 &&
            grid.Items.Filter is null && !GridEditInteraction.HasLayoutBlockingEdit(grid)
            ? (BatchRows<EditableEstimateRow>)grid.ItemsSource : null;
        if (reusable is not null && GridRowSequence.SameReferences(reusable, next)) return true;

        // Measure the full move/bulk publication only when the existing trace
        // is enabled. No change to its selection fence or collection policy.
        using var captureTrace = preserveAllSelection ? StartupTrace.Measure("estimate_ui_full_order_capture") : null;
        var viewport = preserveViewport ? GridViewportOffsets.Capture(grid) : null;
        var primary = grid.SelectedItem is EditableEstimateRow selectedPrimary &&
            GridSelectionScope.IsCurrentRow(grid, selectedPrimary) ? selectedPrimary : null;
        var previousCell = grid.CurrentCell;
        var current = GridSelectionScope.IsCurrentVisibleCell(grid, previousCell)
            ? previousCell.Item as EditableEstimateRow : null;
        var anchors = (preserveViewport || preserveReferenceAnchor) && viewport is not null
            ? GridViewportOffsets.CaptureReferenceAnchors(grid, current) : null;
        var selection = grid.SelectedItems.Count <= (preserveAllSelection ? 10_000 : MaxReplacements)
            ? GridSelectionScope.Rows(grid).OfType<EditableEstimateRow>().ToArray()
            : primary is null ? Array.Empty<EditableEstimateRow>() : new[] { primary };

        var targets = EstimateSelectionRestore.Find(next, selection, primary, current,
            anchors?.Current?.Item as EditableEstimateRow, anchors?.Top?.Item as EditableEstimateRow);
        if (anchors is not null) anchors = RemapAnchors(anchors, targets);
        var oldRows = selectNeighbor ? grid.ItemsSource as IReadOnlyList<EditableEstimateRow> : null;
        var primaryIndex = selectNeighbor && primary is not null ? grid.Items.IndexOf(primary) : -1;
        var neighbor = oldRows is not null && primaryIndex >= 0 && targets.Primary is null && targets.Selected.Length == 0
            ? NeighborAfterRemoval(oldRows, next, primaryIndex) : null;
        IEnumerable<EditableEstimateRow> expected = reusable is not null
            ? reusable : observable ? CreateSource(next) : next;
        if (generation != version.Value || !ReferenceEquals(grid.ItemsSource, previousSource) ||
            GridEditInteraction.HasLayoutBlockingEdit(grid)) return false;
        var canRestore = BeginSelectionPublication(grid, expected);
        captureTrace?.Dispose();
        using (preserveAllSelection ? StartupTrace.Measure(reusable is not null
            ? "estimate_ui_full_order_reset_existing" : "estimate_ui_full_order_assign_source") : null)
        {
            if (reusable is not null)
                reusable.ReplaceSnapshot(next);
            else
                grid.ItemsSource = expected;
        }
        using (preserveAllSelection ? StartupTrace.Measure("estimate_ui_full_order_restore_selection") : null)
        {
            if (RestoreDeleteSelection(grid, targets, neighbor, previousCell.Column, canRestore))
            {
                if (anchors is not null) viewport?.RestoreReferenceAnchorDeferred(grid, anchors, canRestore);
                else viewport?.Restore(grid, canRestore);
            }
        }
        // Another publication may supersede this one in a synchronous WPF
        // callback. Its selection and source must not be overwritten.
        return canRestore();
    }

    private static GridViewportOffsets.ReferenceAnchors RemapAnchors(GridViewportOffsets.ReferenceAnchors anchors,
        EstimateSelectionRestore.Result targets)
    {
        static GridViewportOffsets.ReferenceAnchor? Map(GridViewportOffsets.ReferenceAnchor? anchor, EditableEstimateRow? row) =>
            anchor is { } a && row is not null ? new(row, a.Y) : null;
        return new(Map(anchors.Current, targets.CurrentAnchor), Map(anchors.Top, targets.TopAnchor));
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

    private static bool RestoreDeleteSelection(DataGrid grid, EstimateSelectionRestore.Result targets,
        EditableEstimateRow? neighbor, DataGridColumn? column, Func<bool> canRestore) =>
        GridSelectionScope.RestoreResolvedRows(grid, targets.Selected, targets.Primary ?? neighbor,
            targets.Current ?? neighbor, column, canRestore);

    // Same view uses virtual IDs only for presentation order. The actual
    // logical key and complete ordered membership must also match before a
    // single header can replace its old container/selection in a delta.
    private static bool SameGroupHeaderIdentity(EditableEstimateRow a,EditableEstimateRow b)=>
        a.IsGroup && b.IsGroup && !a.IsPendingInsert && !b.IsPendingInsert && !a.IsTypeHeader && !b.IsTypeHeader &&
        a.Id==b.Id && a.SortKey==b.SortKey && a.Kind==b.Kind && a.Level==b.Level && a.DisplayIndentLevel==b.DisplayIndentLevel &&
        // A rename changes the grouping key. The same ordered physical members
        // in the same slot can still use Replace, keeping the next cell mounted.
        (a.GroupKey==b.GroupKey || a.Source.Name!=b.Source.Name && a.Source.Unit==b.Source.Unit) &&
        a.TypeKey==b.TypeKey && a.IsCollapsed==b.IsCollapsed && a.GroupMemberIds.SequenceEqual(b.GroupMemberIds);

    private static bool SameIdentity(EditableEstimateRow a, EditableEstimateRow b, bool allowSortKeyChange = false) =>
        !a.IsVirtual && !b.IsVirtual && a.Id == b.Id && (allowSortKeyChange || a.SortKey == b.SortKey) &&
        a.Kind == b.Kind && a.IsSub == b.IsSub && a.Level == b.Level && a.ParentSystemId == b.ParentSystemId &&
        a.Source.SystemId == b.Source.SystemId &&
        a.Source.ParentPositionId == b.Source.ParentPositionId &&
        a.IsAreaSummary == b.IsAreaSummary;
}
