using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private void WrapNames_Click(object sender, RoutedEventArgs e) =>
        NameWrapPreference.Current.SetEnabled(WrapNamesToggle.IsChecked == true);

    private long[] VisiblePositionOrder() => ActGrid.Items.OfType<KsRowVm>()
        .Where(row => !row.IsSection).Select(row => row.PositionId).ToArray();

    /// <summary>Navigate in the displayed order, not the underlying unsorted source.</summary>
    private void StepRow(long positionId, int step, long[] priorOrder, bool queued = false)
    {
        if (_loadingAct || _loadFailed || _building || _signed || _contractLocked ||
            (ActWritePending && !(queued && CanEditQueuedQuantity)) || string.IsNullOrEmpty(_revision)) return;
        var rows = ActGrid.Items.OfType<KsRowVm>().Where(row => !row.IsSection).ToArray();
        var order = rows.Select(row => row.PositionId).ToArray();
        var targetId = GmcSmeta.Core.Domain.KsGridNavigation.Next(positionId, step, order, priorOrder);
        if (targetId is null) return;
        var target = rows.FirstOrDefault(row => row.PositionId == targetId.Value);
        var column = ActGrid.Columns.FirstOrDefault(c => c.Header?.ToString() == "В этом акте" &&
            c.Visibility == Visibility.Visible);
        if (target is null || column is null) return;
        ActGrid.ScrollIntoView(target, column);
        if (!GridSelectionScope.SelectSingleCell(ActGrid, new DataGridCellInfo(target, column))) return;
        // A selected cell can start on typing; do not keep an idle editor open
        // while the quantity queue is trying to reconcile its final snapshot.
        if (!queued) ActGrid.BeginEdit();
    }
}
