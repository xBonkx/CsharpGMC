using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ContractActsWorkspace
{
    private bool _treeCommandPending;

    private async Task ExecuteTreeActCommandAsync(AllContractActsWindow overview,
        AllContractActsWindow.TreeActCommand command)
    {
        if (_creatingAct || _treeCommandPending || !ReferenceEquals(_allActs, overview) ||
            !IsLoaded || !IsVisible || !ActsPage.IsVisible || !overview.IsCurrentTreeActCommand(command) ||
            !EmbeddedEditor.TryCommitWorkspaceNavigation()) return;
        var connectionString = _connectionString;
        var originalDocument = _contractId;
        var sourceId = checked((int)command.Act.ContractId);
        bool StillCurrent() => ReferenceEquals(_allActs, overview) && _connectionString == connectionString &&
            _contractId == originalDocument && IsLoaded && IsVisible && ActsPage.IsVisible &&
            overview.IsCurrentTreeActCommand(command);

        _treeCommandPending = true;
        ClearPendingGroup();
        CloseEditorGroupReport(refresh: false);
        UpdateTreeCommandState();
        try
        {
            if (!StillCurrent() ||
                !EmbeddedEditor.TryStartOverviewActLoad(connectionString, sourceId, command.Act.SourceName,
                    command.Act.Id, out var load)) return;
            ActSourceCombo.SelectedValue = command.Act.ContractId;
            await load;
            if (!StillCurrent()) return;
            // Do not execute a modal action with a disabled editor. Navigation
            // remains blocked by the pending flag until the handler starts.
            RightHost.IsEnabled = true;
            EmbeddedEditor.ExecuteTreeActCommand(connectionString, sourceId, command.Act.Id,
                command.Scope.Revision!, command.Action);
        }
        finally
        {
            _treeCommandPending = false;
            if (ReferenceEquals(_allActs, overview)) RefreshTreeFromEditor();
            else UpdateTreeCommandState();
        }
    }

    private async Task ExecuteOwnedTreeActCommandAsync(AllContractActsWindow overview,
        AllContractActsWindow.OwnedTreeActCommand command)
    {
        var target = command.Target;
        var launch = _ownedKs2LaunchCursor;
        if (_creatingAct || _treeCommandPending || Window.GetWindow(this) is not { IsLoaded:true } owner ||
            launch is not { IsPartial:false } ||
            target.ReadFloor is not { IsPartial:false } floor) return;
        var readFloor = floor.IsCompletedContinuationOf(launch) ? floor :
            launch.IsCompletedContinuationOf(floor) ? launch : null;
        var visit = _groupPresentationVersion;
        bool CurrentHost() => readFloor is not null && ReferenceEquals(_ownedKs2LaunchCursor, launch) &&
            ReferenceEquals(_allActs, overview) && IsLoaded && IsVisible && ActsPage.IsVisible &&
            owner.IsLoaded && ReferenceEquals(owner, Window.GetWindow(this)) &&
            visit == _groupPresentationVersion && target.Nonce == _ownedKs2Nonce &&
            target.Connection == _connectionString && target.OverviewDocumentId == _contractId &&
            target.Act.ContractId == _contractId && overview.IsCurrentOwnedTreeActCommand(command);
        if (!CurrentHost() || !EmbeddedEditor.TryCommitWorkspaceNavigation() || !CurrentHost()) return;
        _treeCommandPending = true;
        visit = ++_groupPresentationVersion;
        try
        {
            ClearPendingGroup();
            CloseEditorGroupReport(visit, refresh: false);
            if (!CurrentHost() || EditorGroupHost.Content is not null) return;
            UpdateTreeCommandState();
            if (!CurrentHost() || EditorGroupHost.Content is not null) return;
            await EmbeddedEditor.BindOwnedSchema32EditableAsync(target.Connection, target.Nonce,
                target.OverviewDocumentId, _title, target.Act.Id, readFloor, target.AgreementId);
            if (!CurrentHost()) return;
            RightHost.IsEnabled = true;
            if (!CurrentHost()) return;
            if (command.Action == AllContractActsWindow.ActAction.Properties &&
                command.Scope.Documents.SingleOrDefault(d => d.Id == target.Act.ContractId) is { } source)
                await EmbeddedEditor.EditOwnedTreeActAsync(target, source.Form, CurrentHost);
            else if (command.Action == AllContractActsWindow.ActAction.Delete)
                await EmbeddedEditor.DeleteOwnedTreeActAsync(target, CurrentHost);
        }
        catch (SqlWriteDependencyException error)
        {
            if (CurrentHost()) MessageBox.Show(owner, error.Message,
                command.Action == AllContractActsWindow.ActAction.Properties ? "Свойства КС-2" : "Удаление КС-2",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _treeCommandPending = false;
            if (ReferenceEquals(_allActs, overview)) RefreshTreeFromEditor();
            else UpdateTreeCommandState();
        }
    }

    private sealed record SettingsTarget(string Connection, int Document, AllContractActsWindow? Overview,
        SqlServerKsContractScope.Scope? InitialCostsScope, string? ScopedNonce, SqlWriteFeedCursor? Cursor, Window Owner, long Visit,
        AllContractActsWindow.OwnedPrintRequisitesTarget? PrintScope, KsGroupReportWindow? Report,
        Action? ViewReportRequisites);

    private KsGroupReportWindow? CurrentOwnedInitialCostReport() =>
        _publishedGroupReport is { CanUseOwnedGroupActions: true } report &&
        ReferenceEquals(EditorGroupHost.Content, report) && report.SourceDocumentId == _contractId &&
        _allActs?.CaptureInitialCostsScope() is { Opening: null } scope && !scope.Acts.Any(a => a.Signed)
            ? report : null;

    private KsGroupReportWindow? CurrentOwnedSettingsReport() =>
        _publishedGroupReport is { } report && ReferenceEquals(EditorGroupHost.Content, report) &&
        report.SourceDocumentId == _contractId && report.CanViewPublishedReportRequisites
            ? report : CurrentOwnedInitialCostReport();

    private bool CanOpenSettings => _bound && IsLoaded && IsVisible &&
        !_creatingAct && !_treeCommandPending && _allActs?.IsBusy != true &&
        EmbeddedEditor.CanNavigateWorkspace &&
        (_ownedKs2Nonce is null || ActsPage.IsVisible &&
            (EditorGroupHost.Content is null && (_allActs?.CaptureOwnedPrintRequisitesTarget(_contractId) is not null ||
                _allActs?.CaptureInitialCostsScope() is not null) || CurrentOwnedSettingsReport() is not null));

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (!CanOpenSettings || SettingsButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = SettingsButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void Settings_Opened(object sender, RoutedEventArgs e)
    {
        // Native right click/keyboard opening must capture the same target as
        // the explicit toolbar click. Never resolve a new document at Click.
        var report = _ownedKs2Nonce is not null ? CurrentOwnedSettingsReport() : null;
        var target = CanOpenSettings && Window.GetWindow(this) is { IsLoaded:true, IsVisible:true } owner
            ? new SettingsTarget(_connectionString, _contractId, _allActs,
                ActsPage.IsVisible && (report is null || ReferenceEquals(CurrentOwnedInitialCostReport(), report))
                    ? _allActs?.CaptureInitialCostsScope() : null,
                _ownedKs2Nonce, _allActs?.ScopedOverviewCursor, owner, _groupPresentationVersion,
                EditorGroupHost.Content is null ? _allActs?.CaptureOwnedPrintRequisitesTarget(_contractId) : null,
                report, report?.CaptureReportRequisites())
            : null;
        RequisitesMenuItem.Tag = InitialCostsMenuItem.Tag = target;
        RequisitesMenuItem.IsEnabled = target is { ScopedNonce: null } or { PrintScope: not null } or { ViewReportRequisites: not null };
        RequisitesMenuItem.Header = report is not null ? "Посмотреть реквизиты отчёта…" : "Реквизиты для КС…";
        RequisitesMenuItem.ToolTip = _ownedKs2Nonce is null ? null : target?.Report is not null
            ? "Реквизиты из отчёта КС-3, только просмотр."
            : target?.PrintScope is null ? "Дождитесь загрузки данных выбранного договора КС."
            : "Реквизиты выбранного приложения и его договора.";
        InitialCostsMenuItem.IsEnabled = target?.InitialCostsScope is not null &&
            (target.ScopedNonce is null || target.Cursor is { IsPartial:false });
    }

    private bool IsCurrentSettingsHost(SettingsTarget target) => CanOpenSettings && IsCurrentSettingsBinding(target);

    private bool IsCurrentSettingsBinding(SettingsTarget target) => _bound && IsLoaded && IsVisible &&
        (target.ScopedNonce is null || ActsPage.IsVisible && target.Visit == _groupPresentationVersion &&
            ReferenceEquals(EditorGroupHost.Content, target.Report) &&
            (target.Report is null || ReferenceEquals(CurrentOwnedSettingsReport(), target.Report))) &&
        target.Connection == _connectionString && target.Document == _contractId &&
        target.ScopedNonce == _ownedKs2Nonce && ReferenceEquals(target.Overview, _allActs) &&
        target.Owner is { IsLoaded:true, IsVisible:true } && ReferenceEquals(Window.GetWindow(this), target.Owner);

    private SettingsTarget? CurrentSettingsTarget(object sender) =>
        sender is MenuItem { Tag: SettingsTarget target, IsEnabled: true } && IsCurrentSettingsHost(target)
            ? target : null;

    private void InitialCosts_Click(object sender, RoutedEventArgs e)
    {
        if (!ActsPage.IsVisible || CurrentSettingsTarget(sender) is not { InitialCostsScope: { } scope, Overview: { } overview } target)
            return;
        if (target.ScopedNonce is null)
        {
            overview.RequestInitialCosts(scope);
            return;
        }
        // This is the tree's admitted accounting Snapshot, not the print
        // snapshot or a linked editor underneath the toolbar.
        bool OwnedTargetCurrent() => IsCurrentSettingsHost(target) &&
            (target.Report is null || ReferenceEquals(CurrentOwnedInitialCostReport(), target.Report)) &&
            target.Cursor is { IsPartial:false } && ReferenceEquals(overview.ScopedOverviewCursor, target.Cursor) &&
            ReferenceEquals(overview.CaptureInitialCostsScope(), scope);
        overview.RequestInitialCosts(scope, OwnedTargetCurrent);
    }
}
