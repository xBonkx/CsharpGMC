using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    internal Task<bool> BindOpeningRows<T>(DataGrid grid, IReadOnlyList<T> rows, Func<bool> current, Stack<Action> undo,
        Func<Task<IReadOnlyList<T>>>? completed = null, Func<bool>? retained = null,
        Func<IEnumerable<T>, ObservableCollection<T>>? collection = null, Func<bool>? stillOwned = null,
        int? measuredPrefix = null, Action<ObservableCollection<T>>? mounted = null, Action? interacted = null) where T : class
        => OpeningGridRows.Bind(grid, rows, current, undo, completed, retained, collection, stillOwned,
            () => grid.ActualHeight > 0 ? grid.ActualHeight : DocumentBodyRow.ActualHeight, measuredPrefix, mounted, interacted);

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
