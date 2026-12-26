using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    internal Task<bool> BindOpeningRows<T>(DataGrid grid, IReadOnlyList<T> rows, Func<bool> current, Stack<Action> undo,
        Func<Task<IReadOnlyList<T>>>? completed = null, Func<bool>? retained = null,
        Func<IEnumerable<T>, ObservableCollection<T>>? collection = null, Func<bool>? stillOwned = null,
        int? measuredPrefix = null, Action<ObservableCollection<T>>? mounted = null, Action? interacted = null) where T : class
        => OpeningGridRows.Bind(grid, rows, current, undo, completed, retained, collection, stillOwned,
            () => grid.ActualHeight > 0 ? grid.ActualHeight : DocumentBodyRow.ActualHeight, measuredPrefix, mounted, interacted);

    // Opt-in evidence from the real read-only prefix and the first WPF
    // render with realized intersecting rows. This does not force layout,
    // start a render, admit an editor or claim physical screen scan-out.
    private void ObserveInitialEstimateViewportRender(KpOpening opening, Func<bool> current)
    {
        if(!StartupTrace.Enabled || !current() || !EstimateGrid.IsReadOnly ||
            opening.Source is not IReadOnlyCollection<EditableEstimateRow> mounted ||
            !ReferenceEquals(EstimateGrid.ItemsSource,opening.Source))return;
        StartupTrace.Mark("estimate_initial_viewport_bound");
        StartupTrace.Sample("estimate_initial_viewport_bound_rows",mounted.Count,opening.Document.Rows.Count);
        EventHandler? render=null;
        void Detach()=>CompositionTarget.Rendering-=render;
        render=(_,_) =>
        {
            if(!current() || !EstimateGrid.IsReadOnly || !ReferenceEquals(EstimateGrid.ItemsSource,opening.Source))
            {Detach();return;}
            var visible=GridViewportOffsets.VisibleItems(EstimateGrid).OfType<EditableEstimateRow>().Count();
            if(visible==0)return; // actual first visible realization, not a guessed budget
            Detach();
            StartupTrace.Mark("estimate_initial_viewport_first_render");
            StartupTrace.Sample("estimate_initial_viewport_render_rows",visible,mounted.Count);
        };
        opening.Undo.Push(Detach);
        CompositionTarget.Rendering+=render;
    }

    internal EstimateMoneyLabels? OpeningMoneyForPublication(long request,long visit,EstimateDocument document,SqlWriteFeedCursor? cursor) =>
        _initialEstimateOpening is { Closing:false, MoneyReplaced:false } opening &&
        opening.Request == request && opening.Visit == visit && visit == _scopedEstimateVisit &&
        ReferenceEquals(opening.Document,document) && ReferenceEquals(opening.Cursor,cursor) &&
        ReferenceEquals(opening.Source,EstimateGrid.ItemsSource) ? opening.Money : null;

    // Passive labels only. The loading image does not touch an editor, change
    // a stage allocation or reclassify the source-document check.
    private void SetEstimateMoneyDisplay(EstimateDocument document, EstimateMoneyLabels labels, KpOpening? opening=null)
    {
        void Set(DependencyObject target, DependencyProperty property, object value)
        {
            if (opening is not null && !ColdEstimateOpeningCurrent(opening)) return;
            var old = target.GetValue(property);
            if (Equals(old,value)) return;
            if (opening is not null) opening.Undo.Push(() =>
            {
                if (ReferenceEquals(_initialEstimateOpening,opening) && !opening.MoneyReplaced &&
                    Equals(target.GetValue(property),value)) target.SetCurrentValue(property,old);
            });
            target.SetCurrentValue(property,value);
        }
        const string loading = " (загрузка)";
        Set(MaterialsCaption, TextBlock.TextProperty, document.VatTop ? "Строки сметы (без НДС)" : "Материалы");
        Set(MaterialsText, TextBlock.TextProperty, labels.Materials);
        Set(TotalCaption, TextBlock.TextProperty, opening is null ? labels.Caption : labels.Caption + loading);
        Set(TotalText, TextBlock.TextProperty, labels.Total);
        Set(VatText, TextBlock.TextProperty, labels.Vat);
        Set(DiscountTotalText, UIElement.VisibilityProperty, labels.HasDiscount ? Visibility.Visible : Visibility.Collapsed);
        Set(DiscountTotalText, TextBlock.TextProperty, labels.Discount);
        Set(TotalsSummary, TextBlock.TextProperty, opening is null ? labels.Compact : labels.Compact + loading);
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
