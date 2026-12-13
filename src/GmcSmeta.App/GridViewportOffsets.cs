using System.Windows.Controls;
using System.Windows.Threading;

namespace GmcSmeta.App;

/// <summary>Restore offsets only on the owning grid's scroll viewer, not a nested
/// editor or nested grid. The summary keeps its specialized pixel-row anchor.</summary>
internal sealed record GridViewportOffsets(double Vertical, double Horizontal)
{
    internal static ScrollViewer? FindScrollViewer(DataGrid grid) =>
        grid.Template?.FindName("DG_ScrollViewer", grid) as ScrollViewer;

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
                GridEditInteraction.HasActiveCellEditor(grid)) return;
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
