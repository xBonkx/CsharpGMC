using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One UI-owned collection for the whole visit. A checked persistent opening may
    // supply the first exact row objects before its worker finishes the rest.
    internal async Task<bool> BindOpeningRows<T>(DataGrid grid, IReadOnlyList<T> rows, Func<bool> current, Stack<Action> undo,
        Func<Task<IReadOnlyList<T>>>? completed = null, Func<bool>? retained = null,
        Func<IEnumerable<T>, ObservableCollection<T>>? collection = null, Func<bool>? stillOwned = null) where T : class
    {
        if (!current() || grid.ItemsSource is not null) return false;
        int count = completed is not null ? rows.Count : Math.Max(1, EstimateRowViewIndex.OpeningViewportRowBudget(
            grid.ActualHeight > 0 ? grid.ActualHeight : DocumentBodyRow.ActualHeight, 64));
        var slice = rows.Take(count);
        var visible = collection?.Invoke(slice) ?? new ObservableCollection<T>(slice);
        void BlockEdit(object? sender, DataGridBeginningEditEventArgs e) => e.Cancel = true;
        grid.BeginningEdit += BlockEdit;
        undo.Push(() =>
        {
            grid.BeginningEdit -= BlockEdit;
            if (ReferenceEquals(grid.ItemsSource, visible) && retained?.Invoke() != true) grid.ItemsSource = null;
        });
        grid.ItemsSource = visible;
        bool Owns() => current() && ReferenceEquals(grid.ItemsSource, visible);
        if (completed is not null)
        {
            rows = await completed();
            if (!Owns() || rows.Count < visible.Count) return false;
            for (var i = 0; i < visible.Count; i++)
                if (!ReferenceEquals(visible[i], rows[i])) return false;
        }
        while (visible.Count < rows.Count && Owns())
        {
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            if (!Owns()) return false;
            var end = Math.Min(visible.Count + 64, rows.Count);
            // Each Add can reenter the view. Recheck the visit/source per item, not layout or
            // the entire folding map. Other callers retain their complete original guard.
            while (visible.Count < end && (stillOwned is null ? Owns() :
                stillOwned() && ReferenceEquals(grid.ItemsSource, visible))) visible.Add(rows[visible.Count]);
            if (visible.Count != end) return false;
        }
        return Owns();
    }

    private void ConfigureOpeningColumns(EstimateDocument document, EditableEstimateRow[] rows, KpOpening opening)
    {
        var basisHeader = AreaCellPresentation.BasisHeader(document.Form);
        bool IsVisible(DataGridColumn column)
        {
            if (column == BasisColumn) return ShowEstimateBasis(document);
            if (column == AreaUnitColumn) return _uiSettings.AreaUnitVisible;
            if (column == AreaTotalColumn) return _uiSettings.AreaTotalVisible;
            if (column == WorkColumn || column == WorkTotalColumn)
                return EstimateVisualPolicy.ShowWorkColumns(document.SmrMode);
            if (column == PurchaseColumn)
                return EstimateVisualPolicy.ShowPurchase(_uiSettings.PurchaseVisible, document.HasRootPurchase,
                    firstPublication: true, current: PurchaseToggle.IsChecked == true);
            return column.Visibility == Visibility.Visible;
        }

        var visible = EstimateGrid.Columns.Where(IsVisible).OrderBy(column => column.DisplayIndex).ToArray();
        var measured = _uiSettings.ColumnWidths.Count == 0 ? MeasureEstimateColumns(visible, rows, basisHeader) : null;
        var available = EstimateGrid.ActualWidth - SystemParameters.VerticalScrollBarWidth - 2;
        var widths = FitEstimateColumnWidths(visible, available, measured);
        void Set(DependencyObject target, DependencyProperty property, object value, bool input = false)
        {
            if (!ReferenceEquals(_initialEstimateOpening, opening)) return;
            var old = target.GetValue(property);
            if (Equals(old, value)) return;
            opening.Undo.Push(() =>
            {
                if (ReferenceEquals(_initialEstimateOpening, opening) && (input || _estimate is null) && Equals(target.GetValue(property), value))
                    target.SetCurrentValue(property, old);
            });
            target.SetCurrentValue(property, value);
        }
        Set(EstimateGrid, DataGrid.IsReadOnlyProperty, true, input: true);
        Set(EstimateGrid, DataGrid.CanUserSortColumnsProperty, false, input: true);
        Set(EstimateGrid, UIElement.AllowDropProperty, false, input: true);
        Set(BasisColumn, DataGridColumn.HeaderProperty, basisHeader);
        foreach (var column in EstimateGrid.Columns)
        {
            var show = IsVisible(column);
            Set(column, DataGridColumn.VisibilityProperty, show ? Visibility.Visible : Visibility.Collapsed);
            if (show) Set(column, DataGridColumn.WidthProperty, new DataGridLength(widths[ColumnPreferenceKey(column)]));
        }
    }
}
