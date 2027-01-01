using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private void EstimateFooter_LayoutUpdated(object? sender, EventArgs e) =>
        UpdateTotalsViewportHeight();

    private void UpdateTotalsViewportHeight()
    {
        if (ActualHeight <= 0 || TotalsCardsViewport is not { IsVisible: true } viewport ||
            TotalsFooterPanel.Parent is not Grid layout) return;

        // After the header and tools wrap, leave room for the table header,
        // several rows and its bottom add button. The stage chrome is another
        // top-docked sibling of that grid, not part of this minimum viewport.
        // Tall footer cards keep their existing internal scroll.
        const double minimumTableHeight = 120;
        var available = ActualHeight - minimumTableHeight - VisibleStageChromeHeight() - EstimateTablePanel.Margin.Top -
            EstimateTablePanel.Margin.Bottom - TotalsFooterPanel.Margin.Top - TotalsFooterPanel.Margin.Bottom;
        var tableRow = Grid.GetRow(EstimateTablePanel);
        for (var row = 0; row < tableRow; row++)
            available -= layout.RowDefinitions[row].ActualHeight;

        var maximum = Math.Min(Math.Clamp(ActualHeight * .42, 100, 360), Math.Max(0, available));
        if (Math.Abs(viewport.MaxHeight - maximum) > .5)
            viewport.MaxHeight = maximum;
    }

    private double VisibleStageChromeHeight()
    {
        if (InlineStagesBar is not { IsVisible: true } bar) return 0;
        // ActualHeight can already be clipped by the star-sized table row.
        // The vertical StackPanel measures its visible header/body children
        // with unbounded height, so use their desired height plus the border
        // chrome. A collapsed stage body naturally contributes nothing.
        if (bar.Child is not StackPanel content) return bar.DesiredSize.Height;
        var children = content.Children.Cast<UIElement>()
            .Where(child => child.Visibility == Visibility.Visible)
            .Sum(child => child.DesiredSize.Height);
        var desired = children + content.Margin.Top + content.Margin.Bottom +
            bar.Padding.Top + bar.Padding.Bottom + bar.BorderThickness.Top + bar.BorderThickness.Bottom +
            bar.Margin.Top + bar.Margin.Bottom;
        return Math.Max(bar.DesiredSize.Height, desired);
    }
}
