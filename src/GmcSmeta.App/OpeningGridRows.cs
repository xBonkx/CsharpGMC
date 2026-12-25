using System.Collections.ObjectModel;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

internal static class OpeningGridRows
{
    internal static double RowHeightBound(DataGrid grid) => grid.RowHeight > 0 && double.IsFinite(grid.RowHeight)
        ? grid.RowHeight : Math.Max(grid.MinRowHeight, TableRowHeightPolicy.Minimum(grid.FontSize));

    internal static int MeasuredViewportBudget(DataGrid grid) => grid.IsVisible && grid.IsArrangeValid &&
        GridViewportOffsets.FindViewport(GridViewportOffsets.FindScrollViewer(grid)) is { ActualHeight: > 0 } viewport
        ? EstimateRowViewIndex.OpeningViewportRowBudget(viewport.ActualHeight, 0, RowHeightBound(grid)) : 0;

    // For wrapped rows the minimum height gives only a safe upper bound.
    // Measure the actual realized viewport before first render, retaining the
    // same row objects and four spare rows. Never trim a scrolled/foreign grid.
    internal static bool TryTrimToViewport<T>(DataGrid grid, ObservableCollection<T> source, Func<bool> current) where T : class
    {
        bool Owns() => current() && ReferenceEquals(grid.ItemsSource, source);
        if (!Owns()) return false;
        grid.UpdateLayout();
        if (!Owns()) return false;
        int shown = GridViewportOffsets.VisibleItems(grid).Count();
        if (shown == 0 || !Owns() || GridViewportOffsets.FindScrollViewer(grid)?.VerticalOffset != 0) return false;
        while (Owns() && source.Count > shown + 4) source.RemoveAt(source.Count - 1);
        return Owns();
    }

    // One UI-owned collection for the whole visit. A checked persistent opening may
    // supply the first exact row objects before its worker finishes the rest.
    internal static async Task<bool> Bind<T>(DataGrid grid, IReadOnlyList<T> rows, Func<bool> current, Stack<Action> undo,
        Func<Task<IReadOnlyList<T>>>? completed = null, Func<bool>? retained = null,
        Func<IEnumerable<T>, ObservableCollection<T>>? collection = null, Func<bool>? stillOwned = null, Func<double>? height = null,
        int? measuredPrefix = null, Action<ObservableCollection<T>>? mounted = null, Action? interacted = null) where T : class
    {
        if (!current() || grid.ItemsSource is not null) return false;
        var adaptive = AdaptiveGridRowHeight.GetEnabled(grid);
        int AdaptiveBudget()
        {
            var measured = MeasuredViewportBudget(grid);
            return measured > 0 ? measured : EstimateRowViewIndex.OpeningViewportRowBudget(
                height?.Invoke() ?? grid.ActualHeight, 0, RowHeightBound(grid));
        }
        int count = completed is not null ? (measuredPrefix ?? rows.Count) : Math.Max(1, adaptive ? AdaptiveBudget() :
            EstimateRowViewIndex.OpeningViewportRowBudget(height?.Invoke() ?? grid.ActualHeight, 64));
        // A checked producer may offer more canonical rows than fit after a resize. Clip
        // only while creating the final UI collection, not into another prefix array.
        IEnumerable<T> slice = count >= rows.Count ? rows : rows.Take(count);
        var visible = collection?.Invoke(slice) ?? new ObservableCollection<T>(slice);
        // An obsolete tail may still be awaiting its formatter when a new
        // authoritative collection is already mounted. Block only this
        // incomplete source (even if its visit has since become obsolete).
        void BlockEdit(object? sender, DataGridBeginningEditEventArgs e)
        {
            if (ReferenceEquals(grid.ItemsSource, visible)) e.Cancel = true;
        }
        grid.BeginningEdit += BlockEdit;
        // Only actual input to this mounted prefix supersedes a saved viewport.
        // Programmatic WPF initial current-cell/extent changes are not input.
        if (interacted is not null)
        {
            void SawInput() { if (ReferenceEquals(grid.ItemsSource, visible)) interacted(); }
            MouseButtonEventHandler mouse = (_, _) => SawInput();
            MouseWheelEventHandler wheel = (_, _) => SawInput();
            KeyEventHandler key = (_, _) => SawInput();
            grid.AddHandler(Mouse.PreviewMouseDownEvent, mouse, true);
            grid.AddHandler(Mouse.PreviewMouseWheelEvent, wheel, true);
            grid.AddHandler(Keyboard.PreviewKeyDownEvent, key, true);
            undo.Push(() =>
            {
                grid.RemoveHandler(Mouse.PreviewMouseDownEvent, mouse);
                grid.RemoveHandler(Mouse.PreviewMouseWheelEvent, wheel);
                grid.RemoveHandler(Keyboard.PreviewKeyDownEvent, key);
            });
        }
        undo.Push(() =>
        {
            grid.BeginningEdit -= BlockEdit;
            if (ReferenceEquals(grid.ItemsSource, visible) && retained?.Invoke() != true) grid.ItemsSource = null;
        });
        // The owner must know this exact collection before synchronous
        // ItemsSource notifications can change its filter or invalidate it.
        mounted?.Invoke(visible);
        if (!current() || grid.ItemsSource is not null) return false;
        grid.ItemsSource = visible;
        bool Owns() => current() && ReferenceEquals(grid.ItemsSource, visible);
        if (completed is not null)
        {
            if (!Owns()) return false; // ItemsSource notification can replace the grid synchronously.
            rows = await completed();
            if (!Owns() || rows.Count < visible.Count) return false;
            for (var i = 0; i < visible.Count; i++)
                if (!ReferenceEquals(visible[i], rows[i])) return false;
        }
        // Already prepared cold adaptive tables (e.g. accepted price preview)
        // retain the same measured first viewport as the staged producers.
        else if (adaptive && !(grid.RowHeight > 0) && grid.IsVisible && !TryTrimToViewport(grid, visible, Owns)) return false;
        return await AppendPortions(rows.Count, () => visible.Count, Owns,
            () => stillOwned is null ? Owns() : stillOwned() && ReferenceEquals(grid.ItemsSource, visible),
            () => visible.Add(rows[visible.Count]));
    }

    // Shared continuation for a real list or the actual nested tree. The
    // producer owns its collection and decides how each next ordinal mounts.
    internal static async Task<bool> AppendPortions(int total, Func<int> count,
        Func<bool> current, Func<bool> stillOwned, Action append)
    {
        while (count() < total && current())
        {
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            if (!current()) return false;
            var end = Math.Min(count() + 64, total);
            // Each Add can reenter the view. Check this exact source/visit
            // before each row, and reject an interrupted batch.
            while (count() < end && stillOwned()) append();
            if (count() != end) return false;
        }
        return current();
    }
}
