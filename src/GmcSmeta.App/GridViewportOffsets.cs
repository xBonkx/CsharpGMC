using System.Windows.Controls;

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

    internal void Restore(DataGrid grid)
    {
        if (FindScrollViewer(grid) is not { } scroll) return;
        scroll.ScrollToVerticalOffset(Vertical);
        scroll.ScrollToHorizontalOffset(Horizontal);
    }
}
