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

    private sealed record SettingsTarget(string Connection, int Document, AllContractActsWindow? Overview,
        SqlServerKsContractScope.Scope? InitialCostsScope);

    private bool CanOpenSettings => _ownedKs2Nonce is null && _bound && IsLoaded && IsVisible &&
        !_creatingAct && !_treeCommandPending && _allActs?.IsBusy != true &&
        EmbeddedEditor.CanNavigateWorkspace;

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
        var target = CanOpenSettings ? new SettingsTarget(_connectionString, _contractId,
            _allActs, ActsPage.IsVisible ? _allActs?.CaptureInitialCostsScope() : null) : null;
        RequisitesMenuItem.Tag = InitialCostsMenuItem.Tag = target;
        RequisitesMenuItem.IsEnabled = target is not null;
        InitialCostsMenuItem.IsEnabled = target?.InitialCostsScope is not null;
    }

    private SettingsTarget? CurrentSettingsTarget(object sender) =>
        sender is MenuItem { Tag: SettingsTarget target, IsEnabled: true } && CanOpenSettings &&
        target.Connection == _connectionString && target.Document == _contractId &&
        ReferenceEquals(target.Overview, _allActs) ? target : null;

    private void InitialCosts_Click(object sender, RoutedEventArgs e)
    {
        if (ActsPage.IsVisible && CurrentSettingsTarget(sender) is { InitialCostsScope: { } scope, Overview: { } overview })
            overview.RequestInitialCosts(scope);
    }
}
