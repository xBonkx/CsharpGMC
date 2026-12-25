using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private void WrapNames_Click(object sender, RoutedEventArgs e) =>
        NameWrapPreference.Current.SetEnabled(WrapNamesToggle.IsChecked == true);

    private long[] VisiblePositionOrder() => ActGrid.Items.OfType<KsRowVm>()
        .Where(row => !row.IsSection && !ActSameGroupRowCollapsed(row)).Select(row => row.PositionId).ToArray();

    /// <summary>Navigate in the displayed order, not the underlying unsorted source.</summary>
    private void StepRow(long positionId, int step, long[] priorOrder, bool queued = false)
    {
        if (_loadingAct || _loadFailed || _building || _signed) return;
        if (_scopedReadNonce is null && (_contractLocked || string.IsNullOrEmpty(_revision) ||
            ActWritePending && !(queued && CanEditQueuedQuantity))) return;
        KsRowVm? target=null;
        if(ActGrid.CurrentCell.Item is KsRowVm current && current.PositionId==positionId &&
            ActGrid.Items.IndexOf(current) is var index && index>=0 && step!=0)
        {
            for(var i=index+Math.Sign(step);i>=0 && i<ActGrid.Items.Count;i+=Math.Sign(step))
                if(ActGrid.Items[i] is KsRowVm {IsSection:false} next && !ActSameGroupRowCollapsed(next)) { target=next; break; }
        }
        else
        {
            var rows=ActGrid.Items.OfType<KsRowVm>().Where(r=>!r.IsSection && !ActSameGroupRowCollapsed(r)).ToArray();
            var id=GmcSmeta.Core.Domain.KsGridNavigation.Next(positionId,step,rows.Select(r=>r.PositionId).ToArray(),priorOrder);
            target=rows.FirstOrDefault(r=>r.PositionId==id);
        }
        var column = ActGrid.Columns.FirstOrDefault(c => c.Header?.ToString() == "В этом акте" &&
            c.Visibility == Visibility.Visible);
        if (target is null || column is null || _scopedReadNonce is not null && !CanOpenScopedQuantity(target)) return;
        ActGrid.ScrollIntoView(target, column);
        if (!GridSelectionScope.SelectSingleCell(ActGrid, new DataGridCellInfo(target, column))) return;
        // A template cell does not guarantee keyboard entry merely because it is selected.
        // Transfer real focus and start its editor; scoped readback preserves the untouched caret.
        if (!queued) ActGrid.BeginEdit();
        else
        {
            var source=ActGrid.ItemsSource;
            bool FocusTarget()
            {
                if(!ReferenceEquals(ActGrid.ItemsSource,source) || !ReferenceEquals(ActGrid.CurrentCell.Item,target) ||
                    ActGrid.CurrentCell.Column!=column || !IsVisible || !ActGrid.IsEnabled ||
                    _scopedReadNonce is not null && !CanOpenScopedQuantity(target) ||
                    !ActGrid.IsKeyboardFocusWithin && System.Windows.Input.Keyboard.FocusedElement is not (null or Window))
                    return true;
                for(DependencyObject? node=column.GetCellContent(target);node is not null;
                    node=System.Windows.Media.VisualTreeHelper.GetParent(node))
                    if(node is DataGridCell cell)
                    {
                        if(ReferenceEquals(cell.DataContext,target) && cell.Column==column && cell.IsEnabled && cell.Focus() &&
                            _actCells is {Closing:false} burst && ReferenceEquals(ActGrid.CurrentCell.Item,target) &&
                            ActGrid.CurrentCell.Column==column && ActGrid.BeginEdit() && _qtyEditor is { } editor)
                            burst.UntouchedEditor=(editor,target.PositionId,editor.Text);
                        return true;
                    }
                return false;
            }
            if(!FocusTarget()) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(()=>FocusTarget()));
        }
    }
}
