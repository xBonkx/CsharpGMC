using System.ComponentModel;
using System.Windows.Controls;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private void EstimateGrid_Sorting(object sender, DataGridSortingEventArgs e)
    {
        // Never allow native WPF sorting to separate systems/components or
        // sort the formatted text in a money/quantity cell.
        e.Handled = true;
        var field = e.Column.SortMemberPath;
        if (sender is not DataGrid grid || !ReferenceEquals(grid, EstimateGrid) ||
            !grid.IsEnabled || !grid.Columns.Contains(e.Column) ||
            e.Column.Visibility != System.Windows.Visibility.Visible ||
            string.IsNullOrEmpty(field) || field == EstimateViewProjection.DocumentOrder ||
            !EstimateViewProjection.IsValidSort(field)) return;
        SetTemporarySort(EstimateViewProjection.NextSort(_temporarySort, field));
    }

    private void SetTemporarySort(string sort)
    {
        // Use the same view-change guard as grouping; do not replace a draft
        // bulk insertion or an active cell editor while sorting.
        if (_visibleEstimateMode != "estimate" || !EstimateViewProjection.IsValidSort(sort) ||
            !CanChangeEstimateView()) return;
        _temporarySort = sort;
        _frozenTemporaryOrder.Clear();
        _frozenGroupedOrder.Clear();
        ApplyFilter();
    }

    private void RefreshEstimateSortIndicators()
    {
        var field = EstimateViewProjection.SortField(_temporarySort);
        foreach (var column in EstimateGrid.Columns)
            column.SortDirection = _temporarySort != EstimateViewProjection.DocumentOrder &&
                column.SortMemberPath == field
                ? EstimateViewProjection.IsDescending(_temporarySort)
                    ? ListSortDirection.Descending : ListSortDirection.Ascending
                : null;
    }

    // This is an explicit persistent command. The existing "По цвету" item
    // remains a temporary projection and never invokes the native writer.
    private void AddScopedColorOrderItem(ContextMenu menu)
    {
        if (_scopedReadNonce is null) return;
        var item = new MenuItem { Header = "Сохранить порядок по показанным цветам раздела",
            ToolTip = "По цветам отображённого снимка КП. Последующие изменения цветов порядок не меняют. Отмена через Ctrl+Z." };
        menu.Items.Add(new Separator());
        menu.Items.Add(item);
        if (_estimate is not { } snapshot || _scopedCells is not { } cells ||
            EstimateGrid.SelectedItems.Count != 1 ||
            EstimateGrid.SelectedItem is not EditableEstimateRow { IsSystem:false, IsSub:false } anchor ||
            CaptureScopedPositionOrderBasis(snapshot,[anchor]) is not { } basis ||
            !CanSaveScopedColorOrder(snapshot,basis,anchor,cells))
        {
            item.IsEnabled = false;
            return;
        }
        item.Click += async (_,_) =>
        {
            bool Current() => ReferenceEquals(cells,_scopedCells) &&
                ReferenceEquals(anchor,EstimateGrid.SelectedItem) && EstimateGrid.SelectedItems.Count==1 &&
                ScopedPositionOrderBasisCurrent(basis);
            if (!Current()) return;
            try
            {
                var system=anchor.Source.SystemId;
                var planned=await Task.Run(() =>
                {
                    if (SqlPositionOrderCommand.PlanColorOrder(basis.Nonce,basis.Identity,snapshot,system,basis.Owner) is not { } plan)
                        return ((SqlWritePreparedCommand Command,EstimateDocument Preview)?)null;
                    return (SqlWriteExecutor.Prepare(plan.Command.Intent,plan.Command),plan.Preview);
                });
                if (planned is not { } sort || !Current()) return;
                var display=ScopedMoveDisplay(snapshot,sort.Preview);
                await SubmitScopedEstimateAsync(sort.Command,"Сохранение порядка по цвету","order",anchor.Name,
                    ownerBeforeAdmission:Current,cellOutcome:display.Complete,displayAccepted:display.Begin);
            }
            catch(Exception ex) { if (!_detached) SetStatus(ex.Message,true); }
        };
    }

    private bool CanSaveScopedColorOrder(EstimateDocument snapshot,ScopedDragBasis basis,EditableEstimateRow anchor,ScopedCells cells)
    {
        if (!ScopedPositionOrderBasisCurrent(basis) || _inlineStagesOn ||
            !SqlPositionOrderOriginal.SupportsPlainColorOwner(basis.Identity) || snapshot.MoneyFromStages)
            return false;
        int previous=-1, count=0; bool changed=false;
        foreach(var row in snapshot.Rows.Where(r=>!r.IsSystem && r.SystemId==anchor.Source.SystemId))
        {
            if (++count>SqlPositionOrderOriginal.MaxPositions || !SqlPositionOrderCommand.SupportsPlainColorDisplay(row) ||
                !cells.Numbers.TryGetValue((row.Id,"qty"),out var qty) ||
                qty.Identity is not { Schema32Fixture:true, ComponentNumeric:false, ParentId:null, StageSourceId:null } ||
                qty.Identity.ProtocolEpoch!=basis.Cursor.ProtocolEpoch || qty.ContractId!=basis.Identity.ContractId ||
                qty.Identity.SystemId!=row.SystemId) return false;
            var rank=RowColorPalette.Rank(row.CostColor);
            changed|=rank<previous; previous=rank;
        }
        return count>=2 && changed;
    }
}
