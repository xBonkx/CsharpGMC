using System.Collections.ObjectModel;
using System.Windows.Controls;
using System.Windows.Threading;

namespace GmcSmeta.App;

internal static class OpeningGridRows
{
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
        int? measuredPrefix = null) where T : class
    {
        if (!current() || grid.ItemsSource is not null) return false;
        int count = completed is not null ? (measuredPrefix ?? rows.Count) : Math.Max(1, EstimateRowViewIndex.OpeningViewportRowBudget(
            height?.Invoke() ?? grid.ActualHeight, 64));
        // A checked producer may offer more canonical rows than fit after a resize. Clip
        // only while creating the final UI collection, not into another prefix array.
        IEnumerable<T> slice = count >= rows.Count ? rows : rows.Take(count);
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
            if (!Owns()) return false; // ItemsSource notification can replace the grid synchronously.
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
}
