using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using System.Windows.Input;

namespace GmcSmeta.App;

internal static class GridSortInteraction
{
    private sealed class SortGeneration { internal long Value; }
    private static readonly ConditionalWeakTable<DataGrid, SortGeneration> Generations = new();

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
        if (sender is not DataGrid grid) return;
        // Every newer header sort retires the prior deferred reset, even
        // when that newer sort uses a custom adapter or a modifier.
        var generation = Generations.GetValue(grid, static _ => new SortGeneration());
        var requested = ++generation.Value;
        if (e.Handled || grid.Name == "EstimateGrid" ||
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
            if (generation.Value != requested || !grid.IsLoaded || !grid.IsVisible ||
                !grid.IsEnabled || grid.ItemsSource is null ||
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

            var columns = grid.Columns.ToArray();
            view.SortDescriptions.Clear();
            // Both refresh and each indicator setter can synchronously hand
            // control to a newer order, view or column set.
            bool CanClearIndicators()
            {
                if (generation.Value != requested || !grid.IsLoaded || !grid.IsVisible || !grid.IsEnabled ||
                    !ReferenceEquals(grid.ItemsSource, itemsSource) ||
                    !ReferenceEquals(CollectionViewSource.GetDefaultView(itemsSource), view) ||
                    !view.CanSort || view.IsEditingItem || view.IsAddingNew ||
                    view.SortDescriptions.Count != 0 || view.CustomSort is not null || view.GroupDescriptions.Count != 0)
                    return false;
                return true;
            }

            for (var index = 0; index < columns.Length; index++)
            {
                var column = columns[index];
                if (!CanClearIndicators() || grid.Columns.Count != columns.Length ||
                    !ReferenceEquals(grid.Columns[index], column))
                    return;
                column.SortDirection = null;
            }
        }));
    }
}
