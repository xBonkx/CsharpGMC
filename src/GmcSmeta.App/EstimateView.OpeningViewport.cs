using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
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
