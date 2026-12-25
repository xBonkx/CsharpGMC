using System.Windows;

namespace GmcSmeta.App;

public partial class ContractActsWorkspace
{
    private sealed record PendingGroup(AllContractActsWindow Owner, AllContractActsWindow.GroupSelection Selection);
    private PendingGroup? _pendingGroupSelection;
    private bool _pendingGroupSnapshotReady;
    private long _groupPresentationVersion;
    private KsGroupReportWindow? _publishedGroupReport;
    private PendingGroup? _publishedSavedGroup;

    private void ClearPendingGroup()
    {
        _pendingGroupSelection = null;
        _pendingGroupSnapshotReady = false;
    }

    private bool GroupVisitCurrent(long visit, AllContractActsWindow? overview) =>
        visit == _groupPresentationVersion && ReferenceEquals(overview, _allActs) && _bound && IsLoaded && IsVisible &&
        ActsPage.IsVisible && overview?.IsMutating != true;

    private void SyncVisibleDocumentSelection(AllContractActsWindow? overview)
    {
        if (EditorGroupHost.Content is KsGroupReportWindow report && ReferenceEquals(report, _publishedGroupReport))
            overview?.SyncGroupSelection(report.GroupKey);
        else if (EditorGroupHost.Content is ActsEditorView linkedEditor)
            overview?.SyncEditorSelection(linkedEditor.SelectedActId);
        else if (_pendingGroupSelection is { } pending && ReferenceEquals(pending.Owner, overview))
            overview?.SyncGroupSelection(pending.Selection.Key);
        else
            overview?.SyncEditorSelection(EmbeddedEditor.SelectedActId);
    }

    // Suspend only a previously installed saved group. A partial install,
    // draft preview or old auto-export is never resumed after a tab visit.
    private void SuspendEditorGroupReport()
    {
        var overview = _allActs;
        var visit = ++_groupPresentationVersion;
        var report = EditorGroupHost?.Content as KsGroupReportWindow;
        if (report is not null)
        {
            _pendingGroupSelection = ReferenceEquals(report, _publishedGroupReport) ? _publishedSavedGroup : null;
            _pendingGroupSnapshotReady = false;
        }
        CloseEditorGroupReport(visit, refresh: false);
        if (report is not null && visit == _groupPresentationVersion && ReferenceEquals(overview, _allActs))
            SyncVisibleDocumentSelection(overview);
    }

    private void AbandonPendingGroup()
    {
        var overview = _allActs;
        var visit = _groupPresentationVersion;
        ClearPendingGroup();
        if (!GroupVisitCurrent(visit, overview) || EditorGroupHost.Content is not null) return;
        overview?.SyncEditorSelection(EmbeddedEditor.SelectedActId);
        if (GroupVisitCurrent(visit, overview) && EditorGroupHost.Content is null)
            EmbeddedEditor.RefreshOnTabReturn();
    }

    private void TryRestorePendingGroup()
    {
        var visit = _groupPresentationVersion;
        if (!_pendingGroupSnapshotReady || _pendingGroupSelection is not { Owner: { IsBusy: false } overview } pending ||
            !GroupVisitCurrent(visit, overview) || !EmbeddedEditor.CanNavigateWorkspace) return;
        ClearPendingGroup();
        if (!overview.TryRestoreGroup(pending.Selection) && GroupVisitCurrent(visit, overview))
            AbandonPendingGroup();
    }

    // This is the existing group report control, not a second calculation or
    // export path. Commit, WPF bindings, and selection may reenter navigation.
    private bool ShowEditorGroupReport(KsGroupReportWindow report)
    {
        var overview = _allActs;
        var visit = _groupPresentationVersion;
        var nonce = _ownedKs2Nonce;
        bool CanAttach() => GroupVisitCurrent(visit, overview) && nonce == _ownedKs2Nonce &&
            (nonce is not null) == report.IsScopedReadOnly &&
            report.IsEmbeddedSourceCurrent(nonce is null ? null : _ownedKs2LaunchCursor);
        bool StillInstalled() => CanAttach() && ReferenceEquals(EditorGroupHost.Content, report);
        bool IsPublished() => GroupVisitCurrent(visit, overview) && ReferenceEquals(EditorGroupHost.Content, report) &&
            ReferenceEquals(_publishedGroupReport, report);

        var published = false;
        try
        {
            if (!CanAttach() || !EmbeddedEditor.TryCommitWorkspaceNavigation() || !CanAttach()) return false;
            visit = ++_groupPresentationVersion;
            ClearPendingGroup();
            CloseEditorGroupReport(visit, refresh: false);
            if (!CanAttach() || EditorGroupHost.Content is not null) return false;
            report.ActRequested += (_, act) =>
            {
                if (IsPublished() && overview is not null && !overview.TryOpenReportAct(report, act) && IsPublished())
                    overview.RequestRefresh();
            };
            report.GroupActionsRequested += (_, anchor) =>
            {
                if (IsPublished() && overview is not null && !overview.TryOpenReportActions(report, anchor) && IsPublished())
                    overview.RequestRefresh();
            };
            report.OwnedGroupActionsChanged += () =>
            {
                if (IsPublished()) SettingsButton.IsEnabled = CanOpenSettings;
            };
            EditorGroupHost.Content = report;
            if (!StillInstalled()) return false;
            EmbeddedEditor.Visibility = Visibility.Collapsed;
            if (!StillInstalled()) return false;
            EditorGroupHost.Visibility = Visibility.Visible;
            if (!StillInstalled()) return false;
            overview?.SyncGroupSelection(report.GroupKey);
            if (!StillInstalled()) return false;
            ApplyModeBarLayout();
            if (!StillInstalled()) return false;
            _publishedSavedGroup = nonce is null && overview is not null && overview.CaptureGroupSelection(report) is { } selection
                ? new PendingGroup(overview, selection) : null;
            _publishedGroupReport = report;
            report.IsEmbeddedInstalled = true;
            UpdateTreeCommandState();
            published = StillInstalled() && IsPublished();
            return published;
        }
        finally
        {
            if (!published)
            {
                if (visit == _groupPresentationVersion && ReferenceEquals(EditorGroupHost.Content, report))
                    CloseEditorGroupReport(visit, refresh: true);
                else
                {
                    report.Dispose();
                    if (GroupVisitCurrent(visit, overview)) SyncVisibleDocumentSelection(overview);
                }
            }
        }
    }

    private void CloseEditorGroupReport(bool refresh) => CloseEditorGroupReport(++_groupPresentationVersion, refresh);

    private void CloseEditorGroupReport(long visit, bool refresh)
    {
        if (visit != _groupPresentationVersion || EditorGroupHost is null || EmbeddedEditor is null) return;
        var overview = _allActs;
        var content = EditorGroupHost.Content;
        // Linked KS-2 is normally read-only. Nevertheless an unexpected
        // write/readback barrier must survive a host hide/unload too, not
        // just the main radio's defensive pin. Never discard an outcome.
        if (content is ActsEditorView { HasActTabWriteBarrier:true }) return;
        if (content is not null)
        {
            if (ReferenceEquals(content, _publishedGroupReport))
            {
                _publishedGroupReport = null;
                _publishedSavedGroup = null;
            }
            (content as IDisposable)?.Dispose();
            if (visit != _groupPresentationVersion || !ReferenceEquals(EditorGroupHost.Content, content)) return;
            EditorGroupHost.Content = null;
        }
        else if (EditorGroupHost.Visibility == Visibility.Collapsed && EmbeddedEditor.Visibility == Visibility.Visible)
            return;

        bool OwnsEmptyHost() => visit == _groupPresentationVersion && EditorGroupHost.Content is null;
        if (!OwnsEmptyHost()) return;
        EditorGroupHost.Visibility = Visibility.Collapsed;
        if (!OwnsEmptyHost()) return;
        EmbeddedEditor.Visibility = Visibility.Visible;
        if (!OwnsEmptyHost()) return;
        UpdateTreeCommandState();
        if (!OwnsEmptyHost()) return;
        ApplyModeBarLayout();
        if (refresh && OwnsEmptyHost() && GroupVisitCurrent(visit, overview))
        {
            overview?.SyncEditorSelection(EmbeddedEditor.SelectedActId);
            if (OwnsEmptyHost() && GroupVisitCurrent(visit, overview)) EmbeddedEditor.RefreshOnTabReturn();
        }
    }
}
