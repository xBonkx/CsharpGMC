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
        // A company/family/formula order obtains its own complete native proof
        // before enabling the command. Do not require an unrelated scalar map.
        var cells=_scopedCells;
        if (_estimate is not { } snapshot ||
            EstimateGrid.SelectedItems.Count != 1 ||
            EstimateGrid.SelectedItem is not EditableEstimateRow { IsSystem:false, IsSub:false } anchor ||
            CaptureScopedPositionOrderBasis(snapshot,[anchor]) is not { } basis ||
            !CanSaveScopedColorOrder(snapshot,basis,anchor,cells,out var nativeProof))
        {
            item.IsEnabled = false;
            return;
        }
        bool Current() => ReferenceEquals(cells,_scopedCells) &&
            ReferenceEquals(anchor,EstimateGrid.SelectedItem) && EstimateGrid.SelectedItems.Count==1 &&
            ScopedPositionOrderBasisCurrent(basis);
        Task<(SqlWritePreparedCommand Command,EstimateDocument Preview)?> Prepare() => Task.Run(() =>
        {
            var system=anchor.Source.SystemId;
            if (SqlPositionOrderCommand.PlanColorOrder(basis.Nonce,basis.Identity,snapshot,system,basis.Owner) is not { } plan)
                return ((SqlWritePreparedCommand Command,EstimateDocument Preview)?)null;
            return (SqlWriteExecutor.Prepare(plan.Command.Intent,plan.Command),plan.Preview);
        });
        (SqlWritePreparedCommand Command,EstimateDocument Preview)? verifiedOrder=null;
        if (nativeProof)
        {
            item.IsEnabled=false;
            // The common menu opens after composing its items; never reject a
            // fast task merely because Opened has not been raised yet.
            menu.Opened += OnProofMenuOpened;
            async void OnProofMenuOpened(object sender,System.Windows.RoutedEventArgs e)
            {
                menu.Opened -= OnProofMenuOpened;
                await OfferProvenOrderAsync();
            }
        }

        // Do not infer the native admission from the colors, formatted
        // formulas, or a flattened screen. Reuse this proven intent on click.
        // Formula-free flat roots without a company retain the zero-extra-read fast path.
        async Task OfferProvenOrderAsync()
        {
            try
            {
                var candidate=await Prepare();
                if (candidate is not { } plan || !Current() || !menu.IsOpen ||
                    plan.Command.Adapter is not SqlPositionOrderCommand command ||
                    !await command.ProveDisplayedColorOrderAsync(basis.Connection,basis.Cursor) ||
                    !Current() || !menu.IsOpen) return;
                verifiedOrder=plan;
                item.IsEnabled=true;
            }
            catch(Exception) { /* Native proof unavailable: leave the command disabled. */ }
        }

        item.Click += async (_,_) =>
        {
            if (!Current()) return;
            try
            {
                var planned=nativeProof ? verifiedOrder : await Prepare();
                if (planned is not { } sort || !Current()) return;
                var display=ScopedMoveDisplay(snapshot,sort.Preview);
                await SubmitScopedEstimateAsync(sort.Command,"Сохранение порядка по цвету","order",anchor.Name,
                    ownerBeforeAdmission:Current,cellOutcome:display.Complete,displayAccepted:display.Begin);
            }
            catch(Exception ex) { if (!_detached) SetStatus(ex.Message,true); }
        };
    }

    private bool CanSaveScopedColorOrder(EstimateDocument snapshot,ScopedDragBasis basis,EditableEstimateRow anchor,
        ScopedCells? cells,out bool nativeProof)
    {
        nativeProof=false;
        if (!ScopedPositionOrderBasisCurrent(basis) || _inlineStagesOn ||
            !SqlPositionOrderOriginal.SupportsPlainColorOwner(basis.Identity) || snapshot.MoneyFromStages ||
            snapshot.NativePositionOrders is not { } native) return false;
        var rows=snapshot.Rows.Where(r=>!r.IsSystem && r.SystemId==anchor.Source.SystemId)
            .Take(SqlPositionOrderOriginal.MaxPositions+1).ToArray();
        if (rows.Length is <2 or >SqlPositionOrderOriginal.MaxPositions) return false;
        nativeProof=SqlPositionOrderCommand.RequiresColorOrderNativeProofFor(basis.Identity,
            rows.Any(SqlPositionOrderCommand.NeedsColorFormulaProof),rows.Any(r=>r.IsSub));
        int previous=-1; bool changed=false;
        foreach(var row in rows)
        {
            if (!SqlPositionOrderCommand.SupportsPlainColorDisplay(row) ||
                !native.TryGetValue(row.Id,out var n) || n.SystemId!=row.SystemId ||
                n.ParentId!=row.ParentPositionId || n.StageSource.HasValue || n.Outside!=false || !n.Order.HasValue)
                return false;
            if (!nativeProof && (cells is null || !cells.Numbers.TryGetValue((row.Id,"qty"),out var qty) ||
                qty.Identity is not { Schema32Fixture:true, ComponentNumeric:false, ParentId:null, StageSourceId:null } ||
                qty.Identity.ProtocolEpoch!=basis.Cursor.ProtocolEpoch || qty.ContractId!=basis.Identity.ContractId ||
                qty.Identity.SystemId!=row.SystemId)) return false;
            if (row.IsSub) continue; // Same color-order key as the shared root/component sorter.
            var rank=RowColorPalette.Rank(row.CostColor);
            changed|=rank<previous; previous=rank;
        }
        return changed;
    }
}
