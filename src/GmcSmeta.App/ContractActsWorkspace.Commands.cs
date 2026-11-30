using System.Windows;
using System.Windows.Controls;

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

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (!_bound || _creatingAct || _treeCommandPending || SettingsButton.ContextMenu is not { } menu) return;
        InitialCostsMenuItem.IsEnabled = ActsPage.IsVisible && _allActs?.CanEditInitialCosts == true;
        menu.PlacementTarget = SettingsButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void InitialCosts_Click(object sender, RoutedEventArgs e)
    {
        if (!_creatingAct && !_treeCommandPending && ActsPage.IsVisible)
            _allActs?.RequestInitialCosts();
    }
}
