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
        Func<IEnumerable<T>, ObservableCollection<T>>? collection = null) where T : class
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
            var end = Math.Min(visible.Count + 64, rows.Count);
            while (visible.Count < end && Owns()) visible.Add(rows[visible.Count]);
        }
        return Owns();
    }

    private void ConfigureOpeningColumns(EstimateDocument document, EditableEstimateRow[] rows)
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
        InitialEstimateViewport.Columns.Clear();
        foreach (var column in visible)
        {
            // Share the actual display templates, bindings and styles. Editor
            // templates, selection, commands and live ItemsSource stay on EstimateGrid.
            DataGridColumn display = column switch
            {
                DataGridTextColumn text => new DataGridTextColumn { Binding = text.Binding, ElementStyle = text.ElementStyle },
                DataGridTemplateColumn template => new DataGridTemplateColumn { CellTemplate = template.CellTemplate },
                _ => throw new InvalidOperationException($"Неизвестный тип столбца сметы: {column.GetType().Name}")
            };
            display.Header = column == BasisColumn ? basisHeader : column.Header;
            display.HeaderStyle = column.HeaderStyle;
            display.CellStyle = column.CellStyle;
            display.Width = new DataGridLength(widths[ColumnPreferenceKey(column)]);
            display.IsReadOnly = true;
            InitialEstimateViewport.Columns.Add(display);
        }
    }
}
