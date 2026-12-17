using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

internal static class GridSearchShortcut
{
    internal static bool TryFocus(TextBox? search, DataGrid? grid, DependencyObject? focusedElement)
    {
        if (search is null || grid is null || !CanOwnShortcut(search, grid) ||
            (!ReferenceEquals(search, focusedElement) && GridEditInteraction.IsEditorInput(focusedElement)) ||
            GridEditInteraction.HasActiveCellEditor(grid))
            return false;

        // Ctrl+F on this same search field reselects its text. A real cell editor
        // or a different text field still owns its keyboard input.
        if (!search.IsKeyboardFocused && !search.Focus()) return false;
        // A focus event can synchronously hide or unmount the paired grid.
        if (!search.IsKeyboardFocused || !CanOwnShortcut(search, grid) ||
            GridEditInteraction.HasActiveCellEditor(grid))
            return false;

        search.SelectAll();
        return true;
    }

    private static bool CanOwnShortcut(TextBox search, DataGrid grid) =>
        search is { IsLoaded: true, IsVisible: true, IsEnabled: true } &&
        grid is { IsLoaded: true, IsVisible: true };
}
