using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

internal static class GridSearchShortcut
{
    internal static bool TryFocus(TextBox? search, DataGrid? grid, DependencyObject? focusedElement)
    {
        if (search is not { IsVisible: true, IsEnabled: true } || grid is null ||
            (!ReferenceEquals(search, focusedElement) && GridEditInteraction.IsEditorInput(focusedElement)) ||
            GridEditInteraction.HasActiveCellEditor(grid))
            return false;

        // Ctrl+F on this same search field reselects its text. A real cell editor
        // or a different text field still owns its keyboard input.
        if (!search.IsKeyboardFocused &&
            (!search.Focus() || search is not { IsVisible: true, IsEnabled: true, IsKeyboardFocused: true } ||
                GridEditInteraction.HasActiveCellEditor(grid)))
            return false;

        search.SelectAll();
        return true;
    }
}
