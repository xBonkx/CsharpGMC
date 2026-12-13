using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

internal static class GridSearchShortcut
{
    internal static bool TryFocus(TextBox? search, DataGrid? grid, DependencyObject? focusedElement)
    {
        if (GridEditInteraction.IsEditorInput(focusedElement) ||
            search is not { IsVisible: true, IsEnabled: true } ||
            grid is null || GridEditInteraction.HasActiveCellEditor(grid) ||
            !search.Focus()) return false;
        search.SelectAll();
        return true;
    }
}
