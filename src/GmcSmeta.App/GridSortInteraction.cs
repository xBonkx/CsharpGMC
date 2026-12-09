using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using System.Windows.Input;

namespace GmcSmeta.App;

internal static class GridSortInteraction
{
    internal static void Install() =>
        EventManager.RegisterClassHandler(typeof(DataGrid), ButtonBase.ClickEvent,
            new RoutedEventHandler(OnHeaderClick), handledEventsToo: true);

    private static void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        // The header raises Click before it calls DataGrid.PerformSort.
        // A class-level Loaded handler alone might never see the grid load.
        if (sender is not DataGrid grid || e.OriginalSource is not DataGridColumnHeader { Column: { } column } ||
            !grid.Columns.Contains(column)) return;
        grid.Sorting -= OnSorting;
        grid.Sorting += OnSorting;
    }

    private static void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        // Custom projections handle their own order, including EstimateView.
        // Leave Shift multi-sort, custom comparers and grouped views unchanged.
        if (e.Handled || sender is not DataGrid grid || grid.Name == "EstimateGrid" ||
            grid.ItemsSource is null || Keyboard.Modifiers != ModifierKeys.None ||
            e.Column.SortDirection != ListSortDirection.Descending ||
            CollectionViewSource.GetDefaultView(grid.ItemsSource) is not ListCollectionView view ||
            !view.CanSort || view.IsEditingItem || view.IsAddingNew ||
            view.CustomSort is not null || view.GroupDescriptions.Count != 0 ||
            view.SortDescriptions.Count != 1) return;
        var descriptor = view.SortDescriptions[0];
        if (descriptor.Direction != ListSortDirection.Descending ||
            descriptor.PropertyName != e.Column.SortMemberPath) return;

        // WPF raises Sorting while the view is still inside its sort transaction.
        // Defer the third-click reset to avoid re-entering ListCollectionView refresh.
        var sortColumn = e.Column;
        var sortMemberPath = sortColumn.SortMemberPath;
        var itemsSource = grid.ItemsSource;
        e.Handled = true;
        grid.Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            if (!grid.IsLoaded || !grid.IsEnabled || grid.ItemsSource is null ||
                !ReferenceEquals(grid.ItemsSource, itemsSource) ||
                !ReferenceEquals(CollectionViewSource.GetDefaultView(grid.ItemsSource), view) ||
                !grid.Columns.Contains(sortColumn) || sortColumn.Visibility != Visibility.Visible ||
                sortColumn.SortMemberPath != sortMemberPath ||
                sortColumn.SortDirection != ListSortDirection.Descending ||
                !view.CanSort || view.IsEditingItem || view.IsAddingNew || view.CustomSort is not null ||
                view.GroupDescriptions.Count != 0 || view.SortDescriptions.Count != 1)
                return;

            var current = view.SortDescriptions[0];
            if (current.Direction != ListSortDirection.Descending ||
                current.PropertyName != sortMemberPath)
                return;

            view.SortDescriptions.Clear();
            foreach (var column in grid.Columns) column.SortDirection = null;
        }));
    }
}
