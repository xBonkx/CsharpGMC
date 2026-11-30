using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

public partial class ContractActsWorkspace
{
    private void SummaryWrap_Click(object sender, RoutedEventArgs e) =>
        NameWrapPreference.Current.SetEnabled(SummaryWrapToggle.IsChecked == true);

    private void SummaryByAct_Changed(object sender, RoutedEventArgs e)
    {
        if (_summary is not null) ApplySummaryColumnProfile();
    }

    private void ApplySummaryColumnProfile()
    {
        if (SummaryGrid is null || SummaryByActToggle is null) return;
        var detailed = SummaryByActToggle.IsChecked == true;
        foreach (var column in SummaryGrid.Columns)
        {
            if (TableColumnMenu.GetStableId(column).StartsWith("act-", StringComparison.Ordinal))
                TableColumnMenu.SetDefaultHidden(column, !detailed);
        }
        // Separate preference profiles: compact defaults hide individual acts,
        // detailed keeps the original user layout. Both retain header menus.
        TableColumnMenu.RefreshDynamic(SummaryGrid, detailed ? "contract-acts-summary" :
            "contract-acts-summary-compact", ownHeaderMenu: true);
    }

    private void SummaryTiles_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || e.NewSize.Width <= 0 || sender is not EqualGapTilePanel panel) return;
        var max = ReferenceEquals(panel, ExtrasTilesPanel) ? 2 : 5;
        panel.Columns = Math.Clamp((int)(e.NewSize.Width / 155), 1, max);
    }

    private void ClearSummaryPresentation()
    {
        if (ExtrasTilesPanel is not null) ExtrasTilesPanel.Visibility = Visibility.Collapsed;
        if (SumMatValue is null) return;
        foreach (var value in new[] { SumMatValue, SumSmrValue, SumTotalValue, SumPendingValue,
            SumLeftValue, SumExtraValue, SumAllValue })
            value.Text = "—";
        // Drop tooltips derived from the previous source, without changing
        // the general shared tooltip style.
        SumPendingValue.ClearValue(FrameworkElement.ToolTipProperty);
        SumExtraValue.ClearValue(FrameworkElement.ToolTipProperty);
        SumAllValue.ClearValue(FrameworkElement.ToolTipProperty);
    }
}
