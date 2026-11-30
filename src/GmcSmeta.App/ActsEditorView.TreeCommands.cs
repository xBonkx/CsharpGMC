using System.Windows;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    internal void ExecuteTreeActCommand(string connectionString, int contractId, long actId,
        string expectedRevision, AllContractActsWindow.ActAction action)
    {
        var target = CaptureActCommand();
        if (!IsVisible || target is null || target.ConnectionString != connectionString ||
            target.ContractId != contractId || target.ActId != actId || target.Revision != expectedRevision ||
            _contractLocked || _signed || !IsCurrentActCommand(target))
        {
            SetStatus("КС-2 изменилась или недоступна для правки. Откройте меню заново.", true);
            return;
        }
        // Exactly the same handlers as the active editor, including confirmation,
        // revision guards, write permissions and mandatory post-write readback.
        if (action == AllContractActsWindow.ActAction.Properties) Props_Click(this, new RoutedEventArgs());
        else if (action == AllContractActsWindow.ActAction.Delete) DeleteAct_Click(this, new RoutedEventArgs());
    }
}
