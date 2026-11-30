using System.Windows;

namespace GmcSmeta.App;

public partial class ContractActsWorkspace
{
    private AllContractActsWindow.GroupSelection? _pendingGroupSelection;
    private bool _pendingGroupSnapshotReady;

    private void ClearPendingGroup()
    {
        _pendingGroupSelection = null;
        _pendingGroupSnapshotReady = false;
    }

    private void SyncVisibleDocumentSelection(AllContractActsWindow? overview)
    {
        if (EditorGroupHost.Content is KsGroupReportWindow report)
            overview?.SyncGroupSelection(report.GroupKey);
        else if (_pendingGroupSelection is { } pending)
            overview?.SyncGroupSelection(pending.Key);
        else
            overview?.SyncEditorSelection(EmbeddedEditor.SelectedActId);
    }

    // Cancel hidden report/export work, but retain the identity of a saved group.
    // Never replay an export or a draft preview on a tab return.
    private void SuspendEditorGroupReport()
    {
        if (EditorGroupHost.Content is not KsGroupReportWindow report) return;
        _pendingGroupSelection = _allActs?.CaptureGroupSelection(report);
        _pendingGroupSnapshotReady = false;
        CloseEditorGroupReport(refresh: false);
        SyncVisibleDocumentSelection(_allActs);
    }

    private void AbandonPendingGroup()
    {
        ClearPendingGroup();
        _allActs?.SyncEditorSelection(EmbeddedEditor.SelectedActId);
        if (IsLoaded && IsVisible && ActsPage.IsVisible)
            EmbeddedEditor.RefreshOnTabReturn();
    }

    private void TryRestorePendingGroup()
    {
        if (!_pendingGroupSnapshotReady || _pendingGroupSelection is not { } pending ||
            _allActs is not { IsBusy: false } overview || !IsLoaded || !IsVisible ||
            !ActsPage.IsVisible || !EmbeddedEditor.CanNavigateWorkspace) return;
        ClearPendingGroup();
        if (!overview.TryRestoreGroup(pending) || EditorGroupHost.Content is null)
            AbandonPendingGroup();
    }

    // This is the existing group report control, not a second calculation or
    // export path. The workspace owns its lifetime while it is displayed.
    private void ShowEditorGroupReport(KsGroupReportWindow report)
    {
        if (!_bound || !IsLoaded || !IsVisible || _allActs?.IsMutating == true ||
            ActsPage.Visibility != Visibility.Visible || !EmbeddedEditor.TryCommitWorkspaceNavigation())
        {
            report.Dispose();
            SyncVisibleDocumentSelection(_allActs);
            return;
        }

        ClearPendingGroup();
        CloseEditorGroupReport(refresh: false);
        report.ActRequested += (_, act) =>
        {
            if (ReferenceEquals(EditorGroupHost.Content, report) && _allActs is { } overview &&
                !overview.TryOpenReportAct(report, act))
                overview.RequestRefresh();
        };
        report.GroupActionsRequested += (_, anchor) =>
        {
            if (ReferenceEquals(EditorGroupHost.Content, report) && _allActs is { } overview &&
                !overview.TryOpenReportActions(report, anchor))
                overview.RequestRefresh();
        };
        EmbeddedEditor.Visibility = Visibility.Collapsed;
        EditorGroupHost.Content = report;
        EditorGroupHost.Visibility = Visibility.Visible;
        _allActs?.SyncGroupSelection(report.GroupKey);
        ApplyModeBarLayout();
    }

    private void CloseEditorGroupReport(bool refresh)
    {
        if (EditorGroupHost?.Content is not KsGroupReportWindow report) return;
        report.Dispose();
        EditorGroupHost.Content = null;
        EditorGroupHost.Visibility = Visibility.Collapsed;
        EmbeddedEditor.Visibility = Visibility.Visible;
        ApplyModeBarLayout();
        if (refresh && IsLoaded && IsVisible && ActsPage.Visibility == Visibility.Visible)
        {
            _allActs?.SyncEditorSelection(EmbeddedEditor.SelectedActId);
            EmbeddedEditor.RefreshOnTabReturn();
        }
    }
}
