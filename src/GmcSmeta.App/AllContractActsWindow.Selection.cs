using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    private Ks2RowVm[] MarkedActs() => _visibleRows.Values
        .Where(r => r.CanMark && _markedIds.Contains(r.Id)).ToArray();

    private static bool IsMarkInput(object? source)
    {
        for (var node = source as DependencyObject; node is not null;)
        {
            if (node is System.Windows.Controls.Primitives.ToggleButton) return true;
            if (node is TreeViewItem) return false;
            node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    internal void SyncEditorSelection(long actId)
    {
        if (_closed || (!_groupSelected && _selectedActId == actId)) return;
        _groupSelected = false;
        _selectedActId = actId;
        _selectedGroupKey = _treeRows.ById.TryGetValue(actId, out var row)
            ? GmcSmeta.Core.Domain.KsWorkspaceProjection.GroupKey(row.Info) : "";
        QueueTreeSelection();
    }

    internal void SyncGroupSelection(string key)
    {
        if (_closed || (_groupSelected && _selectedGroupKey == key)) return;
        SetSelectedGroup(key);
        QueueTreeSelection();
    }

    internal IReadOnlyList<SqlServerKsContractScope.Document> SourceDocuments =>
        _scope?.Documents ?? Array.Empty<SqlServerKsContractScope.Document>();

    internal sealed record CreationTarget(SqlServerKsContractScope.Scope Scope,
        SqlServerKsContractScope.Document Document,SqlWriteFeedCursor? Cursor=null);

    internal CreationTarget? CaptureCreationTarget(long documentId)
    {
        if (!CanUseTree || _scope is not { } scope ||
            scope.Documents.SingleOrDefault(d => d.Id == documentId) is not { } document ||
            document.Id <= 0 || document.Id > int.MaxValue) return null;
        if (_scopedNonce is not null)
        {
            // Creation is owned by the embedded editor of the current
            // document. The linked tree only supplies its exact legal basis.
            if (document.Id!=_contractId || _scopedCursor is not { IsPartial:false } cursor ||
                !ReferenceEquals(scope,_scopedBasis?.Scope)) return null;
            return new(scope,document,cursor);
        }
        return string.IsNullOrWhiteSpace(scope.Revision) ? null : new(scope,document);
    }

    internal bool IsCurrentCreationTarget(CreationTarget target) =>
        !_closed && !_loading && !IsMutating && ReferenceEquals(_scope, target.Scope) &&
        target.Scope.Documents.Contains(target.Document) &&
        (_scopedNonce is not null
            ? target.Cursor is { IsPartial:false } && ReferenceEquals(target.Cursor,_scopedCursor) &&
                ReferenceEquals(target.Scope,_scopedBasis?.Scope) && target.Document.Id==_contractId
            : target.Cursor is null && !string.IsNullOrWhiteSpace(target.Scope.Revision));

    internal sealed record OwnedReadOnlyActTarget(string Connection, string Nonce, long AgreementId,
        int OverviewDocumentId, SqlWriteFeedCursor Cursor, SqlServerActs.ActInfo Act,
        IReadOnlyList<SqlServerKsPrintData.Line>? ReportLines = null, SqlWriteFeedCursor? ReadFloor = null,
        bool FromTree = false);

    // Keep an owned navigation consumer separate from the legacy event. It
    // must re-admit the exact agreement/act in its own authoritative Snapshot.
    internal Func<OwnedReadOnlyActTarget, bool>? OpenOwnedReadOnlyAct { get; set; }

    private bool TryOpenOwnedAct(SqlServerActs.ActInfo requested,
        SqlWriteFeedCursor? shownReportCursor = null, string? shownGroup = null,
        IReadOnlyList<SqlServerKsPrintData.Line>? shownReportLines = null, SqlWriteFeedCursor? printCursor = null)
    {
        if (!CanUseTree || _scopedNonce is not { } nonce ||
            _scopedCursor is not { IsPartial: false } cursor ||
            _scope is not { LegalAgreementId: long agreement } scope ||
            !ReferenceEquals(scope, _scopedBasis?.Scope) ||
            shownReportCursor is not null && (!ReferenceEquals(cursor, shownReportCursor) ||
                printCursor?.IsCompletedContinuationOf(shownReportCursor) != true) ||
            !scope.Documents.Any(d => d.Id == requested.ContractId) ||
            scope.Acts.SingleOrDefault(a => a.Id == requested.Id && a.ContractId == requested.ContractId)
                is not { } act ||
            // A report and the overview can come from different SQL snapshots
            // under the same continuation floor. Both saved-group paths use
            // the same ActInfo projection; the report preserves these rows.
            shownReportCursor is not null && (act != requested || shownReportLines is null) ||
            shownGroup is not null &&
                !_groups.Any(g => g.Key == shownGroup && g.Acts.Any(a => a.Id == act.Id && a.ContractId == act.ContractId)) ||
            OpenOwnedReadOnlyAct is not { } open)
            return false;
        try
        {
            var floor = RequiredOverviewCursor(cursor, _scopedOverviewFeedCursor, printCursor);
            if (floor?.IsCompletedContinuationOf(cursor) != true) return false;
            if (!open(new(_connectionString, nonce, agreement, _contractId, cursor, act, shownReportLines, floor,
                FromTree: shownReportCursor is null))) return false;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Open owned KS-2 {0}: {1}", act.Id, ex);
            if (!_closed) OverviewStatus.Text = "Не удалось открыть КС-2: " + ex.Message;
            return false;
        }
        SetSelectedAct(act);
        QueueTreeSelection();
        return true;
    }

    // Report and tree use the same current legal snapshot and the same ActRequested
    // route. A stale report cannot redirect a command to a different group.
    private GmcSmeta.Core.Domain.KsWorkspaceProjection.Ks3Group? CurrentReportGroup(KsGroupReportWindow report)
    {
        if (_scopedNonce is not null || report.IsScopedReadOnly ||
            !CanUseTree || !report.IsSavedGroup || _scope is not { } scope ||
            string.IsNullOrWhiteSpace(scope.Revision) || scope.Revision != report.ExpectedRevision ||
            !scope.Documents.Any(d => d.Id == report.SourceDocumentId)) return null;
        return _groups.SingleOrDefault(g => g.Key == report.GroupKey);
    }

    internal bool TryOpenReportAct(KsGroupReportWindow report, SqlServerActs.ActInfo requested)
    {
        if (CurrentReportGroup(report) is not { } group ||
            group.Acts.SingleOrDefault(a => a.Id == requested.Id && a.ContractId == requested.ContractId) is not { } act ||
            ActRequested is not { } open) return false;
        // The act may be filtered out or the tree collapsed. Its identity,
        // not the visible rows, is the authoritative report selection.
        SetSelectedAct(act);
        QueueTreeSelection();
        open(this, act);
        return true;
    }

    internal bool TryOpenReportActions(KsGroupReportWindow report, System.Windows.Controls.Button anchor)
    {
        if (CurrentReportGroup(report) is not { } group) return false;
        ShowGroupActionsMenu(group, anchor, includeNavigationAndExport: false);
        return true;
    }

    internal sealed record GroupSelection(string Key, long SourceDocumentId, long? MemberActId,
        long? LegalAgreementId, long[] ActIds);

    internal GroupSelection? CaptureGroupSelection(KsGroupReportWindow report)
    {
        if (!report.IsSavedGroup || _scope is not { } scope ||
            !scope.Documents.Any(d => d.Id == report.SourceDocumentId) ||
            _groups.FirstOrDefault(g => g.Key == report.GroupKey) is not { } group) return null;
        return new GroupSelection(group.Key, report.SourceDocumentId, report.MemberActId,
            scope.LegalAgreementId, group.Acts.Select(a => a.Id).ToArray());
    }

    internal bool TryRestoreGroup(GroupSelection selection)
    {
        if (!CanUseTree || _scope is not { } scope || string.IsNullOrWhiteSpace(scope.Revision) ||
            scope.LegalAgreementId != selection.LegalAgreementId ||
            !scope.Documents.Any(d => d.Id == selection.SourceDocumentId) ||
            _groups.FirstOrDefault(g => g.Key == selection.Key) is not { } group ||
            !group.Acts.Any(a => selection.ActIds.Contains(a.Id))) return false;
        if (selection.MemberActId is long member &&
            !group.Acts.Any(a => a.Id == member && a.ContractId == selection.SourceDocumentId)) return false;
        return OpenGroupKs3(selection.Key, sourceDocumentId: selection.SourceDocumentId,
            memberActId: selection.MemberActId);
    }

    private void CaptureExpansion()
    {
        foreach (var item in ActsTree.Items.OfType<Ks3GroupVm>())
            if (ActsTree.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem node)
                _expansion[item.Info.Key] = node.IsExpanded;
    }

    private Action? _resumeIdleTreeSelection;

    private void ResumeIdleTreeSelection()
    {
        var resume = _resumeIdleTreeSelection;
        _resumeIdleTreeSelection = null;
        resume?.Invoke();
    }

    private void QueueTreeSelection(bool restoreExpansion = false, bool idleRefresh = false)
    {
        _resumeIdleTreeSelection = null;
        var version = ++_selectionVersion;
        var request = _requestVersion;
        var source = idleRefresh ? ActsTree.ItemsSource : null;
        // The Loaded callback can outlive a tab visit or be interrupted by layout events.
        bool PaneCurrent() => !_closed && version == _selectionVersion && IsLoaded && IsVisible && CanRead;
        bool RequestCurrent()
        {
            if (!PaneCurrent()) return false;
            if (!idleRefresh) return true;
            if (request != _requestVersion || !ReferenceEquals(source, ActsTree.ItemsSource)) return false;
            // A nested dispatcher frame can run this before the binding has published its basis.
            if (!_loading)
            {
                if (_scopedCursor is not { IsPartial: false } cursor || !CoversOwnedLaunch(cursor) ||
                    _scope is null || !ReferenceEquals(_scope, _scopedBasis?.Scope)) return false;
                if (CanUseScopedIdleOverview()) return true;
            }
            // Keep the exact restore, not a new selection request or a second SQL read.
            _resumeIdleTreeSelection = Schedule;
            return false;
        }
        void Schedule() => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!RequestCurrent()) return;
            _updatingSelection = true;
            try
            {
                TreeViewItem? target = null;
                TreeViewItem? previous = null;
                foreach (var group in ActsTree.Items.OfType<Ks3GroupVm>())
                {
                    if (ActsTree.ItemContainerGenerator.ContainerFromItem(group) is not TreeViewItem parent)
                        continue;
                    if (restoreExpansion && _expansion.TryGetValue(group.Info.Key, out var expanded))
                    {
                        if (idleRefresh && !RequestCurrent()) return;
                        parent.IsExpanded = expanded;
                        if (!RequestCurrent()) return;
                    }
                    if (parent.IsSelected) previous = parent;
                    foreach (var child in group.Acts)
                        if (parent.ItemContainerGenerator.ContainerFromItem(child) is TreeViewItem node && node.IsSelected)
                            previous = node;
                    if (_groupSelected && group.Info.Key == _selectedGroupKey)
                        target = parent;
                    else if (!_groupSelected && group.Acts.FirstOrDefault(a => a.Id == _selectedActId) is { } act)
                    {
                        if (idleRefresh && !RequestCurrent()) return;
                        parent.IsExpanded = true;
                        if (!RequestCurrent()) return;
                        parent.UpdateLayout();
                        if (!RequestCurrent()) return;
                        target = parent.ItemContainerGenerator.ContainerFromItem(act) as TreeViewItem;
                    }
                }
                if (!RequestCurrent()) return;
                if (target is not null) target.IsSelected = true;
                else if (previous is not null) previous.IsSelected = false;
            }
            finally { _updatingSelection = false; }
        }), DispatcherPriority.Loaded);
        Schedule();
    }
}
