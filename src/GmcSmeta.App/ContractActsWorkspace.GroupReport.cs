using System.Windows;

namespace GmcSmeta.App;

public partial class ContractActsWorkspace
{
    // This is the existing group report control, not a second calculation or
    // export path. The workspace owns its lifetime while it is displayed.
    private void ShowEditorGroupReport(KsGroupReportWindow report)
    {
        if (!_bound || !IsLoaded || !IsVisible || _allActs is not null ||
            ActsPage.Visibility != Visibility.Visible || EmbeddedEditor.HasCacheActivity)
        {
            report.Dispose();
            return;
        }

        CloseEditorGroupReport(refresh: false);
        report.CloseRequested += (_, _) =>
        {
            if (ReferenceEquals(EditorGroupHost.Content, report))
                CloseEditorGroupReport(refresh: true);
        };
        EmbeddedEditor.Visibility = Visibility.Collapsed;
        EditorGroupHost.Content = report;
        EditorGroupHost.Visibility = Visibility.Visible;
    }

    private void CloseEditorGroupReport(bool refresh)
    {
        if (EditorGroupHost?.Content is not KsGroupReportWindow report) return;
        report.Dispose();
        EditorGroupHost.Content = null;
        EditorGroupHost.Visibility = Visibility.Collapsed;
        EmbeddedEditor.Visibility = Visibility.Visible;
        if (refresh && IsLoaded && IsVisible && ActsPage.Visibility == Visibility.Visible)
            EmbeddedEditor.RefreshOnTabReturn();
    }
}
