using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace GmcSmeta.App;

/// <summary>Restore offsets only on the owning grid's scroll viewer, not a nested
/// editor or nested grid. The summary keeps its specialized pixel-row anchor.</summary>
internal sealed record GridViewportOffsets(double Vertical, double Horizontal)
{
    internal static ScrollViewer? FindScrollViewer(DataGrid grid) =>
        grid.Template?.FindName("DG_ScrollViewer", grid) as ScrollViewer ?? FindOuterViewer(grid);

    // Custom themes can omit the standard part name. Never enter data rows,
    // nested grids or cell editors when looking for the outer viewport.
    private static ScrollViewer? FindOuterViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer) return viewer;
            if (child is DataGrid or DataGridRow or DataGridCell) continue;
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

    internal static GridViewportOffsets? Capture(DataGrid grid) =>
        FindScrollViewer(grid) is { } scroll
            ? new(scroll.VerticalOffset, scroll.HorizontalOffset) : null;

    // Only the owning view may publish a deferred offset. A newly active
    // editor must not be scrolled away by an older queued layout callback.
    internal void RestoreDeferred(DataGrid grid, Func<bool> isCurrent)
    {
        var source = grid.ItemsSource;
        grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!isCurrent() || !ReferenceEquals(grid.ItemsSource, source) ||
                GridEditInteraction.HasPendingEdit(grid) || GridEditInteraction.HasActiveCellEditor(grid)) return;
            Restore(grid);
        }));
    }

    internal void Restore(DataGrid grid)
    {
        if (FindScrollViewer(grid) is not { } scroll) return;
        scroll.ScrollToVerticalOffset(Vertical);
        scroll.ScrollToHorizontalOffset(Horizontal);
    }
}
