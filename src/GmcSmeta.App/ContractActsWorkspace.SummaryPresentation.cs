using GmcSmeta.Core;
using GmcSmeta.Core.Domain;
using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

public partial class ContractActsWorkspace
{
    private void SummaryWrap_Click(object sender, RoutedEventArgs e) =>
        NameWrapPreference.Current.SetEnabled(SummaryWrapToggle.IsChecked == true);

    private void SummaryByAct_Changed(object sender, RoutedEventArgs e)
    {
        if (_summary is not null)
        {
            ResetSummarySelection();
            ApplySummaryColumnProfile();
        }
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
        panel.Columns = Math.Clamp((int)((e.NewSize.Width + panel.Gap) / (155 + panel.Gap)), 1, max);
    }

    private int _summarySelectionVersion;
    private bool _summarySelectionQueued;

    private void ResetSummarySelection(bool clearCells = true)
    {
        _summarySelectionVersion++;
        _summarySelectionQueued = false;
        if (SummarySelectionTotal is not null)
        {
            SummarySelectionTotal.Text = "";
            SummarySelectionTotal.Visibility = Visibility.Collapsed;
        }
        if (clearCells && SummaryGrid is not null && SummaryGrid.SelectedCells.Count != 0)
            SummaryGrid.UnselectAllCells();
    }

    private bool SummarySelectionCurrent => IsLoaded && IsVisible && SummaryPage?.IsVisible == true && _summary is not null;

    private void SummaryGrid_SelectionChanged(object sender, SelectedCellsChangedEventArgs e)
    {
        if (!SummarySelectionCurrent || SummaryGrid.SelectedCells.Count == 0)
        {
            ResetSummarySelection(clearCells: false);
            return;
        }
        if (_summarySelectionQueued) return;
        _summarySelectionQueued = true;
        var version = _summarySelectionVersion;
        var source = SummaryGrid.ItemsSource;
        var owner = _summary;
        // Match the act editor: coalesce WPF's repeated cell notifications,
        // not an artificial timer or a new SQL read.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
        {
            if (version != _summarySelectionVersion || !_summarySelectionQueued) return;
            _summarySelectionQueued = false;
            if (!SummarySelectionCurrent || !ReferenceEquals(owner, _summary) ||
                !ReferenceEquals(source, SummaryGrid.ItemsSource)) return;
            var selected = GridSelectionScope.Rows(SummaryGrid).OfType<KsSummaryVm>()
                .Where(row => !row.IsTop && !row.IsSub && row.PositionId > 0 &&
                    _summaryPositionViews.TryGetValue(row.PositionId, out var current) && ReferenceEquals(row, current));
            var sum = KsWorkspaceProjection.SelectedRemainderSum(selected.Select(row => (row.PositionId, row.LeftSumRaw)));
            SummarySelectionTotal.Text = sum is decimal value ? $"Σ выделено: {Money.Format(value)} ₽" : "";
            SummarySelectionTotal.Visibility = sum.HasValue ? Visibility.Visible : Visibility.Collapsed;
        }));
    }

    private void ClearSummaryPresentation()
    {
        ResetSummarySelection(clearCells: false);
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
