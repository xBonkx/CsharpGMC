using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace GmcSmeta.App;

/// <summary>Compiled summary visuals. Forward original event senders, including template buttons.</summary>
public partial class EstimateSummaryPanel : Grid
{
    internal EstimateView? Owner { get; set; }

    private MainWindow? _sidebarHost;

    public EstimateSummaryPanel()
    {
        InitializeComponent();
        Loaded += (_, _) => SyncSidebar();
        IsVisibleChanged += (_, _) => SyncSidebar();
        Unloaded += (_, _) =>
        {
            _sidebarHost?.SetSummarySidebarActive(this, false);
            _sidebarHost = null;
        };
    }

    internal void ShowFirstPaint(IReadOnlyList<EstimateView.SummaryFirstPaintRow> rows)
    {
        SummaryFirstPaintItems.ItemsSource = rows;
        SummaryFirstPaintOverlay.Visibility = Visibility.Visible;
    }

    internal void ClearFirstPaint()
    {
        SummaryFirstPaintOverlay.Visibility = Visibility.Collapsed;
        SummaryFirstPaintItems.ItemsSource = null;
    }

    private void SyncSidebar()
    {
        if (!IsLoaded || Owner is null) return;
        var host = Window.GetWindow(this) as MainWindow;
        if (!ReferenceEquals(_sidebarHost, host))
        {
            _sidebarHost?.SetSummarySidebarActive(this, false);
            _sidebarHost = host;
        }
        _sidebarHost?.SetSummarySidebarActive(this, IsVisible);
    }

    private void SummaryTransferSmr_Click(object sender, RoutedEventArgs e) => Owner?.SummaryTransferSmr_Click(sender, e);
    private void SummaryExcelMenu_Click(object sender, RoutedEventArgs e) => Owner?.SummaryExcelMenu_Click(sender, e);
    private void SummaryNameWrap_Click(object sender, RoutedEventArgs e) =>
        NameWrapPreference.Current.SetEnabled(SummaryNameWrapToggle.IsChecked == true);

    private void SummaryGroup_Click(object sender, RoutedEventArgs e) => Owner?.SummaryGroup_Click(sender, e);
    private void SummarySort_Click(object sender, RoutedEventArgs e) => Owner?.SummarySort_Click(sender, e);
    private void SummaryMissing_Changed(object sender, RoutedEventArgs e) => Owner?.SummaryMissing_Changed(sender, e);
    private void SummaryMissingMenu_Click(object sender, RoutedEventArgs e) => Owner?.SummaryMissingMenu_Click(sender, e);
    private void SummaryResetView_Click(object sender, RoutedEventArgs e) => Owner?.SummaryResetView_Click(sender, e);
    private void SummaryMarkupAll_Click(object sender, RoutedEventArgs e) => Owner?.SummaryMarkupAll_Click(sender, e);
    private void SummarySystemFilter_Click(object sender, RoutedEventArgs e) => Owner?.SummarySystemFilter_Click(sender, e);
    private void SummarySearch_TextChanged(object sender, TextChangedEventArgs e) => Owner?.SummarySearch_TextChanged(sender, e);
    private void SummaryGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        // WPF can also request edit on a single click of an already selected
        // cell. Reject that native mouse entry, not keyboard/F2 or paste.
        if (sender is DataGrid grid && GridEditInteraction.RequiresDoubleClick(grid, e.Column) &&
            e.EditingEventArgs is MouseButtonEventArgs { ClickCount: < 2 })
        {
            e.Cancel = true;
            return;
        }
        Owner?.SummaryGrid_BeginningEdit(sender, e);
    }
    private void SummaryGrid_PreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e) => Owner?.SummaryGrid_PreparingCellForEdit(sender, e);
    private void SummaryGrid_RowEditEnding(object? sender, DataGridRowEditEndingEventArgs e) => Owner?.ScheduleSummaryDeferredFrame();
    private void SummaryGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        Owner?.SummaryGrid_CellEditEnding(sender, e);
        Owner?.ScheduleSummaryDeferredFrame();
    }
    private void SummaryGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e) => Owner?.SummaryGrid_ContextMenuOpening(sender, e);
    private void SummaryToggleSystem_Click(object sender, RoutedEventArgs e) => Owner?.SummaryToggleSystem_Click(sender, e);
}
