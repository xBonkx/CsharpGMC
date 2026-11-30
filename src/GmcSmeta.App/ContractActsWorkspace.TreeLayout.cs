using System.Windows;

namespace GmcSmeta.App;

public partial class ContractActsWorkspace
{
    // Reserve room for the default 826-DIP act grid and workspace chrome,
    // where possible. Do not silently hide the tree or change stored width.
    private const double EditorWidthBudget = 850;

    private void ApplyTreeViewportWidth(bool open)
    {
        if (LeftColumn is null || ActsPage is null) return;
        var viewport = ActsPage.ActualWidth;
        var cap = double.IsFinite(viewport) && viewport > 0
            ? Math.Clamp(viewport - EditorWidthBudget, 180, 600) : 600;
        LeftColumn.MinWidth = open ? 180 : 0;
        LeftColumn.MaxWidth = open ? cap : 600;
        var effective = open ? Math.Min(_uiSettings.KsTreeWidth, cap) : 0;
        if (!LeftColumn.Width.IsAbsolute || Math.Abs(LeftColumn.Width.Value - effective) > .01)
            LeftColumn.Width = new GridLength(effective);
    }

    private void ActsPage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || e.NewSize.Width <= 0 || !_bound || _applyingTreeLayout ||
            WorkspaceTreeToggle is null) return;
        ApplyTreeViewportWidth(WorkspaceTreeToggle.IsChecked == true);
    }
}
