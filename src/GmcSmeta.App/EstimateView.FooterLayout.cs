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
        // several rows and its bottom add button. Tall cards scroll internally.
        const double minimumTableHeight = 120;
        var available = ActualHeight - minimumTableHeight - EstimateTablePanel.Margin.Top -
            EstimateTablePanel.Margin.Bottom - TotalsFooterPanel.Margin.Top - TotalsFooterPanel.Margin.Bottom;
        var tableRow = Grid.GetRow(EstimateTablePanel);
        for (var row = 0; row < tableRow; row++)
            available -= layout.RowDefinitions[row].ActualHeight;

        var maximum = Math.Min(Math.Clamp(ActualHeight * .42, 100, 360), Math.Max(0, available));
        if (Math.Abs(viewport.MaxHeight - maximum) > .5)
            viewport.MaxHeight = maximum;
    }
}
