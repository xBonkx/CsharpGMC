using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

/// <summary>Compiled summary visuals. Forward original event senders, including template buttons.</summary>
public partial class EstimateSummaryPanel : Grid
{
    internal EstimateView? Owner { get; set; }

    private MainWindow? _sidebarHost;
    private object? _quantityRefusalItem;
    private DataGridColumn? _quantityRefusalColumn;
    private string? _idleSummaryTitle;

    public EstimateSummaryPanel()
    {
        InitializeComponent();
        Loaded += (_, _) => SyncSidebar();
        IsVisibleChanged += (_, _) =>
        {
            SyncSidebar();
            if(!IsVisible)ClearQuantityRefusal();
        };
        SummaryGrid.CurrentCellChanged+=(_,_)=>
        {
            if(_quantityRefusalItem is not null &&
                (!ReferenceEquals(SummaryGrid.CurrentCell.Item,_quantityRefusalItem) ||
                 !ReferenceEquals(SummaryGrid.CurrentCell.Column,_quantityRefusalColumn)))ClearQuantityRefusal();
        };
        SummaryGrid.UnloadingRow+=(_,e)=>
        {
            if(ReferenceEquals(e.Row.Item,_quantityRefusalItem))ClearQuantityRefusal();
        };
        SummaryGrid.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,e)=>
        {
            if(e.HorizontalChange!=0 || e.VerticalChange!=0)ClearQuantityRefusal();
        }),true);
        Unloaded += (_, _) =>
        {
            ClearQuantityRefusal();
            _sidebarHost?.SetSummarySidebarActive(this, false);
            _sidebarHost = null;
        };
    }

    // Called only for a proven native family refusal from the actual mounted
    // StartingEdit event. Canceled editing can transiently change keyboard
    // focus; the explanation belongs to the selected cell until displacement.
    internal void ShowQuantityRefusal(DataGridBeginningEditEventArgs e,string reason)
    {
        if(!IsVisible || !ReferenceEquals(SummaryGrid.CurrentCell.Item,e.Row.Item) ||
            !ReferenceEquals(SummaryGrid.CurrentCell.Column,e.Column))return;
        _quantityRefusalItem=e.Row.Item;
        _quantityRefusalColumn=e.Column;
        SummaryQuantityRefusal.Text=reason;
        SummaryTitle.Visibility=Visibility.Hidden;
        SummaryQuantityRefusal.Visibility=Visibility.Visible;
    }

    // The title frame is already measured; one pending caption does not
    // introduce another row or replace the actual confirmed total values.
    internal void SetLinkedWorkPendingStatus(bool pending)
    {
        if(pending)
        {
            if(_idleSummaryTitle is not null)return;
            _idleSummaryTitle=SummaryTitle.Text;
            SummaryTitle.Text="СМР сохраняется · итоги после сверки";
        }
        else if(_idleSummaryTitle is {} title)
        {
            _idleSummaryTitle=null;
            SummaryTitle.Text=title;
        }
    }

    private void ClearQuantityRefusal()
    {
        if(_quantityRefusalItem is null)return;
        _quantityRefusalItem=null;
        _quantityRefusalColumn=null;
        SummaryTitle.Visibility=Visibility.Visible;
        SummaryQuantityRefusal.Visibility=Visibility.Collapsed;
        SummaryQuantityRefusal.Text="";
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
    private void SummaryGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e) => Owner?.SummaryGrid_BeginningEdit(sender, e);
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
