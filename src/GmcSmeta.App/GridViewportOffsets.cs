using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Restore offsets only on the owning grid's scroll viewer, not a nested
/// editor or nested grid. Exact references and resolved semantic anchors share
/// the same pixel viewport and owner fence.</summary>
internal sealed record GridViewportOffsets(double Vertical, double Horizontal)
{
    internal static ScrollViewer? FindScrollViewer(DataGrid grid) =>
        grid.Template?.FindName("DG_ScrollViewer", grid) as ScrollViewer ?? FindOuterViewer(grid);

    internal static ScrollViewer? FindScrollViewer(TreeView tree) =>
        tree.Template?.FindName("PART_ScrollViewer", tree) as ScrollViewer ?? FindOuterViewer(tree);

    // Custom themes can omit the standard part name. Never enter data rows,
    // nested grids or cell editors when looking for the outer viewport.
    private static ScrollViewer? FindOuterViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer) return viewer;
            if (child is DataGrid or DataGridRow or DataGridCell) continue;
            if (child is TreeView or TreeViewItem) continue;
            if (FindOuterViewer(child) is { } nested) return nested;
        }
        return null;
    }

    internal static ScrollContentPresenter? FindViewport(ScrollViewer? scroll) =>
        scroll?.Template?.FindName("PART_ScrollContentPresenter", scroll) as ScrollContentPresenter;

    // Visit realized containers only; never descend into another grid.
    internal static IEnumerable<DataGridRow> RealizedRows(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is DataGridRow row) yield return row;
            else if (child is not DataGrid)
                foreach (var nested in RealizedRows(child)) yield return nested;
        }
    }

    internal static double? RowY(DataGridRow row, ScrollContentPresenter viewport,
        bool requireIntersection = false)
    {
        if (!row.IsVisible || row.ActualHeight <= 0 || !viewport.IsAncestorOf(row)) return null;
        var y = row.TranslatePoint(new Point(0, 0), viewport).Y;
        return double.IsFinite(y) && (!requireIntersection ||
            y < viewport.ActualHeight && y + row.ActualHeight > 0) ? y : null;
    }

    // Width measurement shares the same viewport as scrolling/selection.
    // Never enumerate ItemsSource or ask the generator to realize unseen rows.
    internal static IEnumerable<object> VisibleItems(DataGrid grid)
    {
        using var timing = GridEditInteraction.MeasureInputPhase(grid, "viewport_visible_items");
        if (!grid.IsVisible || FindViewport(FindScrollViewer(grid)) is not { } viewport) yield break;
        foreach (var row in RealizedRows(grid))
            if (RowY(row, viewport, requireIntersection: true) is not null &&
                row.Item is { } item && !ReferenceEquals(item, System.Windows.Data.CollectionView.NewItemPlaceholder))
                yield return item;
    }

    internal static void ObserveVisibleRows(DataGrid grid, Action changed)
    {
        grid.LoadingRow += (_, _) => changed();
        grid.UnloadingRow += (_, _) => changed();
        grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, FindScrollViewer(grid)) &&
                (e.VerticalChange != 0 || e.ViewportHeightChange != 0)) changed();
        }), true);
    }

    internal static GridViewportOffsets? Capture(DataGrid grid) =>
        FindScrollViewer(grid) is { } scroll
            ? new(scroll.VerticalOffset, scroll.HorizontalOffset) : null;

    internal readonly record struct ReferenceAnchor(object Item, double Y);
    internal sealed record ReferenceAnchors(ReferenceAnchor? Current, ReferenceAnchor? Top);

    // For a re-filter of the same model rows, exact identity is stronger
    // than a semantic key. Prefer the visible keyboard anchor, then the
    // top surviving row. Keep the existing pixel-offset policy.
    internal static ReferenceAnchors? CaptureReferenceAnchors(DataGrid grid, object? current, Func<object, bool>? include = null)
    {
        if (!grid.IsVisible || FindScrollViewer(grid) is not { } scroll ||
            scroll.CanContentScroll && VirtualizingPanel.GetScrollUnit(grid) != ScrollUnit.Pixel ||
            FindViewport(scroll) is not { } viewport) return null;
        ReferenceAnchor? selected = null, top = null;
        foreach (var row in RealizedRows(viewport))
        {
            if (row.Item is not { } item || ReferenceEquals(item, System.Windows.Data.CollectionView.NewItemPlaceholder) ||
                RowY(row, viewport, requireIntersection: true) is not double y || include?.Invoke(item) == false) continue;
            if (top is null || y < top.Value.Y) top = new(item, y);
            if (ReferenceEquals(item, current) && y >= 0) selected = new(item, y);
        }
        return selected is null && top is null ? null : new(selected, top);
    }

    internal sealed record KeyedView((string Key, DataGridColumn Column)[] Cells, string? CurrentKey,
        DataGridColumn? Column, GridViewportOffsets? Offsets,
        SummaryViewportAnchor.Row? CurrentAnchor, SummaryViewportAnchor.Row? TopAnchor)
    {
        // Unlike a reusable key, this is only proof of the exact old cell
        // that was rejected. It must never authorize a selection or scroll.
        internal DataGridCellInfo? RejectedCurrent { get; init; }

        internal static KeyedView Capture(DataGrid grid, Func<object, string?> identity)
        {
            var selected = GridSelectionScope.CaptureVisibleCells<object>(grid)
                .Select(cell => (Key: identity(cell.Item), cell.Column))
                .Where(cell => cell.Key is not null).Select(cell => (cell.Key!, cell.Column)).ToArray();
            var current = grid.CurrentCell;
            var currentKey = GridSelectionScope.IsCurrentVisibleCell(grid, current) ? identity(current.Item) : null;
            var anchors = CaptureReferenceAnchors(grid, currentKey is null ? null : current.Item,
                item => identity(item) is not null);
            SummaryViewportAnchor.Row? Keyed(ReferenceAnchor? anchor) =>
                anchor is { } a && identity(a.Item) is { } key ? new(key, a.Y) : null;
            var active = Keyed(anchors?.Current);
            var top = Keyed(anchors?.Top);
            // A duplicate in the old view cannot become a stable target just
            // because the replacement contains only one of those rows.
            var wanted = selected.Select(cell => cell.Item1).ToHashSet(StringComparer.Ordinal);
            foreach (var key in new[] { currentKey, active?.Key, top?.Key })
                if (key is not null) wanted.Add(key);
            var unique = GridRestoreIdentity.FindUnique(grid.Items.Cast<object>(), wanted, item => identity(item)!);
            return new(selected.Where(cell => unique.ContainsKey(cell.Item1)).ToArray(),
                currentKey is not null && unique.ContainsKey(currentKey) ? currentKey : null,
                current.Column, GridViewportOffsets.Capture(grid),
                active is { } a && unique.ContainsKey(a.Key) ? active : null,
                top is { } t && unique.ContainsKey(t.Key) ? top : null)
            {
                RejectedCurrent = currentKey is not null && !unique.ContainsKey(currentKey) ? current : null
            };
        }

        internal bool Restore(DataGrid grid, Func<object, string?> identity, Func<bool> current)
        {
            var source = grid.ItemsSource;
            bool Owns() => current() && ReferenceEquals(grid.ItemsSource, source) &&
                !GridEditInteraction.HasLayoutBlockingEdit(grid);
            if (!Owns()) return false;
            var wanted = Cells.Select(cell => cell.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var key in new[] { CurrentKey, CurrentAnchor?.Key, TopAnchor?.Key })
                if (key is not null) wanted.Add(key);
            var byKey = GridRestoreIdentity.FindUnique(grid.Items.Cast<object>(), wanted, item => identity(item)!);
            DataGridCellInfo? currentCell = CurrentKey is { } currentKey && Column is { } column &&
                byKey.TryGetValue(currentKey, out var restoredCurrent) ? new(restoredCurrent, column) : null;
            var resolvedCells = Cells.Where(cell => byKey.ContainsKey(cell.Key))
                .Select(cell => new DataGridCellInfo(byKey[cell.Key], cell.Column));
            if (currentCell is null && RejectedCurrent is { } rejected)
            {
                if (!GridSelectionScope.TryReplaceResolvedCellsAndCurrent(grid, resolvedCells, currentCell, Owns, rejected)) return false;
            }
            else if (!GridSelectionScope.TryReplaceResolvedCellsAndCurrent(grid, resolvedCells, currentCell, Owns)) return false;
            var anchor = SummaryViewportAnchor.Choose(CurrentAnchor, TopAnchor, byKey.Keys.ToHashSet(StringComparer.Ordinal));
            var resolved = anchor is { } target ? new ReferenceAnchor(byKey[target.Key], target.Y) : (ReferenceAnchor?)null;
            if (Owns()) Offsets?.RestoreResolvedAnchor(grid, resolved, Owns);
            return Owns();
        }
    }

    internal void RestoreReferenceAnchorDeferred(DataGrid grid, ReferenceAnchors anchors, Func<bool> isCurrent) =>
        RestoreAnchor(grid, anchors.Current, anchors.Top, isCurrent, deferred: true);

    // Semantic-key tables first resolve their own unique current/live row;
    // realizing and correcting its pixel anchor is the same WPF operation.
    internal void RestoreResolvedAnchor(DataGrid grid, ReferenceAnchor? anchor, Func<bool> isCurrent) =>
        RestoreAnchor(grid, anchor, null, isCurrent, deferred: false);

    private void RestoreAnchor(DataGrid grid, ReferenceAnchor? currentAnchor, ReferenceAnchor? topAnchor,
        Func<bool> isCurrent, bool deferred)
    {
        var source = grid.ItemsSource;
        var template = grid.Template;
        var viewer = FindScrollViewer(grid);
        var selectedCell = grid.CurrentCell;
        bool Owns() => isCurrent() && ReferenceEquals(source, grid.ItemsSource) && grid.CurrentCell.Equals(selectedCell) &&
            (template is null || ReferenceEquals(template, grid.Template)) && !GridEditInteraction.HasLayoutBlockingEdit(grid);
        void Restore(bool realize)
        {
            if (!Owns() || FindScrollViewer(grid) is not { } scroll ||
                viewer is not null && !ReferenceEquals(viewer, scroll)) return;
            scroll.ScrollToHorizontalOffset(Horizontal);
            if (!Owns() || !ReferenceEquals(scroll, FindScrollViewer(grid))) return;
            // Resolve and validate each candidate once per layout pass, including the fallback top row.
            var target = currentAnchor is { } current && GridSelectionScope.IsCurrentRow(grid, current.Item) ? current :
                topAnchor is { } top && GridSelectionScope.IsCurrentRow(grid, top.Item) ? top : (ReferenceAnchor?)null;
            if (target is not { } anchor || scroll.CanContentScroll && VirtualizingPanel.GetScrollUnit(grid) != ScrollUnit.Pixel ||
                FindViewport(scroll) is not { } viewport)
            {
                scroll.ScrollToVerticalOffset(Vertical);
                return;
            }
            if (grid.ItemContainerGenerator.ContainerFromItem(anchor.Item) is DataGridRow row &&
                ReferenceEquals(row.Item, anchor.Item) && RowY(row, viewport) is double y)
                scroll.ScrollToVerticalOffset(SummaryViewportAnchor.Offset(scroll.VerticalOffset, y, anchor.Y, scroll.ScrollableHeight));
            else if (realize) grid.ScrollIntoView(anchor.Item);
            else { scroll.ScrollToVerticalOffset(Vertical); return; }
            if (realize && Owns()) grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => Restore(false)));
        }
        if (deferred) grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => Restore(true)));
        else Restore(true);
    }

    // Only the owning view may publish a deferred offset. A newly active
    // editor must not be scrolled away by an older queued layout callback.
    internal void RestoreDeferred(DataGrid grid, Func<bool> isCurrent)
    {
        var source = grid.ItemsSource;
        var template = grid.Template;
        var viewer = FindScrollViewer(grid);
        grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            // A re-template can keep ItemsSource but replace the actual viewport.
            // A first layout that had no template/viewer can still realize it.
            RestoreCore(grid, () => isCurrent() && ReferenceEquals(grid.ItemsSource, source) &&
                (template is null || ReferenceEquals(grid.Template, template)), viewer);
        }));
    }

    internal void Restore(DataGrid grid, Func<bool>? isCurrent = null) => RestoreCore(grid, isCurrent, null);

    private void RestoreCore(DataGrid grid, Func<bool>? isCurrent, ScrollViewer? expectedViewer)
    {
        var source = grid.ItemsSource;
        bool CanRestore() => (isCurrent?.Invoke() ?? true) &&
            ReferenceEquals(grid.ItemsSource, source) &&
            !GridEditInteraction.HasLayoutBlockingEdit(grid);
        if (!CanRestore() || FindScrollViewer(grid) is not { } scroll ||
            (expectedViewer is not null && !ReferenceEquals(scroll, expectedViewer))) return;
        scroll.ScrollToVerticalOffset(Vertical);
        // A scroll callback can synchronously rebind the view or begin an edit.
        if (!CanRestore() || !ReferenceEquals(FindScrollViewer(grid), scroll)) return;
        scroll.ScrollToHorizontalOffset(Horizontal);
    }
}
